# ASR Benchmarks and Evaluation Status

## Result

No real ASR model accuracy, latency, RAM, VRAM, or GPU benchmark has been completed. There is no defensible “best Arabic model”, “best CPU model”, or “best GPU model” selection yet.

The completed work is the **reproducible scoring harness**, not an inference leaderboard.

## What runs in CI

Workflow: `.github/workflows/asr-eval.yml`.

Successful evidence on `2b642c4eb5`: [ASR evaluation harness run 48725268050](https://github.com/zeiad6/subtitleedit/actions/runs/48725268050).

The standard-library suite covers:

- strict and normalized WER/CER with exact substitution/deletion/insertion counts;
- corpus-level aggregation rather than an average of per-utterance percentages;
- Arabic-aware NFC normalization, diacritic/tatweel handling and four-shape alef folding;
- deliberate preservation of yeh/alef-maqsura, teh-marbuta, dialect words and Arabic-Indic digits;
- timestamp MAE/RMSE/median/p95 and explicit skipped-pair counts;
- diarization missed/false-alarm/confusion/matched seconds and DER;
- undefined metrics represented as `null` with a reason, never a fabricated 0 or 1;
- input/output schemas, canonical JSON and a checked-in synthetic golden fixture.

These tests establish that the calculator follows its written rules. They do not measure recognition quality.

## Dataset source identified, not downloaded by the harness

Source: Hugging Face `google/fleurs` at immutable revision `70bb2e84b976b7e960aa89f1c648e09c59f894dd`, licensed **CC-BY-4.0**.

| Config | Test clips identified | Status |
|---|---:|---|
| `ar_eg` | 428 | Source metadata identified; no inference run |
| `en_us` | 647 | Source metadata identified; no inference run |

No additional Arabic FLEURS subset is claimed. Gulf, Levantine, North African, Yemeni and other dialect coverage requires separately sourced, appropriately licensed data.

## Required real-run protocol

`tools/asr-eval/BENCHMARK.md` is the authoritative protocol. In short:

1. pin dataset revision and every audio/model SHA-256;
2. use identical clips, decode, preprocessing, engine/runtime versions and hardware for baseline and candidate;
3. record optional VAD/noise reduction/separation explicitly and keep a clean-audio control;
4. run candidate → baseline → candidate on one runner to expose drift;
5. preserve raw hypotheses before any correction;
6. publish strict and normalized WER/CER, timestamps, DER, RTF, throughput, peak RAM/VRAM, CPU use, model-load time and failure rate;
7. upload raw result JSON, environment manifests and logs as CI artifacts.

Memory measured only in a parent benchmark host is not engine memory. Missing GPU counters are `not measured`, never zero.

## Leaderboard

| Category | Result |
|---|---|
| Best Arabic model | **Not determined — real evaluation not run** |
| Best multilingual model | **Not determined — real evaluation not run** |
| Best CPU model | **Not determined — runtime comparison not run** |
| Best NVIDIA GPU model | **Blocked — no authorized GPU environment** |
| Best speed/accuracy balance | **Not determined — no paired accuracy/runtime measurements** |
| Best low-memory model | **Not determined — peak process memory not measured** |

The 14 verified model-manifest entries provide hashes, sizes and license metadata for future controlled runs; they are not rankings.
