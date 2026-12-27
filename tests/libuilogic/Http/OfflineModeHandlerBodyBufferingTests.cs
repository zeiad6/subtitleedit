using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.Settings;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace LibUiLogicTests.Http;

/// <summary>
/// The handler buffers a small request body before the first send so a 307/308 can replay it, and
/// deliberately does not buffer a large one: a redirect that then needs the body fails loudly
/// instead of sending half of one. Both paths are awaited (no GetAwaiter().GetResult() inside the
/// handler). A loopback server is used because loopback is the one destination offline mode allows,
/// which keeps these tests deterministic without any internet access.
/// </summary>
public class OfflineModeHandlerBodyBufferingTests : IDisposable
{
    /// <summary>
    /// The handler's MaxBufferedRequestBody, plus one byte: the smallest body that must fail a
    /// replay rather than be held in memory.
    /// </summary>
    private const int OverThresholdBodySize = 8 * 1024 * 1024;

    private readonly bool _originalOffline;
    private readonly HttpListener _listener;
    private readonly string _prefix;
    private readonly Task _serverLoop;

    // path -> (status, Location). "final" is the only route with no Location: it answers 200 with
    // the body it received, so the client sees what arrived over the wire.
    private readonly Dictionary<string, (int Status, string? Location)> _routes = new(StringComparer.Ordinal);

    // What each path actually received (path -> raw body bytes, content type), written by the serve
    // loop before the response is sent, so a replay is checked rather than assumed.
    private readonly ConcurrentDictionary<string, byte[]> _received = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _receivedContentType = new(StringComparer.Ordinal);

    public OfflineModeHandlerBodyBufferingTests()
    {
        _originalOffline = Configuration.Settings.General.OfflineMode;
        _listener = new HttpListener();
        _prefix = $"http://127.0.0.1:{FreePort()}/";
        _listener.Prefixes.Add(_prefix);
        _listener.Start();
        Route("start", 307, _prefix + "final");
        Route("final", 200, null);
        _serverLoop = Task.Run(ServeLoopAsync);
    }

    public void Dispose()
    {
        Configuration.Settings.General.OfflineMode = _originalOffline;
        try
        {
            ((IDisposable)_listener).Dispose();
        }
        catch
        {
            // ignore
        }
    }

    private async Task ServeLoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }

            var path = context.Request.Url?.AbsolutePath.TrimStart('/') ?? string.Empty;

            // Drain the request body before answering: the response is not written until the body is
            // fully read, so whatever the client sent is recorded by the time its send completes.
            byte[] receivedBody;
            using (var buffer = new MemoryStream())
            {
                await context.Request.InputStream.CopyToAsync(buffer).ConfigureAwait(false);
                receivedBody = buffer.ToArray();
            }

            _received[path] = receivedBody;
            _receivedContentType[path] = context.Request.ContentType ?? string.Empty;

            if (_routes.TryGetValue(path, out var route))
            {
                var response = context.Response;
                response.StatusCode = route.Status;
                if (route.Location != null)
                {
                    response.Headers[HttpResponseHeader.Location] = route.Location;
                }

                var bytes = Encoding.UTF8.GetBytes(route.Location == null ? Encoding.UTF8.GetString(receivedBody) : string.Empty);
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes, 0, bytes.Length);
                response.Close();
                continue;
            }

            context.Response.StatusCode = 404;
            context.Response.Close();
        }
    }

    private static int FreePort()
    {
        var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    private void Route(string path, int status, string? location)
    {
        _routes[path] = (status, location);
    }

    [Fact]
    public async Task ATemporaryRedirectReplaysTheSameSmallBody()
    {
        Configuration.Settings.General.OfflineMode = true;

        using var client = new HttpClient(new OfflineModeHttpClientHandler());
        using var content = new StringContent("subtitle-body", Encoding.UTF8, "text/plain");
        using var request = new HttpRequestMessage(HttpMethod.Post, _prefix + "start") { Content = content };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The final hop answered with the body it received, so this is the replayed body as it
        // arrived on the wire, not a copy the handler kept.
        Assert.Equal("subtitle-body", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("subtitle-body", Encoding.UTF8.GetString(_received["start"]));
        Assert.Equal("subtitle-body", Encoding.UTF8.GetString(_received["final"]));

        // Content headers are copied onto the replayed content, so the second hop still knows what
        // it is being sent.
        Assert.Contains("text/plain", _receivedContentType["final"]);
    }

    [Fact]
    public async Task ATemporaryRedirectOfAnUnbufferedBodyFailsLoudly()
    {
        Configuration.Settings.General.OfflineMode = true;

        // One byte over the threshold, as a stream content - the shape an upload actually arrives
        // in, and the one the handler refuses to hold in memory.
        var big = new byte[OverThresholdBodySize + 1];
        using var bigStream = new MemoryStream(big);
        using var streamContent = new StreamContent(bigStream);
        streamContent.Headers.ContentLength = big.Length;

        using var request = new HttpRequestMessage(HttpMethod.Post, _prefix + "start") { Content = streamContent };
        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SendAsync(request, TestContext.Current.CancellationToken));

        Assert.Contains("not buffered", exception.Message);

        // The first hop went through with its whole body; the replay is what refused, so the
        // redirect target was never contacted a second time.
        Assert.Equal(OverThresholdBodySize + 1, _received["start"].Length);
        Assert.False(_received.ContainsKey("final"));
    }
}