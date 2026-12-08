#!/usr/bin/env python3
"""Add SPDX licence identifiers to a CycloneDX SBOM produced by syft for a .NET publish.

syft's `dotnet-deps-binary-cataloger` reads the dependency list out of a single-file
bundle (name and version), but it has no licence data for .NET components: the bundle
carries no `.nuspec`. This script fills that gap from the one authoritative local
source - the `.nuspec` of each restored package in the NuGet package folder - and
records nothing it did not read.

Rules, in order, per component:
  1. `<name>/<version>` in the package folder, or `<name minus "runtimepack.">/<version>`
     for runtime packs; read `<license type="expression">` verbatim.
  2. `<license type="file">`: read that file. "MIT License" -> MIT. The Hunspell
     tri-licence header -> MPL-1.1 OR GPL-2.0-only OR LGPL-2.1-only. Anything else is
     left unresolved rather than guessed.
  3. The application component (`SubtitleEdit`) -> MIT, from the repository LICENSE.
  4. File components with no package (for example the bundle itself) stay unlicensed.

Usage:
    python3 enrich_cyclonedx_licenses.py SBOM.json [--nuget-root DIR] [--app-name NAME]
"""

import argparse
import json
import os
import re
import sys
import xml.etree.ElementTree as ET

SPDX_ID = re.compile(r"^[A-Za-z0-9.+-]+$")


def nuspec_license(package_dir):
    """Return (kind, value) from the package's nuspec, or None."""
    nuspecs = [f for f in os.listdir(package_dir) if f.endswith(".nuspec")]
    if not nuspecs:
        return None
    root = ET.parse(os.path.join(package_dir, nuspecs[0])).getroot()
    # .nuspec files come in two schema versions (2012/06 and 2013/05); match on local name.
    node = root.find(".//{*}license")
    if node is None or not node.text:
        return None
    return node.attrib.get("type"), node.text.strip()


def license_from_file(package_dir, file_name):
    """Map the well-known licence files this project actually ships to SPDX."""
    path = os.path.join(package_dir, file_name)
    if not os.path.isfile(path):
        return None
    text = open(path, encoding="utf-8", errors="replace").read(4000)
    if "MIT License" in text or "Permission is hereby granted, free of charge" in text:
        return "MIT"
    if "MPL 1.1/GPL 2.0/LGPL 2.1" in text:
        return "MPL-1.1 OR GPL-2.0-only OR LGPL-2.1-only"
    return None


def resolve(component, nuget_root, app_name):
    name = component.get("name", "")
    version = component.get("version", "")
    if not name or not version:
        return None
    if name == app_name or name in ("SubtitleEdit", "seconv"):
        return "MIT"  # the repository LICENSE
    candidates = [name]
    if name.startswith("runtimepack."):
        candidates.append(name[len("runtimepack."):])
    for candidate in candidates:
        package_dir = os.path.join(nuget_root, candidate.lower(), version)
        if not os.path.isdir(package_dir):
            continue
        found = nuspec_license(package_dir)
        if not found:
            continue
        kind, value = found
        if kind == "expression":
            return value
        if kind == "file":
            return license_from_file(package_dir, value)
    return None


def apply_license(component, expression):
    if " OR " in expression or " AND " in expression or " WITH " in expression or not SPDX_ID.match(expression):
        component["licenses"] = [{"expression": expression}]
    else:
        component["licenses"] = [{"license": {"id": expression}}]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("sbom")
    parser.add_argument("--nuget-root", default=os.path.expanduser("~/.nuget/packages"))
    parser.add_argument("--app-name", default="SubtitleEdit")
    args = parser.parse_args()

    data = json.load(open(args.sbom, encoding="utf-8"))
    components = data.get("components", [])
    resolved = 0
    unresolved = []
    for component in components:
        expression = resolve(component, args.nuget_root, args.app_name)
        if expression:
            apply_license(component, expression)
            resolved += 1
        else:
            unresolved.append(component.get("name"))

    with open(args.sbom, "w", encoding="utf-8") as handle:
        json.dump(data, handle, indent=2, ensure_ascii=False)
        handle.write("\n")

    print(f"components={len(components)} licensed={resolved} unlicensed={len(unresolved)}")
    for name in unresolved:
        print(f"  no licence source: {name}")
    return 0 if resolved else 1


if __name__ == "__main__":
    sys.exit(main())
