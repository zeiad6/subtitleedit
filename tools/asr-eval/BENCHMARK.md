# ASR benchmark protocol and current status

## Status: scoring harness only; real ASR benchmarks are not run

This directory currently provides deterministic scoring and its synthetic self-test. It does **not** contain measured Arabic accuracy, inference speed, RAM/VRAM use, GPU results, or a model leaderboard. No model was executed to produce the checked-in fixture.

| Evidence | Current state |
|---|---|
| WER/CER/timestamp/DER implementation | Synthetic fixtures only; validated in the ASR-eval CI workflow |
| FLEURS data acquisition | Not downloaded by this harness |
| Arabic ASR model comparison | **Blocked**: no authorized model/GPU benchmark run |
| English/multilingual model comparison | **Blocked**: no authorized model benchmark run |
| Gulf, Levantine, North African, Yemeni and other dialect datasets | **Blocked**: no appropriately licensed, pinned source has been established |
| CUDA/TensorRT/VRAM/load-time measurements | **Blocked**: no authorized GPU execution environment |
| CPU RTF/RAM measurements | **Not run**; a future inference runner must produce them |

No score from the synthetic fixture may be presented as model quality.

## Licensed dataset source identified for a future run

The currently identified source is Hugging Face dataset `google/fleurs` at immutable revision:

```text
70bb2e84b976b7e960aa89f1c648e09c59f894dd
```

At that revision the dataset is licensed **CC-BY-4.0**. The test splits contain **428 clips for `ar_eg`** and **647 clips for `en_us`**. `ar_eg` is the identified Arabic configuration; this document does not claim separate FLEURS Gulf, Levantine, North African or Yemeni subsets.

A future runner must retain the dataset revision, license and attribution, record each source archive/audio SHA-256 in a manifest, and make the manifest a CI artifact. Pinning a revision is necessary but not sufficient: an input manifest must prove which bytes were actually scored.

## Executable CPU runner added; real results still require a dispatch

`fleurs_crisp.py` implements the controlled download/scoring path for CrispASR v0.8.56 on Ubuntu x64, Rumble-2-Flash Q8_0 and Qwen3-ASR 0.6B Q4_K. It verifies the engine, model and FLEURS audio archive hashes, extracts only selected clips, preserves per-clip logs and emits `manifest.json`, `comparison.json`, per-model `input.json`/`output.json` and `runtime.json`.

The manual GitHub Actions workflow is `.github/workflows/asr-fleurs.yml`. Start with two clips; increase only after the output format and all clips pass. Timing uses one fresh process per clip and therefore includes initialization each time; it is not persistent-server throughput. No result is claimed before an artifact from that workflow is reviewed.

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

A leaderboard may be added only after those artifacts exist. “Best Arabic”, “best CPU”, “best NVIDIA GPU”, “best low-memory” and “best speed/accuracy balance” are currently **not determined**.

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
