"""The shipped schemas and the deliberately small stdlib validator stay in sync."""

import math
import unittest

from asr_eval.evaluate import evaluate
from asr_eval.schema import SUPPORTED_KEYWORDS, check_keyword_set, load_schema, validate

from tests import load_fixture


class ShippedSchemaTests(unittest.TestCase):
    def test_schemas_use_only_the_implemented_keyword_subset(self):
        for name in ("input", "output"):
            schema = load_schema(name)
            self.assertLessEqual(check_keyword_set(schema), SUPPORTED_KEYWORDS, name)

    def test_example_input_and_generated_output_conform(self):
        payload = load_fixture("example_input.json")
        self.assertEqual(validate(payload, load_schema("input")), [])
        result = evaluate(payload, input_sha256="abc123")
        self.assertEqual(validate(result, load_schema("output")), [])

    def test_empty_reference_speaker_list_is_valid(self):
        payload = load_fixture("example_input.json")
        item = payload["utterances"][0]
        item["speaker_segments"] = {"reference": [], "hypothesis": []}
        self.assertEqual(validate(payload, load_schema("input")), [])
        result = evaluate(payload)
        self.assertIsNone(result["utterances"][0]["diarization"]["der"])
        self.assertEqual(validate(result, load_schema("output")), [])

    def test_audio_requires_duration_when_present(self):
        payload = load_fixture("example_input.json")
        payload["utterances"][0]["audio"] = {"path": "missing-duration.wav"}
        errors = validate(payload, load_schema("input"))
        self.assertTrue(any("duration_seconds" in error for error in errors), errors)


class ValidatorTests(unittest.TestCase):
    def test_required_and_additional_properties(self):
        schema = {
            "type": "object",
            "required": ["id"],
            "properties": {"id": {"type": "string", "minLength": 1}},
            "additionalProperties": False,
        }
        self.assertEqual(validate({"id": "x"}, schema), [])
        self.assertEqual(len(validate({}, schema)), 1)
        self.assertEqual(len(validate({"id": "x", "extra": 1}, schema)), 1)
        self.assertEqual(len(validate({"id": ""}, schema)), 1)

    def test_boolean_is_not_an_integer_or_number(self):
        self.assertEqual(len(validate(True, {"type": "integer"})), 1)
        self.assertEqual(len(validate(False, {"type": "number"})), 1)
        self.assertEqual(validate(1, {"type": "integer"}), [])
        self.assertEqual(validate(1.5, {"type": "number"}), [])

    def test_non_finite_numbers_are_rejected(self):
        for value in (math.nan, math.inf, -math.inf):
            self.assertEqual(len(validate(value, {"type": "number"})), 1)
        self.assertEqual(validate(10**1000, {"type": "number"}), [])

    def test_local_references_and_additional_property_schema(self):
        schema = {
            "type": "object",
            "additionalProperties": {"$ref": "#/$defs/nonnegative"},
            "$defs": {"nonnegative": {"type": "number", "minimum": 0}},
        }
        self.assertEqual(validate({"a": 0, "b": 2.5}, schema), [])
        self.assertEqual(len(validate({"a": -1}, schema)), 1)

    def test_array_items_enum_const_and_minima(self):
        schema = {
            "type": "array",
            "minItems": 2,
            "items": {"enum": ["strict", "normalized"]},
        }
        self.assertEqual(validate(["strict", "normalized"], schema), [])
        self.assertEqual(len(validate(["strict"], schema)), 1)
        self.assertEqual(len(validate(["strict", "other"], schema)), 1)
        self.assertEqual(len(validate("2", {"const": "1.0"})), 1)


if __name__ == "__main__":
    unittest.main()
