"""CLI exit codes, canonical bytes and malformed-input handling (no subprocess)."""

import contextlib
import io
import json
import os
import tempfile
import unittest

from asr_eval.cli import main

from tests import FIXTURES_DIR, load_fixture


class CliTests(unittest.TestCase):
    def setUp(self):
        self.input_path = os.path.join(FIXTURES_DIR, "example_input.json")
        self.output_path = os.path.join(FIXTURES_DIR, "example_output.json")

    def test_validate_only_success(self):
        stdout = io.StringIO()
        with contextlib.redirect_stdout(stdout):
            code = main([self.input_path, "--validate-only"])
        self.assertEqual(code, 0)
        self.assertIn("valid (sha256 ", stdout.getvalue())

    def test_stdout_matches_canonical_golden_bytes(self):
        stdout = io.StringIO()
        with contextlib.redirect_stdout(stdout):
            code = main([self.input_path])
        self.assertEqual(code, 0)
        with open(self.output_path, encoding="utf-8", newline="") as handle:
            expected = handle.read()
        self.assertEqual(stdout.getvalue(), expected)
        self.assertTrue(stdout.getvalue().endswith("\n"))

    def test_file_output_matches_stdout(self):
        with tempfile.TemporaryDirectory() as directory:
            destination = os.path.join(directory, "result.json")
            code = main([self.input_path, "-o", destination])
            self.assertEqual(code, 0)
            with open(destination, encoding="utf-8") as handle:
                actual = handle.read()
            with open(self.output_path, encoding="utf-8") as handle:
                self.assertEqual(actual, handle.read())

    def test_malformed_json_and_missing_file_return_two(self):
        with tempfile.TemporaryDirectory() as directory:
            malformed = os.path.join(directory, "bad.json")
            with open(malformed, "w", encoding="utf-8") as handle:
                handle.write("{not-json")
            for path in (malformed, os.path.join(directory, "missing.json")):
                stderr = io.StringIO()
                with contextlib.redirect_stderr(stderr):
                    code = main([path])
                self.assertEqual(code, 2)
                self.assertIn("cannot read input", stderr.getvalue())

    def test_schema_failure_returns_two_without_traceback(self):
        with tempfile.TemporaryDirectory() as directory:
            path = os.path.join(directory, "invalid.json")
            with open(path, "w", encoding="utf-8") as handle:
                json.dump({"schema_version": "1.0", "dataset": {"name": "x"}, "utterances": []}, handle)
            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                code = main([path])
            self.assertEqual(code, 2)
            self.assertIn("input does not conform", stderr.getvalue())
            self.assertNotIn("Traceback", stderr.getvalue())

    def test_scoring_rule_failure_returns_two_without_traceback(self):
        payload = load_fixture("example_input.json")
        payload["utterances"][9]["speaker_segments"]["speaker_map"] = {"h1": "A"}
        with tempfile.TemporaryDirectory() as directory:
            path = os.path.join(directory, "unmapped.json")
            with open(path, "w", encoding="utf-8") as handle:
                json.dump(payload, handle)
            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                code = main([path])
            self.assertEqual(code, 2)
            self.assertIn("cannot score input", stderr.getvalue())
            self.assertNotIn("Traceback", stderr.getvalue())


if __name__ == "__main__":
    unittest.main()
