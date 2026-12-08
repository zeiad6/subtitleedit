# `sbom-enrich-licenses`

Adds SPDX licence identifiers to a CycloneDX SBOM that `syft` produced from a .NET
`PublishSingleFile` output.

## Why

`syft`'s `dotnet-deps-binary-cataloger` reads the dependency list out of the single-file
bundle — names and versions — but the bundle carries no `.nuspec`, so every component
comes out without a licence. The information exists locally: NuGet keeps each restored
package's `.nuspec` under `~/.nuget/packages/<id>/<version>/`, and that file is what the
package author published.

The script reads those files; it does not guess. Components with no local package (the
bundle itself, and the `SubtitleEdit`/`/SubtitleEdit` file entry) stay unlicensed rather than being
assigned a licence nobody wrote down.

## Usage

```bash
syft dir:publish-linux-arm64 -o cyclonedx-json=sbom.cdx.json -q
python3 tools/sbom-enrich-licenses/enrich_cyclonedx_licenses.py sbom.cdx.json
```

Options: `--nuget-root DIR` (default `~/.nuget/packages`), `--app-name NAME`
(default `SubtitleEdit`; `seconv` is always treated as the repository's own MIT code).

## What it maps

| Source | Result |
|---|---|
| `<license type="expression">MIT</license>` | `{"license": {"id": "MIT"}}` |
| `<license type="file">LICENSE.txt</license>`, MIT text | `MIT` |
| Hunspell's `license.txt` (`MPL 1.1/GPL 2.0/LGPL 2.1`) | `{"expression": "MPL-1.1 OR GPL-2.0-only OR LGPL-2.1-only"}` |
| The application component | `MIT`, from the repository `LICENSE` |
| No local `.nuspec` and no licence file | left unlicensed, printed as `no licence source` |

The repository's own licence inventory, with the reasoning per package, is
`AUDIT/DEPENDENCY_AUDIT.md`; this script only copies what the package declared.

## Not wired into CI yet

`.github/workflows/build-ui.yml` still produces its SBOM with
`anchore/sbom-action` (SPDX JSON) and does not run this script. The committed Linux ARM64 SBOM was
enriched by hand with it. Whether the CI SBOM carries licence ids has **not** been checked here, and
no claim is made either way; wiring the step in is a follow-up that needs a CI run to verify.
