using System.Net;
using System.Text;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.Settings;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace LibUiLogicTests.Http;

/// <summary>
/// The handler that fronts every HttpClient the app builds follows redirects itself while offline
/// mode is on, so a Location header cannot steer a request at a host the offline gate never saw.
/// A loopback server is used because loopback is the one destination offline mode allows, which
/// keeps these tests deterministic without any internet access.
/// </summary>
public class HttpClientRedirectGateTests : IDisposable
{
    private readonly bool _originalOffline;
    private readonly HttpListener _listener;
    private readonly string _prefix;
    private readonly Task _serverLoop;
    private readonly Dictionary<string, (int Status, string? Location, string Body)> _routes = new(StringComparer.Ordinal);

    public HttpClientRedirectGateTests()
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

        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        // The first hop is loopback and allowed; the second is remote and is what the gate refuses.
        await Assert.ThrowsAsync<OfflineModeException>(() =>
            client.GetStringAsync(_prefix + "model.bin"));
    }

    [Fact]
    public async Task ALoopbackRedirectIsFollowed()
    {
        Configuration.Settings.General.OfflineMode = true;
        Route("start", 302, _prefix + "model.bin", string.Empty);
        Route("model.bin", 200, null, "payload-bytes");

        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        var body = await client.GetStringAsync(_prefix + "start");

        Assert.Equal("payload-bytes", body);
    }

    [Fact]
    public async Task ARedirectLoopIsBounded()
    {
        Configuration.Settings.General.OfflineMode = true;
        Route("a", 302, _prefix + "b", string.Empty);
        Route("b", 302, _prefix + "a", string.Empty);

        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetStringAsync(_prefix + "a"));

        Assert.Contains("Too many redirects", exception.Message);
    }

    [Fact]
    public async Task WithInternetAccessAllowedARemoteRedirectIsStillFollowed()
    {
        // Offline mode off: the gate stops applying, but the handler still owns the chain (its
        // properties are fixed at construction), so a redirect the user has allowed out is followed
        // and the caller still sees the final body.
        Configuration.Settings.General.OfflineMode = false;
        Route("start", 302, "https://example.com/remote.bin", string.Empty);

        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        // The target does not exist on this host, so the request fails on the connection - what the
        // test pins is that the offline gate is what refused it before, not anything else in the
        // handler: with the gate out of the way the redirect is attempted.
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetStringAsync(_prefix + "start"));

        Assert.DoesNotContain("Offline mode is on", exception.ToString());
    }

    [Fact]
    public async Task WithInternetAccessAllowedALoopbackRedirectStillResolves()
    {
        // The same chain with a reachable target: offline mode off changes nothing for a request
        // that stays on the machine.
        Configuration.Settings.General.OfflineMode = false;
        Route("start", 302, _prefix + "model.bin", string.Empty);
        Route("model.bin", 200, null, "reached-with-the-gate-off");

        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        Assert.Equal("reached-with-the-gate-off", await client.GetStringAsync(_prefix + "start"));
    }

    [Fact]
    public async Task ARemoteTargetIsBlockedBeforeAnyRequestIsSent()
    {
        Configuration.Settings.General.OfflineMode = true;
        Route("model.bin", 302, "https://example.com/remote.bin", string.Empty);

        using var client = new HttpClient(new OfflineModeHttpClientHandler());

        // The direct request is refused by the original gate: the redirect handler is not what
        // keeps a remote host out when the url itself is remote.
        await Assert.ThrowsAsync<OfflineModeException>(() =>
            client.GetStringAsync("https://example.com/model.bin"));
    }
}