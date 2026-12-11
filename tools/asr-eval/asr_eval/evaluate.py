"""Turn a validated input document into a result document.

Structure mirrors ``schemas/input.schema.json`` and ``schemas/output.schema.json``.
Per utterance the harness scores both normalization modes (unless the input
restricts ``modes``), the paired timestamps, and the speaker segments when they
are present. Aggregate rates are corpus-level sums, never means of means.

The output records where the input came from (dataset, models, SHA-256 of the
input file) but verifies nothing against the network: model hashes are copied
verbatim from the input document and are NOT checked against downloaded files,
because this tool never downloads anything.
"""

from . import MODES, NORMALIZED, SCHEMA_VERSION, STRICT, TOOL_NAME, TOOL_VERSION
from .der import DerResult, SpeakerSegment, der_result
from .metrics import ErrorRates, aggregate_rates, cer_rate, wer_rate
from .schema import ValidationError, load_schema, validate
from .timestamps import parse_pairs, timestamp_stats

INPUT_SCHEMA_NAME = "input"


def _build_der(speaker):
    segments_reference = [
        SpeakerSegment(speaker=seg["speaker"], start=seg["start"], end=seg["end"])
        for seg in speaker["reference"]
    ]
    segments_hypothesis = [
        SpeakerSegment(speaker=seg["speaker"], start=seg["start"], end=seg["end"])
        for seg in speaker["hypothesis"]
    ]
    return der_result(
        segments_reference,
        segments_hypothesis,
        collar_seconds=speaker.get("collar_seconds", 0.0),
        speaker_map=speaker.get("speaker_map"),
        optimal=speaker.get("optimal_mapping", False),
    )


def evaluate(payload, input_sha256=None):
    """Score ``payload`` (a parsed input document) and return a result document.

    Raises :class:`asr_eval.schema.ValidationError` when the input does not
    conform to ``schemas/input.schema.json`` (all errors are reported at once).
    """
    errors = validate(payload, load_schema(INPUT_SCHEMA_NAME))
    if errors:
        raise ValidationError(errors)

    modes = payload.get("modes", list(MODES))
    for mode in modes:
        if mode not in MODES:
            raise ValidationError(["modes: unknown mode %r" % (mode,)])

    utterances = []
    per_mode_rates = {mode: {"wer": [], "cer": []} for mode in modes}

    for utterance in payload["utterances"]:
        reference_text = utterance["reference_text"]
        hypothesis_text = utterance["hypothesis_text"]
        entry = {
            "id": utterance["id"],
            "text": {},
            "timestamps": None,
            "diarization": None,
        }
        for mode in modes:
            word_rates: ErrorRates = wer_rate(reference_text, hypothesis_text, mode)
            char_rates: ErrorRates = cer_rate(reference_text, hypothesis_text, mode)
            entry["text"][mode] = {
                "wer": word_rates.to_dict(),
                "cer": char_rates.to_dict(),
            }
            per_mode_rates[mode]["wer"].append(word_rates)
            per_mode_rates[mode]["cer"].append(char_rates)

        timestamps = utterance.get("timestamps")
        if timestamps is not None:
            entry["timestamps"] = timestamp_stats(parse_pairs(timestamps["pairs"])).to_dict()

        speaker = utterance.get("speaker_segments")
        if speaker is not None:
            entry["diarization"] = _build_der(speaker).to_dict()

        if "audio" in utterance:
            entry["audio"] = dict(utterance["audio"])

        utterances.append(entry)

    aggregate = {}
    for mode in modes:
        aggregate[mode] = {
            "wer": aggregate_rates(per_mode_rates[mode]["wer"]).to_dict(),
            "cer": aggregate_rates(per_mode_rates[mode]["cer"]).to_dict(),
        }

    return {
        "schema_version": SCHEMA_VERSION,
        "tool": {"name": TOOL_NAME, "version": TOOL_VERSION},
        "input": {
            "sha256": input_sha256,
            "dataset": dict(payload.get("dataset", {})),
            "models": [dict(model) for model in payload.get("models", [])],
            "modes": list(modes),
        },
        "aggregate": aggregate,
        "utterances": utterances,
    }


__all__ = ["evaluate", "STRICT", "NORMALIZED", "DerResult"]