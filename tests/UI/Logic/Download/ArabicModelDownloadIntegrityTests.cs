using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Nikse.SubtitleEdit.Features.Video.SpeechToText.Engines;
using Nikse.SubtitleEdit.Logic.Download;
using Nikse.SubtitleEdit.UiLogic.Models;
using Xunit;

namespace UITests.Logic.Download;

/// <summary>
/// A model URL that is on file in the manifest must be verified before the models view model
/// promotes the ".$$$" temporary file to its final name. A file that fails verification is
/// deleted and the failure is surfaced, so it is never offered as an installed model on the
/// strength of its size alone. URLs with no entry keep the legacy behaviour, and a cancel is
/// still reported as a cancel rather than as an integrity error.
/// </summary>
public class ArabicModelDownloadIntegrityTests : IDisposable
{
    private const string JaisQ4K = "https://huggingface.co/cstr/jais-asr-GGUF/resolve/main/jais-asr-q4_k.gguf";

    /// <summary>
    /// Answers a GET with a body and a HEAD with no range support, and honours the caller's
    /// cancellation token so a cancelled transfer is deterministic rather than racy.
    /// </summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly byte[] _content;
        private readonly HttpStatusCode _status;

        public FakeHandler(byte[] content, HttpStatusCode status = HttpStatusCode.OK)
        {
            _content = content;
            _status = status;
        }

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;

            var isHead = request.Method == HttpMethod.Head;
            var response = new HttpResponseMessage(_status)
            {
                Content = isHead ? new ByteArrayContent(Array.Empty<byte>()) : new ByteArrayContent(_content),
                RequestMessage = request,
            };

            return Task.FromResult(response);
        }
    }

    private readonly string _folder;

    public ArabicModelDownloadIntegrityTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "se-arabic-model-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private static WhisperDownloadService ServiceAt(FakeHandler handler) => new(new HttpClient(handler));

    private string TempFile(string name) => Path.Combine(_folder, name);

    [Fact]
    public async Task DownloadFile_InvalidContent_DeletesTheTemporaryFile()
    {
        // The real weights run to gigabytes, which a test must not allocate, and a size mismatch
        // is the cheapest honest stand-in for the silent-corruption case: the file that arrives
        // is not the file the manifest describes. The same-size-different-bytes case, which is
        // the one only the digest can catch, is covered directly in ModelFileVerifierTests.
        var destination = TempFile("bad-jais.gguf.$$$");
        var body = new byte[] { (byte)'E', (byte)'n', (byte)'t', (byte)'r', (byte)'y', 0x20, (byte)'n', (byte)'o', (byte)'t', 0x20, (byte)'f', (byte)'o', (byte)'u', (byte)'n', (byte)'d' };

        var ex = await Assert.ThrowsAsync<ModelIntegrityException>(() =>
            ServiceAt(new FakeHandler(body)).DownloadFile(JaisQ4K, destination, null, CancellationToken.None));

        // The temporary download is gone, so it cannot be promoted to the final name.
        Assert.False(File.Exists(destination), "the temporary file was left on disk");

        // And the message names what was expected, so the user knows what to do.
        Assert.Contains("failed verification", ex.Message, StringComparison.Ordinal);
        Assert.Contains("truncated", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadFile_InvalidContent_NamesTheManifestSizeNotTheReceivedSize()
    {
        var entry = ModelManifestCatalog.FindByUrl(JaisQ4K);
        Assert.NotNull(entry);
        var destination = TempFile("bad-jais-2.gguf.$$$");

        var ex = await Assert.ThrowsAsync<ModelIntegrityException>(() =>
            ServiceAt(new FakeHandler(new byte[] { 1, 2, 3 })).DownloadFile(JaisQ4K, destination, null, CancellationToken.None));

        Assert.Contains(entry!.SizeBytes.ToString(), ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("3 bytes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadFile_UnknownUrl_KeepsTheLegacyBehaviour()
    {
        // A URL with no manifest entry keeps the previous path: download, then the WhisperX
        // archive-hash gate, which is a no-op for anything that is not a WhisperX URL.
        var destination = TempFile("unlisted.gguf.$$$");
        var body = new byte[] { 1, 2, 3, 4, 5 };

        await ServiceAt(new FakeHandler(body)).DownloadFile("https://huggingface.co/cstr/not-in-the-manifest/model.bin", destination, null, CancellationToken.None);

        Assert.True(File.Exists(destination));
        Assert.Equal(body.Length, new FileInfo(destination).Length);
    }

    [Fact]
    public async Task DownloadFile_Cancellation_IsReportedAsACancel()
    {
        // The integrity path must not turn a user cancel into an integrity error, and it must
        // never delete the partial file a later resume would continue from.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var destination = TempFile("cancelled.gguf.$$$");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ServiceAt(new FakeHandler(new byte[] { 1, 2, 3 })).DownloadFile(JaisQ4K, destination, null, cts.Token));
    }

    [Fact]
    public void CrispAsrQwen3_OffersTheF16WeightsUnderThePublisherFileName()
    {
        // The local name is kept so an existing download and the stored model choice still resolve,
        // while the URL is the publisher's actual file. Three distinct names, verified with HEAD:
        //   qwen3-asr-0.6b-f16.gguf  -> 404 EntryNotFound
        //   qwen3-asr-0.6.gguf       -> 404 EntryNotFound (no "b" - different file again)
        //   qwen3-asr-0.6b.gguf      -> 302 then 200, Content-Length 1882037824 (the F16 weights)
        var engine = new CrispAsrQwen3();
        var f16 = Assert.Single(engine.Models.Where(m => m.Name == "qwen3-asr-0.6b-f16.gguf"));

        var url = Assert.Single(f16.Urls);
        Assert.Equal("https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF/resolve/main/qwen3-asr-0.6b.gguf", url, StringComparer.Ordinal);

        // And it is one of the verified downloads, so it reaches the disk with a digest.
        var entry = ModelManifestCatalog.FindByUrl(url);
        Assert.NotNull(entry);
        Assert.Equal(1882037824, entry!.SizeBytes);
        Assert.Equal("fbfe8f9cd93fd788683c793ff43c9d28847003f925f37fda8b075886f315bdab", entry.Sha256);
    }

    [Fact]
    public void CrispAsrQwen3_KeepsEveryOtherModelOption()
    {
        var names = new CrispAsrQwen3().Models.Select(m => m.Name).ToList();

        Assert.Contains("rumble-2-flash-q8_0.gguf", names);
        Assert.Contains("rumble-2-flash-q4_k.gguf", names);
        Assert.Contains("qwen3-asr-1.7b-q4_k.gguf", names);
        Assert.Contains("qwen3-asr-1.7b-q8_0.gguf", names);
        Assert.Contains("qwen3-asr-1.7b-f16.gguf", names);
        Assert.Contains("qwen3-asr-1.7b-ja-anime-q4_k.gguf", names);
        Assert.Contains("qwen3-asr-1.7b-ja-anime-q8_0.gguf", names);
        Assert.Contains("qwen3-asr-0.6b-q4_k.gguf", names);
        Assert.Contains("qwen3-asr-0.6b-q8_0.gguf", names);
        Assert.Contains("qwen3-asr-0.6b-f16.gguf", names);
        Assert.Equal(10, names.Count);
    }

    [Fact]
    public void CrispAsrQwen3_ForcedAlignerIsInTheManifest()
    {
        // The aligner the engine downloads must be one of the verified downloads, or it is the
        // one ASR weight that reaches disk without a digest of its own.
        var aligner = new CrispAsrQwen3().ForcedAlignerModel;

        Assert.Single(aligner.Urls);
        Assert.NotNull(ModelManifestCatalog.FindByUrl(aligner.Urls[0]));
    }

    [Fact]
    public void TheEngines_OfferEveryVerifiedUrlTheManifestDescribes()
    {
        // Reverse coverage: a manifest entry with no engine pointing at it would be dead weight,
        // and one whose engine no longer offers it would verify a download that never happens.
        // The forced aligners are listed too: the shared qwen3-forced-aligner-0.6b is offered
        // through ForcedAlignerModel rather than Models, so it would otherwise be missed.
        var offered = new CrispAsrEngineBase[]
        {
            new CrispAsrJais(),
            new CrispAsrCohere(),
            new CrispAsrQwen3(),
            new CrispAsrMega(),
        }
        .SelectMany(e => e.Models.SelectMany(m => m.Urls))
        .Append(new CrispAsrQwen3().ForcedAlignerModel.Urls[0])
        .Append(new CrispAsrMega().ForcedAlignerModel.Urls[0])
        .ToArray();

        foreach (var entry in ModelManifestCatalog.Entries)
        {
            Assert.Contains(entry.Url, offered);
        }
    }

    [Fact]
    public void TheEngines_KeepNonArabicModelsOutsideTheManifest()
    {
        // The manifest deliberately covers the Arabic/Qwen3 models only. The general
        // cohere-transcribe files, the Japanese cohere-asr-ja files and the Japanese
        // qwen3-asr anime fine-tunes are not verified, and must stay that way rather than be
        // pulled in by a broad assertion.
        var notVerified = new CrispAsrEngineBase[]
        {
            new CrispAsrCohere(),
            new CrispAsrQwen3(),
        }
        .SelectMany(e => e.Models)
        .SelectMany(m => m.Urls)
        .Where(u => !ModelManifestCatalog.IsVerifiedUrl(u))
        .ToArray();

        Assert.NotEmpty(notVerified);
        foreach (var url in notVerified)
        {
            Assert.True(
                url.Contains("cohere-transcribe-03-2026", StringComparison.Ordinal) ||
                url.Contains("cohere-asr-ja", StringComparison.Ordinal) ||
                url.Contains("ja-anime", StringComparison.Ordinal),
                $"an unverified model that is not a known exclusion: {url}");
        }
    }
}