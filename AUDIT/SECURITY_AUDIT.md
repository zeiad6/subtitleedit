# Security Audit

Snapshot `772d63c044f57680aae3cdfb8fa336f1eeba6faf`, host Ubuntu 26.04 arm64 (PRoot),
2026-12-07. Findings are what was actually executed or read in the tree; nothing is inferred from
the README.

## 1. Automated results

| Check | Command | Result |
|---|---|---|
| NuGet advisories (direct + transitive) | `dotnet list SubtitleEdit.sln package --vulnerable --include-transitive` | 0 vulnerable packages in all 8 projects |
| Filesystem scan (vuln + secret + misconfig) | `trivy fs --scanners vuln,secret,misconfig --skip-dirs .git,bin,obj .` | 0 vulnerabilities, 0 secrets, 0 misconfigurations in the scanned inputs (12 dependency manifests/lock files) |
| Telemetry / analytics code | `grep -rli "telemetry\|appinsights\|analytics" --include='*.cs' src` | 0 matches |

Limits: trivy's .NET coverage reads `deps.json`/lock files, not IL. No CodeQL run was possible
offline in this session; a CodeQL workflow is added so the scan runs on every push once the
repository is on GitHub.

## 2. Manual findings

### F1 — Model downloads are trusted on first use (medium)

`src/ui/Features/Video/SpeechToText/DownloadSpeechToTextEngineViewModel.cs` computes SHA-256 after
downloading and writes it to `.installed.sha256`
(`WriteCrispAsrInstalledHash`, `WriteWhisperCppInstalledHash`). The value is used to notice that an
installed engine changed; it is **not** compared with a digest published by the project. A
compromised mirror or a swapped release asset would therefore be installed and recorded as the new
truth.

Positive control in the same tree: `src/ui/Features/Video/RemoveBurnedIn/ProPainterPackage.cs`
does compare against a pinned expected hash and throws `InvalidDataException` on mismatch. The
capability exists; it is simply not applied to the speech engines.

Remediation added in this work: `src/libuilogic/Models/ModelStore.cs` requires a manifest SHA-256,
downloads to `download.part`, verifies the full file, and only then publishes it under its real
name. It also rejects non-HTTPS URLs (loopback excepted) and path-traversal ids. The existing
per-engine download windows still use the old path; wiring them to `ModelStore` is tracked in
IMPLEMENTATION_PLAN.md.

Updated in the same work: a model folder that is, or sits behind, a symbolic link is refused before
anything is written through it (a link in the model root would point the download and the install's
overwrite outside the root the user chose), concurrent installs of the same model are serialised so
two callers cannot interleave bytes into one `download.part`, an installed file whose bytes no
longer match its metadata is not reported installed - the hash is the state, not the file's
existence - and the manifest's stated size is compared against what was downloaded. That last one
closes the case the hash alone cannot see: a correct digest of content the manifest does not
describe still matches, so a manifest error is caught by the size rather than installing silently.
`ModelStoreTests` covers all five; the class is 25 tests, green.

Still outstanding in F1, narrowed to what is actually left: 43 download services exist in
`src/ui/Logic/Download` and 5 now verify (ffmpeg, libmpv, libVLC, Piper, WhisperX via
`WhisperDownloadService`). The remaining engines do not enforce a digest because no SHA-256 is
on record for their download URLs - the check itself is a one-line
`DownloadHashManager.VerifyDownloadAsync` call per service plus a `KnownHashes` entry, and
`PinnedDownloadHashTests` requires both the hash and the URL it was recorded for, so a URL bump
with a stale hash fails the build instead of failing every user's download. The `ModelStore`
wiring remains documented in IMPLEMENTATION_PLAN.md §3.2 and is unchanged.

### F2 — Downloads cannot resume (availability, low/medium)

`HttpClientDownloader.DownloadAsync` and `LegacyDownloader.DownloadAsync` always start at byte 0.
A dropped connection on a multi-GB model restarts the transfer. `ModelStore` implements HTTP range
resume and falls back to a clean restart when a server ignores `Range`.

### F3 — Archive extraction is hardened (verified, no action)

`src/ui/Logic/Compression/ZipUnpacker.cs`:
- resolves every entry against the extraction root and rejects `..`, rooted paths and escapes
  (lines 62–74);
- for `.tar.gz`, validates symlink **targets** as well, and refuses absolute or escaping links
  (lines 179–196) — the classic symlink-then-write escape;
- `DownloadVoicePacksViewModel.InstallPack` flattens entries with `Path.GetFileName`, so it cannot
  traverse either.

No zip-slip finding.

### F4 — CI authorisation is broader than needed (medium, fixed here)

Before this work: 7 workflows, only `deploy-docs.yml` declared `permissions:`. Actions were pinned
to mutable major tags (`actions/checkout@v5`), so a compromised action tag would execute with the
default `GITHUB_TOKEN` scope. There was no CodeQL, dependency review, SBOM or artifact attestation.

Changes applied:
- `.github/workflows/tests.yml`, `build-flatpak.yml`, `build-seconv.yml`, `publish-nuget.yml`,
  `stale.yml`, `deploy-docs.yml`, `build-ui.yml`: explicit least-privilege `permissions:` blocks;
  release jobs get `contents: write` (and `id-token`/`attestations` only where signing/SBOM needs
  them) instead of the whole workflow.
- All third-party actions pinned to commit SHAs with the human-readable tag kept in a comment.
- New security workflow (CodeQL, dependency review, SBOM, SHA-256 sums) and Dependabot config.
- `SECURITY.md` with a private disclosure route and supported-version statement.

### F5 — Licence obligations are part of the security review (high, informational)

The macOS DMG and Windows installer ship **GPLv2 FFmpeg / libmpv** binaries (see
DEPENDENCY_AUDIT.md). This is not a vulnerability, but redistributing a fork without the GPL
notices and source offer is a legal defect that blocks release. `THIRD-PARTY-NOTICES.md` records
it; the release checklist requires the notices to be present in every artifact.

### F6 — Secrets

No credential, key or token is stored in the tree; trivy found none. The repository does not use
GitHub secrets beyond the default token. Workflows that publish must use `GITHUB_TOKEN` or OIDC,
never a long-lived PAT.

### F7 — Egress control was per-call, not enforced (high, fixed here)

Before this work the product had no single choke point for outbound traffic. Any engine, downloader
or OCR client could construct its own `HttpClient` and reach the network; nothing in the code base
could answer the question "does this build send my file anywhere?" without reading 27 translators
and 30 STT engines. For an "offline" product that is the central security property, and it was
missing.

Control now in place:

- `src/libuilogic/Http/OfflineMode.cs` — `IsLoopback` (127.0.0.0/8, `::1`, `localhost`; `0.0.0.0`
  and `[::]` are **not** loopback — they are the "listen on every interface" bind addresses, and a
  socket opened to one is routed to the machine's external interface), `ThrowIfBlocked` (fail-closed
  on a null URI), `OfflineModeException` naming the host, and `OfflineModeHttpClientHandler`, which
  checks the destination *before* `base.SendAsync` **and follows redirects itself, checking every
  hop** — the one way a request used to reach a host the first check never saw.
- `HttpClientFactoryWithProxy.CreateHandler()` returns that handler, so every DI-registered client
  (`AddHttpClientWithProxy`: downloads, updates, translation, STT model fetches), `LensCore` and the
  UI `OllamaOcr` inherit the gate without touching their code.
- `LegacyDownloader` checks explicitly, because `WebRequest` never passes through a handler.
- `seconv`'s `OllamaOcrEngine` and `LlamaCppOcrEngine` are guarded too, because `--ollama-url` and
  `--ocr-url` accept a remote host.

Two paths were found **unguarded during the review and fixed**:

| Path | Why it mattered |
|---|---|
| `src/ui/Features/Ocr/Engines/LlamaCppOcr.cs` | the llama-server URL is a user setting and may be remote; it used a bare `new HttpClient()` |
| `src/seconv/Core/LlamaCppOcrEngine.cs` | `--ocr-url` accepts a remote host, same bare client |

`CrispEmbedOcr` was loopback-only (hard-coded `127.0.0.1`) but is guarded as well, so a future host
setting cannot quietly reopen the hole.

Residual risk: the guarantee is enforced in application code, not by the OS. Code that is not part
of this process (a browser, a script, a plugin launching its own binary) is outside it. `AGENTS.md`
§2 makes a bare `new HttpClient()` in product code a review defect so the choke point does not erode.

### F8 — Workflow files were never linted (low, fixed here)

All eight workflows were edited in this branch, and none of them can be run on this host, so a typo
in a `permissions:` block or a broken expression would only surface on the first push — the most
expensive place to find it. `actionlint` 1.7.7 was run locally against the tree:

- **3 findings**, all pre-existing in `build-seconv.yml`: three `workflow_call` inputs were declared
  `required: true` *and* given a `default`, which makes the default dead. The only caller
  (`build-ui.yml` → `call-seconv`) passes all three, so removing `required` keeps today's behaviour
  and restores the intent of the defaults.
- **0 findings** afterwards, including shellcheck over every `run:` block and expression checking
  over every `if:`.

`security.yml` now runs the same linter on every push and pull request, pinned by tag **and** image
digest, so the next workflow edit is checked before it reaches a release.

## 3. Threat model summary

| Asset | Threat | Control |
|---|---|---|
| User subtitle/audio files | uploaded to a cloud service without consent | offline mode on by default at the single HTTP choke point (F7); all local engines run in-process; no telemetry |
| Model binaries | substituted malicious weights/binary | SHA-256 manifest + verified install (`ModelStore`); existing per-engine path still TOFU (F1) |
| Archives (plugins, voice packs, llama.cpp) | zip-slip / symlink escape | `ZipUnpacker` containment (F3) |
| Build pipeline | action tag hijack, over-scoped token | SHA pinning + least-privilege permissions + CodeQL/dependency review |
| Release artifacts | silent tampering | SHA256SUMS + SBOM + attestations in the release workflow |

## 4. Residual risks / not verified here

- Native libraries (FFmpeg, libmpv, libSkiaSharp) are not covered by NuGet advisories; their CVEs
  must be tracked through the distro or the bundled build's upstream.
- The Windows installer and macOS bundle were not built or executed on this host, so their
  signature/notarisation state is unverified.
- No dynamic analysis (fuzzing) of the 429 subtitle parsers was performed; this is the largest
  untested attack surface for malformed input.

## 5. Acceptance status

| Gate | Status |
|---|---|
| No unresolved critical/high vulnerability in managed dependencies | pass (0 advisories) |
| No committed secrets | pass |
| Least-privilege CI | pass (workflows updated) |
| Workflow files lint on every push | pass (`actionlint` 1.7.7, 0 findings; job added to `security.yml`) |
| Offline mode blocks outbound traffic by default | pass (`OfflineModeTests`, 14; one choke point, every redirect hop gated) |
| Model integrity verification available | pass (`ModelStore`, 25 tests: resume, hash mismatch, declared-size mismatch, tampered file, symlink refusal, concurrent install) |
| Model integrity applied to every existing downloader | **partial** — 5 of 43 services verify a digest (ffmpeg, libmpv, libVLC, Piper, WhisperX); the rest have no recorded hash to enforce |
| Windows/macOS runtime security verification | **not possible on this host** |
