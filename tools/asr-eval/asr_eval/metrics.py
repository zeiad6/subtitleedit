"""Levenshtein edit counts, WER and CER.

Definitions used by this module (all pinned by ``tests/test_metrics.py``):

* The edit distance is the classic unit-cost Levenshtein distance between the
  reference sequence and the hypothesis sequence (substitution, deletion and
  insertion all cost 1; a match costs 0).
* WER operates on whitespace tokens, CER on non-whitespace characters (see
  :mod:`asr_eval.normalization`).
* ``rate = distance / reference_length`` - the denominator is the *reference*
  length, never the hypothesis length and never an average.
* Empty reference handling: if the reference is empty and the hypothesis is
  empty, the rate is a defined ``0.0``. If the reference is empty and the
  hypothesis is not, WER/CER is mathematically undefined (division by zero) and
  the rate is reported as ``None`` together with an explicit reason and the raw
  insertion count. It is never reported as ``0.0`` (a false perfect score) or as
  ``1.0`` (a false total failure).
* Alignment tie-break: several optimal alignments usually exist. The backtrace
  in :func:`edit_counts` prefers, in order, a diagonal move (match, then
  substitution), then a deletion, then an insertion. That makes the split of a
  distance into substitutions/deletions/insertions deterministic, so the same
  input always yields the same reported counts.
* Corpus aggregation sums numerators and denominators over utterances and reports
  the count of utterances whose rate was undefined. It never averages
  per-utterance rates: those weight a one-word utterance the same as a
  fifty-word one.
"""

from dataclasses import dataclass
from typing import Optional, Sequence

from . import NORMALIZED, STRICT
from .normalization import characters, tokens

# Guard against an accidental quadratic blow-up on a very long single
# utterance: 4,000,000 cells is about 2000 x 2000 units, which covers a normal
# sentence comfortably for WER and a paragraph for CER. The benchmark design
# (BENCHMARK.md) splits long clips per sentence, so a real run stays far below
# this. Exceeding it raises rather than silently swapping in an approximation.
MAX_ALIGNMENT_CELLS = 4_000_000


@dataclass(frozen=True)
class EditCounts:
    """Raw edit counts between two sequences."""

    substitutions: int
    deletions: int
    insertions: int
    reference_length: int

    @property
    def distance(self):
        return self.substitutions + self.deletions + self.insertions

    def to_dict(self):
        return {
            "substitutions": self.substitutions,
            "deletions": self.deletions,
            "insertions": self.insertions,
            "reference_length": self.reference_length,
            "distance": self.distance,
        }


@dataclass(frozen=True)
class ErrorRates:
    """Edit counts plus the rate derived from them, ``None`` when undefined."""

    substitutions: int
    deletions: int
    insertions: int
    reference_length: int
    rate: Optional[float]
    undefined_reason: Optional[str] = None

    @property
    def distance(self):
        return self.substitutions + self.deletions + self.insertions

    def to_dict(self):
        return {
            "substitutions": self.substitutions,
            "deletions": self.deletions,
            "insertions": self.insertions,
            "reference_length": self.reference_length,
            "distance": self.distance,
            "rate": self.rate,
            "undefined_reason": self.undefined_reason,
        }


def edit_counts(reference: Sequence, hypothesis: Sequence) -> EditCounts:
    """Deterministic Levenshtein counts between ``reference`` and ``hypothesis``.

    Both arguments are sequences of tokens (for WER) or single characters (for
    CER). The tie-break rule described in the module docstring makes the
    returned split reproducible.
    """
    n = len(reference)
    m = len(hypothesis)
    if n * m > MAX_ALIGNMENT_CELLS:
        raise ValueError(
            "alignment of %d x %d units exceeds MAX_ALIGNMENT_CELLS=%d; "
            "split the utterance (the benchmark design scores per sentence)"
            % (n, m, MAX_ALIGNMENT_CELLS)
        )

    # distance[i][j] = edit distance between reference[:i] and hypothesis[:j].
    distance = [[0] * (m + 1) for _ in range(n + 1)]
    for i in range(1, n + 1):
        distance[i][0] = i
    for j in range(1, m + 1):
        distance[0][j] = j
    for i in range(1, n + 1):
        row = distance[i]
        previous = distance[i - 1]
        ref_unit = reference[i - 1]
        for j in range(1, m + 1):
            cost = 0 if ref_unit == hypothesis[j - 1] else 1
            row[j] = min(
                previous[j] + 1,  # deletion of a reference unit
                row[j - 1] + 1,  # insertion of a hypothesis unit
                previous[j - 1] + cost,  # match or substitution
            )

    substitutions = 0
    deletions = 0
    insertions = 0
    i = n
    j = m
    while i > 0 or j > 0:
        if i > 0 and j > 0:
            same = reference[i - 1] == hypothesis[j - 1]
            diagonal = distance[i][j] == distance[i - 1][j - 1] + (0 if same else 1)
            if diagonal:
                if not same:
                    substitutions += 1
                i -= 1
                j -= 1
                continue
        if i > 0 and distance[i][j] == distance[i - 1][j] + 1:
            deletions += 1
            i -= 1
            continue
        insertions += 1
        j -= 1

    return EditCounts(
        substitutions=substitutions,
        deletions=deletions,
        insertions=insertions,
        reference_length=n,
    )


def error_rates(reference: Sequence, hypothesis: Sequence) -> ErrorRates:
    """Edit counts plus the rate, or ``None`` when the rate is undefined."""
    counts = edit_counts(reference, hypothesis)
    if counts.reference_length == 0:
        if counts.distance == 0:
            reason = None
        else:
            reason = (
                "reference is empty and the hypothesis is not: the rate is "
                "undefined (no reference length to divide by); the hypothesis "
                "contributes %d insertion(s)" % counts.insertions
            )
        return ErrorRates(
            substitutions=counts.substitutions,
            deletions=counts.deletions,
            insertions=counts.insertions,
            reference_length=0,
            rate=None if reason else 0.0,
            undefined_reason=reason,
        )
    return ErrorRates(
        substitutions=counts.substitutions,
        deletions=counts.deletions,
        insertions=counts.insertions,
        reference_length=counts.reference_length,
        rate=counts.distance / counts.reference_length,
    )


def wer_rate(reference_text: str, hypothesis_text: str, mode: str = STRICT) -> ErrorRates:
    """Word error rate between two strings under ``mode``."""
    return error_rates(tokens(reference_text, mode), tokens(hypothesis_text, mode))


def cer_rate(reference_text: str, hypothesis_text: str, mode: str = STRICT) -> ErrorRates:
    """Character error rate between two strings under ``mode``."""
    return error_rates(characters(reference_text, mode), characters(hypothesis_text, mode))


@dataclass(frozen=True)
class AggregateRates:
    """Corpus-level aggregation of per-utterance rates."""

    substitutions: int
    deletions: int
    insertions: int
    reference_length: int
    rate: Optional[float]
    undefined_reason: Optional[str]
    utterances_evaluated: int
    utterances_undefined: int

    @property
    def distance(self):
        return self.substitutions + self.deletions + self.insertions

    def to_dict(self):
        return {
            "substitutions": self.substitutions,
            "deletions": self.deletions,
            "insertions": self.insertions,
            "reference_length": self.reference_length,
            "distance": self.distance,
            "rate": self.rate,
            "undefined_reason": self.undefined_reason,
            "utterances_evaluated": self.utterances_evaluated,
            "utterances_undefined": self.utterances_undefined,
        }


def aggregate_rates(rates) -> AggregateRates:
    """Sum numerators and denominators over the defined ``rates``.

    Utterances whose rate is undefined (empty reference) are counted in
    ``utterances_undefined`` and excluded from the sums, never silently dropped
    and never treated as zero.
    """
    substitutions = deletions = insertions = length = 0
    evaluated = 0
    undefined = 0
    for item in rates:
        if item.rate is None:
            undefined += 1
            continue
        substitutions += item.substitutions
        deletions += item.deletions
        insertions += item.insertions
        length += item.reference_length
        evaluated += 1
    if length == 0:
        reason = None
        if undefined:
            reason = (
                "%d utterance(s) had an undefined rate (empty reference) and no "
                "utterance with a defined rate remained to aggregate" % undefined
            )
            rate = None
        elif evaluated:
            # Empty reference + empty hypothesis is a defined perfect match.
            # A corpus containing only such utterances has no errors and no
            # undefined rows, not an unexplained null; undefined rows were excluded above.
            rate = 0.0
        else:
            reason = "no utterances were supplied"
            rate = None
    else:
        reason = None
        rate = (substitutions + deletions + insertions) / length
    return AggregateRates(
        substitutions=substitutions,
        deletions=deletions,
        insertions=insertions,
        reference_length=length,
        rate=rate,
        undefined_reason=reason,
        utterances_evaluated=evaluated,
        utterances_undefined=undefined,
    )