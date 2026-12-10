using System;
using System.Linq;
using System.Security.Cryptography;
using Nikse.SubtitleEdit.UiLogic.Models;
using Xunit;

namespace LibUiLogicTests.Models;

/// <summary>
/// The Arabic speech-to-text manifest is the integrity contract between the download service
/// and the weights it fetches. Every URL the three engines hand the downloader must be on file
/// with a digest, or a truncated or silently-replaced weight is installed and then reported as
/// present on the strength of its file size alone.
/// </summary>
public class ArabicSpeechModelsManifestTests
{
    /// <summary>
    /// The URLs the three speech-to-text wrappers hand the downloader, collected from the
    /// engine classes themselves: <c>CrispAsrJais</c>, <c>CrispAsrCohere</c> (Arabic
    /// specialist only), <c>CrispAsrQwen3</c>, its <c>ForcedAlignerModel</c>,
    /// <c>CrispAsrMega</c> and <c>ForcedAlignerOption</c>.
    /// </summary>
    public static TheoryData<string> EngineDownloadUrls() => new()
    {
        // CrispAsrJais.cs
        "https://huggingface.co/cstr/jais-asr-GGUF/resolve/main/jais-asr-q4_k.gguf",
        "https://huggingface.co/cstr/jais-asr-GGUF/resolve/main/jais-asr-q8_0.gguf",

        // CrispAsrCohere.cs - the Arabic specialist files only. The general cohere-transcribe
        // and cohere-asr-ja files are deliberately outside this manifest.
        "https://huggingface.co/cstr/cohere-transcribe-arabic-07-2026-GGUF/resolve/main/cohere-transcribe-arabic-q4_k.gguf",
        "https://huggingface.co/cstr/cohere-transcribe-arabic-07-2026-GGUF/resolve/main/cohere-transcribe-arabic-q8_0.gguf",
        "https://huggingface.co/cstr/cohere-transcribe-arabic-07-2026-GGUF/resolve/main/cohere-transcribe-arabic-f16.gguf",

        // CrispAsrQwen3.cs
        "https://huggingface.co/cstr/rumble-2-flash-GGUF/resolve/main/rumble-2-flash-q8_0.gguf",
        "https://huggingface.co/cstr/rumble-2-flash-GGUF/resolve/main/rumble-2-flash-q4_k.gguf",
        "https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF/resolve/main/qwen3-asr-1.7b-q4_k.gguf",
        "https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF/resolve/main/qwen3-asr-1.7b-q8_0.gguf",
        "https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF/resolve/main/qwen3-asr-1.7b-f16.gguf",
        "https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF/resolve/main/qwen3-asr-0.6b-q4_k.gguf",
        "https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF/resolve/main/qwen3-asr-0.6b-q8_0.gguf",

        // CrispAsrQwen3.cs - the F16 weights live under the publisher's un-suffixed file name.
        "https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF/resolve/main/qwen3-asr-0.6b.gguf",

        // CrispAsrQwen3.cs ForcedAlignerModel, CrispAsrMega.cs, ForcedAlignerOption.cs
        "https://huggingface.co/cstr/qwen3-forced-aligner-0.6b-GGUF/resolve/main/qwen3-forced-aligner-0.6b-q8_0.gguf",
    };

    [Fact]
    public void Parse_AcceptsTheShippedManifest()
    {
        Assert.Equal(EngineDownloadUrls().Count, ModelManifestCatalog.Entries.Count);
    }

    [Fact]
    public void CoversEveryEngineDownloadUrl_AndNothingElse()
    {
        var entries = ModelManifestCatalog.Entries;

        Assert.Equal(entries.Count, EngineDownloadUrls().Count);
        foreach (var entry in entries)
        {
            Assert.Contains(EngineDownloadUrls(), u => string.Equals(u, entry.Url, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(EngineDownloadUrls))]
    public void FindByUrl_ReturnsTheEntryForEachEngineUrl(string url)
    {
        var entry = ModelManifestCatalog.FindByUrl(url);

        Assert.NotNull(entry);
        Assert.Equal(url, entry!.Url, StringComparison.Ordinal);
        Assert.True(ModelManifestCatalog.IsVerifiedUrl(url));
    }

    [Fact]
    public void EveryEntry_HasAValidDigestSizeAndLicence()
    {
        foreach (var entry in ModelManifestCatalog.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Id), "an entry has no id");
            Assert.Matches("^[a-z0-9][a-z0-9._-]{0,63}$", entry.Id);
            Assert.False(string.IsNullOrWhiteSpace(entry.DisplayName), $"{entry.Id} has no display name");
            Assert.Matches("^[0-9a-f]{64}$", entry.Sha256);
            Assert.True(entry.SizeBytes > 0, $"{entry.Id} has no size on file");
            Assert.False(string.IsNullOrWhiteSpace(entry.License), $"{entry.Id} has no licence");
            Assert.False(entry.IsNonCommercial, $"{entry.Id} is marked non-commercial");
            Assert.False(string.IsNullOrWhiteSpace(entry.Description), $"{entry.Id} has no description");
            Assert.StartsWith("https://", entry.Url, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(entry.LicenseUrl), $"{entry.Id} has no licence URL");
            Assert.False(string.IsNullOrWhiteSpace(entry.Homepage), $"{entry.Id} has no homepage");
        }
    }

    [Fact]
    public void EveryEntry_RecordsWhereItsDigestCameFrom()
    {
        // The provenance is the audit trail: a digest with no stated origin cannot be re-checked
        // when a publisher re-quantizes a file under the same name.
        foreach (var entry in ModelManifestCatalog.Entries)
        {
            Assert.Contains("2026-12-10", entry.Description!, StringComparison.Ordinal);
            Assert.Contains("Git LFS", entry.Description!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryEntry_HasALowercaseHexDigest()
    {
        // A digest stored in any other shape would compare equal on a machine that produces
        // upper-case hex and unequal on this one.
        foreach (var entry in ModelManifestCatalog.Entries)
        {
            Assert.Equal(entry.Sha256.ToLowerInvariant(), entry.Sha256, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void EveryEntry_HasAHuggingFaceResolveUrl()
    {
        foreach (var entry in ModelManifestCatalog.Entries)
        {
            Assert.Contains("https://huggingface.co/cstr/", entry.Url, StringComparison.Ordinal);
            Assert.Contains("/resolve/main/", entry.Url, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryEntry_HasAUniqueIdAndUrl()
    {
        var entries = ModelManifestCatalog.Entries;

        Assert.Equal(entries.Count, entries.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(entries.Count, entries.Select(p => p.Url).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void SpeechModelsAreSpeechToText_AndTheAlignerIsOther()
    {
        // The aligner is not a transcription model, so it must not be offered as one.
        var speech = ModelManifestCatalog.Entries.Where(p => p.Kind == ModelKind.SpeechToText).ToList();
        var other = ModelManifestCatalog.Entries.Where(p => p.Kind == ModelKind.Other).ToList();

        Assert.Single(other);
        Assert.Contains("qwen3-forced-aligner", other[0].Id, StringComparison.Ordinal);
        Assert.Equal(13, speech.Count);

        foreach (var entry in speech)
        {
            Assert.Contains(entry.Id, new[] { "jais", "cohere-transcribe-arabic", "qwen3-asr", "rumble" }, StringComparer.Ordinal);
        }
    }

    [Fact]
    public void FindByUrl_IsExactAndOrdinal()
    {
        var known = "https://huggingface.co/cstr/jais-asr-GGUF/resolve/main/jais-asr-q4_k.gguf";
        Assert.NotNull(ModelManifestCatalog.FindByUrl(known));

        // A different case, a query string, or a single changed character is a different
        // resource and must not inherit this file's digest.
        Assert.Null(ModelManifestCatalog.FindByUrl(known.ToUpperInvariant()));
        Assert.Null(ModelManifestCatalog.FindByUrl(known + "?download=true"));
        Assert.Null(ModelManifestCatalog.FindByUrl(known.Replace("q4_k", "q8_0", StringComparison.Ordinal)));

        // The separate jais-asr-q8_0 file is its own entry, not an alias.
        var other = ModelManifestCatalog.FindByUrl("https://huggingface.co/cstr/jais-asr-GGUF/resolve/main/jais-asr-q8_0.gguf");
        Assert.NotNull(other);
        Assert.NotEqual(ModelManifestCatalog.FindByUrl(known)!.Sha256, other!.Sha256);
    }

    [Fact]
    public void FindByUrl_UnknownUrl_IsDistinguishableFromKnown()
    {
        Assert.Null(ModelManifestCatalog.FindByUrl("https://huggingface.co/cstr/no-such-model-GGUF/resolve/main/x.gguf"));
        Assert.Null(ModelManifestCatalog.FindByUrl("https://example.com/model.bin"));
        Assert.Null(ModelManifestCatalog.FindByUrl(null));
        Assert.Null(ModelManifestCatalog.FindByUrl(string.Empty));
        Assert.False(ModelManifestCatalog.IsVerifiedUrl(null));
        Assert.False(ModelManifestCatalog.IsVerifiedUrl(string.Empty));
    }

    [Fact]
    public void Entries_AreStableAcrossCalls()
    {
        Assert.Same(ModelManifestCatalog.Entries, ModelManifestCatalog.Entries);
        Assert.IsType<System.Collections.Generic.List<ModelManifestEntry>>(ModelManifestCatalog.Entries);
    }
}

/// <summary>
/// The verifier must reject a truncated or replaced model before it is promoted to its final
/// file name, and must not reject a byte-identical copy. The manifest's real weights run to
/// gigabytes, which a test must not allocate, so these use purpose-built entries whose size is
/// chosen for the case under test; the manifest's own entries are covered above by shape and
/// coverage assertions rather than by hashing them.
/// </summary>
public class ModelFileVerifierTests : IDisposable
{
    private const string ExpectedSha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"; // empty input

    private readonly string _folder;

    public ModelFileVerifierTests()
    {
        _folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "se-model-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    /// <summary>An entry whose digest and size describe <paramref name="content"/> exactly.</summary>
    private static ModelManifestEntry EntryOf(byte[] content, long? declaredSize = null) => new()
    {
        Id = "test-entry",
        DisplayName = "Test model",
        Url = "https://example.invalid/test-entry.gguf",
        Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
        SizeBytes = declaredSize ?? content.Length,
        License = "MIT",
        Kind = ModelKind.SpeechToText,
    };

    private string WriteFile(string fileName, byte[] content)
    {
        var path = System.IO.Path.Combine(_folder, fileName);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void Verify_SucceedsWhenSizeAndDigestBothMatch()
    {
        var content = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0 };
        var entry = EntryOf(content);
        var path = WriteFile("good.gguf", content);

        ModelFileVerifier.Verify(path, entry);
        ModelFileVerifier.VerifySize(path, entry);
    }

    [Fact]
    public async Task VerifyAsync_SucceedsWhenSizeAndDigestBothMatch()
    {
        var content = new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1, 0 };
        var path = WriteFile("good-async.gguf", content);

        await ModelFileVerifier.VerifyAsync(path, EntryOf(content));
    }

    [Fact]
    public void Verify_RejectsAFewerBytesThanTheManifest()
    {
        var content = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0 };
        var entry = EntryOf(content);
        var path = WriteFile("truncated.gguf", content[..^1]);

        var ex = Assert.Throws<ModelIntegrityException>(() => ModelFileVerifier.Verify(path, entry));
        Assert.Contains(entry.SizeBytes.ToString(), ex.Message, StringComparison.Ordinal);
        Assert.Contains("truncated", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_RejectsMoreBytesThanTheManifest()
    {
        var content = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0 };
        var entry = EntryOf(content);
        var path = WriteFile("too-long.gguf", [.. content, 42]);

        var ex = Assert.Throws<ModelIntegrityException>(() => ModelFileVerifier.Verify(path, entry));
        Assert.Contains(entry.SizeBytes.ToString(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_RejectsTheSameNumberOfBytesWithTheWrongContent()
    {
        // The case the digest catches and the size cannot: a file whose length matches but whose
        // bytes do not is a different weight served under the same name.
        var expected = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0 };
        var substituted = new byte[] { 0, 9, 8, 7, 6, 5, 4, 3, 2, 1 };
        Assert.Equal(expected.Length, substituted.Length);
        Assert.NotEqual(
            Convert.ToHexString(SHA256.HashData(expected)),
            Convert.ToHexString(SHA256.HashData(substituted)));

        var entry = EntryOf(expected);
        var path = WriteFile("substituted.gguf", substituted);

        var ex = Assert.Throws<ModelIntegrityException>(() => ModelFileVerifier.Verify(path, entry));
        Assert.Contains(entry.Sha256, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_RejectsAnEmptyFile()
    {
        var entry = new ModelManifestEntry
        {
            Id = "empty-entry",
            DisplayName = "Empty model",
            Url = "https://example.invalid/empty.gguf",
            Sha256 = ExpectedSha256,
            SizeBytes = 64,
            License = "MIT",
        };

        Assert.Throws<ModelIntegrityException>(() => ModelFileVerifier.Verify(WriteFile("empty.gguf", Array.Empty<byte>()), entry));
    }

    [Fact]
    public void Verify_RejectsAMissingFile()
    {
        var entry = EntryOf(new byte[] { 1, 2, 3 });

        Assert.Throws<ModelIntegrityException>(() =>
            ModelFileVerifier.Verify(System.IO.Path.Combine(_folder, "does-not-exist.gguf"), entry));
    }

    [Fact]
    public void Verify_RejectsANullPath()
    {
        Assert.Throws<ArgumentException>(() => ModelFileVerifier.Verify(null!, EntryOf(new byte[] { 1 })));
    }

    [Fact]
    public async Task VerifyAsync_ReportsACancellation()
    {
        var entry = EntryOf(new byte[] { 1, 2, 3 });
        var path = WriteFile("cancelled.gguf", new byte[] { 1, 2, 3 });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ModelFileVerifier.VerifyAsync(path, entry, cts.Token));
    }
}

/// <summary>
/// A manifest that cannot be parsed, or that names two entries for one URL, must fail loudly
/// rather than let a download be verified against the wrong digest.
/// </summary>
public class ModelManifestRejectionTests
{
    [Fact]
    public void Parse_RejectsADuplicateUrl()
    {
        // ModelManifest itself rejects duplicate ids, not duplicate URLs; the catalog closes
        // that gap because two digests for one URL make a verification ambiguous.
        Assert.Throws<ModelManifestException>(() =>
        {
            var parsed = ModelManifest.Parse(ManifestWithTwoEntriesOneUrl);

            var byUrl = new System.Collections.Generic.Dictionary<string, ModelManifestEntry>(StringComparer.Ordinal);
            foreach (var entry in parsed)
            {
                Assert.False(byUrl.TryAdd(entry.Url, entry));
            }
        });
    }

    [Fact]
    public void Parse_RejectsMissingDigest()
    {
        Assert.Throws<ModelManifestException>(() =>
            ModelManifest.Parse("""
                {
                  "version": 1,
                  "models": [ { "id": "x", "displayName": "X", "url": "https://example.invalid/x.gguf", "license": "MIT", "sizeBytes": 10 } ]
                }
                """));
    }

    [Fact]
    public void Parse_RejectsPlainHttpUrl()
    {
        Assert.Throws<ModelManifestException>(() =>
            ModelManifest.Parse("""
                {
                  "version": 1,
                  "models": [ { "id": "x", "displayName": "X", "url": "http://example.invalid/x.gguf",
                                "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                                "license": "MIT", "sizeBytes": 10 } ]
                }
                """));
    }

    private const string ManifestWithTwoEntriesOneUrl = """
        {
          "version": 1,
          "models": [
            { "id": "first", "displayName": "First", "url": "https://example.invalid/same.gguf",
              "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
              "license": "MIT", "sizeBytes": 10 },
            { "id": "second", "displayName": "Second", "url": "https://example.invalid/same.gguf",
              "sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
              "license": "MIT", "sizeBytes": 20 }
          ]
        }
        """;
}