# <img src="src/ui/Assets/SE.png" alt="" width="32" height="32"> Subtitle Edit

The subtitle editor :)

A cross-platform subtitle editor for Windows, macOS and Linux — Avalonia 12 on .NET 10, 429 subtitle
formats, 27 translation engines, 30 speech-to-text engines, waveform and video editing, and a
command-line batch converter.

[![Tests](https://github.com/zeiad6/subtitleedit/actions/workflows/tests.yml/badge.svg?branch=engineering%2Farabic-offline-hardening-ui-completion)](https://github.com/zeiad6/subtitleedit/actions/workflows/tests.yml)
[![Security](https://github.com/zeiad6/subtitleedit/actions/workflows/security.yml/badge.svg?branch=engineering%2Farabic-offline-hardening-ui-completion)](https://github.com/zeiad6/subtitleedit/actions/workflows/security.yml)
[![Validation](https://github.com/zeiad6/subtitleedit/actions/workflows/validation.yml/badge.svg?branch=engineering%2Farabic-offline-hardening-ui-completion)](https://github.com/zeiad6/subtitleedit/actions/workflows/validation.yml)
[![ASR evaluation](https://github.com/zeiad6/subtitleedit/actions/workflows/asr-eval.yml/badge.svg?branch=engineering%2Farabic-offline-hardening-ui-completion)](https://github.com/zeiad6/subtitleedit/actions/workflows/asr-eval.yml)

---

## ✨ What this tree adds

This working tree is a derivative of upstream Subtitle Edit, focused on **Arabic** and **offline**
use. Everything upstream still works; the additions are:

| Addition | State |
|---|---|
| **Arabic UI, complete** | 5,452 / 5,452 strings, placeholders aligned; a test fails the build if it drifts |
| **Offline mode, on by default** | blocks every request that would leave the machine, except loopback, so local model servers keep working |
| **Verified model-install layer** | resumable, SHA-256/size-verified installs (`src/libuilogic/Models`), 14 ASR/aligner manifest entries, and pinned archive checks for CrispASR/CrispEmbed/Qwen3; universal legacy migration remains open |
| **Hardened CI** | least-privilege permissions, all actions pinned to commit SHAs, SBOM, `SHA256SUMS`, build-provenance attestation |
| **Security workflows** | CodeQL (security-extended) on PRs and weekly; dependency review fails on high severity; Dependabot |
| **Licensing** | `COPYRIGHT.md`, `THIRD-PARTY-NOTICES.md`, `MODEL-LICENSES.md` — including the non-commercial model flags |

The audit that backs those claims, including what could **not** be verified on this machine, is in
[`AUDIT/`](AUDIT/): architecture, dependency and security audits, feature matrix, performance
baseline, platform compatibility, and the [current engineering status](AUDIT/IMPLEMENTATION_STATUS.md) with run-specific evidence.

### Actual Arabic UI captures

Rendered by the real Avalonia views and downloaded from GitHub Actions artifact
`validation-screenshots` (run `48469193361`):

<img src="docs/screenshots/arabic-main.png" alt="Subtitle Edit main window in Arabic, right to left" width="49%">
<img src="docs/screenshots/arabic-speech-to-text.png" alt="Speech-to-text window in Arabic, right to left" width="49%">

---

## 🤖 AI, locally

Local AI engines can run without a network; optional cloud engines require explicitly disabling offline
mode:

- **Speech to text** — whisper.cpp, faster-whisper, Crisp ASR (including an Arabic-specific
  Cohere-transcribe checkpoint), Qwen3-ASR, and more. 30 engine identifiers in total.
- **Translation** — 27 engines, of which llama.cpp, Ollama, LM Studio, NLLB server, Crisp MADLAD and
  LibreTranslate are local or self-hostable.
- **OCR** — Tesseract, PaddleOCR, CrispEmbed, llama.cpp vision, Ollama vision.
- **Text to speech** — Piper, Chatterbox, Qwen3-TTS and others.

Model licences differ, and some strong Arabic models are **non-commercial**. Read
[`MODEL-LICENSES.md`](MODEL-LICENSES.md) before picking one for a commercial product. A limited
30-clip Arabic CPU comparison is documented below; broader model quality, English/dialect and GPU
claims remain unmeasured, so no universal "best Arabic model" claim is made.

When offline mode is on, a cloud engine fails immediately with a message naming the blocked host
instead of hanging on a timeout. Turn it off in **Options → Settings → General** when you do want to
use a cloud provider.

### Reproducible ASR evaluation

`tools/asr-eval` computes strict and normalized WER/CER, timestamp error and DER from existing reference/hypothesis JSON, using only Python's standard library. The scoring suite and golden fixture run in GitHub Actions. A verified CPU run also compared Rumble-2-Flash Q8_0 and Qwen3-ASR 0.6B Q4_K on the same first 30 FLEURS `ar_eg` clips: Rumble measured 14.1156% normalized WER versus 19.8980%, with lower process-per-clip RTF. This is one dataset subset, not a universal model ranking, English/dialect coverage or a GPU claim. Raw hypotheses and runtime evidence are in [`AUDIT/ASR_BENCHMARKS.md`](AUDIT/ASR_BENCHMARKS.md).

---

## 🌐 Documentation & FAQ
https://subtitleedit.github.io/subtitleedit/

---

## 🚀 Automated builds and releases
This derivative has **not published a release yet**. Follow validation runs and downloadable CI
artifacts in [GitHub Actions](https://github.com/zeiad6/subtitleedit/actions). Upstream releases are
available separately at [SubtitleEdit/subtitleedit releases](https://github.com/SubtitleEdit/subtitleedit/releases);
they are not releases of this derivative.

---

## 💻 System Requirements

### Windows
- Minimum: Windows 10 version 22H2 (build 19045) or newer, fully updated. Older Windows 10 builds (2004/20H2/21H1/21H2) are end-of-life and may fail to start with a .NET runtime error (`0x80131506`).

### macOS

- **Minimum macOS version**: 13 (Ventura) or newer on Apple Silicon (arm64), 12 (Monterey) or newer on Intel (x64). The bundled Apple Silicon ffmpeg needs macOS 13.
- **Recommended**: macOS 14 (Sonoma) or newer - the oldest macOS that .NET 10 is supported on. Subtitle Edit still starts on older versions, but that combination is not one the .NET runtime is tested against.
- The `.dmg` is self-contained: `libmpv` and `ffmpeg` are bundled inside `Subtitle Edit.app`, so no MacPorts or Homebrew install is required.

#### Installing Subtitle Edit on macOS

As of **v5.2.0**, the `.dmg` is signed with an Apple Developer ID and notarized by Apple, so it opens normally — no Terminal quarantine-removal step is needed:

1. **Download** and **double-click** the `.dmg` file to mount it.
2. In the window that appears, **drag `Subtitle Edit.app` into your `Applications` folder**.
3. Open **Subtitle Edit** from Applications (or Launchpad).

### Linux

#### Flatpak (any distribution)

A Flatpak package is available from the [Releases](https://github.com/SubtitleEdit/subtitleedit/releases) page. It bundles all required dependencies (mpv, ffmpeg) — no separate installation needed.

```bash
flatpak install SubtitleEdit-linux-x64.flatpak
flatpak run dk.nikse.subtitleedit
```

#### Native builds (`.tar.gz`)

Requires mpv and ffmpeg (ffmpeg is normally already installed) to enable video functionality.

##### Debian/Ubuntu
```bash
sudo apt update && sudo apt install -y mpv libmpv-dev ffmpeg
```

##### Arch
```bash
sudo pacman -S mpv ffmpeg
```

##### Fedora
```bash
sudo dnf install mpv-libs ffmpeg-free
```
(or `ffmpeg` from [RPM Fusion](https://rpmfusion.org/))

##### openSUSE
```bash
sudo zypper install mpv ffmpeg
```

> ⚙️ Note: The provided builds are self-contained and do not require a separate .NET installation.

---

## 🔒 Privacy

**Subtitle Edit** is an offline, open-source application.  
It does **not** collect, store, transmit, or analyze the content of your subtitle files, media files, or any associated metadata — not for analytics, not for model training, and not for any other secondary purpose, now or in the future.

All core features, including editing, converting, video playback, and **local auto-backup**, run entirely on your device.

If you choose to use optional third-party online services within Subtitle Edit (such as translation, speech-to-text, text-to-speech, OCR, or dictionary/lookups), only the minimal data required to perform that specific request is sent directly to the selected provider. Any such data transfer is governed by the provider’s own privacy policy, and Subtitle Edit does not retain or forward this data in any way.

Subtitle Edit aims to give you full control over your files — your data stays yours.

**This fork enforces that, rather than promising it.** Offline mode is on by default and is applied
in the single HTTP handler factory that every download, translation, update and OCR client goes
through, plus explicit checks where a legacy path bypasses handlers. A blocked request raises an
error naming the host; it does not silently succeed later. Loopback addresses stay reachable so a
local llama.cpp/Ollama/LM Studio server keeps working.

---

## 🛠 Building from source

Requires the .NET 10 SDK. On Linux you also need `mpv`/`libmpv` and `ffmpeg` at runtime for video
features; the published builds bundle them.

```bash
git clone https://github.com/zeiad6/subtitleedit.git
cd subtitleedit

dotnet restore SubtitleEdit.sln
dotnet build   SubtitleEdit.sln -c Release

# UI
dotnet src/ui/bin/Release/net10.0/SubtitleEdit.dll

# command-line converter
dotnet src/seconv/bin/Release/net10.0/seconv.dll --help
```

```bash
# tests (xunit v3 — run the built assemblies, or `dotnet test` on a supported SDK)
dotnet tests/libse/bin/Release/net10.0/LibSETests.dll
dotnet tests/libuilogic/bin/Release/net10.0/LibUiLogicTests.dll
dotnet tests/UI/bin/Release/net10.0/UITests.dll
```

Note for this host only: inside the Android/PRoot environment used for the audit the UI starts only
with `GALLIUM_DRIVER=softpipe`; the default Mesa llvmpipe path dies with SIGILL in its JIT
(`AUDIT/PLATFORM_COMPATIBILITY.md` §4). That is a host limitation, not an application defect. With
softpipe the real window appeared in 10–14 s and the Arabic, right-to-left UI rendered; `seconv`
needs no workaround and was benchmarked at 50,000 cues in 0.72 s. The `UITests` assembly does not
complete as one process on this host either (native abort, not a failed assertion), so the audit ran
it one namespace per process — the measured table is in `AUDIT/PLATFORM_COMPATIBILITY.md` §5.

### Repository layout

```
src/libse/        core: formats, time codes, text handling, settings      (net10.0 + netstandard2.1)
src/libuilogic/   AI logic, HTTP, model management, dialogs' logic        (net10.0)
src/ui/           Avalonia desktop app                                    (net10.0)
src/seconv/       command-line batch converter                            (net10.0)
tests/            libse, libuilogic, seconv and UI tests                   (net10.0)
AUDIT/            measured audit and status documents
docs/             user documentation (English; Arabic under docs/ar)
installer/        Windows Inno Setup + macOS bundle
```

---

## 📄 Licence

Subtitle Edit is **MIT** — see [`LICENSE`](LICENSE) and [`COPYRIGHT.md`](COPYRIGHT.md).

Released packages bundle third-party binaries that are **not** MIT: the bundled `ffmpeg` and
`libmpv` builds are GPLv2. Those are aggregated with, not linked into, the MIT application, and they
carry their own notices and source obligations — see [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
Model weights are downloaded by the user and are covered by [`MODEL-LICENSES.md`](MODEL-LICENSES.md).

The name "Subtitle Edit" and the upstream logo belong to the upstream project. This derivative is
not endorsed by it.

---

## ❤️ Support the Project
If you’d like to support the continued development of Subtitle Edit, please consider donating:

- [GitHub Sponsors](https://github.com/sponsors/niksedk)
- [Donate via PayPal](https://www.paypal.com/donate/?hosted_button_id=4XEHVLANCQBCU)

---
