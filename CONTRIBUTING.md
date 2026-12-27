# Contributing

Thanks for helping. This file describes how to get a change accepted — build, test, scope, and the
rules the CI enforces.

## Before you start

- **Bugs and features:** open an issue first for anything larger than a typo or a one-line fix.
  A short "here is the problem and the approach" saves a rejected pull request.
- **Security problems:** never in a public issue. See [SECURITY.md](SECURITY.md).
- **Translations:** the language files live in `src/ui/Assets/Languages/*.json`. Adding a key to
  `English.json` requires adding it to every other language file or the UI test fails. If you only
  speak one language, add your own and leave the rest to fall back to English markers — but keep
  the file valid JSON and keep placeholders intact.

## Requirements

| Tool | Version |
|---|---|
| .NET SDK | 10.0.x (see `global.json` when present) |
| Git | any current version |
| Windows | Visual Studio 2022+ or the SDK alone; Inno Setup 6 for the installer |
| Linux | the SDK plus `libfontconfig1`, `libice6`, `libsm6` for running the UI |
| macOS | the SDK; Xcode command-line tools for the bundle |

## Build and test

```bash
dotnet restore SubtitleEdit.sln
dotnet build   SubtitleEdit.sln -c Release
dotnet test    tests/libse/LibSETests.csproj -c Release
dotnet test    tests/libuilogic/LibUiLogicTests.csproj -c Release
dotnet test    tests/UI/UITests.csproj -c Release
```

Run the narrowest test project that covers your change while iterating; run all four before you
push. The CI (`tests.yml`) shards `UITests` across three jobs, so a green local run and a green CI
run should agree.

`dotnet test` on some ARM64 Linux hosts cannot resolve the SDK host; if you hit
`Could not find 'dotnet' host for the 'ARM64' architecture`, run the built test assembly directly:

```bash
dotnet tests/libse/bin/Release/net10.0/LibSETests.dll
```

## What CI will check

| Check | Workflow | Fails when |
|---|---|---|
| Build + unit tests (4 projects, 3 UI shards) | `tests.yml` | any test fails |
| CodeQL (security-extended) | `security.yml` | a new high-severity finding appears |
| Dependency review | `security.yml` | a pull request adds a dependency with a high advisory |
| Language-file parity | `tests.yml` (`UITests`) | a key is missing, a `{0}` placeholder differs, or a `version` field is stale |
| Flatpak manifest freshness | `build-ui.yml` | `nuget-sources.json` no longer matches the project files |

## Code rules

1. **Keep the diff small.** Fix the reported problem; do not reformat the file or rename unrelated
   members. A reviewer should be able to see the behaviour change in the diff.
2. **Match the surrounding style.** The codebase uses 4-space indentation, `_camelCase` private
   fields, braces on their own line, and `var` where the type is obvious.
3. **No new dependency without a reason.** A new NuGet package needs a licence compatible with MIT
   and a note in `AUDIT/DEPENDENCY_AUDIT.md`. Native binaries need their licence recorded in
   `THIRD-PARTY-NOTICES.md`.
4. **No telemetry, no silent network calls.** Anything that uploads user content must be opt-in,
   named in the UI, and documented. This is a hard rule, not a preference.
5. **Verify what you download.** New download paths must go through
   `src/libuilogic/Models/ModelStore.cs` (manifest SHA-256, resumable, atomic publish) rather than
   writing a stream straight to its final path.
6. **Comment the why.** The project does not want comments that restate the code, but a non-obvious
   workaround, a protocol quirk, or a compatibility constraint should say why it exists.
7. **Tests for behaviour changes.** A parser fix needs a test with the malformed sample; a UI logic
   fix needs a test in `tests/libuilogic`; a language change needs the coverage gate to stay green.

## Commits and pull requests

- One logical change per pull request. Split refactors out.
- Write the commit subject in the imperative: `Fix SRT parser dropping cue 0`, not `fixed bug`.
- In the pull request body say **what was broken, what changed, and how you verified it**. Paste the
  failing test output before the fix and the passing output after, when relevant.
- Link the issue (`Fixes #123`).
- Do not commit build output (`bin/`, `obj/`), local configuration, or large binary samples. Sample
  subtitle files belong in `tests/` only when a test needs them, and they should be tiny.

## Licence

By contributing you agree that your contribution is licensed under the MIT licence in
[LICENSE](LICENSE), and that you have the right to submit it. Do not paste code from a project with
an incompatible licence; if you port an algorithm, say where it came from in the pull request.

## Code of conduct

Participation is covered by [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).
