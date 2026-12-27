using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Nikse.SubtitleEdit.UiLogic.Models;

namespace LibUiLogicTests.Models;

/// <summary>
/// The model store is the integrity layer between a manifest and the disk: it must resume an
/// interrupted download, refuse a file whose hash does not match, and never leave a corrupt model
/// visible as installed.
/// </summary>
public class ModelStoreTests : IDisposable
{
    private sealed class RangeHandler : HttpMessageHandler
    {
        private readonly byte[] _content;

        public RangeHandler(byte[] content, bool ignoreRange = false)
        {
            _content = content;
            IgnoreRange = ignoreRange;
        }

        public bool IgnoreRange { get; }

        public int Requests { get; private set; }

        public List<string?> RangeHeaders { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            RangeHeaders.Add(request.Headers.Range?.ToString());

            var offset = 0;
            if (!IgnoreRange && request.Headers.Range?.Ranges.Count > 0)
            {
                offset = (int)(request.Headers.Range.Ranges.First().From ?? 0);
            }

            var body = new ByteArrayContent(_content[offset..]);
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

    private sealed class CallbackProgress : IProgress<ModelDownloadProgress>
    {
        private readonly Action<ModelDownloadProgress> _callback;

        public CallbackProgress(Action<ModelDownloadProgress> callback) => _callback = callback;

        public void Report(ModelDownloadProgress value) => _callback(value);
    }

    private readonly string _root;

    public ModelStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "se-model-store-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static ModelManifestEntry Entry(
        byte[] content,
        string id = "test-model",
        string? url = null,
        long? sizeBytes = null) => new()
    {
        Id = id,
        DisplayName = "Test model",
        Url = url ?? "http://127.0.0.1:9/model.bin",
        Sha256 = Hash(content),
        SizeBytes = sizeBytes ?? content.Length,
        License = "MIT",
        Kind = ModelKind.Translation,
    };

    private ModelStore StoreAt(RangeHandler handler) => new(new HttpClient(handler), _root);

    [Fact]
    public void Parse_AcceptsAValidManifest()
    {
        var content = Encoding.UTF8.GetBytes("model bytes");
        var json = $$"""
        {
          "version": 1,
          "models": [
            {
              "id": "nllb-test",
              "displayName": "NLLB test",
              "url": "https://example.org/model.bin",
              "sha256": "{{Hash(content)}}",
              "sizeBytes": {{content.Length}},
              "license": "CC-BY-NC-4.0",
              "kind": "translation"
            }
          ]
        }
        """;

        var models = ModelManifest.Parse(json);

        var model = Assert.Single(models);
        Assert.Equal("nllb-test", model.Id);
        Assert.Equal(ModelKind.Translation, model.Kind);
        Assert.True(model.IsNonCommercial);
    }

    [Theory]
    [InlineData("", "Model 'x' needs a 64-character hex SHA-256.")]
    [InlineData("not-a-hash", "Model 'x' needs a 64-character hex SHA-256.")]
    public void Parse_RejectsMissingOrMalformedHash(string hash, string expectedMessage)
    {
        var json = Manifest("x", "https://example.org/m.bin", hash);

        var exception = Assert.Throws<ModelManifestException>(() => ModelManifest.Parse(json));

        Assert.Contains(expectedMessage, exception.Message);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("Upper")]
    [InlineData("has space")]
    public void Parse_RejectsUnsafeIds(string id)
    {
        var json = Manifest(id, "https://example.org/m.bin", new string('a', 64));

        var exception = Assert.Throws<ModelManifestException>(() => ModelManifest.Parse(json));

        Assert.Contains("Invalid model id", exception.Message);
    }

    [Theory]
    [InlineData("http://example.org/m.bin")]
    [InlineData("ftp://example.org/m.bin")]
    public void Parse_RejectsNonHttpsRemoteUrls(string url)
    {
        var json = Manifest("x", url, new string('a', 64));

        var exception = Assert.Throws<ModelManifestException>(() => ModelManifest.Parse(json));

        Assert.Contains("must use https", exception.Message);
    }

    [Fact]
    public void Parse_AcceptsLoopbackHttpForSelfHostedCaches()
    {
        var models = ModelManifest.Parse(Manifest("x", "http://127.0.0.1:8080/m.bin", new string('a', 64)));

        Assert.Single(models);
    }

    [Fact]
    public void Parse_RejectsDuplicateIds()
    {
        var hash = new string('a', 64);
        var json = $$"""{ "models": [ {{ModelJson("x", hash)}}, {{ModelJson("x", hash)}} ] }""";

        var exception = Assert.Throws<ModelManifestException>(() => ModelManifest.Parse(json));

        Assert.Contains("Duplicate model id", exception.Message);
    }

    [Fact]
    public async Task Install_WritesTheVerifiedFile()
    {
        var content = Encoding.UTF8.GetBytes("the whole model");
        var store = StoreAt(new RangeHandler(content));
        var entry = Entry(content);

        var result = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.AlreadyInstalled);
        Assert.Equal(content.Length, result.SizeBytes);
        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath, TestContext.Current.CancellationToken));
        Assert.Equal(ModelInstallState.Installed, store.GetState(entry));
        Assert.True(store.GetDiskUsageBytes() >= content.Length);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(result.FilePath)!, "download.part")));
    }

    [Fact]
    public async Task Install_SecondCallDoesNotDownloadAgain()
    {
        var content = Encoding.UTF8.GetBytes("cached model");
        var handler = new RangeHandler(content);
        var store = StoreAt(handler);
        var entry = Entry(content);

        await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);
        var second = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(second.AlreadyInstalled);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task Install_ResumesAnInterruptedDownload()
    {
        var content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
        var handler = new RangeHandler(content);
        var store = StoreAt(handler);
        var entry = Entry(content);

        var folder = store.GetModelFolder(entry);
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "download.part"), content[..7], TestContext.Current.CancellationToken);

        var result = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath, TestContext.Current.CancellationToken));
        Assert.Contains("bytes=7-", handler.RangeHeaders);
    }

    [Fact]
    public async Task Install_RestartsWhenTheServerIgnoresTheRange()
    {
        var content = Encoding.UTF8.GetBytes("0123456789abcdefghij");
        var handler = new RangeHandler(content, ignoreRange: true);
        var store = StoreAt(handler);
        var entry = Entry(content);

        var folder = store.GetModelFolder(entry);
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "download.part"), content[..7], TestContext.Current.CancellationToken);

        var result = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(content, await File.ReadAllBytesAsync(result.FilePath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Install_DeletesThePartialFileWhenTheHashDoesNotMatch()
    {
        var content = Encoding.UTF8.GetBytes("payload");
        var store = StoreAt(new RangeHandler(content));
        var entry = new ModelManifestEntry
        {
            Id = "corrupt",
            DisplayName = "Corrupt",
            Url = "http://127.0.0.1:9/model.bin",
            Sha256 = new string('b', 64),
            License = "MIT",
        };

        await Assert.ThrowsAsync<ModelIntegrityException>(() => store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(ModelInstallState.NotInstalled, store.GetState(entry));
        Assert.False(File.Exists(Path.Combine(store.GetModelFolder(entry), "download.part")));
    }

    [Fact]
    public async Task Install_KeepsThePartialFileWhenCancelled()
    {
        var content = new byte[512 * 1024];
        Random.Shared.NextBytes(content);
        var store = StoreAt(new RangeHandler(content));
        var entry = Entry(content);
        using var cancellation = new CancellationTokenSource();
        var progress = new CallbackProgress(p =>
        {
            if (p.BytesReceived > 0)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.InstallAsync(entry, progress, cancellation.Token));

        var part = Path.Combine(store.GetModelFolder(entry), "download.part");
        Assert.True(File.Exists(part));
        Assert.InRange(new FileInfo(part).Length, 1, content.Length);
        Assert.Equal(ModelInstallState.PartiallyDownloaded, store.GetState(entry));
    }

    [Fact]
    public async Task Verify_DetectsAChangedFile()
    {
        var content = Encoding.UTF8.GetBytes("verified");
        var store = StoreAt(new RangeHandler(content));
        var entry = Entry(content);
        var result = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(await store.VerifyAsync(entry, TestContext.Current.CancellationToken));

        await File.WriteAllBytesAsync(result.FilePath, Encoding.UTF8.GetBytes("tampered"), TestContext.Current.CancellationToken);

        Assert.False(await store.VerifyAsync(entry, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Delete_RemovesTheModelAndFreesDiskUsage()
    {
        var content = Encoding.UTF8.GetBytes("delete me");
        var store = StoreAt(new RangeHandler(content));
        var entry = Entry(content);
        await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        store.Delete(entry);

        Assert.Equal(ModelInstallState.NotInstalled, store.GetState(entry));
        Assert.False(Directory.Exists(store.GetModelFolder(entry)));
        Assert.Equal(0, store.GetDiskUsageBytes());
    }

    [Fact]
    public void NonCommercial_IsDetectedFromTheLicenceId()
    {
        Assert.False(Entry(Array.Empty<byte>(), "a").IsNonCommercial);

        foreach (var licence in new[] { "cc-by-nc-4.0", "CC-BY-NC-SA-4.0", "non-commercial", "NC" })
        {
            var entry = new ModelManifestEntry
            {
                Id = "x",
                DisplayName = "X",
                Url = "https://example.org/m.bin",
                Sha256 = new string('a', 64),
                License = licence,
            };

            Assert.True(entry.IsNonCommercial, licence);
        }

        foreach (var licence in new[] { "MIT", "Apache-2.0", "cc-by-4.0" })
        {
            var entry = new ModelManifestEntry
            {
                Id = "x",
                DisplayName = "X",
                Url = "https://example.org/m.bin",
                Sha256 = new string('a', 64),
                License = licence,
            };

            Assert.False(entry.IsNonCommercial, licence);
        }
    }

    private static string ModelJson(string id, string hash) => $$"""
        {
          "id": "{{id}}",
          "displayName": "Test",
          "url": "https://example.org/m.bin",
          "sha256": "{{hash}}",
          "license": "MIT"
        }
        """;

    private static string Manifest(string id, string url, string hash) => $$"""
        {
          "models": [
            {
              "id": "{{id}}",
              "displayName": "Test",
              "url": "{{url}}",
              "sha256": "{{hash}}",
              "license": "MIT"
            }
          ]
        }
        """;

    [Fact]
    public async Task ADeclaredSizeThatDoesNotMatchTheDownloadIsRefused()
    {
        // The manifest states the size as well as the hash. A download that lands on the right
        // bytes still has to be the size the manifest said, or a truncated-but-hash-matching file
        // (and a manifest that describes a different model) would install silently.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var entry = Entry(content, sizeBytes: content.Length + 7);
        var store = StoreAt(new RangeHandler(content));

        var exception = await Assert.ThrowsAsync<ModelIntegrityException>(() => store.InstallAsync(entry));

        Assert.Contains("bytes", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnUndeclaredSizeInstallsAnyway()
    {
        // 0 means the publisher did not state a size. There is nothing to compare against, and the
        // hash is still the integrity gate, so the install must not be blocked by the absence.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var store = StoreAt(new RangeHandler(content));

        var result = await store.InstallAsync(Entry(content, sizeBytes: 0));

        Assert.Equal(content.Length, result.SizeBytes);
        Assert.True(await store.VerifyAsync(Entry(content, sizeBytes: 0)));
    }

    [Fact]
    public async Task ConcurrentInstallsOfTheSameModelInstallItOnce()
    {
        // Two callers installing the same model at the same time would both write download.part and
        // interleave their bytes; the second must wait for the first and then find it installed.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var handler = new RangeHandler(content);
        var store = StoreAt(handler);

        var results = await Task.WhenAll(
            store.InstallAsync(Entry(content)),
            store.InstallAsync(Entry(content)));

        Assert.Equal(2, results.Length);
        Assert.Contains(results, r => r.AlreadyInstalled);
        Assert.Contains(results, r => !r.AlreadyInstalled);

        // The verified file is on disk exactly once, and no part file is left behind.
        Assert.Equal(ModelInstallState.Installed, store.GetState(Entry(content)));
        var folder = store.GetModelFolder(Entry(content));
        Assert.False(File.Exists(Path.Combine(folder, "download.part")));
    }

    [Fact]
    public async Task AnInstalledFileThatWasModifiedAfterwardsIsNotTrusted()
    {
        // The metadata says installed, but the bytes on disk are no longer what was verified: the
        // store must not hand that file to inference.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var handler = new RangeHandler(content);
        var store = StoreAt(handler);

        var installed = await store.InstallAsync(Entry(content));
        File.WriteAllBytes(installed.FilePath, Encoding.UTF8.GetBytes("tampered!!!!!"));

        Assert.NotEqual(ModelInstallState.Installed, store.GetState(Entry(content)));
        Assert.False(await store.VerifyAsync(Entry(content)));
    }

    [Fact]
    public async Task AnInstalledFileRewrittenWithTheSameLengthIsDetectedAndRepaired()
    {
        // A post-install rewrite that keeps the byte length fools a size check - the recorded
        // metadata, the manifest and the file all still agree on the length - so only the digest
        // of the bytes on disk catches it. The state must drop, and the next install must
        // reacquire rather than report the tampered file as already installed.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var rewritten = Encoding.UTF8.GetBytes("MODEL BYTES");
        Assert.Equal(content.Length, rewritten.Length);
        var handler = new RangeHandler(content);
        var store = StoreAt(handler);
        var entry = Entry(content);

        var installed = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);
        File.WriteAllBytes(installed.FilePath, rewritten);

        Assert.Equal(content.Length, new FileInfo(installed.FilePath).Length);
        Assert.NotEqual(ModelInstallState.Installed, store.GetState(entry));

        var repaired = await store.InstallAsync(entry, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(repaired.AlreadyInstalled);
        Assert.Equal(2, handler.Requests);
        Assert.Equal(content, File.ReadAllBytes(repaired.FilePath));
        Assert.Equal(ModelInstallState.Installed, store.GetState(entry));
        Assert.True(await store.VerifyAsync(entry, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AServerThatIgnoresTheRangeRestartsInsteadOfCorruptingTheFile()
    {
        // The part file exists from an earlier attempt, the server answers 200 with the whole body,
        // and appending it would double the file. The store must start over.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var handler = new RangeHandler(content, ignoreRange: true);
        var store = StoreAt(handler);
        var folder = store.GetModelFolder(Entry(content));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "download.part"), content);

        var result = await store.InstallAsync(Entry(content));

        Assert.False(result.AlreadyInstalled);
        Assert.Equal(content.Length, result.SizeBytes);
        Assert.True(await store.VerifyAsync(Entry(content)));
    }

    [Fact]
    public async Task AModelFolderBehindASymbolicLinkIsRefused()
    {
        // A link planted in the model root would point the download (and the install's overwrite)
        // outside the root the user chose.
        var content = Encoding.UTF8.GetBytes("model bytes");
        var entry = Entry(content, id: "linked");
        var store = StoreAt(new RangeHandler(content));
        var target = Path.Combine(Path.GetTempPath(), "se-link-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);

        try
        {
            Directory.CreateDirectory(_root);
            Directory.CreateSymbolicLink(Path.Combine(_root, entry.Id), target);

            var exception = await Assert.ThrowsAsync<IOException>(() => store.InstallAsync(entry));
            Assert.Contains("symbolic link", exception.Message);

            // Nothing was written through the link.
            Assert.Empty(Directory.GetFiles(target));
        }
        finally
        {
            Directory.Delete(target, true);
        }
    }
}
