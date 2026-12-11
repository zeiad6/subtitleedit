"""Timestamp pairing and percentile rules, with hand-computed expectations."""

import math
import unittest

from asr_eval.timestamps import parse_pairs, percentile, timestamp_stats

from tests import utterance


class PercentileTests(unittest.TestCase):
    def test_linear_interpolation(self):
        self.assertEqual(percentile([10, 0], 50), 5.0)
        self.assertEqual(percentile([0, 10], 95), 9.5)
        self.assertEqual(percentile([0, 10, 20, 30], 50), 15.0)
        self.assertAlmostEqual(percentile([0, 10, 20, 30], 95), 28.5)

    def test_bounds_and_singleton(self):
        self.assertEqual(percentile([4, 1, 3], 0), 1.0)
        self.assertEqual(percentile([4, 1, 3], 100), 4.0)
        self.assertEqual(percentile([7], 95), 7.0)
        self.assertIsNone(percentile([], 50))


class TimestampStatsTests(unittest.TestCase):
    def test_fixture_values(self):
        raw = utterance("u09-timestamps")["timestamps"]["pairs"]
        stats = timestamp_stats(parse_pairs(raw))
        self.assertEqual(stats.usable_pairs, 3)
        self.assertEqual(stats.skipped_pairs, 2)
        self.assertAlmostEqual(stats.mae, 2 / 15)
        self.assertAlmostEqual(stats.rmse, math.sqrt(0.08 / 3))
        self.assertAlmostEqual(stats.median, 0.2)
        self.assertAlmostEqual(stats.p95, 0.2)
        self.assertIsNone(stats.undefined_reason)

    def test_all_unusable_is_explained_null(self):
        stats = timestamp_stats([(1.0, None), (None, 2.0), (None, None)])
        self.assertEqual(stats.usable_pairs, 0)
        self.assertEqual(stats.skipped_pairs, 3)
        for value in (stats.mae, stats.rmse, stats.median, stats.p95):
            self.assertIsNone(value)
        self.assertIsNotNone(stats.undefined_reason)

    def test_empty_input_does_not_fabricate_zero_error(self):
        stats = timestamp_stats([])
        self.assertEqual(stats.usable_pairs, 0)
        self.assertEqual(stats.skipped_pairs, 0)
        self.assertIsNone(stats.mae)
        self.assertIsNotNone(stats.undefined_reason)

    def test_sign_becomes_absolute_error(self):
        stats = timestamp_stats([(2.0, 1.0), (2.0, 3.0)])
        self.assertEqual(stats.mae, 1.0)
        self.assertEqual(stats.rmse, 1.0)


if __name__ == "__main__":
    unittest.main()
