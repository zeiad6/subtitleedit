# Copyright

## Upstream work

Subtitle Edit is Copyright (c) 2026 Nikolaj Olsson and contributors, and is distributed under the
MIT License. The full licence text is in [`LICENSE`](LICENSE).

```
MIT License

Copyright (c) 2026 Nikolaj Olsson

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## This repository

This repository is a **derivative work** of the upstream project. The MIT grant above covers the
upstream code and, because the derivative is distributed under the same MIT terms, the modifications
listed below as well. No file in this repository is relicensed.

Modifications present in this tree:

| Area | Files | Nature |
|---|---|---|
| Arabic UI translation | `src/ui/Assets/Languages/Arabic.json` | 133 missing strings added, placeholders aligned; no upstream string removed |
| Offline mode | `src/libse/Settings/GeneralSettings.cs`, `src/libuilogic/Http/OfflineMode.cs`, `HttpClientFactoryWithProxy.cs`, `LegacyDownloader.cs`, `src/seconv/Core/OllamaOcrEngine.cs` | new gate, default on |
| Settings UI | `src/ui/Features/Options/Settings/SettingsViewModel.cs`, `SettingsPage.cs`, `src/ui/Logic/Config/Language/LanguageGeneral.cs`, `English.json` | one checkbox and its string |
| Model management | `src/libuilogic/Models/*` | new, no upstream file touched |
| Tests | `tests/UI/Features/Options/Language/*`, `tests/libuilogic/Http/*`, `tests/libuilogic/Models/*` | new |
| CI | `.github/workflows/*`, `.github/dependabot.yml` | permissions, SHA pins, SBOM, checksums, provenance; no job removed |
| Documentation | `AUDIT/*`, `README.md`, `CHANGELOG.md`, `docs/ar/*`, `AGENTS.md`, `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md` | new |

Files added under `src/` carry the same MIT terms as the rest of the tree. Upstream copyright
headers were not removed or altered.

## The name and the marks

"Subtitle Edit" and the upstream logo identify the upstream project. A fork that changes behaviour
should say so plainly and should not imply endorsement by the upstream author. This repository keeps
the upstream name only because it has not been renamed yet; renaming is a separate, deliberate
decision (see `AUDIT/IMPLEMENTATION_PLAN.md` §5) that touches the installer, the application id and
the update channel.

## Bundled third-party binaries

The MIT licence above does **not** cover the third-party binaries that the release bundles or the
models that the app downloads. Those carry their own terms:

- software components: [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)
- downloadable models: [`MODEL-LICENSES.md`](MODEL-LICENSES.md)
