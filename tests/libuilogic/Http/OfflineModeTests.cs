using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.Settings;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace LibUiLogicTests.Http;

/// <summary>
/// Offline mode is the promise that a user's files never leave the machine. The gate must block a
/// remote host, must keep local model servers reachable, and must be the safe default when a caller
/// has no settings at all.
/// </summary>
public class OfflineModeTests : IDisposable
{
    private readonly bool _original;

    public OfflineModeTests()
    {
        _original = Configuration.Settings.General.OfflineMode;
    }

    public void Dispose()
    {
        Configuration.Settings.General.OfflineMode = _original;
    }

    [Theory]
    [InlineData("https://api.openai.com/v1/chat/completions")]
    [InlineData("http://example.org/model.bin")]
    [InlineData("https://translate.googleapis.com/translate_a/single")]
    public void RemoteHostsAreBlockedWhenOffline(string url)
    {
        Configuration.Settings.General.OfflineMode = true;

        var exception = Assert.Throws<OfflineModeException>(() => OfflineMode.ThrowIfBlocked(new Uri(url)));

        Assert.Contains(new Uri(url).Host, exception.Message);
        Assert.Contains("Offline mode is on", exception.Message);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/api/chat")]
    [InlineData("http://localhost:1234/v1/chat/completions")]
    [InlineData("http://[::1]:8080/v1/models")]
    [InlineData("ftp://127.0.0.1/file")]
    public void LoopbackStaysReachableWhenOffline(string url)
    {
        Configuration.Settings.General.OfflineMode = true;

        OfflineMode.ThrowIfBlocked(new Uri(url));
    }

    [Fact]
    public void RemoteHostsAreAllowedWhenTheUserOptsIn()
    {
        Configuration.Settings.General.OfflineMode = false;

        OfflineMode.ThrowIfBlocked(new Uri("https://api.openai.com/v1/chat/completions"));
    }

    [Fact]
    public void ANullUriIsTreatedAsRemote()
    {
        Configuration.Settings.General.OfflineMode = true;

        Assert.Throws<OfflineModeException>(() => OfflineMode.ThrowIfBlocked(null));
    }

    [Fact]
    public void IsLoopback_RejectsAHostNameThatOnlyLooksLocal()
    {
        // "localhost.example.org" starts with "localhost" but resolves off the machine.
        Assert.False(OfflineMode.IsLoopback(new Uri("https://localhost.example.org/x")));
        Assert.True(OfflineMode.IsLoopback(new Uri("http://localhost:8080/x")));
    }

    [Theory]
    [InlineData("http://0.0.0.0:11434/api/chat")]
    [InlineData("http://[::]:11434/api/chat")]
    public void TheWildcardBindAddressesAreNotAnOfflineExemption(string url)
    {
        // 0.0.0.0 and [::] are the "listen on every interface" addresses a server is configured
        // with, not addresses a client connects to. A socket opened to one is routed to the OS's
        // local host, which on a machine with an external interface is that interface, so treating
        // it as loopback would let a request leave the machine while offline mode is on.
        Assert.False(OfflineMode.IsLoopback(new Uri(url)));
        Configuration.Settings.General.OfflineMode = true;

        Assert.Throws<OfflineModeException>(() => OfflineMode.ThrowIfBlocked(new Uri(url)));
    }

    [Fact]
    public void TheDefaultSettingIsOffline()
    {
        // A freshly constructed settings object must not permit traffic: the constructor default is
        // what a caller gets before any file is loaded.
        Assert.True(new GeneralSettings().OfflineMode);
    }

    [Fact]
    public async Task TheLegacyDownloaderHonoursOfflineMode()
    {
        Configuration.Settings.General.OfflineMode = true;
        using var downloader = new LegacyDownloader(new HttpClient());

        // Throws before any socket is created, so this test needs no network.
        await Assert.ThrowsAsync<OfflineModeException>(() =>
            downloader.DownloadAsync("https://example.org/model.bin", Stream.Null, cancellationToken: TestContext.Current.CancellationToken));
    }
}
