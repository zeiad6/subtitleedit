# Model Licences

The application itself does not contain any model weights. Every model is downloaded at the user's
request, from Hugging Face or a user-supplied server, into the user's own data folder. The terms
below are the terms the user accepts when downloading.

Licence values were read from the Hugging Face API (`cardData.license`) on **2026-12-07**, for the
exact repositories the code points at. They are recorded here because a model's licence is a
product decision, not a detail: several strong Arabic-capable models are **non-commercial**, and a
commercial release must not make one of those the default.

## 1. Arabic-relevant models referenced by this code base

### Speech to text (local)

| Model / repo used | Licence | Commercial use | Arabic |
|---|---|---|---|
| `cstr/cohere-transcribe-arabic-07-2026-GGUF` | Apache-2.0 | yes | Arabic-specific checkpoint; accuracy and speed not measured here |
| `cstr/cohere-transcribe-03-2026-GGUF` | Apache-2.0 | yes | multilingual; Arabic quality not measured here |
| `cstr/qwen3-asr-1.7b-GGUF`, `cstr/qwen3-asr-0.6b-GGUF` | Apache-2.0 | yes | multilingual; Arabic quality not measured here |
| `ggerganov/whisper.cpp` (ggml models) | MIT (repo) | yes | the runtime is MIT; weights derive from OpenAI Whisper, `large-v3` Apache-2.0, `large-v3-turbo` MIT |
| `openai/whisper-large-v3` | Apache-2.0 | yes | multilingual, including Arabic; quality and large-download cost not measured here |
| `openai/whisper-large-v3-turbo` | MIT | yes | multilingual; comparative Arabic accuracy and speed not measured here |
| `cstr/canary-1b-v2-GGUF` | Apache-2.0 (base NVIDIA Canary) | yes | language coverage and Arabic quality not measured here |
| `Aratako/anime-whisper-ggml` | see card | check | Japanese/anime only |

### Machine translation

| Model / repo used | Licence | Commercial use | Notes |
|---|---|---|---|
| `cstr/madlad400-3b-mt-GGUF` (base `google/madlad-400`) | Apache-2.0 | yes | 400+ languages, Arabic included; ~2 GB at Q4_K |
| `IndexTeam/Index-Translate-2B-GGUF` | Apache-2.0 | yes | small, fast; Arabic quality unmeasured here |
| `facebook/m2m100_418M` | MIT | yes | small baseline, 100 languages |
| `Helsinki-NLP/opus-mt-ar-en` | Apache-2.0 | yes | one direction per model; useful as a reference baseline |
| `facebook/nllb-200-distilled-600M` (and the NLLB API/serve engines) | **CC-BY-NC-4.0** | **no** | strong Arabic, but **non-commercial only** |
| `CohereLabs/aya-expanse-8b` (via `bartowski/aya-expanse-8b-GGUF`) | **CC-BY-NC-4.0**, gated | **no** | gated: user must accept terms on Hugging Face |
| `bartowski/google_gemma-3-*` / `google/gemma-4-*` GGUF | **Gemma Terms of Use** (not an OSI licence), gated | permitted under Google's terms, with use restrictions | redistribution of weights is restricted; keep as user-downloaded only |
| `Meta-Llama-3.1-8B-Instruct` (GGUF) | Llama 3.1 Community Licence | permitted with conditions (naming, 700 M MAU clause) | not OSI |
| `Qwen/Qwen3-*`, `Qwen3.5-*` (GGUF) | Apache-2.0 | yes | general instruct models used for translation and AI review |
| `utter-project/EuroLLM-22B-Instruct-2512` (GGUF) | see card | check | European languages; Arabic not a target |
| `microsoft/Phi-4-mini-instruct` (GGUF) | MIT | yes | small instruct model |

### Text to speech

| Model repo | Licence | Commercial use |
|---|---|---|
| `cstr/confucius4-tts-GGUF` | Apache-2.0 | yes |
| `cstr/chatterbox-GGUF`, `cstr/chatterbox-turbo-GGUF` | see card (Chatterbox is MIT upstream) | yes |
| `cstr/qwen3-tts-*` | Apache-2.0 | yes |
| `cstr/omnivoice-tts-GGUF` | **not declared** | **check before use** |
| `bosonai/higgs-tts-3-4b` | see `LICENSE` in repo | check |
| `BreezeBlue/Breeze-TTS-2` | see `LICENSE` in repo | check |
| Piper voices | per-voice (most are CC-BY or public domain, some research-only) | check per voice |

## 2. How the code handles this

`src/libuilogic/Models/ModelManifestEntry.cs` carries an `IsNonCommercial` flag derived from the
licence string (`NC`, `non-commercial`, `cc-by-nc`, …). `ModelManifest` rejects duplicate ids and
invalid hashes; `ModelStore` verifies the SHA-256 before the file becomes usable.

Current coverage and limits:

- `src/libuilogic/Models/ArabicSpeechModels.json` records 14 ASR/aligner entries with license IDs and license URLs; this is a verified subset, not a manifest for every engine.
- the non-commercial flag is not consistently shown in every legacy download UI,
- a non-commercial model is not automatically blocked when the build is commercial,
- most legacy engines still need their own reviewed manifest and license mapping.

The remaining work is tracked in `AUDIT/IMPLEMENTATION_STATUS.md`. For models without an entry, the license is visible on the publisher's page rather than in a unified application registry; no universal coverage is claimed.

## 3. Licence-clean candidates for a commercial, Arabic-first build

These are candidates for a future reproducible evaluation, selected only on licence and availability —
**not** recommended as quality-based defaults, because no model could be run on this host (see
`AUDIT/PERFORMANCE_BASELINE.md`):

| Job | Model | Why |
|---|---|---|
| Arabic STT | `cohere-transcribe-arabic` (Apache-2.0) or `whisper-large-v3` (Apache-2.0) | licence-clean candidates with declared Arabic coverage; WER/CER/RTF unmeasured |
| Arabic MT (small footprint candidate) | `madlad400-3b-mt` Q4_K (Apache-2.0) | declared multilingual coverage; memory use and Arabic quality require measurement |
| Arabic MT (larger candidate) | `Qwen3-8B` instruct or `Index-Translate-9B` (Apache-2.0) | licence-clean instruct candidates; memory use and Arabic quality require measurement |
| Arabic TTS | `qwen3-tts` or `chatterbox` (Apache-2.0/MIT) | licence-clean candidates; Arabic quality and latency unmeasured |

**Explicitly not defaults:** NLLB-200 and Aya Expanse. Both are non-commercial, and NLLB is the one
most likely to be picked for Arabic because it is well known — which is precisely why the flag and
this note exist.

A limited 30-clip FLEURS `ar_eg` comparison now exists for Rumble-2-Flash Q8_0 and Qwen3-ASR 0.6B
Q4_K; see `AUDIT/ASR_BENCHMARKS.md`. It does not turn either model into a universal default or remove
the need for broader licensed-data evaluation.

## 4. What this repository does not do

- It does not redistribute weights.
- It does not convert a model's licence into MIT by wrapping it.
- It makes no universal quality claim about any model, Arabic or otherwise. The limited measured
  comparison is reported with its exact dataset, run and limitations in `AUDIT/ASR_BENCHMARKS.md`;
  broader benchmarks and GPU evaluation remain open.
