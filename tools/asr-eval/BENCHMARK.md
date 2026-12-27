# ASR benchmark protocol and current status

## Status: controlled 30-clip Arabic CPU comparison completed

This directory provides deterministic scoring, synthetic self-tests and a verified FLEURS/CrispASR runner. A real CPU comparison has completed on the first 30 `ar_eg` clips for Rumble-2-Flash Q8_0 and Qwen3-ASR 0.6B Q4_K. No model was executed to produce the checked-in **synthetic** fixture; those hand-written cases remain separate from real inference.

| Evidence | Current state |
|---|---|
| WER/CER/timestamp/DER implementation | Validated in the ASR-eval CI workflow |
| FLEURS data acquisition | Pinned audio archive and TSV downloaded in CI; hashes and manifest retained |
| Arabic ASR model comparison | Completed for 30 `ar_eg` clips/model in run [48737091031](https://github.com/zeiad6/subtitleedit/actions/runs/48737091031); not a full 428-clip result |
| English/multilingual model comparison | **Not run**; `en_us` is only sourced |
| Gulf, Levantine, North African, Yemeni and other dialect datasets | **Blocked**: no appropriately licensed, pinned source has been established |
| CUDA/TensorRT/VRAM/load-time measurements | **Blocked**: no authorized GPU execution environment; separate model-load time is not measured |
| CPU RTF/RAM measurements | Completed in the same run; timing is process-per-clip and includes initialization |

See `AUDIT/ASR_BENCHMARKS.md` and `AUDIT/results/fleurs-ar_eg-crisp-0.8.56-30/` for the actual rates and limitations. No score from the synthetic fixture is presented as model quality.

## Licensed dataset source identified for a future run

The currently identified source is Hugging Face dataset `google/fleurs` at immutable revision:

```text
70bb2e84b976b7e960aa89f1c648e09c59f894dd
```

At that revision the dataset is licensed **CC-BY-4.0**. The test splits contain **428 clips for `ar_eg`** and **647 clips for `en_us`**. `ar_eg` is the identified Arabic configuration; this document does not claim separate FLEURS Gulf, Levantine, North African or Yemeni subsets.

A future runner must retain the dataset revision, license and attribution, record each source archive/audio SHA-256 in a manifest, and make the manifest a CI artifact. Pinning a revision is necessary but not sufficient: an input manifest must prove which bytes were actually scored.

## Executable CPU runner and retained result

`fleurs_crisp.py` implements the controlled download/scoring path for CrispASR v0.8.56 on Ubuntu x64, Rumble-2-Flash Q8_0 and Qwen3-ASR 0.6B Q4_K. It verifies the engine, model and FLEURS audio archive hashes, extracts only selected clips, preserves per-clip logs and emits `manifest.json`, `comparison.json`, per-model `input.json`/`output.json` and `runtime.json`.

The GitHub Actions workflow is `.github/workflows/asr-fleurs.yml`. A two-clip smoke validated the output format, then the 30-clip comparison completed with no failed clips. Timing uses one fresh process per clip and therefore includes initialization each time; it is not persistent-server throughput. The reviewed result is retained under `AUDIT/results/fleurs-ar_eg-crisp-0.8.56-30/`.

## Controlled comparison design

For every baseline/candidate or engine comparison:

1. Use the same pinned clips, reference transcripts, audio decode, preprocessing, hardware and software environment on both sides.
2. Decode to 16 kHz mono PCM for engines that require it; record the original codec/channel/sample rate and every conversion command.
3. Keep preprocessing optional and explicit. Clean-audio control runs must use no enhancement. Any VAD, noise reduction, separation or normalization is a separate configuration, not a silent change shared by only one side.
4. Record model identifier, immutable source revision, actual file SHA-256, license, engine version, runtime/library versions and hardware.
5. Run candidate → baseline → candidate on the same runner. The two candidate passes expose drift and repeatability; do not compare a local baseline with a cloud candidate.
6. Preserve raw hypotheses before correction. Do not merge conflicting transcripts without a separately reported quality rule.
7. Score strict and normalized WER/CER with this harness. Publish raw edit counts and undefined rows alongside rates.
8. Retain the exact input/output JSON, engine logs, failures and environment manifest as artifacts.

A broad leaderboard requires those artifacts across representative datasets and repeated runs. Rumble is lower on WER/CER and RTF **in this exact 30-clip comparison**, but “best Arabic”, “best multilingual”, “best CPU”, “best NVIDIA GPU”, “best low-memory” and “best speed/accuracy balance” remain **not universally determined**.

## Metrics required from a real inference runner

The scoring CLI intentionally handles text, timestamps and speaker segments only. A separate runner must measure:

- **WER/CER**: corpus edit distance divided by corpus reference length, with both normalization modes.
- **Timestamp error**: paired MAE/RMSE/median/p95; report unusable pairs and never turn them into zero error.
- **DER**: `(missed + false alarm + confusion) / union of reference speech`, with the speaker-mapping method and collar recorded. Empty reference speech yields `null`, not zero.
- **RTF**: processing wall time divided by audio duration, including a declaration of whether decode/load time is included.
- **Throughput**: audio seconds processed per wall-clock second, derived from the same timestamps as RTF.
- **Peak RAM**: peak resident memory of the inference process tree, sampled or reported by an OS facility whose method is recorded.
- **Peak VRAM**: device-reported peak for the relevant GPU/process where supported; otherwise `not measured`, never zero.
- **CPU utilization**: measurement window and core-count normalization must be explicit.
- **Model load time**: measured separately from inference, with cold/warm cache state recorded.
- **Failure rate**: failed clips divided by attempted clips, with every failure and stage retained.

Do not infer memory use from a parent benchmark host, and do not report unavailable GPU counters as zero.

## Required result evidence

Each real run should produce a versioned manifest containing at least:

```json
{
  "dataset_revision": "70bb2e84b976b7e960aa89f1c648e09c59f894dd",
  "audio_manifest_sha256": "not measured",
  "model_sha256": "not measured",
  "engine_version": "not run",
  "preprocessing": "not run",
  "hardware": "not run",
  "status": "blocked"
}
```

That example is a status placeholder, not a result. Replace placeholders only with values read from an actual run. Preserve candidate/baseline environment JSON and report missing evidence as `not measured` or `blocked` rather than estimating it.
