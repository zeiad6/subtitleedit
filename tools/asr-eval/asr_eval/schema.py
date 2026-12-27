"""Minimal JSON Schema validator for the harness input and output documents.

The harness ships machine-readable schemas (``schemas/input.schema.json`` and
``schemas/output.schema.json``) in JSON Schema draft 2020-12 so that any
external tool can use them. This module implements the *subset* those two files
actually use, with the standard library, so a run needs no third-party package:

* ``$schema``, ``$id``, ``title``, ``description`` - annotations, not checked
* ``$ref`` - local pointer inside the same document (``#/$defs/...``)
* ``type`` - a single type name or a list of them
* ``properties``, ``required``, ``additionalProperties`` (boolean or schema)
* ``items`` - a single schema (list-form validation is not used by our schemas)
* ``enum``, ``const``
* ``minimum``, ``maximum`` (numbers), ``minLength`` (strings), ``minItems`` (arrays)

Any other keyword is ignored rather than guessed at. ``tests/test_schema.py``
pins the shipped schema files to exactly this keyword set, so the schemas and
the validator cannot drift apart silently.
"""

import json
import math
import os

SCHEMA_DIR = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "schemas")

SUPPORTED_KEYWORDS = frozenset(
    {
        "$schema",
        "$id",
        "$defs",
        "title",
        "description",
        "type",
        "$ref",
        "properties",
        "required",
        "additionalProperties",
        "items",
        "enum",
        "const",
        "minimum",
        "maximum",
        "minLength",
        "minItems",
    }
)

_JSON_TYPES = {
    "object": dict,
    "array": list,
    "string": str,
    "boolean": bool,
    "null": type(None),
}


def _type_matches(value, type_name):
    if type_name == "integer":
        return isinstance(value, int) and not isinstance(value, bool)
    if type_name == "number":
        if isinstance(value, int) and not isinstance(value, bool):
            return True
        return isinstance(value, float) and math.isfinite(value)
    if type_name == "boolean":
        return isinstance(value, bool)
    expected = _JSON_TYPES[type_name]
    return isinstance(value, expected)


def _resolve_pointer(document, ref):
    if not ref.startswith("#/"):
        raise ValueError("only local $ref pointers are supported, got %r" % (ref,))
    node = document
    for part in ref[2:].split("/"):
        part = part.replace("~1", "/").replace("~0", "~")
        node = node[part]
    return node


def validate(instance, schema, document=None, path="$"):
    """Return a list of validation error strings (empty when ``instance`` is valid)."""
    document = schema if document is None else document
    errors = []

    ref = schema.get("$ref")
    if ref is not None:
        errors.extend(validate(instance, _resolve_pointer(document, ref), document, path))
        return errors

    type_name = schema.get("type")
    if type_name is not None:
        names = type_name if isinstance(type_name, list) else [type_name]
        if not any(_type_matches(instance, name) for name in names):
            expected = " or ".join(names)
            errors.append("%s: expected type %s, got %s" % (path, expected, type(instance).__name__))
            return errors

    if "const" in schema and instance != schema["const"]:
        errors.append("%s: expected %r, got %r" % (path, schema["const"], instance))
    if "enum" in schema and instance not in schema["enum"]:
        errors.append("%s: %r is not one of %r" % (path, instance, schema["enum"]))

    if isinstance(instance, str):
        minimum_length = schema.get("minLength")
        if minimum_length is not None and len(instance) < minimum_length:
            errors.append("%s: shorter than minLength %d" % (path, minimum_length))

    if isinstance(instance, (int, float)) and not isinstance(instance, bool):
        minimum = schema.get("minimum")
        if minimum is not None and instance < minimum:
            errors.append("%s: %r is below minimum %r" % (path, instance, minimum))
        maximum = schema.get("maximum")
        if maximum is not None and instance > maximum:
            errors.append("%s: %r is above maximum %r" % (path, instance, maximum))

    if isinstance(instance, list):
        minimum_items = schema.get("minItems")
        if minimum_items is not None and len(instance) < minimum_items:
            errors.append("%s: fewer than minItems %d" % (path, minimum_items))
        item_schema = schema.get("items")
        if item_schema is not None:
            for index, item in enumerate(instance):
                errors.extend(validate(item, item_schema, document, "%s[%d]" % (path, index)))

    if isinstance(instance, dict):
        for key in schema.get("required", []):
            if key not in instance:
                errors.append("%s: missing required property %r" % (path, key))
        properties = schema.get("properties", {})
        for key, value in instance.items():
            child_path = "%s.%s" % (path, key)
            if key in properties:
                errors.extend(validate(value, properties[key], document, child_path))
                continue
            additional = schema.get("additionalProperties", True)
            if additional is False:
                errors.append("%s: unexpected property %r" % (child_path, key))
            elif additional is not True:
                errors.extend(validate(value, additional, document, child_path))

    return errors


def load_schema(name):
    """Load ``schemas/<name>.schema.json`` as a parsed document."""
    path = os.path.join(SCHEMA_DIR, "%s.schema.json" % name)
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)


def check_keyword_set(schema, found=None):
    """Every keyword used by ``schema`` must be in the supported subset.

    ``properties`` and ``$defs`` contain maps of *names* to child schemas; those
    names are data, not schema keywords. Only actual child-schema positions are
    traversed, so a property named e.g. ``type`` cannot confuse this audit.
    """
    found = set() if found is None else found
    for key, value in schema.items():
        found.add(key)
        if key in ("properties", "$defs") and isinstance(value, dict):
            for child in value.values():
                if isinstance(child, dict):
                    check_keyword_set(child, found)
        elif key in ("items", "additionalProperties") and isinstance(value, dict):
            check_keyword_set(value, found)
    return found


class ValidationError(Exception):
    """Raised when an input document does not conform to the input schema."""

    def __init__(self, errors):
        self.errors = list(errors)
        super().__init__("; ".join(self.errors))