using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Nikse.SubtitleEdit.UiLogic.Http;
using Nikse.SubtitleEdit.UiLogic.Models;

namespace LibUiLogicTests.Models;

/// <summary>
/// The store must refuse a model that cannot fit on the destination volume before it moves a byte,
/// and must keep every exit that follows from a refusal indistinguishable from a cancelled one: the
/// part file survives for a later resume, and a volume that cannot be measured (or a download whose
/// length nobody declares) is left to the old path instead of being guessed at. Every probe here is
/// a fake - no test fills a disk.
/// </summary>
public class ModelStoreDiskSpaceTests : IDisposable
{
    private const long Margin = DownloadSpace.SafetyMarginBytes;

    /// <summary>
    /// Answers GET with the whole body, or with a 206 range when the caller asks for one and
    /// <paramref name="ignoreRange"/> is false. The body carries a Content-Length only when
    /// <paramref name="stateLength"/> is set, which is how a server that chunked the transfer
    /// (and therefore states no length at all) is reproduced.
    /// </summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly byte[] _content;
        private readonly bool _stateLength;
        private readonly bool _ignoreRange;

        public FakeHandler(byte[] content, bool stateLength = true, bool ignoreRange = false)
        {
            _content = content;
            _stateLength = stateLength;
            _ignoreRange = ignoreRange;
        }

        public int Requests { get; private set; }

        public List<string?> RangeHeaders { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            RangeHeaders.Add(request.Headers.Range?.ToString());

            var offset = 0;
            if (!_ignoreRange && request.Headers.Range?.Ranges.Count > 0)
            {
                offset = (int)(request.Headers.Range.Ranges.First().From ?? 0);
            }

            HttpContent body = _stateLength
                ? new ByteArrayContent(_content[offset..])
                : new StreamContent(new MemoryStream(_content[offset..]));
            if (!_stateLength)
            {
                // Prevent StreamContent from volunteering a length: this case means chunked/unknown.
                body.Headers.ContentLength = null;
            }

            var response = new HttpResponseMessage(offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = body,
            };

            if (offset > 0)
            {
                body.Headers.ContentRange = new ContentRangeHeaderValue(offset, _content.Length - 1, _content.Length);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class FakeProbe : IFreeSpaceProbe
    {
        private readonly long _available;

        public FakeProbe(long available) => _available = available;

        public bool TryGetFreeSpace(string destinationPath, out long availableBytes)
        {
            availableBytes = _available;
            return true;
        }
    }

    private readonly string _root;

    public ModelStoreDiskSpaceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "se-model-space-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static ModelManifestEntry Entry(byte[] content, long? sizeBytes = null) => new()
    {
        Id = "space-model",
        DisplayName = "Space model",
        Url = "http://127.0.0.1:9/model.bin",
        Sha256 = Hash(content),
        SizeBytes = sizeBytes ?? content.Length,
        License = "MIT",
        Kind = ModelKind.Translation,
    };

    private ModelStore StoreAt(FakeHandler handler, long freeBytes) =>
        new(new HttpClient(handler), _root, new FakeProbe(freeBytes));

    [Fact]
    public async Task Install_FailsBeforeWriting_WhenTheVolumeIsTooSmall()
    {
        // The failure the precheck exists for: a model that cannot fit must be refused from the
        // response headers, before download.part is opened. Nothing is written, so a later attempt
        // after freeing space starts from the same clean state.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var handler = new FakeHandler(content);
        var store = StoreAt(handler, freeBytes: 10);

        await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() =>
            store.InstallAsync(Entry(content), cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(File.Exists(Path.Combine(store.GetModelFolder(Entry(content)), "download.part")));
        Assert.Equal(ModelInstallState.NotInstalled, store.GetState(Entry(content)));

        // The request was made and answered - the failure is the space, not the transport - and no
        // retry loop ran, because a second attempt cannot win bytes that were never there.
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task Install_Succeeds_WhenTheVolumeHasRoomForTheWholeModel()
    {
        var content = Encoding.UTF8.GetBytes("model bytes");
        var handler = new FakeHandler(content);
        var store = StoreAt(handler, content.Length + Margin);

        var result = await store.InstallAsync(Entry(content), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(content.Length, result.SizeBytes);
        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath, TestContext.Current.CancellationToken));
        Assert.True(await store.VerifyAsync(Entry(content), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Install_WithTheProductionProbe_SucceedsOnTheTestVolume()
    {
        // The real DriveInfo probe must not refuse a download on an ordinary volume: the same tiny
        // model that the fake probes judge goes through the public constructor here.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var store = new ModelStore(new HttpClient(new FakeHandler(content)), _root);

        var result = await store.InstallAsync(Entry(content), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(content.Length, result.SizeBytes);
    }

    [Fact]
    public async Task Install_Proceeds_WhenNeitherTheServerNorTheManifestStateALength()
    {
        // A chunked response with no declared size: there is no number to charge the volume for, so
        // the download keeps the old behaviour even against a nearly full disk.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var handler = new FakeHandler(content, stateLength: false);
        var store = StoreAt(handler, freeBytes: 1);

        var result = await store.InstallAsync(Entry(content, sizeBytes: 0), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(content.Length, result.SizeBytes);
        Assert.True(await store.VerifyAsync(Entry(content, sizeBytes: 0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Install_UsesTheManifestSizeAsABoundWhenTheServerStatesNoLength()
    {
        // The manifest declares the size even when the server will not, so the download is still
        // bounded - and refused when the volume cannot hold the declared size.
        var content = Encoding.UTF8.GetBytes("model bytes");

        var tooSmall = StoreAt(new FakeHandler(content, stateLength: false), content.Length + Margin - 1);
        await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() =>
            tooSmall.InstallAsync(Entry(content), cancellationToken: TestContext.Current.CancellationToken));

        var bigEnough = StoreAt(new FakeHandler(content, stateLength: false), content.Length + Margin);
        var result = await bigEnough.InstallAsync(Entry(content), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(content.Length, result.SizeBytes);
    }

    [Fact]
    public async Task Install_ResumeIsChargedForTheRemainingBytesOnly()
    {
        // A 206 resume is charged for what the server still owes, not for the whole file: the seven
        // bytes already in download.part are on the disk and are not needed again.
        var content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
        var handler = new FakeHandler(content);
        var store = StoreAt(handler, content.Length - 7 + Margin);
        var entry = Entry(content);

        var folder = store.GetModelFolder(entry);
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "download.part"), content[..7], TestContext.Current.CancellationToken);

        var result = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(content.Length, result.SizeBytes);
        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath, TestContext.Current.CancellationToken));
        Assert.Contains("bytes=7-", handler.RangeHeaders);
    }

    [Fact]
    public async Task Install_ResumeRefusedBeforeWriting_WhenTheRemainingBytesDoNotFit()
    {
        // One byte less than the remaining amount plus the margin: the check fires, and the partial
        // file is left exactly as it was for a later attempt after space is freed.
        var content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
        var store = StoreAt(new FakeHandler(content), content.Length - 7 + Margin - 1);
        var entry = Entry(content);

        var folder = store.GetModelFolder(entry);
        Directory.CreateDirectory(folder);
        var partPath = Path.Combine(folder, "download.part");
        await File.WriteAllBytesAsync(partPath, content[..7], TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() =>
            store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(7, new FileInfo(partPath).Length);
        Assert.Equal(ModelInstallState.PartiallyDownloaded, store.GetState(entry));
    }

    [Fact]
    public async Task Install_ARestartIsChargedForTheWholeFile()
    {
        // A server that ignores the range restarts from byte zero, so the volume must hold the whole
        // model again - the room that was enough for the remaining bytes of a resume is not enough
        // for a restart, and the store must say so before truncating the part file.
        var content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
        var entry = Entry(content);

        var folder = Path.Combine(_root, entry.Id);
        Directory.CreateDirectory(folder);
        var partPath = Path.Combine(folder, "download.part");
        await File.WriteAllBytesAsync(partPath, content[..7], TestContext.Current.CancellationToken);

        var tooSmall = StoreAt(new FakeHandler(content, ignoreRange: true), content.Length - 7 + Margin);
        await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() =>
            tooSmall.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken));

        // The refusal happened before the part stream was opened, so the seven bytes a resume would
        // want are still there.
        Assert.Equal(7, new FileInfo(partPath).Length);

        var bigEnough = StoreAt(new FakeHandler(content, ignoreRange: true), content.Length + Margin);
        var result = await bigEnough.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(content.Length, result.SizeBytes);
        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath, TestContext.Current.CancellationToken));
        Assert.True(await bigEnough.VerifyAsync(entry, TestContext.Current.CancellationToken));
    }
}