# AGENTS.md

Instructions for any AI agent working in this repository. Read this before editing. The product is
a working subtitle editor; the job of an agent here is to make **small, verified** changes, not to
rewrite it.

## 1. Build and test

```bash
export DOTNET_ROOT=/root/.dotnet PATH="$HOME/.dotnet:$PATH"   # this host only

dotnet restore SubtitleEdit.sln
dotnet build   SubtitleEdit.sln -c Release
```

On this aarch64 host `dotnet test` fails with *"Could not find 'dotnet' host for the 'ARM64'
architecture"*. Run the built xunit v3 assemblies directly:

```bash
dotnet tests/libse/bin/Release/net10.0/LibSETests.dll
dotnet tests/libuilogic/bin/Release/net10.0/LibUiLogicTests.dll
dotnet tests/UI/bin/Release/net10.0/UITests.dll
dotnet tests/UI/bin/Release/net10.0/UITests.dll -class UITests.Features.Options.Language.ArabicTranslationCoverageTests
dotnet src/seconv/bin/Release/net10.0/seconv.dll --help
```

The UI starts on this host only with `GALLIUM_DRIVER=softpipe`; the default Mesa llvmpipe path dies
with SIGILL inside its JIT (`AUDIT/PLATFORM_COMPATIBILITY.md` §4). Do not spend time "fixing" the
llvmpipe fault; verify UI logic through tests, or run the app with that variable set. Run `UITests`
one namespace at a time here: the aggregate process aborts in native code, with no failing assertion
to chase (`AUDIT/PLATFORM_COMPATIBILITY.md` §5).

## 2. Invariants — do not break these

1. **Offline mode stays on by default.** `GeneralSettings.OfflineMode` defaults to `true`, and every
   new `HttpClient` must be created through `HttpClientFactoryWithProxy.CreateHandler()` (or
   `new HttpClient(new OfflineModeHttpClientHandler())` when there is no factory). A bare
   `new HttpClient()` in product code is a bug: it bypasses the gate.
2. **Loopback must keep working.** Local model servers (llama.cpp, Ollama, LM Studio, a local NLLB
   server) are reached on 127.0.0.1/::1. Do not widen or narrow that exemption casually.
3. **Arabic must stay complete.** If you add a key to `src/ui/Assets/Languages/English.json`, add it
   to `Arabic.json` in the same commit. The gate test fails otherwise; that is the point.
4. **No telemetry, ever.** No analytics SDK, no crash reporting that uploads, no "anonymous usage"
   ping. Test-only transitive packages do not count, but they must not leak into the app output.
5. **No model quality claims without a benchmark.** The hardware cannot run the models
   (`AUDIT/PERFORMANCE_BASELINE.md`). Say "not measured" rather than guessing.
6. **Preserve upstream behaviour.** Changes are additive or a single gate. Do not reformat, rename
   or "clean up" files you touch for an unrelated reason.
7. **Never publish.** Do not create repositories, change visibility, push to a non-project remote,
   publish packages, or upload artifacts. Publication is a human decision
   (`AUDIT/IMPLEMENTATION_PLAN.md` §5).

## 3. Where things are

| Path | What it owns |
|---|---|
| `src/libse/` | formats (429), time codes, text, `Settings/*` |
| `src/libuilogic/` | AI engines, HTTP, `Models/`, `Http/OfflineMode.cs` |
| `src/ui/` | Avalonia app; `Features/Options/Settings` holds the settings page; `Assets/Languages/*.json` holds UI strings |
| `src/seconv/` | CLI converter |
| `tests/` | xunit v3; `tests/UI` holds the Arabic gate |
| `AUDIT/` | measured status; update it when a claim changes |
| `docs/` | user docs; Arabic under `docs/ar/` |

## 4. Ownership (workstreams)

Four workstreams were used for this project. When a task spans two, the owner of the file listed
first decides; the other reviews.

| Workstream | Owns | Must not touch |
|---|---|---|
| **A — Core & platform** | `src/libse/`, `src/seconv/`, `installer/`, platform/runtime issues | UI strings, CI |
| **B — UI & Arabic** | `src/ui/`, `Assets/Languages/*`, `docs/ar/` | engine logic, workflow files |
| **C — AI & models** | `src/libuilogic/AutoTranslate`, `AudioToText`, `Ocr`, `Models/` | settings UI layout, release YAML |
| **D — Security, CI & release** | `.github/`, `SECURITY.md`, `THIRD-PARTY-NOTICES.md`, `MODEL-LICENSES.md`, `AUDIT/SECURITY_AUDIT.md` | feature code |

Cross-cutting files and their single owner:

| File | Owner |
|---|---|
| `src/libuilogic/Http/OfflineMode.cs` | D (security), reviewed by C |
| `src/libse/Settings/GeneralSettings.cs` | A |
| `src/ui/Assets/Languages/English.json` | B |
| `.github/workflows/*` | D |
| `README.md`, `CHANGELOG.md` | A |

## 5. Error memory

Before touching a build or toolchain problem, query the shared error database:

```bash
sqlite3 "$HOME/.local/share/opencode/errors.db" \
  "SELECT fix, prevention FROM errors WHERE signature LIKE '%<keyword>%' LIMIT 3;"
```

After fixing a build/test error, insert the **root cause** (not the symptom), a literal fix, and a
rule that prevents recurrence. Use named columns, never positional `INSERT INTO errors VALUES(...)`.

Known entries for this repository: ARM64 `dotnet test` host error, Avalonia `XOpenDisplay failed`
(no display), llvmpipe SIGILL under PRoot (`GALLIUM_DRIVER=softpipe` works), `Arabic.json`
BOM/indent handling.

## 6. Pull-request checklist

- [ ] `dotnet build SubtitleEdit.sln -c Release` — 0 errors
- [ ] affected test assemblies run green (or the failure is proven pre-existing)
- [ ] Arabic gate green if any UI string changed
- [ ] offline gate intact if any HTTP path was touched (`OfflineModeTests`)
- [ ] no new bare `new HttpClient()` in product code
- [ ] workflows lint clean if `.github/workflows/` changed (`actionlint`; CI runs it too)
- [ ] `AUDIT/` updated if a measured claim changed
- [ ] licence implications checked if a dependency or model was added (`THIRD-PARTY-NOTICES.md`,
      `MODEL-LICENSES.md`)
- [ ] no secrets, no credentials, no tokens in the diff
