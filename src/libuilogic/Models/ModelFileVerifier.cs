using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nikse.SubtitleEdit.UiLogic.Models;

/// <summary>
/// Checks a downloaded model file against the digest and size the manifest published for it,
/// so a truncated, corrupted or silently-replaced weight is rejected before it is promoted to
/// its final file name and reported as installed.
/// </summary>
public static class ModelFileVerifier
{
    /// <summary>
    /// Verifies <paramref name="filePath"/> against <paramref name="entry"/>.
    /// <para>
    /// Size is checked first because it is cheap: a download that stopped early fails here
    /// without hashing gigabytes. The SHA-256 is then computed over the whole file; a digest
    /// alone would pass a file that matches the manifest's digest but not its size only by
    /// coincidence.
    /// </para>
    /// </summary>
    /// <exception cref="ModelIntegrityException">
    /// The file is missing, the wrong size, or the wrong content.
    /// </exception>
    public static void Verify(string filePath, ModelManifestEntry entry)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            throw new ArgumentException("A file path is required.", nameof(filePath));
        }

        ArgumentNullException.ThrowIfNull(entry);

        CheckSize(filePath, entry);
        var actual = Sha256Util.ComputeSha256(filePath);

        if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ModelIntegrityException(
                $"Model '{entry.DisplayName}' failed verification: expected SHA-256 {entry.Sha256.ToLowerInvariant()}, " +
                $"got {actual}. Delete the partial download and try again - the file was replaced or truncated in transit.");
        }
    }

    /// <summary>
    /// Async form of <see cref="Verify"/>, so hashing a multi-gigabyte file does not block a
    /// calling thread.
    /// </summary>
    public static async Task VerifyAsync(string filePath, ModelManifestEntry entry, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            throw new ArgumentException("A file path is required.", nameof(filePath));
        }

        ArgumentNullException.ThrowIfNull(entry);

        CheckSize(filePath, entry);
        var actual = await Sha256Util.ComputeSha256Async(filePath, cancellationToken).ConfigureAwait(false);

        if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ModelIntegrityException(
                $"Model '{entry.DisplayName}' failed verification: expected SHA-256 {entry.Sha256.ToLowerInvariant()}, " +
                $"got {actual}. Delete the partial download and try again - the file was replaced or truncated in transit.");
        }
    }

    /// <summary>
    /// Size-only check, for a caller that has already hashed the file or that wants to fail
    /// fast before an expensive hash.
    /// </summary>
    public static void VerifySize(string filePath, ModelManifestEntry entry)
    {
        CheckSize(filePath, entry);
    }

    private static void CheckSize(string filePath, ModelManifestEntry entry)
    {
        if (!File.Exists(filePath))
        {
            throw new ModelIntegrityException(
                $"Model '{entry.DisplayName}' could not be verified: the downloaded file '{filePath}' no longer exists.");
        }

        var length = new FileInfo(filePath).Length;

        // 0 in the manifest means the publisher stated no size and there is nothing to compare
        // against; ModelManifestCatalog refuses those entries, so this is a defensive branch.
        if (entry.SizeBytes > 0 && length != entry.SizeBytes)
        {
            throw new ModelIntegrityException(
                $"Model '{entry.DisplayName}' failed verification: the manifest states {entry.SizeBytes} bytes but {length} were downloaded. " +
                "The download was truncated or the file was replaced - delete the partial download and try again.");
        }

        if (length == 0)
        {
            throw new ModelIntegrityException(
                $"Model '{entry.DisplayName}' failed verification: the downloaded file is empty.");
        }
    }
}