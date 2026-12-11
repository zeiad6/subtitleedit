# Security Policy

## Supported versions

Security fixes are applied to the current release line only. The version is in
`src/ui/Logic/Config/Se.cs` (`Version`) and appears in the release tag. This derivative has not yet
published a release; the engineering branch and PR #1 are the current review targets.

| Version | Supported |
|---|---|
| Current stable release | Yes |
| Current `-beta` pre-release | Fixes land here first |
| Anything older | No — upgrade first |

## Reporting a vulnerability

**Do not open a public issue, pull request or discussion for a security problem.**

Use GitHub's private reporting form:
<https://github.com/zeiad6/subtitleedit/security/advisories/new>

The form gives you a private thread with the maintainers. If you cannot use it, email the
address in the repository profile and ask for a private channel; do not include exploit
details in that first message.

Please include:

- affected version (or commit) and platform;
- the smallest file or request that reproduces the problem;
- the impact you believe it has (crash, code execution, data disclosure, denial of service);
- whether you want to be credited by name in the advisory.

## What to expect

| Stage | Target |
|---|---|
| Acknowledgement | 3 working days |
| Initial assessment (severity, affected versions) | 10 working days |
| Fix or documented mitigation for critical/high | 30 days |
| Public advisory | after the fix ships, coordinated with you |

We follow coordinated disclosure: we publish a GitHub Security Advisory once a fixed release is
available, and credit the reporter unless asked not to. If a report is declined we explain why.

## Scope

In scope:

- the application in `src/ui`, `src/libse`, `src/libuilogic` and `src/seconv`;
- bundled native binaries we ship (FFmpeg, libmpv, libSkiaSharp, HarfBuzz) — report the
  vulnerable version and the code path that reaches it;
- installer and update behaviour on Windows, macOS, Linux and Flatpak;
- the model-download path: a manifest or download that can install an unverified binary is a
  security bug, not a feature request.

Out of scope:

- vulnerabilities that require an already-compromised machine or a malicious local administrator;
- crashes with no security impact (report those as normal bugs with a sample file);
- reports produced by a scanner with no demonstrated code path;
- third-party online services the app can *optionally* call (Google Translate, OpenAI, etc.) —
  report those to the service;
- social engineering of maintainers.

## Handling untrusted subtitle files

Subtitle files are untrusted input. The parsers in `src/libse` are the largest attack surface
(429 format handlers). If you are fuzzing them, a crash that is reachable from
`Subtitle.Parse` on a file the user opens is in scope even when you cannot show code execution.

## Embedded credentials

The app ships **no vendor API keys**. Every engine that needs one (Google Translate, Mistral, Google
Vision, Google Lens) reads it from the user's own settings, and offline mode blocks non-loopback
requests by default.

One Google Lens API key was historically compiled into
`src/ui/Logic/Ocr/GoogleLens/Constants.cs`. It was reachable by anyone holding a build, so it is now
removed with no fallback, and users enter their own key in the OCR window.

- **The exposed credential must be rotated.** It remains readable in the git history of this
  repository, so it is treated as compromised. Rotation is an action for the credential's owner and
  is **not** claimed here; nothing in this tree should be read as "already rotated".
- This section is the record of the finding. It is not a baseline to suppress it, and no scanner
  rule should be muted to hide the historical occurrence. `.gitleaks.toml` exempts only narrowly
  scoped false positives in public voice IDs, model-filename assertions, synthetic tensor names and
  italic-setting member assignments; it has no exemption for `gcp-api-key` or `Constants.cs`.
- A source scan test (`tests/UI/Features/Ocr/GoogleLensApiKeyTests.cs`) fails the build if a Google
  API key pattern is reintroduced anywhere under `src`, and the engine fails closed before any HTTP
  request when the key is empty.

## Build and release integrity

- Release binaries are built by the `Build and release UI` workflow from a tagged commit.
- The release workflow is configured to ship `SHA256SUMS`, an SPDX SBOM, and — for every release,
  prereleases included — a Sigstore build-provenance attestation (`gh attestation verify <file>
  --repo zeiad6/subtitleedit`). No release has been published by this derivative yet, so these are
  workflow capabilities awaiting end-to-end validation, not evidence about an existing release.
- Workflow actions are pinned to commit SHAs and each workflow declares least-privilege
  `permissions:`.
- Files installed through `ModelStore` are verified against a SHA-256 manifest before publication
  (`src/libuilogic/Models/ModelStore.cs`). Legacy per-engine downloaders are not all wired to that
  store; selected services enforce pinned hashes separately. Full coverage remains open in
  `AUDIT/SECURITY_AUDIT.md`.

If you find a release whose checksum or attestation does not match, treat it as compromised and
report it privately.
