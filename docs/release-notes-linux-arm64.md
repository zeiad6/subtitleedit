# Release notes — Linux ARM64 build

**Version** `5.5.0-beta21` (derived from upstream `v5.5.0-beta21`), **runtime** .NET 10,
**architecture** linux-arm64, **self-contained** (no .NET install needed).

## What this is

A Linux ARM64 build of this tree, produced the same way `.github/workflows/build-ui.yml` produces its
`se-linux-arm64` artifact: `dotnet publish -r linux-arm64 --self-contained true -p:PublishSingleFile=true`.
The version is stamped the way CI derives it from `Se.cs` —
`-p:Version=5.5.0.21 -p:FileVersion=5.5.0.21 -p:InformationalVersion=v5.5.0-beta21` — so the
binaries report `v5.5.0-beta21`, not the SDK's `1.0.0` and not `seconv`'s fallback string.
It carries the Arabic-complete UI, offline mode on by default, and the verified model-download layer.

It is **not** a Windows or macOS build; those are produced by their own CI legs.

## Files

| File | Contents |
|---|---|
| `SubtitleEdit-Linux-ARM64.tar.gz` | the app, its managed dependencies and the .NET runtime |
| `SubtitleEdit-Linux-ARM64.tar.gz.sha256` | SHA-256 of the tarball |
| `sbom-linux-arm64.cdx.json` | CycloneDX SBOM of the published tree |
| `SubtitleEdit-Linux-ARM64.manifest.txt` | every published file with its SHA-256 |
| `SeConv-Linux-ARM64.tar.gz` | the batch converter, self-contained (**tested on this host**) |
| `SeConv-Linux-ARM64.tar.gz.sha256` | SHA-256 of that tarball |
| `sbom-seconv-linux-arm64.cdx.json` | CycloneDX SBOM of the converter |
| `SeConv-Linux-ARM64.manifest.txt` | every file in that tarball with its SHA-256 |

## SeConv — this one was actually run

```bash
tar -xzf SeConv-Linux-ARM64.tar.gz -C seconv && cd seconv
chmod +x seconv
./seconv --help
./seconv input.srt ass
```

Verified on the machine that built it, from the **extracted tarball**, not from the build output:

| Check | Result |
|---|---|
| `./seconv --version` | `v5.5.0-beta21` |
| `--help` | exit 0, full option list |
| Arabic SRT → ASS | 126 ms, three cues, Arabic text byte-identical in the `Dialogue:` lines |
| Arabic SRT → WebVTT | 93 ms, Arabic intact, correct BOM + cue timing |
| 50,000 cues SRT → ASS | 0.75 s median of 3, 151 MB peak RSS, 8.05 MB output |


## Run it

```bash
tar -xzf SubtitleEdit-Linux-ARM64.tar.gz -C SubtitleEdit
cd SubtitleEdit
./SubtitleEdit
```

If the executable bit was lost in transfer: `chmod +x SubtitleEdit`.

Video playback needs `mpv`/`libmpv` and `ffmpeg` from the distribution — they are deliberately not
bundled in this tarball:

```bash
sudo apt install mpv ffmpeg        # Debian/Ubuntu
sudo pacman -S mpv ffmpeg          # Arch
sudo dnf install mpv-libs ffmpeg-free   # Fedora (+ RPM Fusion for full ffmpeg)
```

The batch converter is a separate artifact from the `build-seconv` workflow; it is not in this
tarball.

## Known limitation of the machine that produced it

On this host the UI needs `GALLIUM_DRIVER=softpipe`. With the default Mesa llvmpipe driver it dies
with SIGILL in JIT-generated code, and the faulting instruction decodes as SVE. The kernel here does
**not** advertise SVE — `AT_HWCAP` bit 22 is clear, `prctl(PR_SVE_GET_VL)` returns `EINVAL`, and
`/proc/cpuinfo` has no `sve`. The A/B identifies the emitter as the llvmpipe software-GL path: the
same binary exits 132 twice with the default driver and runs, opens a window and paints with
`softpipe`. It is not this build's managed code: there is no exception and no log line, and
`libSkiaSharp.so` and `libHarfBuzzSharp.so` contain **zero** SVE instructions. Four .NET JIT switches
(`DOTNET_EnableArm64Sve=0`, `DOTNET_PreferredVectorBitWidth=128`, both,
`DOTNET_TieredCompilation=0`) do not change the outcome. See `AUDIT/PLATFORM_COMPATIBILITY.md` §4.

So: **this tarball was unpacked and launched here.** With `GALLIUM_DRIVER=softpipe` and a settings
file set to Arabic, the extracted `./SubtitleEdit` opened its window in **1.4 s** on a virtual X
server (1080×630), stayed up past the capture, and painted the Arabic, right-to-left main window —
menus mirrored, grid headers `النص` / `المدة`. That session is
`docs/screenshots/arabic-main-tarball.png`. A run with the default settings file opened in 2.3 s and
rendered in English. The 10–14 s figure quoted elsewhere is the cold start measured earlier from
`src/ui` in this same container; warm starts are faster.

The Arabic UI was also rendered through Avalonia's headless platform, which needs no GL workaround:
`docs/screenshots/arabic-main.png` and `arabic-settings.png` are real Skia renders of this build's
`MainView` (with Arabic subtitles loaded, right-to-left) and `SettingsWindow`, and the generator
asserts both the pixels and the window direction (`tests/UI/Screenshots/ArabicScreenshots.cs`). The
X11 capture exercises window creation, mapping and painting; input handling and GPU compositing
remain unverified.

What *was* run on this host: the engine path, via `seconv` — 50,000 cues, 6.9 MiB SRT → ASS in
0.72 s median, 162 MB peak RSS (0.75 s / 151 MB when re-measured from the packaged tarball; the 4%
spread is this container, not a different build).

## Verify the download

```bash
sha256sum -c SubtitleEdit-Linux-ARM64.tar.gz.sha256
```

The GitHub release, when it exists, also carries a build-provenance attestation and an SBOM
generated in CI. For this local artifact, the SBOM and the manifest above are generated locally
with `syft`; the licence ids are then read from each package's own `.nuspec` by
`tools/sbom-enrich-licenses`, which is why 70 of the 71 components carry a licence and the bundle
file itself carries none. That tool is **not** part of the CI release job yet — see its README — so
the CI SBOM's licence coverage is unverified.

## Licence

Subtitle Edit is MIT — `LICENSE` is inside the tarball and next to it. This tarball bundles no
GPL binaries, so it is MIT plus the .NET runtime licence. If you add ffmpeg/libmpv from your
distribution, their licences apply to them. See `THIRD-PARTY-NOTICES.md`.

Model weights are not included and are not redistributed by this project. They are downloaded by
you, at your request, under their own terms — several strong Arabic models are non-commercial
(`MODEL-LICENSES.md`).
