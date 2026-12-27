using SeConv.Commands;
using SeConv.Core;
using Xunit;

namespace SeConvTests.Core;

/// <summary>
/// A host-supplied CancellationToken must stop a convert run like Ctrl+C does. Regression:
/// ExecuteAsync accepted the parameter and ignored it, so an embedding host (Spectre's
/// CommandApp.Run(args, token) forwards the token to ExecuteAsync) had no way to stop a
/// multi-file run - every file was converted, and with --overwrite pre-existing outputs were
/// clobbered, before the token was ever looked at.
/// </summary>
public class ConvertCommandCancellationTest : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _inFolder;
    private readonly string _outFolder;

    private const string EarlierOutput = "earlier output";

    public ConvertCommandCancellationTest()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "SeConvTests_" + Guid.NewGuid().ToString("N"));
        _inFolder = Path.Combine(_tempRoot, "in");
        _outFolder = Path.Combine(_tempRoot, "out");
        Directory.CreateDirectory(_inFolder);
        Directory.CreateDirectory(_outFolder);

        foreach (var name in new[] { "a.srt", "b.srt", "c.srt" })
        {
            File.WriteAllText(Path.Combine(_inFolder, name), Srt(name));
        }

        // A pre-existing output: a cancelled run must leave it exactly as it was.
        File.WriteAllText(Path.Combine(_outFolder, "b.srt"), EarlierOutput);
    }

    public void Dispose()
    {
        // Leave the static run source uncancelled for the test classes that run after this
        // one in the same process: their conversions poll the same flag.
        ReArmCancellation();

        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static string Srt(string name) =>
        $"1\n00:00:01,000 --> 00:00:04,000\nLine from {name}.\n";

    private string[] InputPatterns() =>
        [Path.Combine(_inFolder, "a.srt"), Path.Combine(_inFolder, "b.srt"), Path.Combine(_inFolder, "c.srt")];

    private static ConvertCommand.Settings MakeSettings(string[] pattern, string outputFolder) => new()
    {
        Pattern = pattern,
        Format = "SubRip",
        OutputFolder = outputFolder,
        // Overwrite decides whether an existing output is replaced or gets a "_2" collision
        // name (SubtitleConverter.ResolveOutputFileName). The normal-path test asserts the
        // pre-existing out/b.srt is actually re-converted, so it needs overwrite semantics;
        // the cancelled-path test writes nothing either way, so this changes nothing there.
        Overwrite = true,
        Quiet = true,
    };

    /// <summary>
    /// CliCancellation's source is static and survives tests in this process; re-arm it so
    /// every test starts from the state the app has at startup (a fresh, uncancelled source).
    /// </summary>
    private static void ReArmCancellation()
    {
        using var fresh = CliCancellation.Listen();
    }

    [Fact]
    public async Task ExecuteAsync_PreCancelledHostToken_ConvertsNothingAndKeepsExistingOutputs()
    {
        ReArmCancellation();

        // Arrange: a host that hands us an already-cancelled token, plus a run that must stop
        // before its first file - the old code converted all three and overwrote b.srt.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var settings = MakeSettings(InputPatterns(), _outFolder);

        // Act
        var exit = await new ConvertCommand().ExecuteAsync(null!, settings, cts.Token);

        // Assert
        Assert.Equal(CliCancellation.ExitCode, exit);
        Assert.False(File.Exists(Path.Combine(_outFolder, "a.srt")));
        Assert.False(File.Exists(Path.Combine(_outFolder, "c.srt")));
        Assert.Equal(EarlierOutput, await File.ReadAllTextAsync(Path.Combine(_outFolder, "b.srt")));
        Assert.Empty(Directory.GetFiles(_outFolder, "*.tmp"));
        Assert.Empty(AtomicFileWriter.GetActiveTempFiles());
    }

    [Fact]
    public async Task ExecuteAsync_WithoutHostToken_StillConvertsEveryFile()
    {
        ReArmCancellation();

        // The CLI path: Spectre hands ExecuteAsync CliCancellation.Token itself (or none at
        // all), and every file must still convert exactly as before the host-token link.
        var settings = MakeSettings(InputPatterns(), _outFolder);

        var exit = await new ConvertCommand().ExecuteAsync(null!, settings, CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Equal(3, Directory.GetFiles(_outFolder, "*.srt").Length);
        Assert.NotEqual(EarlierOutput, await File.ReadAllTextAsync(Path.Combine(_outFolder, "b.srt")));
        Assert.Empty(Directory.GetFiles(_outFolder, "*.tmp"));
    }

    [Fact]
    public void LinkHostToken_CancelsRunSource_LikeCtrlC_AndIsNoOpOnTheCliPath()
    {
        ReArmCancellation();

        // CLI path: the token the app passes IS the run source - linking must be a no-op.
        using (var self = CliCancellation.LinkHostToken(CliCancellation.Token))
        {
            Assert.False(CliCancellation.IsCancellationRequested);
        }

        // A token that can never cancel is a no-op too.
        using (var none = CliCancellation.LinkHostToken(default))
        {
            Assert.False(CliCancellation.IsCancellationRequested);
        }

        using var host = new CancellationTokenSource();
        using (var link = CliCancellation.LinkHostToken(host.Token))
        {
            Assert.False(CliCancellation.IsCancellationRequested);

            host.Cancel();

            // The flag the converter polls, its catch filters and the exit code all follow.
            Assert.True(CliCancellation.IsCancellationRequested);
            Assert.True(CliCancellation.Token.IsCancellationRequested);
            Assert.Equal(130, CliCancellation.ExitCode);
        }
    }
}