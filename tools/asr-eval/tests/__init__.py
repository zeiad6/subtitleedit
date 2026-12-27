"""Shared helpers for the asr-eval unit tests (standard library only)."""

import json
import os

TOOL_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FIXTURES_DIR = os.path.join(TOOL_DIR, "fixtures")


def load_fixture(name):
    with open(os.path.join(FIXTURES_DIR, name), encoding="utf-8") as handle:
        return json.load(handle)


def text_case(case_id):
    for case in load_fixture("text_fixtures.json")["cases"]:
        if case["id"] == case_id:
            return case
    raise KeyError(case_id)


def utterance(utterance_id):
    for item in load_fixture("example_input.json")["utterances"]:
        if item["id"] == utterance_id:
            return item
    raise KeyError(utterance_id)