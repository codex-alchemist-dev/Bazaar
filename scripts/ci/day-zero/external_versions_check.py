#!/usr/bin/env python3
"""Compares deps/external-versions.json with upstream releases (docs/FORWARD-FACING.md, "Day-zero pipeline").

Per tool: GREEN pinned at the newest stable, no newer prerelease; YELLOW unpinned, or a newer
prerelease exists, or upstream could not be read; RED a newer stable release exists than the pin.
Writes a JSON and a markdown table (the weekly audit reads the JSON). Always exits 0 unless
--strict is given and a RED row exists. GitHub reads use $GITHUB_TOKEN when present.
"""
import argparse
import datetime
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from common import get_json, md_table, parse_version  # noqa: E402


def read_pin(root, spec):
    try:
        with open(os.path.join(root, spec["file"]), encoding="utf-8") as fh:
            m = re.search(spec["regex"], fh.read(), re.M)
        return m.group(1) if m else None
    except OSError:
        return None


def upstream_github(src):
    token = os.environ.get("GITHUB_TOKEN")
    data = get_json(f"https://api.github.com/repos/{src['repo']}/releases?per_page=60", token)
    if not isinstance(data, list):
        return None, None
    rx = re.compile(src["tag_regex"])
    stable, pre = [], []
    for rel in data:
        if rel.get("draft"):
            continue
        m = rx.match(rel.get("tag_name", ""))
        if m:
            (pre if rel.get("prerelease") else stable).append(m.group(1))
    best = lambda xs: max(xs, key=parse_version) if xs else None
    return best(stable), best(pre)


def upstream_npm(src):
    data = get_json(f"https://registry.npmjs.org/{src['package']}")
    if not data:
        return None, None
    tags = data.get("dist-tags", {})
    return tags.get("latest"), tags.get("next")


def upstream_postgres(src):
    data = get_json("https://www.postgresql.org/versions.json")
    if not isinstance(data, list):
        return None, None
    for row in data:
        if str(row.get("major")) == str(src["major"]):
            minor = row.get("latestMinor")
            return (f"{src['major']}.{minor}" if minor is not None else None), None
    return None, None


def upstream_manual(src):
    return src.get("known_latest"), None


FETCH = {"github": upstream_github, "npm": upstream_npm, "postgres": upstream_postgres, "manual": upstream_manual}


def classify(pinned, latest, pre):
    if latest is None and pre is None:
        return "YELLOW", "upstream unreadable"
    if pinned is None:
        return "YELLOW", "unpinned"
    pk, lk = parse_version(pinned), parse_version(latest) if latest else None
    if lk and pk and lk > pk:
        return "RED", "newer stable upstream"
    if pre and pk and parse_version(pre) > max(pk, lk or pk):
        return "YELLOW", "newer prerelease upstream"
    return "GREEN", "current"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--manifest", default="deps/external-versions.json")
    ap.add_argument("--root", default=".")
    ap.add_argument("--json", default="external-versions.json")
    ap.add_argument("--md", default="external-versions.md")
    ap.add_argument("--strict", action="store_true")
    a = ap.parse_args()

    with open(a.manifest, encoding="utf-8") as fh:
        manifest = json.load(fh)
    rows = []
    for t in manifest["tools"]:
        pinned = read_pin(a.root, t["pin_from"]) if "pin_from" in t else t.get("pinned")
        if "pin_from" in t and pinned is None:
            rows.append({"id": t["id"], "name": t["name"], "pinned": None, "latest": None, "prerelease": None,
                         "status": "RED", "reason": "pin_from did not match (manifest out of date)", "note": t.get("note", "")})
            continue
        up = t["upstream"]
        latest, pre = FETCH[up["type"]](up)
        status, reason = classify(pinned, latest, pre)
        if up["type"] == "manual":
            try:
                age = (datetime.date.today() - datetime.date.fromisoformat(up["checked"])).days
            except ValueError:
                age = 9999
            if age > 60 and status == "GREEN":
                status, reason = "YELLOW", f"manual value last checked {age} days ago"
        rows.append({"id": t["id"], "name": t["name"], "pinned": pinned, "latest": latest, "prerelease": pre,
                     "status": status, "reason": reason, "note": t.get("note", "")})

    with open(a.json, "w", encoding="utf-8") as fh:
        json.dump({"kind": "external-versions", "generated": datetime.datetime.now(datetime.timezone.utc).isoformat(),
                   "rows": rows}, fh, indent=2)
    order = {"RED": 0, "YELLOW": 1, "GREEN": 2}
    table = md_table(["Tool", "Pinned", "Newest stable", "Newest prerelease", "Status", "Reason"],
                     [(r["name"], r["pinned"] or "unpinned", r["latest"] or "?", r["prerelease"] or "-", r["status"], r["reason"])
                      for r in sorted(rows, key=lambda r: (order[r["status"]], r["id"]))])
    with open(a.md, "w", encoding="utf-8") as fh:
        fh.write(f"## External tool versions\n\n{table}\n")
    print({s: sum(1 for r in rows if r["status"] == s) for s in order})
    if a.strict and any(r["status"] == "RED" for r in rows):
        sys.exit(1)


if __name__ == "__main__":
    main()
