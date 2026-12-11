# UI benchmarks

BenchmarkDotNet harness for the hot paths in the subtitle grid and the waveform. Deliberately
**not** part of `SubtitleEdit.sln`: it references the UI app project, and a normal solution build
should not pay for a benchmark host.

Run everything:

```bash
dotnet run -c Release --project tests/benchmarks/UiBenchmarks.csproj -- --filter '*'
```

Run one class, quickly (3 iterations instead of the default ~15):

```bash
dotnet run -c Release --project tests/benchmarks/UiBenchmarks.csproj -- --filter '*IsSelectedHelper*' --job short
```

Reports land in `tests/benchmarks/BenchmarkDotNet.Artifacts/results/` (gitignored). Pass
`--artifacts <dir>` to put them somewhere else.

## What is covered

| Benchmark | Hot path it stands in for |
| --- | --- |
| `IsSelectedHelperBenchmarks` | The waveform's per-pixel "is this sample selected" probe, run on every geometry rebuild (scroll / zoom / resize / selection change). |
| `WaveformSelectionBenchmarks` | The selected-paragraph hash set that `DrawParagraphs` builds every frame. |
| `SubtitleLineViewModelBenchmarks` | The row getters the grid re-reads as rows are recycled - text error highlight and CPS. |
| `SubtitleGridSelectionBenchmarks` | What `SubtitleGridSelectionChanged` does per selection change: copy the selection, find the line's index. |
| `WaveformBufferBenchmarks` | The 50 ms position timer's refill of the waveform's subtitle buffer. |
| `AudioVisualizerRenderBenchmarks` | One full playback frame of the real `AudioVisualizer.Render` (headless, real Skia, record-only): static view vs center-mode scrolling vs a forced geometry rebuild. |
| `TextMeasurerBenchmarks` | The per-line text measurement the statistics window and batch convert run over every line of a subtitle. |
| `SubtitleImageAdjusterBenchmarks` | The full-frame pixel adjustments the binary-edit dialogs run on every debounced slider tick (brightness/contrast/gamma, alpha, colorize). |
| `FixCommonErrorsAllowFixBenchmarks` | One apply pass worth of `AllowFix` probes - what every libse fix rule asks once per paragraph during "Apply selected fixes". |
| `ModifySelectionRuleBenchmarks` | One 250 ms preview-timer tick of the modify-selection window: the selected rule evaluated against every line (regex, line-count and style rules). |
| `GridCellConverterBenchmarks` | One repaint of a 200-row viewport through the time-code, gap, CPS/WPM, flow-direction and duration-background value converters. |
| `SyntaxHighlightingConverterBenchmarks` | The same repaint through the syntax highlighting converter - the most expensive per-row work in the grid - in all three formatting modes. |
| `SmallConverterBenchmarks` | The handful of small converters a row goes through (boolean/null bindings, color swatches, ellipsis, batch convert status). |
| `BrushCreationBenchmarks` | Why the converters hand out `ImmutableSolidColorBrush`: a `SolidColorBrush` is an AvaloniaObject with a property store, for a color that never changes. |
| `TimeCodeCellRepaintBenchmarks` | The grid's time-code cells as the app drives them: three cell bindings plus the accessible-name MultiBinding over the same three values. |
| `WaveformPerFrameTextBenchmarks` | A playback frame zoomed far out, and one with a video loaded whose waveform has not been generated yet. |
| `ColoredSyntaxHighlightingBenchmarks` | The syntax highlighting converter over rows carrying colours (font tags, ASSA colour overrides), in both formatting modes. |
| `BatchConvertAddFilesBenchmarks` | Batch convert "Add files"/"Add folder": the real per-file parse over text files, container fixtures (MKV/MP4/TS/SUP) and a mix - sequential vs the `BatchConvertFileLoader` queue with 1-8 workers. |
| `BatchConvertAddFilesSlowStorageBenchmarks` | The same over container files with a simulated per-file I/O wait (network share, USB/HDD). |
| `BatchConvertAddFilesUiUpdateBenchmarks` | The UI-thread work per add: one update per file vs one per ~100 ms batch (list appends + the "N files" info scan). |
| `SeConvEndToEndBenchmarks` | The shipped `seconv` CLI end-to-end, as a child process: 50k-cue SRT → ASS, the same input → WebVTT, and one run over a batch of 200 small files (see below). |

Benchmarks that model a collection the app gets from Avalonia (e.g. `DataGrid.SelectedItems`)
reproduce its interface surface rather than substituting a `List<T>` - `SelectedItems` only
implements the non-generic `IList`, which is what makes `Cast<T>().ToList()` slow there, and a
`List<T>` stand-in would silently measure LINQ's fast path instead.

## seconv end-to-end benchmarks (for same-runner A/B runs)

`SeConvEndToEndBenchmarks` measures the shipped CLI, not a stand-in for it: every job spawns the
built `seconv` as a child process with the same argument shape a user types, so the measured path
is argument parsing, format/encoding detection, the parse + write pipeline and the atomic write.
That is also the procedure behind the one measured figure in `AUDIT/PERFORMANCE_BASELINE.md`
(`seconv big.srt ass`), so the historical number and a future runner number are at least the same
shape of measurement - not the same measurement.

What each row measures:

| Row | Input | Command shape |
| --- | --- | --- |
| `Convert50kSrtToAss` | 50,000 cues, mixed Arabic + English, UTF-8, no BOM (~the AUDIT input shape) | `seconv big.srt --format ass --output-folder out --quiet` |
| `Convert50kSrtToWebVtt` | the same 50k input | `seconv big.srt --format vtt --output-folder out --quiet` |
| `BatchConvert200SmallFiles` | 200 generated files × 40 cues, one run over a wildcard | `seconv batch/*.srt --format vtt --output-folder out --quiet` |
| `SubRipParseControl` | the same 50k file, in-process libse SubRip parse | drift control, see below |

Run one half of an A/B comparison (per worktree, same runner, same job):

```bash
dotnet run -c Release --project tests/benchmarks/UiBenchmarks.csproj -- \
  --filter '*SeConvEndToEnd*' --job short \
  --exporters FullJSON Markdown \
  --artifacts results/<label>
```

`FullJSON` is the machine-readable result (per-benchmark mean/error/StdDev/ratio and the raw
measurements); `Markdown` is the human-readable table. Both land in the `--artifacts` directory.
`SE_BENCH_SUBTITLE` points the single-file rows at a real `.srt`; without it a deterministic
fixture is generated into a unique temp folder (nothing is written inside the repository, and the
bytes are identical on every machine, so two worktrees stay comparable).

Read before comparing any row:

- **`SubRipParseControl` is the gate.** Nothing in these jobs touches libse's SubRip reader; if the
  control's ratio is far from 1.0, the two halves of the comparison are not trustworthy and no
  claim may be made from the other rows.
- **`[MemoryDiagnoser]` here measures the host that spawns the CLI, not the CLI.** No memory
  number for seconv may be read off these results; child-process memory is a separate
  measurement, not yet built.
- **These rows are process measurements:** each invocation includes .NET startup and JIT, which
  the AUDIT baseline figure also included.
- **No performance claim exists until a baseline run on the same runner does.** Rows from two
  different runners, or from the old aarch64/PRoot host, are not comparable to each other.
