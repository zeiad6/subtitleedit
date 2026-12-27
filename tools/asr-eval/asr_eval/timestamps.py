"""Timestamp error statistics.

Input is a list of pairs, each pair being a reference time and a hypothesis time
in seconds. A pair where either side is missing (``None``) cannot produce an
error, so it is *skipped* and counted in ``skipped_pairs`` - it is never treated
as zero error and never silently dropped. When no pair is usable, every
statistic is ``None`` with a recorded reason; nothing is fabricated.

Percentile method: linear interpolation between the two closest ranks, i.e.
``rank = (p / 100) * (n - 1)`` over the ascending sample, then
``x[floor(rank)] + (rank - floor(rank)) * (x[ceil(rank)] - x[floor(rank)])``.
This is the "inclusive" / linear method (the one ``numpy.percentile`` uses by
default), and it is why ``median`` equals ``percentile(..., 50)``: for an even
sample size it is the mean of the two middle values.
"""

import math
from dataclasses import dataclass
from typing import List, Optional, Tuple


def percentile(values, p):
    """Linear-interpolation percentile (see module docstring). ``None`` if empty."""
    ordered = sorted(values)
    n = len(ordered)
    if n == 0:
        return None
    if n == 1:
        return float(ordered[0])
    rank = (p / 100.0) * (n - 1)
    low = math.floor(rank)
    high = math.ceil(rank)
    if low == high:
        return float(ordered[low])
    fraction = rank - low
    return ordered[low] + (ordered[high] - ordered[low]) * fraction


def mean(values):
    return math.fsum(values) / len(values) if values else None


def rms(values):
    return math.sqrt(math.fsum(v * v for v in values) / len(values)) if values else None


@dataclass(frozen=True)
class TimestampStats:
    """Error statistics over the usable pairs only."""

    usable_pairs: int
    skipped_pairs: int
    mae: Optional[float]
    rmse: Optional[float]
    median: Optional[float]
    p95: Optional[float]
    undefined_reason: Optional[str] = None

    def to_dict(self):
        return {
            "usable_pairs": self.usable_pairs,
            "skipped_pairs": self.skipped_pairs,
            "mae": self.mae,
            "rmse": self.rmse,
            "median": self.median,
            "p95": self.p95,
            "undefined_reason": self.undefined_reason,
        }


def timestamp_stats(pairs) -> TimestampStats:
    """Statistics over ``pairs`` of ``(reference_seconds, hypothesis_seconds)``.

    Absolute error is used for every statistic, so the sign of the hypothesis
    bias is not visible here by design; the paired list is retained in the input
    document for anyone who needs the signed residuals.
    """
    usable: List[float] = []
    skipped = 0
    for reference, hypothesis in pairs:
        if reference is None or hypothesis is None:
            skipped += 1
            continue
        usable.append(abs(float(hypothesis) - float(reference)))

    if not usable:
        reason = "no pair had both a reference and a hypothesis timestamp"
        return TimestampStats(
            usable_pairs=0,
            skipped_pairs=skipped,
            mae=None,
            rmse=None,
            median=None,
            p95=None,
            undefined_reason=reason,
        )
    return TimestampStats(
        usable_pairs=len(usable),
        skipped_pairs=skipped,
        mae=mean(usable),
        rmse=rms(usable),
        median=percentile(usable, 50),
        p95=percentile(usable, 95),
    )


def parse_pairs(raw_pairs) -> List[Tuple[Optional[float], Optional[float]]]:
    """Convert validated JSON pairs into ``(reference, hypothesis)`` tuples."""
    return [
        (pair.get("reference_seconds"), pair.get("hypothesis_seconds"))
        for pair in raw_pairs
    ]