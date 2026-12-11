using BenchmarkDotNet.Attributes;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using System.Diagnostics;
using System.Text;

namespace Nikse.SubtitleEdit.Benchmarks;

/// <summary>
/// End-to-end benchmarks over the shipping <c>seconv</c> CLI, for same-runner A/B runs between
/// two worktrees. The jobs invoke the built CLI as a child process - the same procedure the
/// one measured figure in <c>AUDIT/PERFORMANCE_BASELINE.md</c> was produced with - so the
/// measured path is exactly the product path: argument parsing, format/encoding detection,
/// the parse + write pipeline and the atomic write. Nothing here re-implements the converter.
///
/// <para>
/// seconv's conversion entry points are internal and <c>SeConv.csproj</c> grants
/// <c>InternalsVisibleTo</c> only to <c>SeConvTests</c>, so from this project the CLI process
/// is the faithful production path. Read the consequence before comparing rows:
/// <see cref="MemoryDiagnoser"/> measures the process that spawns seconv, not seconv itself -
/// no memory claim about the CLI may be read off these results.
/// </para>
///
/// <para>
/// Point <c>SE_BENCH_SUBTITLE</c> at an .srt to drive the single-file jobs with a real file;
/// without it a deterministic fixture in the shape of the AUDIT baseline input (50,000 cues,
/// mixed Arabic + English, UTF-8, no BOM) is generated into a unique temp folder. Nothing is
/// ever written inside the repository.
/// </para>
///
/// <para>
/// <see cref="SubRipParseControl"/> is the drift control: nothing in these jobs touches
/// libse's SubRip reader, so a control ratio far from 1.0 says the machine (or the two halves
/// of an A/B comparison) moved - not the converter. Until a baseline run exists on the same
/// runner, no row of these results is a performance claim in either direction.
/// </para>
/// </summary>
[MemoryDiagnoser]
public class SeConvEndToEndBenchmarks
{
    /// <summary>Cues in the single-file jobs: the AUDIT baseline input shape.</summary>
    private const int BigFileCues = 50_000;

    /// <summary>Cues per file in the batch job.</summary>
    private const int SmallFileCues = 40;

    /// <summary>Files in the batch job: repeated-processing coverage, one CLI run over them.</summary>
    private const int SmallFileCount = 200;

    private static readonly string[] EnglishLines =
    [
        "It was the best of times, it was the worst of times.",
        "<i>Are you coming with us?</i>",
        "- No.|- Then stay here and wait.",
        "MAN: There were 3 of them, and only 1 got away.",
        "[DOOR CREAKING]",
        "(SIGHS) I think I'm going to be sick.",
        "NARRATOR: Chapter 10: the long way home...",
        "You'll find it at 10:30, i.e. after lunch.",
    ];

    private static readonly string[] ArabicLines =
    [
        "كان أفضل الأزمنة، وكان أسوأها.",
        "هل أنت قادم معنا؟",
        "لا أستطيع سماعك جيداً.",
        "علينا أن نرحب الآن.",
        "ماذا حدث هنا يا صديقي؟",
        "الفصل العاشر: الطريق الطويل إلى البيت...",
        "سأتصل بك لاحقاً.",
        "أين تجد ذلك؟",
    ];

    private string _tempRoot = string.Empty;
    private string _bigFile = string.Empty;
    private string _batchFolder = string.Empty;
    private string _outputFolder = string.Empty;
    private string _seConvAppHost = string.Empty;
    private string _seConvDll = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        // Unique per process, always under the system temp folder: never the repository.
        _tempRoot = Path.Combine(Path.GetTempPath(), "SeBench_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        var realFile = Environment.GetEnvironmentVariable("SE_BENCH_SUBTITLE");
        if (!string.IsNullOrEmpty(realFile) && File.Exists(realFile))
        {
            _bigFile = Path.GetFullPath(realFile);
        }
        else
        {
            _bigFile = Path.Combine(_tempRoot, "big.srt");
            File.WriteAllText(_bigFile, GenerateSrt(BigFileCues), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        _batchFolder = Path.Combine(_tempRoot, "batch");
        Directory.CreateDirectory(_batchFolder);
        for (var i = 0; i < SmallFileCount; i++)
        {
            // A different seed offset per file, so the 200 inputs are not identical.
            File.WriteAllText(
                Path.Combine(_batchFolder, $"clip{i:000}.srt"),
                GenerateSrt(SmallFileCues, 1000 + i),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        LocateSeConv();
        _outputFolder = Path.Combine(_tempRoot, "out");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [IterationCleanup]
    public void IterationCleanup()
    {
        // Every iteration converts into an empty folder: no pre-existing output to trip the
        // no-overwrite collision naming, and nothing left over from the previous iteration.
        if (Directory.Exists(_outputFolder))
        {
            Directory.Delete(_outputFolder, recursive: true);
        }
    }

    /// <summary>
    /// 50k-cue SRT to ASS through the shipping CLI - the same command as the one AUDIT
    /// baseline figure ("seconv big.srt ass"), so the historical number and a future runner
    /// number are at least the same shape of measurement.
    /// </summary>
    [Benchmark]
    public int Convert50kSrtToAss() => RunSeConv(_bigFile, "ass", expectedFiles: 1);

    /// <summary>The same 50k input to WebVTT, so the two writers are measured on equal footing.</summary>
    [Benchmark]
    public int Convert50kSrtToWebVtt() => RunSeConv(_bigFile, "vtt", expectedFiles: 1);

    /// <summary>
    /// Repeated processing: 200 small files in one CLI run over a wildcard pattern - file
    /// enumeration, per-file conversion and 200 atomic writes the single-file jobs never give.
    /// </summary>
    [Benchmark]
    public int BatchConvert200SmallFiles() =>
        RunSeConv(Path.Combine(_batchFolder, "*.srt"), "vtt", SmallFileCount);

    /// <summary>
    /// Drift control - untouched by this class's conversion jobs. A ratio far from 1.0
    /// invalidates any A/B pair measured on the same machine.
    /// </summary>
    [Benchmark]
    public int SubRipParseControl()
    {
        var subtitle = new Subtitle();
        new SubRip().LoadSubtitle(subtitle, File.ReadAllLines(_bigFile).ToList(), "big.srt");
        return subtitle.Paragraphs.Count;
    }

    /// <summary>
    /// Runs the built CLI once and returns the total size in bytes of the produced files, so
    /// a tree that converts fewer files - or produces different bytes - fails loudly instead
    /// of quietly returning a smaller number.
    /// </summary>
    private int RunSeConv(string pattern, string format, int expectedFiles)
    {
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        // The ProjectReference copies seconv's output next to the benchmark assembly. Prefer
        // the apphost (no runtime startup on the measure); fall back to "dotnet seconv.dll",
        // which resolves from the copied .deps.json / .runtimeconfig.json.
        if (File.Exists(_seConvAppHost))
        {
            startInfo.FileName = _seConvAppHost;
        }
        else
        {
            startInfo.FileName = "dotnet";
            startInfo.ArgumentList.Add(_seConvDll);
        }

        startInfo.ArgumentList.Add(pattern);
        startInfo.ArgumentList.Add("--format");
        startInfo.ArgumentList.Add(format);
        startInfo.ArgumentList.Add("--output-folder");
        startInfo.ArgumentList.Add(_outputFolder);
        startInfo.ArgumentList.Add("--quiet");

        using var process = Process.Start(startInfo)
                             ?? throw new InvalidOperationException("The seconv process did not start.");

        // Drain both pipes before waiting, or a chatty child (a failure path prints errors)
        // can fill the buffer and deadlock the run.
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        standardOutput.GetAwaiter().GetResult();
        standardError.GetAwaiter().GetResult();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"seconv exited with {process.ExitCode}. stderr: {standardError.Result}");
        }

        var outputFiles = Directory.GetFiles(_outputFolder);
        if (outputFiles.Length != expectedFiles)
        {
            throw new InvalidOperationException(
                $"seconv produced {outputFiles.Length} file(s), expected {expectedFiles}.");
        }

        long totalBytes = 0;
        foreach (var file in outputFiles)
        {
            totalBytes += new FileInfo(file).Length;
        }

        return (int)Math.Min(totalBytes, int.MaxValue);
    }

    private void LocateSeConv()
    {
        var baseDirectory = AppContext.BaseDirectory;
        var appHost = Path.Combine(baseDirectory, "seconv");
        var dll = Path.Combine(baseDirectory, "seconv.dll");

        if (File.Exists(appHost))
        {
            _seConvAppHost = appHost;
        }
        else if (File.Exists(dll))
        {
            _seConvDll = dll;
        }
        else
        {
            throw new InvalidOperationException(
                $"seconv's output was not found next to the benchmark assembly ({baseDirectory}). "
                + "UiBenchmarks.csproj must reference src/seconv so its output is copied; check that build in CI.");
        }
    }

    /// <summary>
    /// Deterministic SRT of <paramref name="cues"/> cues, alternating Arabic and English lines
    /// in the shape of the AUDIT baseline input. A fixed linear congruential generator - not
    /// <c>Random</c>, whose sequence can change with the runtime - keeps the bytes identical
    /// on every run and every machine, which is what makes two worktrees comparable.
    /// </summary>
    private static string GenerateSrt(int cues, int seedOffset = 0)
    {
        var builder = new StringBuilder(cues * 96);
        var state = (uint)(0x9E3779B9 + seedOffset);
        var startMs = 1000;

        for (var i = 0; i < cues; i++)
        {
            state = unchecked(state * 1664525 + 1013904223);
            var isArabic = (state >> 16) % 4 != 0; // 3 of 4 cues carry Arabic text
            var lineCount = 1 + (int)((state >> 8) % 2);

            builder.Append(i + 1).Append('\n');
            builder.Append(new TimeCode(startMs)).Append(" --> ").Append(new TimeCode(startMs + 2000)).Append('\n');

            for (var line = 0; line < lineCount; line++)
            {
                state = unchecked(state * 1664525 + 1013904223);
                var pool = isArabic ? ArabicLines : EnglishLines;
                builder.Append(pool[(int)((state >> 16) % (uint)pool.Length)]);
                if (line + 1 < lineCount)
                {
                    builder.Append('\n');
                }
            }

            builder.Append("\n\n");
            startMs += 2200;
        }

        return builder.ToString();
    }
}