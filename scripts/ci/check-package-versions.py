#!/usr/bin/env python3
"""Cross-repo package consistency check: one version per package across every Directory.Packages.props.

Usage: check-package-versions.py [--root DIR ...] [--allow-conditional] [--latest]

Finds every Directory.Packages.props under each --root (default: the repository root, which includes the module
submodules under external/, and the sibling checkouts of the module repos when run from a workspace). Reads each
<PackageVersion Include="X" Version="Y" /> and fails when one package carries two different versions.

A pin with a Condition attribute (for example a net10.0 leg that stays on an older line) is exempt only when
--allow-conditional is passed; the PR that adds one must say why.

--latest also asks api.nuget.org for the newest stable version of each package and fails when any pin is behind
(day-zero rule in CLAUDE.md). It needs network access, so it is off by default.

Packages named in package-version-exceptions.txt (next to this script, with the reason) may differ.

Exit code 0 when consistent, 1 otherwise.
"""
from __future__ import annotations

import argparse
import collections
import json
import pathlib
import re
import sys
import urllib.request
import xml.etree.ElementTree as ET


def collect(roots: list[pathlib.Path], allow_conditional: bool) -> dict[str, dict[str, set[str]]]:
    pins: dict[str, dict[str, set[str]]] = collections.defaultdict(lambda: collections.defaultdict(set))
    seen: set[pathlib.Path] = set()
    for root in roots:
        for props in sorted(root.rglob("Directory.Packages.props")):
            real = props.resolve()
            if real in seen or "node_modules" in props.parts or "bin" in props.parts or "obj" in props.parts:
                continue
            seen.add(real)
            for element in ET.parse(props).getroot().iter("PackageVersion"):
                name, version = element.get("Include"), element.get("Version")
                if not name or not version:
                    continue
                parent_condition = element.get("Condition")
                if parent_condition and allow_conditional:
                    continue
                pins[name][version].add(str(props))
    return pins


def load_exceptions(path: pathlib.Path) -> set[str]:
    if not path.exists():
        return set()
    names = set()
    for line in path.read_text().splitlines():
        line = line.strip()
        if line and not line.startswith("#"):
            names.add(line.split()[0])
    return names


def newest_stable(package: str) -> str | None:
    url = f"https://api.nuget.org/v3-flatcontainer/{package.lower()}/index.json"
    try:
        with urllib.request.urlopen(url, timeout=30) as response:
            versions = json.load(response)["versions"]
    except Exception:  # network or unknown package: reported by the caller
        return None
    stable = [v for v in versions if not re.search(r"-", v)]
    return stable[-1] if stable else None


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--root", action="append", type=pathlib.Path, help="directory to scan (repeatable)")
    parser.add_argument("--allow-conditional", action="store_true")
    parser.add_argument("--latest", action="store_true")
    args = parser.parse_args()

    roots = args.root or [pathlib.Path(__file__).resolve().parents[2]]
    pins = collect(roots, args.allow_conditional)
    exceptions = load_exceptions(pathlib.Path(__file__).with_name("package-version-exceptions.txt"))
    failures = 0

    for package in sorted(pins):
        versions = pins[package]
        if len(versions) > 1 and package not in exceptions:
            failures += 1
            print(f"MISMATCH {package}")
            for version in sorted(versions):
                for props in sorted(versions[version]):
                    print(f"    {version}  {props}")

    if args.latest:
        for package in sorted(pins):
            newest = newest_stable(package)
            if newest is None:
                print(f"UNKNOWN  {package} (could not read the newest stable version)")
                failures += 1
            elif newest not in pins[package] or (len(pins[package]) > 1 and package not in exceptions):
                failures += 1
                print(f"BEHIND   {package}: pinned {sorted(pins[package])}, newest stable {newest}")

    print(f"{len(pins)} packages checked, {failures} problem(s).")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
