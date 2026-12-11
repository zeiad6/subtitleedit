using System.IO;
using Nikse.SubtitleEdit.UiLogic.Http;

namespace LibUiLogicTests.Models;

/// <summary>
/// The space precheck decides whether a download is refused before it starts. Its two edges are
/// the ones that matter: it must fail a disk that cannot hold the file, and it must not fail a
/// download just because it could not measure either the length or the volume. The arithmetic is
/// exercised here against a fake probe - no test on this machine fills a disk.
/// </summary>
public class DownloadSpaceCheckTests
{
    private const long Margin = DownloadSpace.SafetyMarginBytes;

    private sealed class FakeProbe : IFreeSpaceProbe
    {
        private readonly long _available;

        public FakeProbe(long available) => _available = available;

        public int Calls { get; private set; }

        public bool TryGetFreeSpace(string destinationPath, out long availableBytes)
        {
            Calls++;
            availableBytes = _available;
            return true;
        }
    }

    /// <summary>A volume whose free space cannot be determined: an unsupported drive, no root, a permission problem.</summary>
    private sealed class BlindProbe : IFreeSpaceProbe
    {
        public int Calls { get; private set; }

        public bool TryGetFreeSpace(string destinationPath, out long availableBytes)
        {
            Calls++;
            availableBytes = 0;
            return false;
        }
    }

    [Theory]
    [InlineData(null, 0L, null)]
    [InlineData(null, 700L, null)]
    [InlineData(0L, 0L, null)]
    [InlineData(-5L, 0L, null)]
    [InlineData(100L, 0L, 100L)]
    [InlineData(100L, 30L, 70L)]
    [InlineData(100L, 100L, 0L)]
    [InlineData(100L, 150L, 0L)]
    [InlineData(100L, -7L, 100L)]
    public void ComputeRemainingBytes_SubtractsWhatIsAlreadyOnDisk(long? totalBytes, long onDisk, long? expected)
    {
        Assert.Equal(expected, DownloadSpace.ComputeRemainingBytes(totalBytes, onDisk));
    }

    [Fact]
    public void TheRequiredBytesIncludeTheSafetyMarginAndNothingElse()
    {
        var probe = new FakeProbe(500 - 100 + Margin + 1);

        var check = DownloadSpace.Check("/tmp/model.bin", 500, 100, probe);

        Assert.True(check.HasRoom);
        Assert.Equal(500 - 100 + Margin, check.RequiredBytes);
        Assert.Equal(500 - 100 + Margin + 1, check.AvailableBytes);
    }

    [Fact]
    public void OneByteShortIsRefused()
    {
        var probe = new FakeProbe(500 - 100 + Margin - 1);

        var check = DownloadSpace.Check("/tmp/model.bin", 500, 100, probe);

        Assert.False(check.HasRoom);
        Assert.Equal(500 - 100 + Margin, check.RequiredBytes);
        Assert.Equal(500 - 100 + Margin - 1, check.AvailableBytes);
    }

    [Fact]
    public void AnUnknownLengthMakesNoDemandOnTheVolume()
    {
        // A server that will not state a length must not be charged for a guess, and the volume is
        // not even asked - the probe is proof that the decision was made from the length alone.
        var probe = new FakeProbe(1);

        var check = DownloadSpace.Check("/tmp/model.bin", null, 0, probe);

        Assert.True(check.HasRoom);
        Assert.Null(check.RequiredBytes);
        Assert.Null(check.AvailableBytes);
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public void AVolumeThatCannotBeMeasuredDoesNotFailTheDownload()
    {
        var probe = new BlindProbe();

        var check = DownloadSpace.Check("/tmp/model.bin", 500, 0, probe);

        Assert.True(check.HasRoom);
        Assert.Equal(500 + Margin, check.RequiredBytes);
        Assert.Null(check.AvailableBytes);
    }

    [Fact]
    public void NothingLeftToWriteAsksTheVolumeForNothing()
    {
        // A resume that already holds the whole file writes no bytes; a margin must not manufacture
        // a demand out of nothing and refuse a download that was about to finish for free.
        var probe = new FakeProbe(1);

        var check = DownloadSpace.Check("/tmp/model.bin", 500, 500, probe);

        Assert.True(check.HasRoom);
        Assert.Equal(0L, check.RequiredBytes);
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public void Ensure_ThrowsWithBothByteCountsAndWritesNothing()
    {
        var path = Path.Combine(Path.GetTempPath(), "se-space-check-" + Guid.NewGuid().ToString("N") + ".bin");

        try
        {
            var exception = Assert.Throws<InsufficientDiskSpaceException>(() =>
                DownloadSpace.EnsureSufficientSpace(path, 4096, 0, probe: new FakeProbe(10)));

            Assert.Contains(path, exception.Message, StringComparison.Ordinal);
            Assert.Contains((4096 + Margin).ToString(), exception.Message, StringComparison.Ordinal);
            Assert.Contains("10", exception.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(path), "the precheck must not create or touch the destination");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Ensure_DoesNotThrowWhenTheVolumeHasRoom()
    {
        DownloadSpace.EnsureSufficientSpace("/tmp/model.bin", 4096, 0, probe: new FakeProbe(4096 + Margin));
    }

    [Fact]
    public void ATotalNearTheLongMaximumDoesNotWrapTheMarginIntoAPass()
    {
        // long.MaxValue - 1 free, a total of long.MaxValue and a 4 MiB margin: the naive sum
        // overflows to a negative requirement, and a negative requirement compares as "room".
        // The demand must saturate instead, so a disk one byte short is still refused.
        var check = DownloadSpace.Check("/tmp/model.bin", long.MaxValue, 0, new FakeProbe(long.MaxValue - 1));

        Assert.False(check.HasRoom);
        Assert.Equal(long.MaxValue, check.RequiredBytes);
        Assert.Equal(long.MaxValue - 1, check.AvailableBytes);
    }

    [Fact]
    public void ASaturatedDemandIsMetByAVolumeWithEverythingFree()
    {
        var check = DownloadSpace.Check("/tmp/model.bin", long.MaxValue, 0, new FakeProbe(long.MaxValue));

        Assert.True(check.HasRoom);
        Assert.Equal(long.MaxValue, check.RequiredBytes);
    }

    [Fact]
    public void TheProbeReportsTheVolumeOfARelativePath()
    {
        // A relative destination resolves against the current directory, so it still has a volume;
        // the precheck must not throw or mis-handle it.
        var probe = new DriveInfoFreeSpaceProbe();

        Assert.True(probe.TryGetFreeSpace("relative/model.bin", out var available));
        Assert.True(available > 0);
    }

    [Fact]
    public void TheProbeReportsTheVolumeOfAPathWhoseDirectoriesDoNotExistYet()
    {
        var path = Path.Combine(Path.GetTempPath(), "se-no-such-folder-" + Guid.NewGuid().ToString("N"), "model.bin");

        var probe = new DriveInfoFreeSpaceProbe();

        Assert.True(probe.TryGetFreeSpace(path, out var available));
        Assert.True(available > 0);
    }

    [Fact]
    public void TheProbeReportsNoSpaceForAPathItCannotResolve()
    {
        // An unsupported drive or a path the platform rejects (invalid characters, no root) reports
        // "unknown", which the check turns into a pass rather than a false failure.
        var probe = new DriveInfoFreeSpaceProbe();
        var unusable = "bad" + new string(Path.GetInvalidPathChars().Take(1).ToArray()) + "path";

        Assert.False(probe.TryGetFreeSpace(unusable, out _));
    }

    [Fact]
    public void TheProbeKeepsItsAnswerInsideTheCheck()
    {
        // The production probe and the decision are separate concerns: the same verdict is reached
        // through the public entry point the downloaders call.
        var path = Path.Combine(Path.GetTempPath(), "se-probe-check" + Guid.NewGuid().ToString("N") + ".bin");

        var check = DownloadSpace.Check(path, 64, 0, new DriveInfoFreeSpaceProbe());

        Assert.True(check.HasRoom);
        Assert.Equal(64 + Margin, check.RequiredBytes);
        Assert.True(check.AvailableBytes > check.RequiredBytes);
        Assert.False(File.Exists(path));
    }
}