"""End-to-end harness results, independent golden values and output schema."""

import hashlib
import json
import math
import os
import unittest

from asr_eval.evaluate import evaluate
from asr_eval.schema import load_schema, validate

from tests import FIXTURES_DIR, load_fixture


class HarnessGoldenTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.payload = load_fixture("example_input.json")
        raw = open(os.path.join(FIXTURES_DIR, "example_input.json"), "rb").read()
        cls.sha256 = hashlib.sha256(raw).hexdigest()
        cls.result = evaluate(cls.payload, input_sha256=cls.sha256)

    def by_id(self, utterance_id):
        return next(item for item in self.result["utterances"] if item["id"] == utterance_id)

    def test_aggregate_golden_values(self):
        expected = {
            "strict": {"wer": (8, 22), "cer": (15, 103)},
            "normalized": {"wer": (1, 22), "cer": (1, 92)},
        }
        for mode, metrics in expected.items():
            for metric, (distance, denominator) in metrics.items():
                value = self.result["aggregate"][mode][metric]
                self.assertEqual(value["distance"], distance, (mode, metric))
                self.assertEqual(value["reference_length"], denominator, (mode, metric))
                self.assertEqual(value["rate"], distance / denominator, (mode, metric))
                self.assertEqual(value["utterances_undefined"], 1, (mode, metric))

    def test_timestamp_golden_values(self):
        value = self.by_id("u09-timestamps")["timestamps"]
        self.assertEqual(value["usable_pairs"], 3)
        self.assertEqual(value["skipped_pairs"], 2)
        self.assertAlmostEqual(value["mae"], 2 / 15)
        self.assertAlmostEqual(value["rmse"], math.sqrt(0.08 / 3))
        self.assertAlmostEqual(value["median"], 0.2)
        self.assertAlmostEqual(value["p95"], 0.2)

    def test_der_golden_values_for_provided_and_optimal_maps(self):
        for utterance_id in ("u10-speaker-provided-map", "u11-speaker-optimal-mapping"):
            value = self.by_id(utterance_id)["diarization"]
            self.assertEqual(value["total_reference_speech"], 7, utterance_id)
            self.assertEqual(value["matched"], 6, utterance_id)
            self.assertEqual(value["missed"], 1, utterance_id)
            self.assertEqual(value["false_alarm"], 0, utterance_id)
            self.assertEqual(value["confusion"], 0, utterance_id)
            self.assertEqual(value["der"], 1 / 7, utterance_id)
            self.assertEqual(value["speaker_mapping"], {"h1": "A", "h2": "B"})

    def test_undefined_empty_reference_is_not_a_perfect_score(self):
        value = self.by_id("u08-empty-reference")["text"]
        for mode in ("strict", "normalized"):
            for metric in ("wer", "cer"):
                self.assertIsNone(value[mode][metric]["rate"])
                self.assertEqual(value[mode][metric]["insertions"], 1 if metric == "wer" else 4)
                self.assertIsNotNone(value[mode][metric]["undefined_reason"])

    def test_output_conforms_and_preserves_evidence(self):
        self.assertEqual(validate(self.result, load_schema("output")), [])
        self.assertEqual(self.result["input"]["sha256"], self.sha256)
        self.assertEqual(self.result["input"]["dataset"]["name"], "synthetic-fixture")
        self.assertEqual(self.result["input"]["models"], self.payload["models"])
        self.assertIn("no model was run", self.result["input"]["models"][0]["hash_source"])

    def test_checked_in_golden_document_is_current(self):
        self.assertEqual(self.result, load_fixture("example_output.json"))

    def test_repeated_evaluation_is_deterministic(self):
        repeated = evaluate(self.payload, input_sha256=self.sha256)
        self.assertEqual(
            json.dumps(repeated, ensure_ascii=False, sort_keys=True),
            json.dumps(self.result, ensure_ascii=False, sort_keys=True),
        )


if __name__ == "__main__":
    unittest.main()
