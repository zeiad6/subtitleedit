using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace Nikse.SubtitleEdit.UiLogic.Models;

public enum ModelInstallState
{
    NotInstalled,
    PartiallyDownloaded,
    Installed,
}

public sealed record ModelDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0, 1) : null;
}

public sealed record ModelInstallResult(string Id, string FilePath, bool AlreadyInstalled, long SizeBytes);

public sealed class ModelIntegrityException : Exception
{
    public ModelIntegrityException(string message) : base(message)
    {
    }
}

/// <summary>
/// Installs and tracks verified model files below one root folder.
///
/// A download goes to <c>download.part</c> and only becomes visible under its real file name after
/// its SHA-256 matches the manifest. Interrupted downloads keep the part file and resume with an
/// HTTP range request; a server that ignores the range restarts the file instead of corrupting it.
/// </summary>
public sealed class ModelStore
{
    private const string PartFileName = "download.part";
    private const string MetadataFileName = "model.json";
    private const int BufferSize = 81920;

    private static readonly JsonSerializerOptions MetadataOptions = new() { WriteIndented = true };

    // One install at a time per model folder. Two installers of the same model would otherwise both
    // open download.part and interleave their bytes, and the hash check at the end would fail on a
    // file neither of them wrote. The lock is per id, so installing different models still runs in
    // parallel and a caller that cancels one install does not stall another.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> InstallLocks = new();

    private readonly HttpClient _httpClient;
    private readonly string _rootFolder;
    private readonly IFreeSpaceProbe _freeSpaceProbe;

    public ModelStore(HttpClient httpClient, string rootFolder)
        : this(httpClient, rootFolder, DownloadSpace.SystemProbe)
    {
    }

    internal ModelStore(HttpClient httpClient, string rootFolder, IFreeSpaceProbe freeSpaceProbe)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            throw new ArgumentException("A model root folder is required.", nameof(rootFolder));
        }

        _freeSpaceProbe = freeSpaceProbe ?? throw new ArgumentNullException(nameof(freeSpaceProbe));
        _rootFolder = Path.GetFullPath(rootFolder);
    }

    public string RootFolder => _rootFolder;

    public string GetModelFolder(ModelManifestEntry entry)
    {
        // The id is validated by ModelManifest, but the store is public API: keep the containment
        // check here too so a caller cannot hand in "../x" and write outside the root.
        var folder = Path.GetFullPath(Path.Combine(_rootFolder, entry.Id));
        var relative = Path.GetRelativePath(_rootFolder, folder);
        if (relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || relative == "..")
        {
            throw new ArgumentException($"Model id '{entry.Id}' resolves outside the model folder.", nameof(entry));
        }

        return folder;
    }

    public string GetInstalledFilePath(ModelManifestEntry entry, string folder) =>
        Path.Combine(folder, GetFileName(entry));

    public ModelInstallState GetState(ModelManifestEntry entry)
    {
        var folder = GetModelFolder(entry);
        var filePath = GetInstalledFilePath(entry, folder);
        if (File.Exists(filePath) && IsInstalledFileIntact(entry, folder, filePath))
        {
            return ModelInstallState.Installed;
        }

        return File.Exists(Path.Combine(folder, PartFileName))
            ? ModelInstallState.PartiallyDownloaded
            : ModelInstallState.NotInstalled;
    }

    /// <summary>
    /// True only when the file on disk is the one the manifest published for this model.
    /// <para>
    /// The metadata is a cheap first gate: it is written by this store after the hash was
    /// verified, so a mismatch means someone else touched the folder or the install never
    /// finished. It is not enough on its own - a rewrite that keeps the byte length still matches
    /// the recorded size, so the digest of the bytes actually on disk is the check that decides.
    /// </para>
    /// <para>
    /// An unreadable file, or one whose bytes cannot be hashed, is not a verified one: it fails
    /// closed, which sends <see cref="InstallAsync"/> to reacquire the model instead of trusting it.
    /// </para>
    /// </summary>
    private static bool IsInstalledFileIntact(ModelManifestEntry entry, string folder, string filePath)
    {
        var metadata = ReadMetadata(folder);
        if (metadata == null ||
            !string.Equals(metadata.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase) ||
            metadata.SizeBytes != new FileInfo(filePath).Length)
        {
            return false;
        }

        string? actualHash;
        try
        {
            actualHash = Sha256Util.ComputeSha256(filePath);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return actualHash != null &&
            string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ModelInstallResult> InstallAsync(
        ModelManifestEntry entry,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // Same id, one install at a time - see InstallLocks. The second caller waits, then finds the
        // model already installed and verified, and returns immediately.
        var gate = InstallLocks.GetOrAdd(entry.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await InstallVerifiedAsync(entry, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ModelInstallResult> InstallVerifiedAsync(
        ModelManifestEntry entry,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var folder = GetModelFolder(entry);
        CreateModelFolder(folder);
        var filePath = GetInstalledFilePath(entry, folder);
        var partPath = Path.Combine(folder, PartFileName);

        if (GetState(entry) == ModelInstallState.Installed)
        {
            return new ModelInstallResult(entry.Id, filePath, true, new FileInfo(filePath).Length);
        }

        var resumeFrom = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, entry.Url);
        if (resumeFrom > 0)
        {
            request.Headers.Range = new RangeHeaderValue(resumeFrom, null);
        }

        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        // 206 means the server honoured the range; anything else (usually 200) means the body starts
        // at byte zero, so the existing part file must be discarded rather than appended to.
        var append = response.StatusCode == HttpStatusCode.PartialContent && resumeFrom > 0;
        if (!append)
        {
            resumeFrom = 0;
        }

        var contentLength = response.Content.Headers.ContentLength;
        long? totalBytes = contentLength.HasValue ? contentLength.Value + resumeFrom : null;

        // The manifest declares the size as well as the hash, so a declared size bounds the
        // download even when the server will not state a length; whichever bound is larger is
        // what the volume must hold, minus whatever the resume has already fetched. A server that
        // ignored the range has already reset resumeFrom, so a restart is charged for the whole
        // file - the bytes FileMode.Create discards are not rewound before that open.
        long? declaredTotal = totalBytes;
        if (entry.SizeBytes > 0)
        {
            declaredTotal = totalBytes.HasValue ? Math.Max(totalBytes.Value, entry.SizeBytes) : entry.SizeBytes;
        }

        // Bounded precheck against the volume holding download.part, made from these response
        // headers and before the part stream is opened: a model that cannot fit must fail before
        // bytes move, not at the end of a multi-gigabyte transfer. An unknown length and no
        // declared size make no demand, and a part file that already holds the whole file asks
        // for nothing - both keep the old behaviour instead of guessing.
        DownloadSpace.EnsureSufficientSpace(partPath, declaredTotal, resumeFrom, _freeSpaceProbe);

        long received = resumeFrom;
        progress?.Report(new ModelDownloadProgress(received, totalBytes));
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var destination = new FileStream(
                         partPath,
                         append ? FileMode.Append : FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         BufferSize,
                         useAsync: true))
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                progress?.Report(new ModelDownloadProgress(received, totalBytes));
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        var actualHash = await Sha256Util.ComputeSha256Async(partPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partPath);
            throw new ModelIntegrityException(
                $"Model '{entry.Id}' failed verification: expected {entry.Sha256.ToLowerInvariant()}, got {actualHash}.");
        }

        // The manifest states the size as well as the hash. The hash covers what was downloaded, so
        // a mismatch here is a manifest that describes a different file - which is the one case the
        // hash alone cannot see, because a correct hash of the wrong content still matches. 0 means
        // the publisher did not state a size and there is nothing to compare against.
        var downloadedLength = new FileInfo(partPath).Length;
        if (entry.SizeBytes > 0 && downloadedLength != entry.SizeBytes)
        {
            File.Delete(partPath);
            throw new ModelIntegrityException(
                $"Model '{entry.Id}' failed verification: the manifest states {entry.SizeBytes} bytes but {downloadedLength} were downloaded.");
        }

        File.Move(partPath, filePath, overwrite: true);
        var size = new FileInfo(filePath).Length;
        await WriteMetadataAsync(folder, new ModelInstallMetadata
        {
            Id = entry.Id,
            Sha256 = actualHash!,
            SizeBytes = size,
            License = entry.License,
            InstalledUtc = DateTime.UtcNow,
        }, cancellationToken).ConfigureAwait(false);

        return new ModelInstallResult(entry.Id, filePath, false, size);
    }

    /// <summary>Full hash of the installed file; use after a crash or a disk error to re-check.</summary>
    public async Task<bool> VerifyAsync(ModelManifestEntry entry, CancellationToken cancellationToken = default)
    {
        var filePath = GetInstalledFilePath(entry, GetModelFolder(entry));
        if (!File.Exists(filePath))
        {
            return false;
        }

        var hash = await Sha256Util.ComputeSha256Async(filePath, cancellationToken).ConfigureAwait(false);
        return string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public void Delete(ModelManifestEntry entry)
    {
        var folder = GetModelFolder(entry);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public long GetDiskUsageBytes()
    {
        if (!Directory.Exists(_rootFolder))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(_rootFolder, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (IOException)
            {
                // A file removed while enumerating contributes nothing.
            }
        }

        return total;
    }

    private static string GetFileName(ModelManifestEntry entry)
    {
        var path = Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri)
            ? Uri.UnescapeDataString(uri.AbsolutePath)
            : entry.Url;
        var name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            return "model.bin";
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name;
    }

    /// <summary>
    /// Creates the model folder, refusing to follow a symbolic link planted there. A link in the
    /// model root would let the download write (and the install overwrite) wherever it points,
    /// outside the root the user chose - so the folder is recreated as a real directory when a link
    /// is what is found.
    /// </summary>
    private static void CreateModelFolder(string folder)
    {
        var directory = new DirectoryInfo(folder);
        while (directory != null && !directory.Exists)
        {
            directory = directory.Parent;
        }

        if (directory != null && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(
                $"The model folder '{folder}' is behind a symbolic link. Remove the link and let the application create a real folder.");
        }

        Directory.CreateDirectory(folder);
    }

    private static ModelInstallMetadata? ReadMetadata(string folder)
    {
        var path = Path.Combine(folder, MetadataFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ModelInstallMetadata>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteMetadataAsync(string folder, ModelInstallMetadata metadata, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(metadata, MetadataOptions);
        await File.WriteAllTextAsync(Path.Combine(folder, MetadataFileName), json, cancellationToken).ConfigureAwait(false);
    }

    private sealed class ModelInstallMetadata
    {
        public string Id { get; set; } = string.Empty;

        public string Sha256 { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public string License { get; set; } = string.Empty;

        public DateTime InstalledUtc { get; set; }
    }
}
