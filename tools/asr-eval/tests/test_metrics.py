"""Levenshtein counts, WER / CER, empty-reference handling, aggregation.

Expected values are hand-computed and asserted as exact integers or exact
float divisions (``2 / 3`` compares bit-identically when both sides compute the
same division, so an exact assertEqual is stronger than assertAlmostEqual).
"""

import unittest

from asr_eval.metrics import (
    MAX_ALIGNMENT_CELLS,
    EditCounts,
    aggregate_rates,
    cer_rate,
    edit_counts,
    error_rates,
    wer_rate,
)
from asr_eval.normalization import STRICT, tokens

from tests import text_case, utterance


class EditCountsTests(unittest.TestCase):
    def test_perfect_match(self):
        counts = edit_counts(["the", "cat", "sat"], ["the", "cat", "sat"])
        self.assertEqual(
            counts.to_dict(),
            {
                "substitutions": 0,
                "deletions": 0,
                "insertions": 0,
                "reference_length": 3,
                "distance": 0,
            },
        )

    def test_single_substitution(self):
        counts = edit_counts(["the", "cat"], ["the", "bat"])
        self.assertEqual((counts.substitutions, counts.deletions, counts.insertions), (1, 0, 0))
        self.assertEqual(counts.distance, 1)

    def test_all_deletions(self):
        counts = edit_counts(["a", "b", "c"], [])
        self.assertEqual((counts.substitutions, counts.deletions, counts.insertions), (0, 3, 0))

    def test_all_insertions(self):
        counts = edit_counts([], ["x", "y"])
        self.assertEqual((counts.substitutions, counts.deletions, counts.insertions), (0, 0, 2))
        self.assertEqual(counts.reference_length, 0)
        self.assertEqual(counts.distance, 2)

    def test_mixed_counts(self):
        # ref: the quick brown fox ; hyp: a quick brown fox jumps
        reference = "the quick brown fox".split()
        hypothesis = "a quick brown fox jumps".split()
        counts = edit_counts(reference, hypothesis)
        self.assertEqual((counts.substitutions, counts.deletions, counts.insertions), (1, 0, 1))
        self.assertEqual(counts.distance, 2)

    def test_tie_break_is_deterministic_substitution_first(self):
        # ref [a b] vs hyp [b a]: two optimal alignments exist (2 substitutions,
        # or 1 deletion + 1 insertion). The documented tie-break picks diagonal
        # first, so the reported split must always be 2 substitutions.
        first = edit_counts(["a", "b"], ["b", "a"])
        second = edit_counts(["a", "b"], ["b", "a"])
        self.assertEqual(first, second)
        self.assertEqual((first.substitutions, first.deletions, first.insertions), (2, 0, 0))
        self.assertEqual(first.distance, 2)
        # Distance is tie-break independent.
        self.assertEqual(
            edit_counts(["a", "b", "c"], ["c", "b", "a"]).distance, 2
        )

    def test_distance_is_symmetric(self):
        for reference, hypothesis in (
            (["a", "b", "c"], ["a", "c"]),
            (["كَلَّ"], ["كل"]),
            ([], ["x"]),
        ):
            self.assertEqual(
                edit_counts(reference, hypothesis).distance,
                edit_counts(hypothesis, reference).distance,
            )

    def test_alignment_guard_raises(self):
        with self.assertRaises(ValueError):
            edit_counts(["x"] * 2001, ["y"] * 2001)


class WerTests(unittest.TestCase):
    def test_exact_rate_is_exact_division(self):
        self.assertEqual(wer_rate("a b c d", "a b x d", STRICT).rate, 1 / 4)
        self.assertEqual(wer_rate("قال مرحبا", "قال مرحبا", STRICT).rate, 0.0)

    def test_strict_versus_normalized_on_fixture_cases(self):
        diacritics = text_case("diacritics")
        self.assertEqual(
            wer_rate(diacritics["reference"], diacritics["hypothesis"], "strict").rate, 1.0
        )
        self.assertEqual(
            wer_rate(diacritics["reference"], diacritics["hypothesis"], "normalized").rate, 0.0
        )
        punctuation = text_case("punctuation-arabic")
        self.assertEqual(
            wer_rate(punctuation["reference"], punctuation["hypothesis"], "strict").rate, 2 / 4
        )
        self.assertEqual(
            wer_rate(punctuation["reference"], punctuation["hypothesis"], "normalized").rate, 0.0
        )

    def test_example_input_utterances_strict_rates(self):
        expected = {
            "u01-identical-control": 0.0,
            "u02-diacritics": 1.0,
            "u03-tatweel": 1.0,
            "u04-alef-hamza": 1 / 3,
            "u05-yeh-preserved": 1.0,
            "u06-ascii-case": 2 / 3,
            "u07-punctuation-arabic": 2 / 4,
            "u08-empty-reference": None,
            "u09-timestamps": 0.0,
            "u10-speaker-provided-map": 0.0,
            "u11-speaker-optimal-mapping": 0.0,
        }
        payload = load_example_input()
        for utterance_item in payload["utterances"]:
            rates = wer_rate(
                utterance_item["reference_text"],
                utterance_item["hypothesis_text"],
                "strict",
            )
            self.assertEqual(rates.rate, expected[utterance_item["id"]], utterance_item["id"])

    def test_example_input_utterances_normalized_rates(self):
        expected = {
            "u01-identical-control": 0.0,
            "u02-diacritics": 0.0,
            "u03-tatweel": 0.0,
            "u04-alef-hamza": 0.0,
            "u05-yeh-preserved": 1.0,
            "u06-ascii-case": 0.0,
            "u07-punctuation-arabic": 0.0,
            "u08-empty-reference": None,
            "u09-timestamps": 0.0,
            "u10-speaker-provided-map": 0.0,
            "u11-speaker-optimal-mapping": 0.0,
        }
        payload = load_example_input()
        for utterance_item in payload["utterances"]:
            rates = wer_rate(
                utterance_item["reference_text"],
                utterance_item["hypothesis_text"],
                "normalized",
            )
            self.assertEqual(rates.rate, expected[utterance_item["id"]], utterance_item["id"])


class CerTests(unittest.TestCase):
    def test_whitespace_is_not_a_character(self):
        rates = cer_rate("قال مرحبا", "قال مرحبا", STRICT)
        self.assertEqual(rates.reference_length, 8)
        self.assertEqual(rates.rate, 0.0)

    def test_punctuation_is_a_character_in_strict_mode(self):
        strict = cer_rate("a.b", "ab", "strict")
        self.assertEqual(strict.reference_length, 3)
        self.assertEqual((strict.substitutions, strict.deletions, strict.insertions), (0, 1, 0))
        self.assertEqual(strict.rate, 1 / 3)
        self.assertEqual(cer_rate("a.b", "ab", "normalized").rate, 0.0)

    def test_diacritics_are_characters_in_strict_mode(self):
        case = text_case("diacritics")
        strict = cer_rate(case["reference"], case["hypothesis"], "strict")
        self.assertEqual(strict.reference_length, 5)
        self.assertEqual(strict.deletions, 3)
        self.assertEqual(strict.rate, 3 / 5)
        normalized = cer_rate(case["reference"], case["hypothesis"], "normalized")
        self.assertEqual(normalized.reference_length, 2)
        self.assertEqual(normalized.rate, 0.0)

    def test_example_input_cer_reference_lengths(self):
        expected = {
            "u01-identical-control": 8,
            "u02-diacritics": 2,
            "u03-tatweel": 5,
            "u04-alef-hamza": 12,
            "u05-yeh-preserved": 5,
            "u06-ascii-case": 13,
            "u07-punctuation-arabic": 13,
            "u09-timestamps": 16,
            "u10-speaker-provided-map": 9,
            "u11-speaker-optimal-mapping": 9,
        }
        for item in load_example_input()["utterances"]:
            rates = cer_rate(item["reference_text"], item["hypothesis_text"], "normalized")
            if item["id"] in expected:
                self.assertEqual(rates.reference_length, expected[item["id"]], item["id"])


class EmptyReferenceTests(unittest.TestCase):
    def test_empty_reference_nonempty_hypothesis_is_undefined(self):
        case = text_case("empty-reference-nonempty-hypothesis")
        for mode in ("strict", "normalized"):
            rates = wer_rate(case["reference"], case["hypothesis"], mode)
            self.assertIsNone(rates.rate)
            self.assertEqual(rates.insertions, len(tokens(case["hypothesis"], mode)))
            self.assertIsNotNone(rates.undefined_reason)
            char_rates = cer_rate(case["reference"], case["hypothesis"], mode)
            self.assertIsNone(char_rates.rate)
            self.assertIsNotNone(char_rates.undefined_reason)

    def test_empty_both_is_defined_zero(self):
        case = text_case("empty-both")
        for mode in ("strict", "normalized"):
            self.assertEqual(wer_rate(case["reference"], case["hypothesis"], mode).rate, 0.0)
            self.assertEqual(cer_rate(case["reference"], case["hypothesis"], mode).rate, 0.0)
            self.assertIsNone(
                wer_rate(case["reference"], case["hypothesis"], mode).undefined_reason
            )

    def test_never_reports_zero_or_one_for_undefined(self):
        rates = error_rates([], ["x"])
        self.assertIsNone(rates.rate)
        self.assertNotEqual(rates.rate, 0.0)
        self.assertNotEqual(rates.rate, 1.0)


class AggregateTests(unittest.TestCase):
    def test_corpus_sums_not_mean_of_means(self):
        # One 1-word utterance with 1 error and one 10-word utterance with 1
        # error: the mean of rates would be 0.55; the corpus rate is 2/11.
        rates = [error_rates(["a"], ["b"]), error_rates(["a"] * 10, ["a"] * 9 + ["b"])]
        aggregate = aggregate_rates(rates)
        self.assertEqual(aggregate.rate, 2 / 11)
        self.assertEqual(aggregate.reference_length, 11)
        self.assertEqual(aggregate.substitutions, 2)

    def test_example_input_aggregate_wer(self):
        payload = load_example_input()
        strict = aggregate_rates(
            [
                wer_rate(u["reference_text"], u["hypothesis_text"], "strict")
                for u in payload["utterances"]
            ]
        )
        self.assertEqual(strict.reference_length, 22)
        self.assertEqual(strict.substitutions + strict.deletions + strict.insertions, 8)
        self.assertEqual(strict.rate, 8 / 22)
        self.assertEqual(strict.utterances_undefined, 1)

        normalized = aggregate_rates(
            [
                wer_rate(u["reference_text"], u["hypothesis_text"], "normalized")
                for u in payload["utterances"]
            ]
        )
        self.assertEqual(normalized.reference_length, 22)
        self.assertEqual(normalized.rate, 1 / 22)

    def test_example_input_aggregate_cer(self):
        payload = load_example_input()
        expected = {"strict": (15, 103), "normalized": (1, 92)}
        for mode, (distance, reference_length) in expected.items():
            aggregate = aggregate_rates(
                [
                    cer_rate(u["reference_text"], u["hypothesis_text"], mode)
                    for u in payload["utterances"]
                ]
            )
            self.assertEqual(aggregate.distance, distance, mode)
            self.assertEqual(aggregate.reference_length, reference_length, mode)
            self.assertEqual(aggregate.rate, distance / reference_length, mode)
            self.assertEqual(aggregate.utterances_undefined, 1, mode)

    def test_aggregate_skips_undefined_and_counts_them(self):
        rates = [
            wer_rate("a b", "a b"),
            wer_rate("", "x"),
            wer_rate("c d", "c d"),
        ]
        aggregate = aggregate_rates(rates)
        self.assertEqual(aggregate.utterances_evaluated, 2)
        self.assertEqual(aggregate.utterances_undefined, 1)
        self.assertEqual(aggregate.rate, 0.0)
        self.assertIsNone(aggregate.undefined_reason)

    def test_aggregate_with_nothing_defined_is_null(self):
        aggregate = aggregate_rates([wer_rate("", "x"), wer_rate("", "y")])
        self.assertIsNone(aggregate.rate)
        self.assertEqual(aggregate.utterances_undefined, 2)
        self.assertIsNotNone(aggregate.undefined_reason)

    def test_aggregate_of_defined_empty_matches_is_zero(self):
        aggregate = aggregate_rates([wer_rate("", ""), cer_rate("", "")])
        self.assertEqual(aggregate.rate, 0.0)
        self.assertEqual(aggregate.utterances_evaluated, 2)
        self.assertIsNone(aggregate.undefined_reason)

    def test_aggregate_of_no_utterances_is_explained_null(self):
        aggregate = aggregate_rates([])
        self.assertIsNone(aggregate.rate)
        self.assertEqual(aggregate.utterances_evaluated, 0)
        self.assertIsNotNone(aggregate.undefined_reason)

    def test_edit_counts_dataclass_immutable(self):
        counts = EditCounts(0, 0, 0, 0)
        with self.assertRaises(Exception):
            counts.substitutions = 1


def load_example_input():
    from tests import load_fixture

    return load_fixture("example_input.json")


if __name__ == "__main__":
    unittest.main()