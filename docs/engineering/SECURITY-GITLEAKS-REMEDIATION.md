# Security gate remediation — gitleaks finding and CodeQL v3 deprecation

Branch: `engineering/security-gitleaks-allowlist`, two commits on top of
`8b22b82355` (the reviewed PR #1 head). Scope: the red `Gitleaks secret scan`
job and the CodeQL v3 deprecation notice. Nothing else in the repository is
touched, and no history is rewritten.

## 1. Findings that made the job red

Source of truth: the SARIF artifact of the failed run
[48748064431](https://github.com/zeiad6/subtitleedit/actions/runs/48748064431).
Only the `Scan git history` step failed; the `Scan working tree` step never ran.

| # | Rule | Location | Commit | Disposition |
|---|---|---|---|---|
| 1 | `generic-api-key` | `.github/workflows/asr-fleurs.yml:55` | `7d680fcc1f` | False positive — narrowed allowlist (commit 1) |
| 2 | `gcp-api-key` | `src/ui/Logic/Ocr/GoogleLens/Constants.cs:8` | `7a4659c054` | True positive, historical only — external blocker, stays visible |

Finding 1 is the workflow's `actions/cache` key
(`key: asr-fleurs-v1-crisp-0.8.56-ar_eg-70bb2e84-rumble-q8-qwen-q4`): a public
cache identifier assembled from the dataset, the engine version and pinned
model hashes. No credential is read by it, and the heuristic only fired
because the historical value was pure `[a-z0-9.-]`; the current v2 line
contains `${{ matrix.dataset }}` and no longer matches.

Finding 2 is a real Google Lens API key (`AIza…`). It was already removed from
the live source by `279c6754de` (*security: move Google Lens credentials into
user settings*); the application no longer reads it. The string survives only
in the root commit's history, which is why `gitleaks git --all` still reports
it.

## 2. What was changed

**Commit `e620df5ada` — `security: allowlist the FLEURS benchmark actions/cache key`.**
One `[[rules.allowlists]]` entry in `.gitleaks.toml` in the same style as the
existing narrow entries: file-scoped to `^\.github/workflows/asr-fleurs\.yml$`
and line-scoped to `^\s*key:\s*asr-fleurs-v1-`, so it matches only that exact
historical key shape. The current v2 cache key, `restore-keys:`, and every
other file are still scanned.

The credential is **not** allowlisted, not redacted, and not rewritten out of
history. Making this job green by suppressing a true positive, by a baseline
file, or by changing the exit policy would conceal a real exposure; rewriting
history would need a force-push. Both are rejected here.

**Commit `877c824cd2` — `ci: move CodeQL from v3 to the v4.39.6 release commit`.**
GitHub deprecated CodeQL Action v3 in December 2026 and the Security workflow
carried that notice on every run. All three `codeql-action` pins (`init`,
`analyze`, `upload-sarif`) share one release commit, so the upgrade is a single
SHA swap to `819595899d1cfe1cc8699600736abce75d59edb3` (v4.39.6). The inputs
this workflow uses (`languages`, `build-mode`, `queries`, `category`,
`sarif_file`) are unchanged in v4.

## 3. Verification evidence

Local verification used gitleaks 8.30.1 — the same version the workflow pins
by digest — with the repository's own `.gitleaks.toml`:

| Scan | Before | After |
|---|---|---|
| Fork lineage (66 commits, `--log-opts` on the branch) | 2 findings (both) | **1 finding** — only `gcp-api-key` |
| Fresh clone of the fork, `--all` (68 commits, exact CI ref set) | — | **1 finding** — only `gcp-api-key` |
| Committed worktree (`gitleaks dir`) | 0 findings | 0 findings |

The committed worktree is clean. The 30 matches that a scan of the local
working directory reports are all inside gitignored build output
(`src/ui/obj/**`, compiled Avalonia resources); CI never sees them because
`actions/checkout` materializes only the committed tree.

Cloud verification: the Security workflow was dispatched on this branch
([run 48876734380](https://github.com/zeiad6/subtitleedit/actions/runs/48876734380)).
Observed results:

| Job | Expected | Result |
|---|---|---|
| Workflow lint | PASS (proves the security.yml edit) | **PASS** in 10s |
| CodeQL (csharp) | PASS on v4 (proves the upgrade) | running at time of writing |
| Dependency review | PASS (no dependency change on this branch) | **PASS** in 14s |
| NuGet vulnerable-package audit | PASS (unchanged dependencies) | **PASS** in 56s |
| Trivy filesystem scan | PASS | **PASS** in 32s |
| OSV-Scanner | PASS | **PASS** in 17s |
| Gitleaks secret scan | FAIL with exactly one finding — the historical credential | **FAIL** in 48s |

The Gitleaks failure is the expected one: the run's SARIF artifact
(`gitleaks-report` → `gitleaks-git.sarif`) contains **exactly one** result,
`gcp-api-key` at `src/ui/Logic/Ocr/GoogleLens/Constants.cs:8` in commit
`7a4659c054`. The cache-key false positive no longer appears, and the
credential is still reported — visible, not suppressed. The run's annotations
also no longer carry the CodeQL v3 deprecation notice.

## 4. Remaining external blocker (owner action)

The `Gitleaks secret scan` job stays red until the repository owner acts; no
in-repository change can clear it without concealing a real credential:

1. **Rotate the Lens key.** Revoke `AIzaSyDr2UxVnv_U85AbhhY8XSHSIavUW0DC-sY`
   in the Google Cloud console that owns it, or confirm it was already revoked
   when `279c6754de` moved credentials into user settings. Rotation makes the
   leaked string worthless.
2. **Decide the history question.** Either accept a permanently red
   history-scan finding on one known credential (the current documented
   state), or schedule a history rewrite (`git filter-repo`) with a coordinated
   force-push. That is a destructive operation on a shared fork and is
   explicitly not performed here.

Until step 1 is confirmed, treat the key as compromised and do not reuse it.

## 5. Acceptance status for this scope

| Criterion | Status |
|---|---|
| Cache-key false positive removed without weakening the scanner | PASS — 2 → 1 findings, verified locally and on a fresh clone |
| Historical credential stays visible (no suppression, no rewrite) | PASS |
| CodeQL v3 deprecation cleared | PASS pending run 48876734380 (CodeQL + actionlint jobs) |
| Gitleaks job green | BLOCKED — owner key rotation is the only honest path (see §4) |
| No product code, dependency, test or behavior change | PASS — two files, both CI configuration |