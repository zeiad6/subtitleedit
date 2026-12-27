# Changelog

All notable changes to this tree. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and the project uses the upstream version numbering.

This file records the changes made in this derivative. Upstream's own history lives in
[`Changelog.txt`](Changelog.txt) and [`change-log.txt`](change-log.txt) and is not duplicated here.

## [Unreleased] — based on upstream v5.5.0-beta21

### Added

- **Offline mode**, on by default (`GeneralSettings.OfflineMode`). Every HTTP client created through
  `HttpClientFactoryWithProxy`, every DI-registered download/translate/update client, `LegacyDownloader`
  and `seconv`'s Ollama OCR engine now refuse a non-loopback request before the socket opens, with an
  `OfflineModeException` naming the host. Only actual loopback destinations (`127.0.0.0/8`, `::1`,
  `localhost`) stay reachable so local model servers keep working; wildcard bind addresses such as
  `0.0.0.0` and `[::]` are not exempt. UI toggle in **Options → Settings → General**.
- **Model management layer** (`src/libuilogic/Models`): `ModelManifest` / `ModelManifestEntry`
  validation (id charset, path containment, mandatory 64-hex SHA-256, https-only with loopback
  exception, duplicate ids rejected, non-commercial licence flag) and `ModelStore` with resumable
  `download.part`, `Range` requests, restart on a `200` answer, SHA-256 verification before the file
  becomes usable, atomic rename, `model.json` metadata, verify/delete/disk-usage.
- **Arabic ASR model manifest**: 14 Arabic/multilingual speech and forced-alignment downloads now
  carry publisher-sourced SHA-256, exact byte size and Apache-2.0 metadata in
  `src/libuilogic/Models/ArabicSpeechModels.json`. `WhisperDownloadService` verifies these files
  before the temporary download can be promoted, without changing unlisted legacy download paths.
- **Arabic UI completed**: the 133 missing strings were translated and inserted into
  `src/ui/Assets/Languages/Arabic.json`. Arabic now covers 5,450 / 5,450 leaf keys with 0 placeholder
  mismatches.
- **Arabic translation gate** (`tests/UI/Features/Options/Language/ArabicTranslationCoverageTests.cs`):
  3 tests that fail the build when a key is added to `English.json` and not to Arabic, when a `{0}`
  placeholder differs, or when the version field is stale.
- **Tests**: expanded offline/model coverage, `seconv` host-cancellation regression tests, an
  opt-in Arabic STT screenshot case, and end-to-end `seconv` benchmarks for same-runner A/B runs.
- **Cross-platform validation workflow** (`.github/workflows/validation.yml`): build/package and
  runtime smoke legs for Linux x64/ARM64, Windows x64 and macOS ARM64, build-only Windows ARM64
  and macOS x64, real Arabic screenshots, SHA256SUMS and SBOM. Runtime and build-only results are
  reported separately.
- **Security workflow** (`.github/workflows/security.yml`): CodeQL `csharp` with
  `security-extended` on PRs and weekly, plus dependency review failing on high severity.
- **Dependabot** (`.github/dependabot.yml`): grouped patch updates for NuGet and GitHub Actions.
- **Workflow lint** in `security.yml`: `actionlint` 1.7.7 (pinned by tag and image digest) on every
  push and PR. Running it locally found three contradictory `required`/`default` inputs in
  `build-seconv.yml`, now fixed — the only caller passes them anyway, so behaviour is unchanged.
- **Release integrity** in `build-ui.yml`: CycloneDX SBOM (`anchore/sbom-action`), `SHA256SUMS`, and
  `attest-build-provenance` with `id-token`/`attestations: write`; SBOM and checksums are attached to
  the release.
- **Community files**: `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, pull-request template,
  issue templates.
- **Documentation**: `COPYRIGHT.md`, `THIRD-PARTY-NOTICES.md`, `MODEL-LICENSES.md`, `AGENTS.md`,
  `AUDIT/*` (architecture, dependency audit, security audit, feature matrix, performance baseline,
  platform compatibility, implementation plan), Arabic docs under `docs/ar/`.

### Changed

- All eight GitHub workflows now declare least-privilege top-level `permissions:`, and every
  third-party action is pinned to a commit SHA with a `# vN` comment (including `flatpak-builder`).
- `English.json` / `Arabic.json` gained the `general.offlineMode` key; `LanguageGeneral` gained the
  matching property with an English default.

### Fixed

- `Arabic.json` had 133 untranslated keys and several `{0}` placeholder mismatches; both are now zero
  and enforced by a test.
- `LegacyDownloader` bypassed `HttpClient` handlers, so an offline gate placed only in the handler
  chain would have leaked. It now checks explicitly.
- Two clients still bypassed the gate with a bare `new HttpClient()`: the UI llama.cpp OCR engine
  (`LlamaCppOcr`, whose server URL is a user setting and can be remote) and `seconv`'s
  `LlamaCppOcrEngine` (`--ocr-url` accepts a remote host). Both now use
  `OfflineModeHttpClientHandler`; `CrispEmbedOcr` was loopback-only but is guarded for the same
  reason.
- The offline toggle would not have compiled into the UI: `Se.Settings.General` (`SeGeneral`) and
  libse's `Configuration.Settings.General` are different objects. The value now lives in the UI
  settings JSON, is mirrored onto libse in the documented `Se.UpdateLibSeSettings` bridge, and is
  applied again on save so a change takes effect without restart. libse's default stays `true`, so a
  missed mirror fails closed.
- `ConvertCommand.ExecuteAsync` accepted but ignored its `CancellationToken`; host cancellation now
  reaches the same run source and safe stop points as Ctrl+C, with overwrite/temp-file regression
  coverage.
- The Ollama model picker and ProPainter downloader bypassed offline mode with bare `HttpClient`
  instances. They now use the guarded factory; llama.cpp's loopback health client follows the same
  construction rule.
- `ModelStore.GetState` trusted metadata and byte length without hashing the installed file, so a
  same-size post-install rewrite was accepted. Installed bytes are now verified and repaired on
  mismatch.
- `DownloadHelper` truncated a partial file on every new call and did not check free space before
  writing. Named downloads now resume with Range/restart semantics, fail before body writes when
  the destination cannot fit, and preserve the partial after integrity or space failures.
- Offline redirect body buffering used `GetAwaiter().GetResult()` in two places; it is now awaited
  with the request's cancellation token while preserving the 8 MiB limit and replay behavior.
- The Qwen3 ASR 0.6B F16 URL used a nonexistent `qwen3-asr-0.6b-f16.gguf` filename. It now uses the
  publisher's actual `qwen3-asr-0.6b.gguf` object (HTTP 302 → 200), with its exact digest and size.

### Security

- **Removed the embedded Google Lens API key.** The constant in
  `src/ui/Logic/Ocr/GoogleLens/Constants.cs` was compiled into every build and readable by anyone
  holding one, so it is deleted outright — no fallback value, no replacement constant. The key is
  now the user's own: `SeOcr.GoogleLensApiKey`, empty by default, entered in a password-masked field
  next to the Google Lens language selector and persisted with the rest of the OCR settings.
  `LensCore.SendProtoRequest` resolves that setting and throws a localized, actionable message
  before any request is built, so a missing key can no longer masquerade as a server-side 403. The
  standalone (downloaded) Google Lens engine is untouched, as are all other engines and the selected
  language. Existing users must enter their own key — see the migration note in
  [`SECURITY.md`](SECURITY.md). The previously exposed credential is still reachable in git history;
  it is treated as compromised and **must be rotated by its owner** — rotation is not claimed here.
  Covered by a source scan that keeps a Google API key pattern out of `src`, a settings roundtrip
  test, and a request-construction test proving no request is made and nothing is logged when the
  key is empty (`tests/UI/Features/Ocr/GoogleLensApiKeyTests.cs`).
- Trivy `fs` scan: 0 vulnerabilities, 0 secrets, 0 misconfigurations across 12 manifests.
- NuGet vulnerability audit clean for all 8 projects.
- No telemetry: `Microsoft.ApplicationInsights` appears only in test output, transitively via
  `Microsoft.Testing.Extensions.Telemetry`; it is absent from `SubtitleEdit.deps.json` and from the
  app output.

### Artifact

`SubtitleEdit-Linux-ARM64.tar.gz` — self-contained `dotnet publish -r linux-arm64` of this tree,
60.4 MiB, SHA-256 `907c542cd11775bd1950a4853a4665b5928e2b07f1308b10fe958350f8b895bd`, version-stamped
`5.5.0.21` / `v5.5.0-beta21` the way CI derives it from `Se.cs`. Shipped with a per-file manifest and
a CycloneDX 1.7 SBOM (71 components, 70 licensed: 69 SPDX ids plus one compound expression; the ids
are read from each package's own `.nuspec` by `tools/sbom-enrich-licenses`, and the bundle file
itself stays unlicensed rather than guessed). The
tarball was unpacked and launched here: window in 1.4 s, Arabic right-to-left UI rendered
(`docs/screenshots/arabic-main-tarball.png`).
Release notes: [`docs/release-notes-linux-arm64.md`](docs/release-notes-linux-arm64.md).

`SeConv-Linux-ARM64.tar.gz` — the batch converter, same publish shape, 38.0 MiB, SHA-256
`f6f8b7764b39a7546944c35aa1fe915a46e144ff1fcb4da5c413945fff43186a`, with its own manifest and
SBOM (14 components, 13 licensed). **This one was unpacked and executed here:**
`--version` → `v5.5.0-beta21`, Arabic SRT → ASS/WebVTT with the text intact, 50,000 cues in
0.75 s median.

### Known limitations

- The UI needs `GALLIUM_DRIVER=softpipe` on the Android/PRoot host used for this work. With the
  default Mesa llvmpipe driver it dies with SIGILL, and the faulting instruction decodes as SVE even
  though the kernel advertises no SVE at all (`HWCAP` bit 22 clear, `prctl(PR_SVE_GET_VL)` →
  `EINVAL`, no `sve` in `/proc/cpuinfo`). An A/B that changes only the Gallium driver flips the
  outcome, which places the emitter in llvmpipe's LLVM JIT, not in this code; the two bulk native
  libraries contain no SVE instructions and no .NET JIT switch changes the outcome. See
  `AUDIT/PLATFORM_COMPATIBILITY.md` §4. With `softpipe` the real window appeared after 10–14 s and
  the Arabic, right-to-left UI rendered (`docs/screenshots/arabic-main-x11.png`), in addition to the
  headless renders `arabic-main.png` / `arabic-settings.png`. Input handling and GPU compositing
  remain unverified, and frame time is not measured.
- Windows and macOS artifacts were not built or started here. CI builds them; that run has not
  happened yet.
- Translation model quality was not benchmarked: no model fits in the free RAM and there is no GPU.
  No "best Arabic model" claim is made.
- `ModelStore` is tested but not yet wired into the per-engine downloaders; the old download path is
  still the one the UI uses (`AUDIT/IMPLEMENTATION_PLAN.md` §3.2).

## Upstream baseline

Upstream release notes for v5.5.0-beta21 and earlier: see [`Changelog.txt`](Changelog.txt).
