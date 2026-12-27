using System;
using System.IO;

namespace Nikse.SubtitleEdit.UiLogic.Http;

/// <summary>
/// Raised before any body byte is written when the volume holding the destination cannot hold
/// the bytes still to come. It is an <see cref="IOException"/> because that is the failure the
/// caller would otherwise have met mid-download, but it is deliberately not retried by the
/// downloader: free space does not grow by asking again.
/// </summary>
public class InsufficientDiskSpaceException : IOException
{
    public InsufficientDiskSpaceException(string message)
        : base(message)
    {
    }

    public InsufficientDiskSpaceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The free space a destination volume reports. Kept behind an interface so the "not enough room"
/// decision can be tested without a disk that is actually full.
/// </summary>
public interface IFreeSpaceProbe
{
    /// <summary>
    /// Writes the bytes available to the caller on the volume that would hold
    /// <paramref name="destinationPath"/> and returns false when that number cannot be determined
    /// (an unsupported drive, a path with no root, a permission problem). A false result means
    /// "unknown", and an unknown volume must not fail a download.
    /// </summary>
    bool TryGetFreeSpace(string destinationPath, out long availableBytes);
}

/// <summary>The production probe: <see cref="DriveInfo.AvailableFreeSpace"/> of the destination's volume.</summary>
public sealed class DriveInfoFreeSpaceProbe : IFreeSpaceProbe
{
    public bool TryGetFreeSpace(string destinationPath, out long availableBytes)
    {
        availableBytes = 0;
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return false;
        }

        try
        {
            // GetFullPath first: a relative destination resolves against the current directory,
            // and the root of a path that was never made absolute is meaningless. The parent
            // directories do not have to exist - only the volume decides the answer.
            var root = Path.GetPathRoot(Path.GetFullPath(destinationPath));
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return false;
            }

            availableBytes = drive.AvailableFreeSpace;
            if (availableBytes < 0)
            {
                // A drive that reports no usable number (a network share without quota
                // information answers -1) is an unknown volume, not an empty one: reading -1 as
                // "full" would refuse every download to that share.
                availableBytes = 0;
                return false;
            }

            return true;
        }
        catch (ArgumentException)
        {
            // A path the platform rejects (invalid characters, no root) reports no space rather
            // than failing the download.
            return false;
        }
        catch (PathTooLongException)
        {
            // A path the platform cannot resolve because it is too long; it derives from
            // IOException, and is caught here so the intent is visible rather than incidental.
            return false;
        }
        catch (IOException)
        {
            // An unreadable volume reports the same unknown, not "full".
            return false;
        }
        catch (NotSupportedException)
        {
            // A path the platform cannot make sense of at all reports the same unknown.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// One bounded space precheck. <see cref="RequiredBytes"/> is null when the length of the download
/// is unknown, so no demand is made of the volume; <see cref="AvailableBytes"/> is null when the
/// volume could not be interrogated. Both unknowns report <see cref="HasRoom"/> as true: a
/// download that might fit must not be refused on missing information.
/// </summary>
public readonly record struct DiskSpaceCheck(bool HasRoom, long? RequiredBytes, long? AvailableBytes);

/// <summary>
/// Decides, before a body byte is written, whether the volume holding the destination can hold
/// the bytes still to come. The arithmetic is pure and the volume lookup sits behind
/// <see cref="IFreeSpaceProbe"/>, so the whole decision is testable without filling a disk.
/// </summary>
public static class DownloadSpace
{
    /// <summary>
    /// Headroom demanded on top of the exact byte count. A file whose length is not a multiple of
    /// the filesystem block size occupies one more block than its bytes suggest, the metadata for
    /// the download takes space as well, and a long download shares its volume with everything
    /// else running on the machine. The amount is deliberately tiny next to a model (a tenth of a
    /// percent of 4 GiB): it turns a disk that is full to the last byte into a clear error instead
    /// of a write failure, without refusing a download a user could complete.
    /// </summary>
    public const long SafetyMarginBytes = 4L * 1024 * 1024;

    /// <summary>The probe used when a caller names a real destination but supplies no test double.</summary>
    public static IFreeSpaceProbe SystemProbe { get; } = new DriveInfoFreeSpaceProbe();

    /// <summary>
    /// The bytes the volume must still supply: the total minus what is already on disk. Null when
    /// the total is unknown - an unknown length makes no demand, and a caller must not guess one.
    /// A resume that already holds the whole file needs nothing more.
    /// </summary>
    public static long? ComputeRemainingBytes(long? totalBytes, long bytesAlreadyOnDisk)
    {
        if (totalBytes is null or <= 0)
        {
            return null;
        }

        var onDisk = Math.Max(0, bytesAlreadyOnDisk);
        var remaining = totalBytes.Value - onDisk;
        return remaining > 0 ? remaining : 0;
    }

    /// <summary>
    /// Compares what the download still needs against what the volume can give. An unknown length
    /// or a volume that cannot be interrogated both pass: the precheck exists to fail early on a
    /// disk that is certainly too small, never to refuse a download on missing information.
    /// </summary>
    public static DiskSpaceCheck Check(
        string destinationPath,
        long? totalBytes,
        long bytesAlreadyOnDisk,
        IFreeSpaceProbe probe,
        long safetyMargin = SafetyMarginBytes)
    {
        ArgumentNullException.ThrowIfNull(probe);

        var remaining = ComputeRemainingBytes(totalBytes, bytesAlreadyOnDisk);
        if (remaining is null)
        {
            return new DiskSpaceCheck(true, null, null);
        }

        if (remaining.Value == 0)
        {
            // Nothing left to write: a resume that already holds the whole file asks the volume
            // for no bytes, and a margin must not manufacture a demand out of nothing.
            return new DiskSpaceCheck(true, 0, null);
        }

        var margin = Math.Max(0, safetyMargin);
        long required;
        if (remaining.Value > long.MaxValue - margin)
        {
            // A total near long.MaxValue would wrap the sum negative, and a negative requirement
            // reads as "plenty of room": the demand saturates instead, which still refuses every
            // real disk but never passes on an overflow.
            required = long.MaxValue;
        }
        else
        {
            required = remaining.Value + margin;
        }
        if (!probe.TryGetFreeSpace(destinationPath, out var available))
        {
            return new DiskSpaceCheck(true, required, null);
        }

        return new DiskSpaceCheck(available >= required, required, available);
    }

    /// <summary>
    /// Throws <see cref="InsufficientDiskSpaceException"/> when the check fails. The message names
    /// the destination and both byte counts, so the user knows what to free and why.
    /// </summary>
    public static void EnsureSufficientSpace(
        string destinationPath,
        long? totalBytes,
        long bytesAlreadyOnDisk,
        IFreeSpaceProbe? probe = null,
        long safetyMargin = SafetyMarginBytes)
    {
        var check = Check(destinationPath, totalBytes, bytesAlreadyOnDisk, probe ?? SystemProbe, safetyMargin);

        if (!check.HasRoom)
        {
            throw new InsufficientDiskSpaceException(
                $"Not enough disk space to download to '{destinationPath}': {check.RequiredBytes} bytes are needed but only {check.AvailableBytes} are free. Free some space and try again.");
        }
    }
}