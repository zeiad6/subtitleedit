"""Diarization error rate components and DER.

Only the components are computed: missed speech, false alarm speech, speaker
confusion, and DER = (missed + false alarm + confusion) / total reference
speech. No score is invented: when the reference has no speech at all
(``total_reference_speech == 0``) DER is ``None`` with a recorded reason, and
the raw component seconds are still reported.

Timeline model
--------------
Segments are half-open ``[start, end)``. The union of all reference and
hypothesis boundaries cuts the timeline into elementary intervals; each
interval is classified once by its midpoint, so a boundary is never
double-counted. For one interval:

* reference speaking, hypothesis silent      -> ``missed``
* hypothesis speaking, reference silent      -> ``false_alarm``
* both speaking, and at least one active hypothesis speaker maps onto an active
  reference speaker                            -> ``matched``
* both speaking, and no active hypothesis speaker maps onto an active reference
  speaker                                       -> ``confusion``

``total_reference_speech`` is the union of the reference segments, so two
people talking at the same time contribute that second once, not twice.

Speaker mapping
---------------
Hypothesis speaker labels are rarely the reference speaker labels, so a mapping
is required. Three modes, reported in the result as ``speaker_mapping_mode``:

``identity``
    Used when no map is supplied and ``optimal_mapping`` is not requested and
    every hypothesis speaker label also occurs as a reference speaker label.
    Any hypothesis speaker outside the reference labels is an input error
    (``ValueError``), never a silent mismatch.
``provided``
    The caller supplies ``speaker_map`` (hypothesis label -> reference label).
    Every hypothesis speaker must be mapped.
``optimal``
    Computed by exhaustive search over one-to-one assignments of hypothesis
    speakers to reference speakers (hypothesis speakers may stay unmapped),
    maximizing the total collared overlap between a hypothesis speaker and its
    assigned reference speaker. That is the standard DER selection criterion.
    The candidate list is generated in lexicographic order and only a strictly
    better score replaces the current best, so ties resolve deterministically
    to the lexicographically smallest assignment. More than
    ``MAX_SPEAKERS`` (8) speakers on either side raises ``ValueError`` instead
    of falling back to a greedy approximation; supply ``speaker_map`` instead.

Collar
------
``collar_seconds`` (default 0.0, i.e. no forgiveness) merges adjacent segments
of the *same* speaker that are separated by less than the collar, the usual
"do not score the boundaries themselves" convention. It does not otherwise
move a boundary.
"""

from dataclasses import dataclass, field
from typing import Dict, List, Optional, Sequence

MAX_SPEAKERS = 8


@dataclass(frozen=True)
class SpeakerSegment:
    """One speaker-labelled time span, in seconds."""

    speaker: str
    start: float
    end: float

    @property
    def duration(self):
        return self.end - self.start


def _clean(segments: Sequence[SpeakerSegment]) -> List[SpeakerSegment]:
    """Drop non-positive durations and sort by start time."""
    usable = [s for s in segments if s.end > s.start]
    usable.sort(key=lambda s: (s.start, s.end, s.speaker))
    return usable


def apply_collar(segments: Sequence[SpeakerSegment], collar: float) -> List[SpeakerSegment]:
    """Merge adjacent same-speaker segments whose gap is below ``collar``."""
    ordered = _clean(segments)
    if collar <= 0:
        return ordered
    merged: List[SpeakerSegment] = []
    for segment in ordered:
        if merged:
            last = merged[-1]
            if last.speaker == segment.speaker and segment.start - last.end < collar:
                merged[-1] = SpeakerSegment(
                    speaker=last.speaker,
                    start=min(last.start, segment.start),
                    end=max(last.end, segment.end),
                )
                continue
        merged.append(segment)
    return merged


def speakers_of(segments: Sequence[SpeakerSegment]) -> List[str]:
    """Sorted, de-duplicated speaker labels of ``segments``."""
    return sorted({s.speaker for s in segments})


def _overlap_matrix(reference, hypothesis) -> Dict:
    """collared overlap seconds per (reference speaker, hypothesis speaker)."""
    matrix: Dict = {}
    boundaries = sorted(
        {s.start for s in reference} | {s.end for s in reference}
        | {s.start for s in hypothesis} | {s.end for s in hypothesis}
    )
    for index in range(len(boundaries) - 1):
        start = boundaries[index]
        end = boundaries[index + 1]
        duration = end - start
        if duration <= 0:
            continue
        middle = start + duration / 2.0
        ref_active = {s.speaker for s in reference if s.start <= middle < s.end}
        hyp_active = {s.speaker for s in hypothesis if s.start <= middle < s.end}
        if not ref_active or not hyp_active:
            continue
        for ref_speaker in ref_active:
            for hyp_speaker in hyp_active:
                matrix[(ref_speaker, hyp_speaker)] = (
                    matrix.get((ref_speaker, hyp_speaker), 0.0) + duration
                )
    return matrix


def optimal_speaker_map(matrix: Dict, reference_speakers, hypothesis_speakers) -> Dict[str, str]:
    """One-to-one hypothesis->reference assignment maximizing total overlap.

    Exhaustive, lexicographically ordered, deterministic. Raises ``ValueError``
    beyond ``MAX_SPEAKERS`` on either side.
    """
    if len(reference_speakers) > MAX_SPEAKERS or len(hypothesis_speakers) > MAX_SPEAKERS:
        raise ValueError(
            "optimal speaker mapping needs at most %d speakers per side "
            "(got %d reference, %d hypothesis); supply an explicit speaker_map"
            % (MAX_SPEAKERS, len(reference_speakers), len(hypothesis_speakers))
        )

    ref_order = sorted(reference_speakers)
    hyp_order = sorted(hypothesis_speakers)
    best_mapping: Optional[Dict[str, str]] = None
    best_score = -1.0

    def recurse(index, used, current, score):
        nonlocal best_mapping, best_score
        if index == len(hyp_order):
            # Strict >: the first (lexicographically smallest) maximum wins.
            if score > best_score:
                best_score = score
                best_mapping = dict(current)
            return
        speaker = hyp_order[index]
        for candidate in ref_order:
            if candidate in used:
                continue
            current[speaker] = candidate
            recurse(
                index + 1,
                used | {candidate},
                current,
                score + matrix.get((candidate, speaker), 0.0),
            )
            del current[speaker]
        # Leaving this hypothesis speaker unmapped is also an option.
        recurse(index + 1, used, current, score)

    recurse(0, frozenset(), {}, 0.0)
    return best_mapping or {}


@dataclass(frozen=True)
class DerResult:
    """Diarization components for one utterance."""

    total_reference_speech: float
    matched: float
    missed: float
    false_alarm: float
    confusion: float
    der: Optional[float]
    undefined_reason: Optional[str]
    speaker_mapping: Dict[str, str] = field(default_factory=dict)
    speaker_mapping_mode: str = ""
    collar_seconds: float = 0.0

    def to_dict(self):
        return {
            "total_reference_speech": self.total_reference_speech,
            "matched": self.matched,
            "missed": self.missed,
            "false_alarm": self.false_alarm,
            "confusion": self.confusion,
            "der": self.der,
            "undefined_reason": self.undefined_reason,
            "speaker_mapping": dict(sorted(self.speaker_mapping.items())),
            "speaker_mapping_mode": self.speaker_mapping_mode,
            "collar_seconds": self.collar_seconds,
        }


def der_result(
    reference_segments: Sequence[SpeakerSegment],
    hypothesis_segments: Sequence[SpeakerSegment],
    collar_seconds: float = 0.0,
    speaker_map: Optional[Dict[str, str]] = None,
    optimal: bool = False,
) -> DerResult:
    """Components and DER for one utterance.

    ``speaker_map`` maps hypothesis labels to reference labels; ``optimal`` asks
    for the exhaustive optimal mapping. See the module docstring for the three
    mapping modes.
    """
    reference = apply_collar(reference_segments, collar_seconds)
    hypothesis = apply_collar(hypothesis_segments, collar_seconds)
    reference_speakers = speakers_of(reference)
    hypothesis_speakers = speakers_of(hypothesis)

    if speaker_map is not None:
        mapping = dict(speaker_map)
        mode = "provided"
        missing = [s for s in hypothesis_speakers if s not in mapping]
        if missing:
            raise ValueError(
                "speaker_map is missing hypothesis speaker(s): %s"
                % ", ".join(sorted(missing))
            )
    elif optimal:
        matrix = _overlap_matrix(reference, hypothesis)
        mapping = optimal_speaker_map(matrix, reference_speakers, hypothesis_speakers)
        mode = "optimal"
    else:
        unknown = [s for s in hypothesis_speakers if s not in reference_speakers]
        if unknown:
            raise ValueError(
                "hypothesis speaker(s) %s do not occur in the reference; supply "
                "speaker_map or set optimal_mapping"
                % ", ".join(sorted(unknown))
            )
        mapping = {s: s for s in hypothesis_speakers}
        mode = "identity"

    matched = 0.0
    missed = 0.0
    false_alarm = 0.0
    confusion = 0.0
    total_reference_speech = 0.0

    boundaries = sorted(
        {s.start for s in reference} | {s.end for s in reference}
        | {s.start for s in hypothesis} | {s.end for s in hypothesis}
    )
    for index in range(len(boundaries) - 1):
        start = boundaries[index]
        end = boundaries[index + 1]
        duration = end - start
        if duration <= 0:
            continue
        middle = start + duration / 2.0
        ref_active = {s.speaker for s in reference if s.start <= middle < s.end}
        hyp_active = {s.speaker for s in hypothesis if s.start <= middle < s.end}
        if ref_active:
            total_reference_speech += duration
        if ref_active and not hyp_active:
            missed += duration
        elif hyp_active and not ref_active:
            false_alarm += duration
        elif ref_active and hyp_active:
            mapped = {mapping.get(s, "") for s in hyp_active}
            if mapped & ref_active:
                matched += duration
            else:
                confusion += duration

    if total_reference_speech == 0.0:
        der = None
        reason = "the reference has no speech (no positive-duration reference segment)"
    else:
        der = (missed + false_alarm + confusion) / total_reference_speech
        reason = None

    return DerResult(
        total_reference_speech=total_reference_speech,
        matched=matched,
        missed=missed,
        false_alarm=false_alarm,
        confusion=confusion,
        der=der,
        undefined_reason=reason,
        speaker_mapping=mapping,
        speaker_mapping_mode=mode,
        collar_seconds=collar_seconds,
    )