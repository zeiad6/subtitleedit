# Implementation Status

Current review head: `2b642c4eb5`; the completed A/B evidence is reported in `PERFORMANCE_REPORT.md`. This file supersedes the local-only status in `IMPLEMENTATION_PLAN.md`; that older document remains a historical baseline, not a statement that nothing was pushed or validated.

## Evidence key

- **Done**: code exists and the cited test or cloud run passed.
- **Partial**: a useful, tested subset exists, but the full requested coverage does not.
- **Blocked**: an external credential, licensed dataset, account, or authorized hardware is required.
- **Not run**: no valid measurement exists; no number is inferred.

## Requirement matrix

| Area | Status | Evidence and exact limit |
|---|---|---|
| Repository architecture and feature audit | Done for the audited tree | `ARCHITECTURE.md`, `FEATURE_MATRIX.md`, `DEPENDENCY_AUDIT.md`; current diagrams are in `ARCHITECTURE.md` |
| Preserve Avalonia/.NET 10 architecture | Done | No WinForms rewrite or shell replacement; project separation remains `UI`/`LibUiLogic`/`LibSE`/`SeConv` |
| Arabic localization | Done | English and Arabic each contain 5,452 leaf strings; `ArabicTranslationCoverageTests` runs in the Tests shards |
| Arabic/RTL visual behavior | Done for generated views | Real CI-generated captures under `docs/screenshots`; no interactive GPU/input claim |
| Offline-by-default networking | Done for reviewed HTTP paths | Default-on setting, loopback exemption, redirect-hop gate, wildcard-address rejection, guarded legacy clients |
| No telemetry | Done for source reviewed | No analytics SDK or upload-based crash reporting was added; workflows use no telemetry service |
| Model integrity core | Done | `ModelStore`: hash/size checks, resume, atomic publication, per-id locks, free-space checks, symlink refusal and installed-file revalidation |
| Publisher-verified ASR/aligner manifest | Partial | `ArabicSpeechModels.json` has 14 entries with Hugging Face LFS hash/size metadata and license fields |
| Legacy engine-download verification | Partial, expanded | CrispASR, CrispEmbed and Qwen3 ASR.cpp now call `VerifyDownloadAsync`; `DownloadServiceIntegrityTests` rejects invalid payloads on every public engine path. Other legacy services are not all migrated to `ModelStore` |
| Model license awareness | Partial | `MODEL-LICENSES.md` and manifest license fields exist; not every one of the referenced third-party models has a completed license review |
| Secret exposure remediation | **Open — owner action required** | Current source has no embedded Google Lens key; the historical key remains in Git history and must be rotated by its owner |
| Unit/regression tests | Done on `2b642c4eb5` | Tests run [48725268340](https://github.com/zeiad6/subtitleedit/actions/runs/48725268340) succeeded, including the new engine-archive verification tests |
| Cross-platform validation | Done on `2b642c4eb5` | Validation run [48725268011](https://github.com/zeiad6/subtitleedit/actions/runs/48725268011) succeeded, including Linux x64/ARM64 smoke and all 12 package inspections |
| ASR scoring harness | Done on `2b642c4eb5` | ASR-eval run [48725268050](https://github.com/zeiad6/subtitleedit/actions/runs/48725268050) succeeded; this validates metrics, not model quality |
| Static/dependency/filesystem scans | Done on `2b642c4eb5` | CodeQL, dependency review, actionlint, NuGet audit, Trivy and OSV-Scanner succeeded in Security run [48725267965](https://github.com/zeiad6/subtitleedit/actions/runs/48725267965) |
| Full-history secret gate | **Intentionally failing** | The same Security run has exactly one Gitleaks finding: the historical Google Lens credential. It is not allowlisted |
| Same-runner SeConv A/B benchmark | Done — no supported difference | Run [48725262183](https://github.com/zeiad6/subtitleedit/actions/runs/48725262183) completed with real measurements; all four methods are `no statistically supported difference`. See `PERFORMANCE_REPORT.md` |
| Arabic/English ASR model accuracy | **Not run** | Only the synthetic scorer fixture is green. No WER/CER claim exists for a real model |
| Arabic dialect leaderboard | **Blocked** | Only FLEURS `ar_eg` is identified among Arabic subsets at the pinned revision; additional licensed dialect sources were not established |
| GPU inference, VRAM and CUDA/TensorRT validation | **Blocked** | No authorized GPU execution environment or paid infrastructure was supplied |
| Backward settings/data compatibility | Partial | Additive settings and preserved directories/APIs; no broad old-version upgrade matrix was run. See `BACKWARD_COMPATIBILITY.md` |
| Release packaging implementation | Done as workflow code | Release identity/collision guards, required-check gate, checksums, SBOM and provenance are configured |
| Published derivative release | **Not done** | No release was published and no existing tag/release was overwritten. The historical secret and incomplete acceptance evidence block publication |

## Cloud validation distinctions

The validation matrix does not mean every artifact was executed on every architecture:

- Linux x64 and ARM64: published binaries executed in the Linux runtime legs.
- Windows x64: runtime smoke executed; Windows ARM64 is build-only on the x64 host.
- macOS ARM64: runtime smoke executed on the hosted Apple Silicon runner; macOS x64 is build-only on that host and receives architecture/package checks.
- All six UI/SeConv package pairs: archive integrity, LICENSE presence, no PDB/`libse.xml`, executable presence, SHA256SUMS and SBOM checks passed on the cited green Validation run.

## Remaining execution order

1. Preserve the completed A/B FullJSON evidence and do not infer speed from its inconclusive comparisons or any failed run.
2. Keep current-head Tests/Validation/ASR runs green after every change.
3. Rotate the historical Google Lens credential with its owner and decide how to handle the exposed history without hiding the finding.
4. Extend verified download coverage only where publisher hashes and license terms are actually known.
5. Run real licensed-data ASR and authorized-GPU benchmarks when infrastructure is available; until then keep all leaderboard fields `not measured`/`blocked`.
6. Publish only after all mandatory checks, credential handling, measured reports and release-owner approval are complete.
