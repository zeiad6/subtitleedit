#!/usr/bin/env python3
"""Summarize candidate -> baseline -> candidate BenchmarkDotNet FullJSON evidence.

This is a conservative screening report, not a TOST equivalence analysis and not a
replacement for a fully powered significance test. A faster/slower label requires
all of the following for one method:

* at least MIN_N measured iterations in all three runs;
* repeatable candidate passes (overlapping BDN confidence intervals and a small
  relative mean difference);
* a stable SubRipParseControl drift control;
* both candidate/baseline comparisons in the same direction, past their own BDN
  confidence intervals, above MIN_EFFECT, and with |Welch z| >= MIN_WELCH_Z.

Every other completed comparison is reported as exactly
"no statistically supported difference" with machine-readable reasons.
"""

import argparse
import datetime
import hashlib
import json
import math
import pathlib
import sys

CONTROL_METHOD = "SubRipParseControl"
NO_DIFFERENCE = "no statistically supported difference"
MIN_N = 15
MIN_EFFECT = 0.05
MIN_WELCH_Z = 2.0
REPEATABILITY_TOLERANCE = 0.03
CONTROL_TOLERANCE = 0.02
MEMORY_WARNING = (
    "[MemoryDiagnoser] measures the process that spawns seconv, not seconv, "
    "so the per-run memory columns are host information only."
)
REPORT_PATTERN = "*SeConvEndToEndBenchmarks*-report-full.json"
REQUIRED_RUNS = ("candidate-1", "baseline", "candidate-2")


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def number(value, field):
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError("%s must be a JSON number" % field)
    result = float(value)
    if not math.isfinite(result):
        raise ValueError("%s must be finite" % field)
    return result


def integer(value, field):
    if isinstance(value, bool) or not isinstance(value, int):
        raise ValueError("%s must be a JSON integer" % field)
    return value


def ratio(numerator, denominator):
    if denominator == 0:
        return None
    return numerator / denominator


def relative_difference(value, reference):
    if reference == 0:
        return None
    return abs(value - reference) / abs(reference)


def load_run(label, directory):
    directory = pathlib.Path(directory)
    result = {
        "label": label,
        "directory": str(directory),
        "report": None,
        "host_environment": None,
        "methods": {},
        "invalid_benchmarks": [],
        "errors": [],
    }
    if not directory.is_dir():
        result["errors"].append("run directory does not exist: %s" % directory)
        return result
    reports = sorted(directory.rglob(REPORT_PATTERN))
    if len(reports) != 1:
        result["errors"].append(
            "expected exactly one %s under %s, found %d"
            % (REPORT_PATTERN, directory, len(reports))
        )
        return result
    path = reports[0]
    result["report"] = {"path": str(path), "sha256": sha256(path)}
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
        benchmarks = document["Benchmarks"]
        if not isinstance(benchmarks, list) or not benchmarks:
            raise ValueError("Benchmarks must be a nonempty array")
        result["host_environment"] = document.get("HostEnvironmentInfo")
        for index, benchmark in enumerate(benchmarks):
            method = benchmark["Method"]
            if not isinstance(method, str) or not method:
                raise ValueError("Benchmarks[%d].Method must be a nonempty string" % index)
            if method in result["methods"]:
                raise ValueError("duplicate benchmark Method: %s" % method)
            statistics = benchmark.get("Statistics")
            if not isinstance(statistics, dict):
                reason = (
                    "%s has no Statistics; the benchmark did not produce measurements "
                    "(build/run failed or was skipped)" % method
                )
                result["invalid_benchmarks"].append({"method": method, "reason": reason})
                result["errors"].append(reason)
                continue
            confidence = statistics.get("ConfidenceInterval")
            if not isinstance(confidence, dict):
                raise ValueError("%s has no usable ConfidenceInterval" % method)
            measurements = benchmark.get("Measurements", [])
            if not isinstance(measurements, list):
                raise ValueError("%s.Measurements must be an array" % method)
            result["methods"][method] = {
                "n": integer(statistics["N"], "%s.Statistics.N" % method),
                "mean": number(statistics["Mean"], "%s.Statistics.Mean" % method),
                "standard_error": number(
                    statistics["StandardError"], "%s.Statistics.StandardError" % method
                ),
                "standard_deviation": number(
                    statistics["StandardDeviation"], "%s.Statistics.StandardDeviation" % method
                ),
                "confidence_interval": {
                    "lower": number(confidence["Lower"], "%s CI Lower" % method),
                    "upper": number(confidence["Upper"], "%s CI Upper" % method),
                    "raw": confidence,
                },
                "measurement_count": len(measurements),
                "measurements": measurements,
            }
    except (OSError, UnicodeError, json.JSONDecodeError, KeyError, TypeError, ValueError) as error:
        # Preserve any valid methods parsed before a later malformed entry: partial
        # raw evidence is useful even though the run must not receive a decision.
        result["errors"].append("cannot parse %s: %s" % (path, error))
    return result


def welch_z(candidate, baseline):
    variance = candidate["standard_error"] ** 2 + baseline["standard_error"] ** 2
    if variance <= 0:
        return None
    return (candidate["mean"] - baseline["mean"]) / math.sqrt(variance)


def ci_overlap(first, second):
    a = first["confidence_interval"]
    b = second["confidence_interval"]
    return max(a["lower"], b["lower"]) <= min(a["upper"], b["upper"])


def comparison(candidate, baseline):
    mean_ratio = ratio(candidate["mean"], baseline["mean"])
    return {
        "candidate_over_baseline": mean_ratio,
        "relative_difference": relative_difference(candidate["mean"], baseline["mean"]),
        "ci_overlap": ci_overlap(candidate, baseline),
        "welch_z_screen": welch_z(candidate, baseline),
    }


def evaluate_method(method, runs, control_stable):
    candidate_1 = runs["candidate-1"]["methods"][method]
    candidate_2 = runs["candidate-2"]["methods"][method]
    baseline = runs["baseline"]["methods"][method]
    first = comparison(candidate_1, baseline)
    second = comparison(candidate_2, baseline)
    repeat_difference = relative_difference(candidate_1["mean"], candidate_2["mean"])
    repeat_overlap = ci_overlap(candidate_1, candidate_2)
    repeatable = (
        repeat_difference is not None
        and repeat_difference <= REPEATABILITY_TOLERANCE
        and repeat_overlap
    )
    adequate_n = min(candidate_1["n"], candidate_2["n"], baseline["n"]) >= MIN_N
    reasons = []
    if not adequate_n:
        reasons.append("fewer than %d measured iterations" % MIN_N)
    if not repeatable:
        reasons.append("candidate passes are not repeatable within the configured gate")
    if method != CONTROL_METHOD and not control_stable:
        reasons.append("SubRipParseControl drift gate failed")

    comparisons = (first, second)
    if any(item["ci_overlap"] for item in comparisons):
        reasons.append("a candidate/baseline confidence interval overlaps")
    if any(item["welch_z_screen"] is None or abs(item["welch_z_screen"]) < MIN_WELCH_Z for item in comparisons):
        reasons.append("Welch z screening is unavailable or below %.1f" % MIN_WELCH_Z)
    if any(item["relative_difference"] is None or item["relative_difference"] < MIN_EFFECT for item in comparisons):
        reasons.append("relative effect is unavailable or below %.1f%%" % (MIN_EFFECT * 100))
    directions = [
        1 if candidate["mean"] > baseline["mean"] else -1 if candidate["mean"] < baseline["mean"] else 0
        for candidate in (candidate_1, candidate_2)
    ]
    if directions[0] == 0 or directions != [directions[0], directions[0]]:
        reasons.append("candidate passes do not show the same nonzero direction")

    decision = NO_DIFFERENCE
    if method == CONTROL_METHOD:
        # The control is a gate, not a product-performance claim.
        pass
    elif not reasons:
        decision = "slower" if directions[0] > 0 else "faster"

    return {
        "raw": {
            "candidate-1": candidate_1,
            "baseline": baseline,
            "candidate-2": candidate_2,
        },
        "candidate_repeatability": {
            "candidate_1_over_candidate_2": ratio(candidate_1["mean"], candidate_2["mean"]),
            "relative_difference": repeat_difference,
            "ci_overlap": repeat_overlap,
            "consistent": repeatable,
        },
        "comparisons": {"candidate-1": first, "candidate-2": second},
        "adequate_n": adequate_n,
        "decision": decision,
        "reasons": reasons,
        "welch_note": "Welch z is a screening heuristic only; this is not TOST or a calibrated p-value analysis.",
    }


def load_environment(env_dir):
    env_dir = pathlib.Path(env_dir)
    evidence = {"directory": str(env_dir), "candidate": None, "baseline": None, "input_sha256": None}
    for label in ("candidate", "baseline"):
        path = env_dir / (label + ".json")
        if path.is_file():
            evidence[label] = {
                "path": str(path),
                "sha256": sha256(path),
                "document": json.loads(path.read_text(encoding="utf-8")),
            }
    input_path = env_dir / "input.sha256"
    if input_path.is_file():
        evidence["input_sha256"] = input_path.read_text(encoding="utf-8").strip()
    return evidence


def markdown(summary):
    lines = [
        "# SeConv candidate/baseline/candidate A/B evidence",
        "",
        "Generated: `%s`" % summary["generated_at_utc"],
        "",
        "> %s" % MEMORY_WARNING,
        "",
        "No memory claim about seconv is made. Welch z is a screening heuristic only; this is not TOST or a calibrated p-value analysis.",
        "",
        "Gate thresholds: N >= %d; repeatability <= %.1f%% plus overlapping CIs; control drift <= %.1f%% plus overlapping CIs; effect >= %.1f%%; |Welch z| >= %.1f."
        % (MIN_N, REPEATABILITY_TOLERANCE * 100, CONTROL_TOLERANCE * 100, MIN_EFFECT * 100, MIN_WELCH_Z),
        "",
        "## Run evidence",
        "",
        "| Run | Report | SHA-256 | Methods | Errors |",
        "|---|---|---|---:|---|",
    ]
    for label in REQUIRED_RUNS:
        run = summary["runs"].get(label)
        if not run:
            lines.append("| %s | missing | - | 0 | run not loaded |" % label)
            continue
        report = run.get("report") or {}
        lines.append(
            "| %s | `%s` | `%s` | %d | %s |"
            % (
                label,
                report.get("path", "not found"),
                report.get("sha256", "-"),
                len(run.get("methods", {})),
                "; ".join(run.get("errors", [])) or "none",
            )
        )
    env = summary.get("environment", {})
    lines.extend(["", "Input SHA-256 record: `%s`" % (env.get("input_sha256") or "not present"), ""])
    for label in ("candidate", "baseline"):
        item = env.get(label)
        if item:
            document = item["document"]
            lines.append(
                "- %s commit `%s`; environment `%s`; environment SHA-256 `%s`"
                % (label, document.get("commit", "not recorded"), item["path"], item["sha256"])
            )
    lines.extend([
        "",
        "## Raw statistics",
        "",
        "Times are the native BenchmarkDotNet `Statistics.Mean` unit (normally ns). Confidence intervals are read from BDN, not recomputed.",
        "",
        "| Method | Run | N | Mean | Std. error | Std. dev. | BDN CI lower | BDN CI upper |",
        "|---|---|---:|---:|---:|---:|---:|---:|",
    ])
    for method, value in summary.get("methods", {}).items():
        for label in REQUIRED_RUNS:
            raw = value["raw"][label]
            ci = raw["confidence_interval"]
            lines.append(
                "| `%s` | %s | %d | %.6g | %.6g | %.6g | %.6g | %.6g |"
                % (method, label, raw["n"], raw["mean"], raw["standard_error"], raw["standard_deviation"], ci["lower"], ci["upper"])
            )
    lines.extend([
        "",
        "## Decisions",
        "",
        "Control stable: **%s**." % summary.get("control_stable", False),
        "",
        "| Method | c1/baseline | c2/baseline | c1/c2 | Welch z c1 / c2 | Decision | Reasons |",
        "|---|---:|---:|---:|---:|---|---|",
    ])
    for method, value in summary.get("methods", {}).items():
        c1 = value["comparisons"]["candidate-1"]
        c2 = value["comparisons"]["candidate-2"]
        repeat = value["candidate_repeatability"]
        lines.append(
            "| `%s` | %s | %s | %s | %s / %s | **%s** | %s |"
            % (
                method,
                format_number(c1["candidate_over_baseline"]),
                format_number(c2["candidate_over_baseline"]),
                format_number(repeat["candidate_1_over_candidate_2"]),
                format_number(c1["welch_z_screen"]),
                format_number(c2["welch_z_screen"]),
                value["decision"],
                "; ".join(value["reasons"]) or "all configured gates passed",
            )
        )
    if summary.get("errors"):
        lines.extend(["", "## Errors", ""] + ["- %s" % error for error in summary["errors"]])
    return "\n".join(lines) + "\n"


def format_number(value):
    if value is None:
        return "n/a"
    if isinstance(value, float) and math.isinf(value):
        return "inf"
    return "%.6g" % value


def write_text(path, text):
    path = pathlib.Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")


def parse_run(value):
    if "=" not in value:
        raise argparse.ArgumentTypeError("--run must be label=directory")
    label, directory = value.split("=", 1)
    if label not in REQUIRED_RUNS or not directory:
        raise argparse.ArgumentTypeError("--run label must be one of %s" % ", ".join(REQUIRED_RUNS))
    return label, directory


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", action="append", type=parse_run, required=True)
    parser.add_argument("--env-dir", required=True)
    parser.add_argument("--out-json", required=True)
    parser.add_argument("--out-markdown", required=True)
    parser.add_argument("--step-summary")
    args = parser.parse_args(argv)
    labels = [label for label, _ in args.run]
    if len(labels) != len(set(labels)) or set(labels) != set(REQUIRED_RUNS):
        parser.error("provide each run exactly once: %s" % ", ".join(REQUIRED_RUNS))
    return args


def main(argv=None):
    args = parse_args(argv)
    summary = {
        "schema_version": "1.0",
        "generated_at_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "runs": {},
        "environment": {},
        "methods": {},
        "control_method": CONTROL_METHOD,
        "control_stable": False,
        "memory_warning": MEMORY_WARNING,
        "thresholds": {
            "min_n": MIN_N,
            "min_effect": MIN_EFFECT,
            "min_welch_z_screen": MIN_WELCH_Z,
            "repeatability_tolerance": REPEATABILITY_TOLERANCE,
            "control_tolerance": CONTROL_TOLERANCE,
        },
        "errors": [],
    }
    try:
        for label, directory in args.run:
            summary["runs"][label] = load_run(label, directory)
        summary["environment"] = load_environment(args.env_dir)
        for label in REQUIRED_RUNS:
            summary["errors"].extend("%s: %s" % (label, error) for error in summary["runs"][label]["errors"])

        if not summary["errors"]:
            method_sets = {label: set(summary["runs"][label]["methods"]) for label in REQUIRED_RUNS}
            if len(set(frozenset(names) for names in method_sets.values())) != 1:
                summary["errors"].append("benchmark method sets differ between runs: %s" % method_sets)
            elif CONTROL_METHOD not in method_sets["baseline"]:
                summary["errors"].append("required drift control is missing: %s" % CONTROL_METHOD)

        if not summary["errors"]:
            method_names = sorted(summary["runs"]["baseline"]["methods"])
            control = evaluate_method(CONTROL_METHOD, summary["runs"], control_stable=True)
            control_comparisons = control["comparisons"]
            control_stable = (
                control["adequate_n"]
                and control["candidate_repeatability"]["consistent"]
                and all(item["ci_overlap"] for item in control_comparisons.values())
                and all(
                    item["relative_difference"] is not None
                    and item["relative_difference"] <= CONTROL_TOLERANCE
                    for item in control_comparisons.values()
                )
            )
            summary["control_stable"] = control_stable
            for method in method_names:
                summary["methods"][method] = evaluate_method(method, summary["runs"], control_stable)
    except (OSError, UnicodeError, json.JSONDecodeError, KeyError, TypeError, ValueError) as error:
        summary["errors"].append(str(error))

    text = markdown(summary)
    try:
        write_text(args.out_json, json.dumps(summary, ensure_ascii=False, indent=2, sort_keys=True) + "\n")
        write_text(args.out_markdown, text)
        if args.step_summary:
            with pathlib.Path(args.step_summary).open("a", encoding="utf-8", newline="\n") as handle:
                handle.write(text)
    except OSError as error:
        print("ab_summary: cannot write report: %s" % error, file=sys.stderr)
        return 2

    if summary["errors"]:
        for error in summary["errors"]:
            print("ab_summary: %s" % error, file=sys.stderr)
        print("ab_summary: partial raw evidence was written where available", file=sys.stderr)
        return 2
    print("ab_summary: wrote %s and %s" % (args.out_json, args.out_markdown))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
