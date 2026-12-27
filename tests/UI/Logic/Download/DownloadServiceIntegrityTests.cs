using System.Net;
using Nikse.SubtitleEdit.Logic.Download;

namespace UITests.Logic.Download;

/// <summary>
/// Engine archives with publisher hashes in <see cref="DownloadHashManager"/> must be checked by
/// the service before its caller can unpack them. These handlers return no network data; their
/// deliberately invalid payload proves the verification call is present on every public path.
/// </summary>
public class DownloadServiceIntegrityTests
{
    [Fact]
    public async Task CrispAsr_RejectsInvalidPayloadsOnEveryDownloadPath()
    {
        using var client = CreateClient();
        var service = new CrispAsrDownloadService(client);
        var downloads = new Func<Stream, CancellationToken, Task>[]
        {
            (stream, ct) => service.DownloadEngine(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsCuda(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsCuda13(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsVulkan(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsCpu(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsCpuLegacy(stream, null, ct),
            (stream, ct) => service.DownloadEngineLinuxCuda(stream, null, ct),
            (stream, ct) => service.DownloadEngineLinuxCuda13(stream, null, ct),
            (stream, ct) => service.DownloadEngineLinuxVulkan(stream, null, ct),
            (stream, ct) => service.DownloadEngineLinuxHip(stream, null, ct),
        };

        foreach (var download in downloads)
        {
            await AssertIntegrityFailure(download, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task CrispEmbed_RejectsInvalidPayloadsOnEveryEnginePath()
    {
        using var client = CreateClient();
        var service = new CrispEmbedDownloadService(client);
        var downloads = new Func<Stream, CancellationToken, Task>[]
        {
            (stream, ct) => service.DownloadEngine(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsCuda(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsVulkan(stream, null, ct),
            (stream, ct) => service.DownloadEngineWindowsCpu(stream, null, ct),
            (stream, ct) => service.DownloadEngineLinuxCuda(stream, null, ct),
        };

        foreach (var download in downloads)
        {
            await AssertIntegrityFailure(download, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Qwen3AsrCpp_RejectsInvalidPayloadsForCpuAndVulkan()
    {
        using var client = CreateClient();
        var service = new Qwen3AsrCppDownloadService(client);

        await AssertIntegrityFailure(
            (stream, ct) => service.DownloadEngine(stream, null, ct, useVulkan: false),
            TestContext.Current.CancellationToken);
        await AssertIntegrityFailure(
            (stream, ct) => service.DownloadEngine(stream, null, ct, useVulkan: true),
            TestContext.Current.CancellationToken);
    }

    private static HttpClient CreateClient() => new(new InvalidPayloadHandler());

    private static async Task AssertIntegrityFailure(
        Func<Stream, CancellationToken, Task> download,
        CancellationToken cancellationToken)
    {
        await using var stream = new MemoryStream();
        var exception = await Assert.ThrowsAsync<IOException>(() => download(stream, cancellationToken));
        Assert.Contains("integrity check", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class InvalidPayloadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3, 4]),
            });
        }
    }
}
