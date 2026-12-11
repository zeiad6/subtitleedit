"""Synthetic tests for ab_summary; no benchmark or product process is run."""

import contextlib
import io
import json
import pathlib
import tempfile
import unittest

import ab_summary


class AbSummaryTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self.temporary.name)
        self.env = self.root / "env"
        self.env.mkdir()
        (self.env / "candidate.json").write_text('{"commit":"candidate-sha"}\n', encoding="utf-8")
        (self.env / "baseline.json").write_text('{"commit":"baseline-sha"}\n', encoding="utf-8")
        (self.env / "input.sha256").write_text("abc123  big.srt\n", encoding="utf-8")

    def tearDown(self):
        self.temporary.cleanup()

    def write_run(self, label, means=None, halfwidths=None, ns=None):
        means = means or {}
        halfwidths = halfwidths or {}
        ns = ns or {}
        directory = self.root / label
        directory.mkdir(parents=True, exist_ok=True)
        benchmarks = []
        for method, mean in means.items():
            halfwidth = halfwidths.get(method, mean * 0.01)
            n = ns.get(method, 20)
            benchmarks.append(
                {
                    "Method": method,
                    "Statistics": {
                        "N": n,
                        "Mean": mean,
                        "StandardError": 1.0,
                        "StandardDeviation": 4.0,
                        "ConfidenceInterval": {
                            "N": n,
                            "Mean": mean,
                            "Margin": halfwidth,
                            "Lower": mean - halfwidth,
                            "Upper": mean + halfwidth,
                        },
                    },
                    "Measurements": [{"IterationMode": "Workload", "Nanoseconds": mean}],
                }
            )
        report = directory / "UiBenchmarks.SeConvEndToEndBenchmarks-report-full.json"
        report.write_text(
            json.dumps({"HostEnvironmentInfo": {"OsVersion": "synthetic"}, "Benchmarks": benchmarks}),
            encoding="utf-8",
        )
        return directory

    def valid_runs(self):
        common_control = {ab_summary.CONTROL_METHOD: 100.0}
        return {
            "candidate-1": self.write_run(
                "candidate-1", {**common_control, "Convert": 150.0, "SubRipWrite": 150.0},
                halfwidths={"SubRipWrite": 30.0},
            ),
            "baseline": self.write_run(
                "baseline", {**common_control, "Convert": 200.0, "SubRipWrite": 200.0},
                halfwidths={"SubRipWrite": 30.0},
            ),
            "candidate-2": self.write_run(
                "candidate-2", {**common_control, "Convert": 150.0, "SubRipWrite": 150.0},
                halfwidths={"SubRipWrite": 30.0},
            ),
        }

    def invoke(self, runs):
        out_json = self.root / "summary.json"
        out_markdown = self.root / "summary.md"
        step_summary = self.root / "step.md"
        argv = []
        for label in ab_summary.REQUIRED_RUNS:
            argv.extend(["--run", "%s=%s" % (label, runs[label])])
        argv.extend(
            [
                "--env-dir", str(self.env),
                "--out-json", str(out_json),
                "--out-markdown", str(out_markdown),
                "--step-summary", str(step_summary),
            ]
        )
        stdout = io.StringIO()
        stderr = io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            code = ab_summary.main(argv)
        result = json.loads(out_json.read_text(encoding="utf-8")) if out_json.exists() else None
        markdown = out_markdown.read_text(encoding="utf-8") if out_markdown.exists() else ""
        return code, result, markdown, step_summary, stderr.getvalue()

    def test_faster_and_confidence_overlap_no_difference(self):
        code, result, markdown, step_summary, stderr = self.invoke(self.valid_runs())
        self.assertEqual(code, 0, stderr)
        self.assertTrue(result["control_stable"])
        self.assertEqual(result["methods"]["Convert"]["decision"], "faster")
        self.assertEqual(
            result["methods"]["SubRipWrite"]["decision"], ab_summary.NO_DIFFERENCE
        )
        self.assertIn(ab_summary.MEMORY_WARNING, markdown)
        self.assertIn("not TOST", markdown)
        self.assertEqual(step_summary.read_text(encoding="utf-8"), markdown)
        self.assertEqual(result["environment"]["candidate"]["document"]["commit"], "candidate-sha")
        self.assertEqual(result["environment"]["input_sha256"], "abc123  big.srt")
        self.assertEqual(result["methods"]["Convert"]["raw"]["baseline"]["n"], 20)

    def test_control_drift_blocks_every_performance_label(self):
        runs = self.valid_runs()
        for label in ("candidate-1", "candidate-2"):
            (self.root / label).rename(self.root / (label + "-old"))
            runs[label] = self.write_run(
                label,
                {ab_summary.CONTROL_METHOD: 110.0, "Convert": 150.0, "SubRipWrite": 150.0},
                halfwidths={ab_summary.CONTROL_METHOD: 1.0},
            )
        code, result, _, _, stderr = self.invoke(runs)
        self.assertEqual(code, 0, stderr)
        self.assertFalse(result["control_stable"])
        for method in ("Convert", "SubRipWrite"):
            self.assertEqual(result["methods"][method]["decision"], ab_summary.NO_DIFFERENCE)
            self.assertIn("SubRipParseControl drift gate failed", result["methods"][method]["reasons"])

    def test_candidate_disagreement_blocks_difference(self):
        runs = self.valid_runs()
        (self.root / "candidate-2").rename(self.root / "candidate-2-old")
        runs["candidate-2"] = self.write_run(
            "candidate-2",
            {ab_summary.CONTROL_METHOD: 100.0, "Convert": 170.0, "SubRipWrite": 150.0},
        )
        code, result, _, _, stderr = self.invoke(runs)
        self.assertEqual(code, 0, stderr)
        self.assertEqual(result["methods"]["Convert"]["decision"], ab_summary.NO_DIFFERENCE)
        self.assertFalse(result["methods"]["Convert"]["candidate_repeatability"]["consistent"])

    def test_inadequate_iteration_count_blocks_difference(self):
        runs = self.valid_runs()
        (self.root / "candidate-2").rename(self.root / "candidate-2-old")
        runs["candidate-2"] = self.write_run(
            "candidate-2",
            {ab_summary.CONTROL_METHOD: 100.0, "Convert": 150.0, "SubRipWrite": 150.0},
            ns={"Convert": 10},
        )
        code, result, _, _, stderr = self.invoke(runs)
        self.assertEqual(code, 0, stderr)
        self.assertFalse(result["methods"]["Convert"]["adequate_n"])
        self.assertEqual(result["methods"]["Convert"]["decision"], ab_summary.NO_DIFFERENCE)

    def test_missing_report_returns_two_and_retains_partial_evidence(self):
        runs = self.valid_runs()
        for report in runs["baseline"].rglob("*-report-full.json"):
            report.unlink()
        code, result, markdown, step_summary, stderr = self.invoke(runs)
        self.assertEqual(code, 2)
        self.assertIn("expected exactly one", stderr)
        self.assertEqual(len(result["runs"]["candidate-1"]["methods"]), 3)
        self.assertIn("partial", stderr)
        self.assertIn("Errors", markdown)
        self.assertEqual(step_summary.read_text(encoding="utf-8"), markdown)


if __name__ == "__main__":
    unittest.main()
