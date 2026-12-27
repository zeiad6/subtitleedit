# ASR evaluation harness

`asr-eval` scores **existing reference/hypothesis pairs**. It does not download a dataset, load an ASR model, run inference, or contact a network service. The implementation uses only the Python standard library.

The harness reports:

- corpus and per-utterance WER and CER, in `strict` and `normalized` modes;
- exact substitution, deletion and insertion counts behind every rate;
- timestamp MAE, RMSE, median and p95 over usable reference/hypothesis pairs;
- diarization missed speech, false-alarm speech, confusion, matched speech and DER;
- the input SHA-256, dataset identity/revision and declared model hashes in the output evidence.

The checked-in fixture is synthetic. Its hypotheses are hand-written, not model output, and its placeholder model hash is deliberately identified as such. It is a correctness test for the scoring code, not an ASR leaderboard.

## Run in CI or a Python 3.12 environment

From this directory:

```bash
python3 run_tests.py --json test-results.json
python3 -m asr_eval fixtures/example_input.json --validate-only
python3 -m asr_eval fixtures/example_input.json -o /tmp/asr-example-output.json
cmp fixtures/example_output.json /tmp/asr-example-output.json
```

The test runner writes human-readable results to stderr and a JSON report containing every test, outcome and duration. A failed test produces a nonzero exit code. The CLI returns `2` for malformed input, schema violations or scoring-rule violations such as a missing speaker mapping.

To score another document:

```bash
python3 -m asr_eval /path/to/input.json -o /path/to/result.json
```

Use `--validate-only` to check an input without scoring it. Output is canonical JSON (`sort_keys`, UTF-8, `ensure_ascii=False`, trailing newline), so identical input bytes and tool code produce byte-identical output.

## Input and output contracts

- [`schemas/input.schema.json`](schemas/input.schema.json) describes the input.
- [`schemas/output.schema.json`](schemas/output.schema.json) describes the result.
- [`fixtures/example_input.json`](fixtures/example_input.json) is a complete input example.
- [`fixtures/example_output.json`](fixtures/example_output.json) is generated from that input and pinned by tests.

The local validator implements the schema-keyword subset used by those two documents. `tests/test_schema.py` rejects schema drift outside that subset. External validators may also consume the draft 2020-12 schemas directly.

Model hashes in an input are **evidence labels copied verbatim**, not proof. This scorer cannot verify them because it never opens model files. A real benchmark runner must hash the actual model and input artifacts before invoking an engine.

## Normalization policy

Both modes begin with Unicode NFC, never NFKC.

- **strict**: no further rewrite. Diacritics, punctuation, symbols, letter case, tatweel and bidi controls remain part of the score.
- **normalized**: remove Unicode `Mn` marks and tatweel; fold only the four alef shapes `أ إ آ ٱ` to `ا`; fold ASCII `A-Z` to `a-z`; remove Unicode punctuation (`P*`), symbols (`S*`) and format controls (`Cf`).

Yeh/alef-maqsura and teh-marbuta/heh are **not** folded. Arabic-Indic digits are not converted, dialect words are not mapped to Modern Standard Arabic, and punctuation deletion does not insert a space. These choices avoid hiding dialect or morphological errors behind aggressive normalization.

WER divides edit distance by reference token count. CER uses non-whitespace characters and divides by reference character count. Corpus rates sum edit counts and reference lengths; they never average per-utterance percentages.

An empty reference with a nonempty hypothesis has an **undefined** rate (`null` plus a reason and raw insertion count), not a fabricated `0` or `1`. Empty reference and empty hypothesis is a defined perfect match. Timestamp pairs missing either side are counted as skipped, never converted to zero error. DER is `null` with a reason when the reference has no speech.

See [`BENCHMARK.md`](BENCHMARK.md) for the real-data and runtime-measurement protocol, including what remains blocked.
