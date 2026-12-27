"""asr-eval: deterministic scoring primitives for ASR / diarization evaluation.

Scope of this package, deliberately narrow:

* text normalization (NFC plus a documented, Arabic-aware rule set),
* whitespace tokenization,
* Levenshtein edit counts and WER / CER,
* timestamp error statistics (MAE / RMSE / median / p95),
* diarization error-rate components (missed / false alarm / confusion) and DER,
* validation of the machine-readable input schema and evaluation of an input
  document into an output document.

What this package deliberately does NOT do:

* download anything (no dataset, no model, no network access),
* run a model, so it produces no score of its own for any model,
* fabricate a metric: when a metric is undefined (empty reference, no paired
  timestamps, no reference speech) the field is ``None`` and the reason is
  recorded. See ``AGENTS.md`` invariant 5.

Python 3 standard library only. Supported on CPython 3.12 and newer.
"""

# Normalization modes, defined here so every submodule shares one spelling.
STRICT = "strict"
NORMALIZED = "normalized"
MODES = (STRICT, NORMALIZED)

TOOL_NAME = "asr-eval"
TOOL_VERSION = "0.1.0"
SCHEMA_VERSION = "1.0"