#!/usr/bin/env python3
"""Run the stdlib unittest suite and retain a machine-readable JSON report."""

import argparse
import datetime
import json
import pathlib
import sys
import time
import traceback
import unittest

from asr_eval import TOOL_NAME, TOOL_VERSION


class JsonTestResult(unittest.TextTestResult):
    """Text output on stderr plus per-test outcomes for the JSON artifact."""

    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.rows = []
        self._started = None
        self._outcomes = {}
        self._details = {}

    def startTest(self, test):
        super().startTest(test)
        self._started = time.perf_counter()

    def stopTest(self, test):
        elapsed = time.perf_counter() - self._started if self._started is not None else None
        key = test.id()
        self.rows.append(
            {
                "id": key,
                "outcome": self._outcomes.get(key, "unknown"),
                "duration_seconds": elapsed,
                "detail": self._details.get(key),
            }
        )
        self._started = None
        super().stopTest(test)

    def _record(self, test, outcome, error=None):
        key = test.id()
        self._outcomes[key] = outcome
        if error is not None:
            self._details[key] = "".join(traceback.format_exception(*error))

    def addSuccess(self, test):
        super().addSuccess(test)
        self._record(test, "passed")

    def addFailure(self, test, err):
        super().addFailure(test, err)
        self._record(test, "failed", err)

    def addError(self, test, err):
        super().addError(test, err)
        self._record(test, "error", err)

    def addSkip(self, test, reason):
        super().addSkip(test, reason)
        self._record(test, "skipped")
        self._details[test.id()] = reason

    def addExpectedFailure(self, test, err):
        super().addExpectedFailure(test, err)
        self._record(test, "expected-failure", err)

    def addUnexpectedSuccess(self, test):
        super().addUnexpectedSuccess(test)
        self._record(test, "failed-unexpected-success")


def utc_now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--start-dir", default="tests")
    parser.add_argument("--pattern", default="test_*.py")
    parser.add_argument("--json", default="test-results.json", help="report path, or - for stdout")
    return parser.parse_args(argv)


def main(argv=None):
    args = parse_args(argv)
    started = utc_now()
    suite = unittest.defaultTestLoader.discover(args.start_dir, pattern=args.pattern, top_level_dir=".")
    runner = unittest.TextTestRunner(stream=sys.stderr, verbosity=2, resultclass=JsonTestResult)
    result = runner.run(suite)
    report = {
        "schema_version": "1.0",
        "tool": {"name": TOOL_NAME, "version": TOOL_VERSION},
        "python": sys.version,
        "started_at_utc": started,
        "finished_at_utc": utc_now(),
        "success": result.wasSuccessful(),
        "totals": {
            "run": result.testsRun,
            "failures": len(result.failures),
            "errors": len(result.errors),
            "skipped": len(result.skipped),
            "expected_failures": len(result.expectedFailures),
            "unexpected_successes": len(result.unexpectedSuccesses),
        },
        "tests": result.rows,
    }
    text = json.dumps(report, ensure_ascii=False, indent=2, sort_keys=True) + "\n"
    if args.json == "-":
        sys.stdout.write(text)
    else:
        destination = pathlib.Path(args.json)
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_text(text, encoding="utf-8", newline="\n")
    return 0 if result.wasSuccessful() else 1


if __name__ == "__main__":
    raise SystemExit(main())
