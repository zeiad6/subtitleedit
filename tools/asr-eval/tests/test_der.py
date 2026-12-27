"""Timeline DER components, speaker mapping, collars and undefined cases."""

import unittest

from asr_eval.der import (
    MAX_SPEAKERS,
    SpeakerSegment,
    apply_collar,
    der_result,
    optimal_speaker_map,
)


def segment(speaker, start, end):
    return SpeakerSegment(speaker=speaker, start=start, end=end)


class DerTimelineTests(unittest.TestCase):
    def test_missed_false_alarm_confusion_and_match(self):
        # Reference: A 0-4, B 4-6. Hypothesis: h1 0-2, h2 2-5, h3 6-7.
        # 0-2 matched (2); 2-4 confusion (2); 4-5 matched (1);
        # 5-6 missed (1); 6-7 false alarm (1). DER = 4/6.
        result = der_result(
            [segment("A", 0, 4), segment("B", 4, 6)],
            [segment("h1", 0, 2), segment("h2", 2, 5), segment("h3", 6, 7)],
            speaker_map={"h1": "A", "h2": "B", "h3": "A"},
        )
        self.assertEqual(result.total_reference_speech, 6)
        self.assertEqual(result.matched, 3)
        self.assertEqual(result.missed, 1)
        self.assertEqual(result.false_alarm, 1)
        self.assertEqual(result.confusion, 2)
        self.assertEqual(result.der, 4 / 6)
        self.assertEqual(result.speaker_mapping_mode, "provided")

    def test_fixture_overlap_union_is_not_double_counted(self):
        # Reference union is 0-7, hypothesis union is 0-6: six seconds match,
        # the final reference second is missed. Overlap at 3-4 counts once.
        result = der_result(
            [segment("A", 0, 4), segment("B", 3, 7)],
            [segment("h1", 0, 4), segment("h2", 3.5, 6)],
            speaker_map={"h1": "A", "h2": "B"},
        )
        self.assertEqual(result.total_reference_speech, 7)
        self.assertEqual(result.matched, 6)
        self.assertEqual(result.missed, 1)
        self.assertEqual(result.false_alarm, 0)
        self.assertEqual(result.confusion, 0)
        self.assertEqual(result.der, 1 / 7)

    def test_zero_duration_segments_do_not_create_speech(self):
        result = der_result([segment("A", 1, 1)], [])
        self.assertEqual(result.total_reference_speech, 0)
        self.assertIsNone(result.der)
        self.assertIsNotNone(result.undefined_reason)

    def test_no_reference_speech_has_null_der_and_raw_false_alarm(self):
        result = der_result([], [segment("A", 0, 2)], optimal=True)
        self.assertEqual(result.total_reference_speech, 0)
        self.assertEqual(result.false_alarm, 2)
        self.assertIsNone(result.der)
        self.assertIsNotNone(result.undefined_reason)


class SpeakerMappingTests(unittest.TestCase):
    def test_identity_mapping(self):
        result = der_result([segment("A", 0, 1)], [segment("A", 0, 1)])
        self.assertEqual(result.speaker_mapping, {"A": "A"})
        self.assertEqual(result.speaker_mapping_mode, "identity")
        self.assertEqual(result.der, 0)

    def test_unknown_identity_label_is_an_error(self):
        with self.assertRaisesRegex(ValueError, "supply speaker_map"):
            der_result([segment("A", 0, 1)], [segment("other", 0, 1)])

    def test_missing_provided_label_is_an_error(self):
        with self.assertRaisesRegex(ValueError, "missing hypothesis"):
            der_result(
                [segment("A", 0, 1)],
                [segment("h1", 0, 1)],
                speaker_map={"different": "A"},
            )

    def test_optimal_mapping_uses_overlap(self):
        result = der_result(
            [segment("A", 0, 4), segment("B", 3, 7)],
            [segment("h1", 0, 4), segment("h2", 3.5, 6)],
            optimal=True,
        )
        self.assertEqual(result.speaker_mapping, {"h1": "A", "h2": "B"})
        self.assertEqual(result.speaker_mapping_mode, "optimal")
        self.assertEqual(result.matched, 6)
        self.assertEqual(result.der, 1 / 7)

    def test_optimal_tie_break_is_deterministic(self):
        matrix = {("A", "h1"): 1.0, ("B", "h1"): 1.0}
        first = optimal_speaker_map(matrix, ["B", "A"], ["h1"])
        second = optimal_speaker_map(matrix, ["A", "B"], ["h1"])
        self.assertEqual(first, {"h1": "A"})
        self.assertEqual(first, second)

    def test_optimal_mapping_speaker_limit_is_explicit(self):
        with self.assertRaisesRegex(ValueError, "at most"):
            optimal_speaker_map({}, ["A"], ["h%d" % i for i in range(MAX_SPEAKERS + 1)])


class CollarTests(unittest.TestCase):
    def test_collar_merges_only_near_same_speaker_segments(self):
        segments = [segment("A", 0, 1), segment("B", 1.1, 2), segment("A", 1.2, 2)]
        merged = apply_collar(segments, 0.25)
        self.assertEqual(merged, [segment("A", 0, 1), segment("B", 1.1, 2), segment("A", 1.2, 2)])
        same_speaker = apply_collar([segment("A", 0, 1), segment("A", 1.2, 2)], 0.25)
        self.assertEqual(same_speaker, [segment("A", 0, 2)])

    def test_gap_equal_to_collar_is_not_merged(self):
        segments = [segment("A", 0, 1), segment("A", 1.25, 2)]
        self.assertEqual(apply_collar(segments, 0.25), segments)


if __name__ == "__main__":
    unittest.main()
