using System.Net;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.Settings;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace LibUiLogicTests.Http;

/// <summary>
/// Redirects are followed by the downloader itself now, so every hop passes the offline gate. A
/// loopback test server is used because loopback is the one destination offline mode allows, which
/// makes these tests deterministic without any internet access.
/// </summary>
public class LegacyDownloaderRedirectTests : IDisposable
{
    private readonly bool _originalOffline;
    private readonly HttpListener _listener;
    private readonly string _prefix;
    private readonly Task _serverLoop;

    // path -> (status, Location, body). The server answers from this table, so a redirect chain
    // needs no handshake with the test thread.
    private readonly Dictionary<string, (int Status, string? Location, string Body)> _routes = new(StringComparer.Ordinal);

    public LegacyDownloaderRedirectTests()
    {
        _originalOffline = Configuration.Settings.General.OfflineMode;
        _listener = new HttpListener();
        _prefix = $"http://127.0.0.1:{FreePort()}/";
        _listener.Prefixes.Add(_prefix);
        _listener.Start();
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
            if (_routes.TryGetValue(path, out var route))
            {
                var response = context.Response;
                response.StatusCode = route.Status;
                if (route.Location != null)
                {
                    response.Headers[HttpResponseHeader.Location] = route.Location;
                }

                var bytes = Encoding.UTF8.GetBytes(route.Body);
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

    private void Route(string path, int status, string? location, string body)
    {
        _routes[path] = (status, location, body);
    }

    [Fact]
    public async Task ARemoteRedirectOffALoopbackServerIsBlocked()
    {
        Configuration.Settings.General.OfflineMode = true;
        Route("model.bin", 302, "https://example.com/remote.bin", string.Empty);

        using var downloader = new LegacyDownloader(new HttpClient(new OfflineModeHttpClientHandler()));

        // The second hop is remote, and the downloader is what contacts it - so the downloader,
        // not the base handler, is where the gate has to hold.
        await Assert.ThrowsAsync<OfflineModeException>(() =>
            downloader.DownloadAsync(_prefix + "model.bin", Stream.Null, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ALoopbackRedirectIsFollowed()
    {
        Configuration.Settings.General.OfflineMode = true;
        Route("start", 302, _prefix + "model.bin", string.Empty);
        Route("model.bin", 200, null, "payload-bytes");

        using var downloader = new LegacyDownloader(new HttpClient(new OfflineModeHttpClientHandler()));

        using var destination = new MemoryStream();
        await downloader.DownloadAsync(_prefix + "start", destination, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("payload-bytes", Encoding.UTF8.GetString(destination.ToArray()));
    }

    [Fact]
    public void AnHttpsPageMayNotRedirectToHttp()
    {
        // Offline mode off, so the offline gate is not what stops this: an https url answered with an
        // http Location would hand the download to anyone on the path. The rule is one comparison on
        // the response scheme, so it is asserted directly - standing up an https test server would
        // need a certificate this project does not ship.
        Assert.Throws<WebException>(() => RedirectPolicy.EnsureFollowable(
            new Uri("https://example.org/model.bin"), new Uri("http://example.org/model.bin")));
        Assert.Contains("downgrades", Assert.Throws<WebException>(() => RedirectPolicy.EnsureFollowable(
            new Uri("https://example.org/model.bin"), new Uri("http://example.org/model.bin"))).Message);
    }

    [Theory]
    [InlineData("http://example.org/a.bin", "http://example.org/b.bin")]
    [InlineData("http://example.org/a.bin", "https://example.org/b.bin")]
    [InlineData("https://example.org/a.bin", "https://example.org/b.bin")]
    public void OtherSchemeChangesAreFollowed(string from, string to)
    {
        RedirectPolicy.EnsureFollowable(new Uri(from), new Uri(to));
    }

    [Fact]
    public async Task ARedirectLoopIsBounded()
    {
        Configuration.Settings.General.OfflineMode = true;
        // Two paths that redirect to each other: the chain must stop at MaxRedirects, not spin.
        Route("a", 302, _prefix + "b", string.Empty);
        Route("b", 302, _prefix + "a", string.Empty);

        using var downloader = new LegacyDownloader(new HttpClient(new OfflineModeHttpClientHandler()));

        var exception = await Assert.ThrowsAsync<WebException>(() =>
            downloader.DownloadAsync(_prefix + "a", Stream.Null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("Too many redirects", exception.Message);
    }
}