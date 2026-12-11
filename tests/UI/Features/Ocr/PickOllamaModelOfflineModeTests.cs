using System.Net;
using System.Net.Sockets;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Features.Ocr;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace UITests.Features.Ocr;

/// <summary>
/// The Ollama model picker talks to a host the user configures, which may be another machine, so
/// its client is built by <see cref="HttpClientFactoryWithProxy"/> like every other engine's.
/// These tests pin what that means: a remote host is refused while offline mode is on, and the
/// loopback exemption that keeps local Ollama servers working still applies.
///
/// A loopback fixture serves the wire format the picker parses, so nothing here needs internet.
/// </summary>
public class PickOllamaModelOfflineModeTests
{
    [Fact]
    public async Task NonLoopbackHost_WithOfflineModeOn_ReturnsAnEmptyModelList()
    {
        // Offline mode is the shipped default; restore it so a later test in this collection
        // does not inherit a machine where nothing may be sent.
        var originalOffline = Configuration.Settings.General.OfflineMode;
        Configuration.Settings.General.OfflineMode = true;

        var vm = new PickOllamaModelViewModel();
        try
        {
            // .invalid cannot resolve, so any result would only ever come from a request that
            // actually went out. The picker logs and returns an empty list on failure
            // (GetModelsWithCapabilitiesAsync catches everything), so an empty list is the
            // whole observable contract here - there is no exception to assert.
            var models = await vm.GetModelsWithCapabilitiesAsync("https://example.invalid/", apiKey: null);

            Assert.Empty(models);
        }
        finally
        {
            Configuration.Settings.General.OfflineMode = originalOffline;
        }
    }

    [Fact]
    public async Task TheGuardRefusesARemoteHostBeforeAnySocketIsOpened()
    {
        // Proof that the empty list above is the offline gate and not a failed lookup: the
        // client construction the picker uses throws for a remote host before a connection
        // exists. A client that bypassed the guard would instead fail on DNS, after a socket.
        var originalOffline = Configuration.Settings.General.OfflineMode;
        Configuration.Settings.General.OfflineMode = true;

        using var client = HttpClientFactoryWithProxy.CreateHttpClientWithProxy();
        try
        {
            var exception = await Assert.ThrowsAsync<OfflineModeException>(() =>
                client.GetAsync("https://example.invalid/api/tags", TestContext.Current.CancellationToken));

            Assert.Contains("example.invalid", exception.Message);
        }
        finally
        {
            Configuration.Settings.General.OfflineMode = originalOffline;
        }
    }

    [Fact]
    public async Task LoopbackHost_WithOfflineModeOn_ListsModelsAndTheirVisionCapability()
    {
        // Loopback is the one exemption offline mode allows: local Ollama, LM Studio and
        // llama.cpp servers must keep working with the gate on.
        var originalOffline = Configuration.Settings.General.OfflineMode;
        Configuration.Settings.General.OfflineMode = true;

        using var server = new OllamaStubServer();
        var vm = new PickOllamaModelViewModel();
        try
        {
            var listing = vm.GetModelsWithCapabilitiesAsync(server.Url, apiKey: null);

            // Bounded: a fixture that never answers fails the test instead of hanging the run.
            var finished = await Task.WhenAny(listing,
                Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            Assert.Same(listing, finished);

            var models = await listing;

            var model = Assert.Single(models);
            Assert.Equal("llava:7b", model.Name);
            Assert.True(model.IsVision);

            // One /api/tags plus one /api/show for the single model: the vision flag above could
            // only come from the show response, so the lookup path ran.
            Assert.Equal(2, server.Requests);
        }
        finally
        {
            Configuration.Settings.General.OfflineMode = originalOffline;
        }
    }

    /// <summary>
    /// Minimal Ollama fixture on loopback. Answers from the request path only - the accept loop
    /// is started by the constructor and never waits on the test thread, so the client can open
    /// its requests while this serves them. The request body is read in full before a response is
    /// written, so a POST cannot deadlock the pair.
    /// </summary>
    private sealed class OllamaStubServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _stopping = new();
        private readonly Task _loop;
        private int _requests;

        public OllamaStubServer()
        {
            var (listener, url) = StartListener();
            _listener = listener;
            Url = url;
            _loop = Task.Run(ServeLoopAsync);
        }

        public string Url { get; }

        public int Requests => Volatile.Read(ref _requests);

        public void Dispose()
        {
            _stopping.Cancel();
            try
            {
                _listener.Close();
            }
            catch
            {
                // already closed
            }

            try
            {
                _loop.Wait(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // a background answer loop must never fail the test on teardown
            }

            _stopping.Dispose();
        }

        private static (HttpListener Listener, string Url) StartListener()
        {
            for (var attempt = 0; ; attempt++)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();

                var url = "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";
                var listener = new HttpListener();
                listener.Prefixes.Add(url);
                try
                {
                    listener.Start();
                    return (listener, url);
                }
                catch (HttpListenerException) when (attempt < 5)
                {
                    listener.Close(); // the port was taken between the probe and the start
                }
            }
        }

        private async Task ServeLoopAsync()
        {
            while (!_stopping.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return; // the listener was closed - the test is over
                }

                try
                {
                    Interlocked.Increment(ref _requests);
                    await RespondAsync(context).ConfigureAwait(false);
                }
                finally
                {
                    context.Response.Close();
                }
            }
        }

        private static async Task RespondAsync(HttpListenerContext context)
        {
            // Every socket operation is bounded, so a client that walks away mid-request cannot
            // hold this loop (and with it the next request) for the length of the test run.
            using var bounded = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                var path = context.Request.Url?.AbsolutePath.TrimStart('/') ?? string.Empty;
                string json;
                if (path.Equals("api/tags", StringComparison.OrdinalIgnoreCase))
                {
                    json = "{\"models\":[{\"name\":\"llava:7b\"}]}";
                }
                else if (path.Equals("api/show", StringComparison.OrdinalIgnoreCase))
                {
                    var body = await ReadBodyAsync(context.Request, bounded.Token).ConfigureAwait(false);
                    json = body.Contains("llava:7b", StringComparison.Ordinal)
                        ? "{\"capabilities\":[\"vision\",\"completion\"]}"
                        : "{\"capabilities\":[]}";
                }
                else
                {
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(json);
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes, bounded.Token).ConfigureAwait(false);
                context.Response.Close();
            }
            catch (Exception)
            {
                // A request this fixture fails to answer is a test failure the assertions will
                // report; throwing here would only take the accept loop down with it.
            }
        }

        private static async Task<string> ReadBodyAsync(HttpListenerRequest request, CancellationToken cancellationToken)
        {
            var buffer = new byte[4096];
            using var body = new MemoryStream();
            int read;
            while ((read = await request.InputStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                body.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(body.ToArray());
        }
    }
}