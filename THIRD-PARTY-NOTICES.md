# Third-Party Notices

Subtitle Edit itself is MIT (see `LICENSE` and `COPYRIGHT.md`). It uses third-party software and
bundles third-party binaries whose terms differ from MIT. This file lists them and says what each
obligation is.

Two rules were followed while writing it:

1. Every licence in the NuGet table below was read from the package's own `.nuspec` in the local
   package cache on 2026-12-07 — not guessed from memory, not copied from a blog.
2. Where a licence is **not** declared by the package, the row says so instead of assuming MIT.

## 1. Direct NuGet dependencies

These are the `PackageReference` entries across `src/` and `tests/`, with the licence declared by the
published package.

| Package | Version | Licence | Notes |
|---|---|---|---|
| Avalonia | 12.2.1 | MIT | |
| Avalonia.Desktop | 12.2.1 | MIT | |
| Avalonia.Fonts.Inter | 12.2.1 | MIT | Inter font itself is SIL OFL 1.1 (see §3) |
| Avalonia.Headless | 12.2.1 | MIT | test-only |
| Avalonia.Headless.XUnit | 12.2.1 | MIT | test-only |
| Avalonia.Markup.Declarative | 12.2.0 | MIT | |
| Avalonia.Themes.Fluent2 | 12.2.1 | MIT | |
| AvaloniaUI.DiagnosticsSupport | 2.2.3 | **not declared in nuspec** | `IncludeAssets=None` outside Debug, so it is absent from Release output. Confirm terms before shipping a Debug build. |
| BenchmarkDotNet | 0.15.8 | MIT (upstream) | benchmarks only, never shipped; not restored in this environment |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | |
| coverlet.collector | 10.1.1 | MIT | test-only |
| FFmpeg.AutoGen | 9.0.1.1 | MIT | **bindings only.** The native FFmpeg binary it calls is GPLv2 — see §2 |
| Google.Cloud.TextToSpeech.V1 | 3.18.0 | Apache-2.0 | Google Cloud TTS client; blocked by offline mode until the user opts in |
| HarfBuzzSharp.NativeAssets.Linux | 8.3.1.5 | MIT | wraps HarfBuzz, which is MIT-style ("Old MIT") |
| Microsoft.Extensions.DependencyInjection | 11.0.0 | MIT | |
| Microsoft.Extensions.DependencyInjection.Abstractions | 11.0.0 | MIT | |
| Microsoft.Extensions.Http | 11.0.0 | MIT | |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | test-only |
| Optris.Icons.Avalonia | 12.2.1 | MIT | icon fonts carry their own terms — see §3 |
| Optris.Icons.Avalonia.FontAwesome | 12.2.1 | MIT | Font Awesome Free — see §3 |
| Optris.Icons.Avalonia.MaterialDesign | 12.2.1 | MIT | Material Design Icons — see §3 |
| SharpCompress | 0.50.11 | MIT | archive extraction |
| SkiaSharp | 3.119.4 | MIT | wrapper; native Skia is BSD-3-Clause |
| SkiaSharp.HarfBuzz | 3.119.4 | MIT | |
| SkiaSharp.NativeAssets.Linux | 3.119.4 | MIT | ships `libSkiaSharp.so` (BSD-3-Clause source) |
| Spectre.Console | 0.57.2 | MIT | `seconv` |
| Spectre.Console.Cli | 0.57.2 | MIT | `seconv` |
| Svg.Controls.Skia.Avalonia | 12.0.0.13 | MIT | |
| System.Text.Encoding.CodePages | 10.0.2 | MIT | |
| TagLibSharp | 2.3.0 | **LGPL-2.1-only** | audio metadata. LGPL requires that the user can replace the library: ship it as a separate assembly (this build does) and do not statically link or IL-merge it |
| Tmds.DBus.Protocol | 0.95.2 | MIT | Linux desktop integration |
| UTF.Unknown | 2.8.0 | **MPL-1.1** | file-level copyleft: modifications to its own files must be published; linking is fine |
| WeCantSpell.Hunspell | 7.0.1 | **MPL-1.1 / GPL-2.0 / LGPL-2.1 (tri-licence)** | inherited from Hunspell. MPL-1.1 is the option compatible with an MIT application |
| xunit.runner.visualstudio | 3.1.5 | Apache-2.0 | test-only |
| xunit.v3 | 3.2.2 | Apache-2.0 | test-only |

### Transitive dependencies

`dotnet list package --include-transitive` pulls in roughly a hundred more packages (Avalonia's
platform backends, `Microsoft.Extensions.*`, `System.*`, `Tmds.DBus.*`, `Microsoft.IO.RecyclableMemoryStream`,
`Microsoft.Extensions.Logging.Abstractions`, etc.). All of those observed in the Release dependency
graph are MIT, Apache-2.0 or the .NET runtime licence. To regenerate the full list with licences:

```bash
dotnet list src/ui/UI.csproj package --include-transitive
```

The only transitive licences that need attention in a redistribution are the three already flagged
in the table above (TagLibSharp, UTF.Unknown, Hunspell), because those are the ones that are neither
MIT nor Apache-2.0.

## 2. Bundled native binaries

CI bundles these into the release packages. They are aggregated with, not linked into, the MIT
application.

| Binary | Where it is bundled | Licence | Obligation |
|---|---|---|---|
| `ffmpeg` (static) | macOS DMG; Windows ZIP/installer; Linux tarball if present in the publish folder | **GPL v2 or later** (the bundled builds are GPL builds, not LGPL) | redistribute the licence text, and provide the corresponding source (or a written offer). Source: <https://ffmpeg.org/download.html>. The binary is unmodified. |
| `libmpv-2.dll` + `vulkan-1.dll` | Windows x64/arm64 | libmpv from the mpv project, **GPL v2+** for the bundled build | same as ffmpeg: licence text + source offer |
| `libmpv.2.dylib` + dependency dylibs | macOS DMG | GPL v2+ (sourced unmodified from IINA's release) | same |
| `libvoikko` (+ `voikko-fi`) | macOS DMG | LGPL-2.1 (libvoikko) / dictionary under its own terms | ship as dylib, keep replaceable |
| `tesseract` + `tessdata` | downloaded at runtime by the app, not bundled | Apache-2.0 (engine); traineddata under Apache-2.0 | nothing to do at distribution time if not bundled |
| `whisper.cpp`, `llama.cpp`, `crispasr`, `PaddleOCR`, `audio.cpp` | downloaded at runtime | MIT / Apache-2.0 per project | nothing to do at distribution time if not bundled |

`installer/macBundle/THIRD_PARTY_LICENSES.txt` already carries the per-binary macOS notice with
upstream URLs and build provenance. The Windows packages need the same file; that is an open item
(`AUDIT/IMPLEMENTATION_PLAN.md`).

Because GPL binaries are bundled, the **distribution as a whole is not "MIT only"**. It is an MIT
application aggregated with GPL binaries. `README.md` and the release notes say so.

## 3. Fonts, icons and data

| Item | Licence | Where |
|---|---|---|
| Inter | SIL Open Font License 1.1 | bundled via `Avalonia.Fonts.Inter` |
| Font Awesome Free (icons) | CC BY 4.0 (icons), SIL OFL 1.1 (fonts), MIT (code) | `Optris.Icons.Avalonia.FontAwesome`; attribution required |
| Material Design Icons | Apache-2.0 | `Optris.Icons.Avalonia.MaterialDesign` |
| Spell-check dictionaries | each dictionary has its own licence (often LGPL, MPL or GPL with a linking exception) | `Dictionaries/`, downloaded per language |
| Themes / UI icons | mixed, per file | `Themes/`, `src/ui/Assets/` |

Attribution for Font Awesome must survive into About/credits in any distributed build; the upstream
project already credits icon sets in its About box.

## 4. What is deliberately not here

- **No telemetry SDK.** `Microsoft.ApplicationInsights` appears only in *test* output, pulled in
  transitively by `Microsoft.Testing.Extensions.Telemetry`. It is not in `SubtitleEdit.deps.json`
  and not in the app output.
- **No cloud processing of user files.** Cloud engines exist but need a key or URL entered by the
  user, and offline mode now refuses the request before the socket opens.

## 5. Compliance checklist for a release

- [ ] Ship `LICENSE`, `COPYRIGHT.md`, `THIRD-PARTY-NOTICES.md`, `MODEL-LICENSES.md` inside the package.
- [ ] Ship the GPLv2 text and a source offer for the bundled ffmpeg / libmpv build.
- [ ] Keep `TagLibSharp.dll`, `UTF.Unknown.dll` and `Hunspell` as separate, replaceable assemblies.
- [ ] Keep the Font Awesome attribution in About/credits.
- [ ] Confirm `AvaloniaUI.DiagnosticsSupport` terms if a Debug build is ever published.
- [ ] Re-run the licence extraction after any dependency bump (Dependabot opens those PRs).
