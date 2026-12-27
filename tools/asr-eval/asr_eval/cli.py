"""Command line entry point: score one input document and emit one result document.

Usage::

    python3 -m asr_eval INPUT.json [-o OUTPUT.json] [--validate-only]

``-o -`` (the default) writes the canonical JSON document to stdout. The output
is always written with ``sort_keys``, ``ensure_ascii=False`` and a trailing
newline, so the same input always produces byte-identical output (that is what
``fixtures/example_output.json`` pins).

Exit codes: 0 on success, 2 when the input does not conform to the schema, and
``python3 -m asr_eval --help`` for usage. The tool never touches the network.
"""

import argparse
import hashlib
import json
import sys

from . import TOOL_VERSION
from .evaluate import evaluate
from .schema import ValidationError, load_schema, validate


def _dump(document):
    return json.dumps(document, ensure_ascii=False, indent=2, sort_keys=True) + "\n"


def build_parser():
    parser = argparse.ArgumentParser(
        prog="asr_eval",
        description="Deterministic ASR/diarization scoring of one input document "
        "(no model, no network).",
    )
    parser.add_argument("input", help="input JSON document (see schemas/input.schema.json)")
    parser.add_argument(
        "-o",
        "--output",
        default="-",
        help="output path, or - for stdout (default: -)",
    )
    parser.add_argument(
        "--validate-only",
        action="store_true",
        help="validate the input against the schema and exit without scoring",
    )
    parser.add_argument("--version", action="version", version="%(prog)s " + TOOL_VERSION)
    return parser


def main(argv=None):
    parser = build_parser()
    args = parser.parse_args(argv)

    try:
        with open(args.input, "rb") as handle:
            raw = handle.read()
        payload = json.loads(raw.decode("utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as error:
        print("asr-eval: cannot read input: %s" % error, file=sys.stderr)
        return 2
    input_sha256 = hashlib.sha256(raw).hexdigest()

    if args.validate_only:
        errors = validate(payload, load_schema("input"))
        if errors:
            for error in errors:
                print("asr-eval: input does not conform: %s" % error, file=sys.stderr)
            return 2
        print("%s: valid (sha256 %s)" % (args.input, input_sha256))
        return 0

    try:
        result = evaluate(payload, input_sha256=input_sha256)
    except ValidationError as error:
        for message in error.errors:
            print("asr-eval: input does not conform: %s" % message, file=sys.stderr)
        return 2
    except ValueError as error:
        print("asr-eval: cannot score input: %s" % error, file=sys.stderr)
        return 2

    text = _dump(result)
    if args.output == "-":
        sys.stdout.write(text)
    else:
        with open(args.output, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
    return 0