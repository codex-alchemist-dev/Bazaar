"""Shared helpers for the day-zero pipeline scripts (docs/FORWARD-FACING.md, "Day-zero pipeline").

Standard library only, so the lanes need no pip install. Network failures degrade to an
"unknown" row instead of failing a lane: the pipeline is advisory and never blocks a merge.
"""
import json
import re
import urllib.error
import urllib.request

UA = "bazaar-day-zero-pipeline/1 (+https://github.com/codex-alchemist-dev/Bazaar)"


def get_json(url, token=None, timeout=30):
    """GET a JSON document. Returns None on any network or parse error."""
    req = urllib.request.Request(url, headers={"User-Agent": UA, "Accept": "application/json"})
    if token:
        req.add_header("Authorization", f"Bearer {token}")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return json.load(resp)
    except (urllib.error.URLError, TimeoutError, ValueError, OSError):
        return None


_SEMVER = re.compile(r"^v?(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.\-]+))?(?:\+.*)?$")


def parse_version(text):
    """Returns a sortable key, or None when the text is not a version. Prereleases sort before the release."""
    m = _SEMVER.match(text.strip())
    if not m:
        return None
    nums = tuple(int(x) if x else 0 for x in m.group(1, 2, 3, 4))
    pre = m.group(5)
    if pre is None:
        return (nums, (1,))
    parts = []
    for p in pre.split("."):
        parts.append((0, int(p), "") if p.isdigit() else (1, 0, p))
    return (nums, (0, tuple(parts)))


def is_prerelease(text):
    m = _SEMVER.match(text.strip())
    return bool(m and m.group(5))


def newest(versions, prerelease):
    keyed = [(parse_version(v), v) for v in versions if parse_version(v) is not None and is_prerelease(v) == prerelease]
    return max(keyed)[1] if keyed else None


def md_table(headers, rows):
    out = ["| " + " | ".join(headers) + " |", "|" + "|".join("---" for _ in headers) + "|"]
    for r in rows:
        out.append("| " + " | ".join(str(c).replace("|", "\\|") for c in r) + " |")
    return "\n".join(out)
