#!/usr/bin/env python3
"""Detects the newest .NET major that has a preview (or RC) channel, for the canary lane.

Reads the official release index. A channel counts as upcoming when its support phase is
"preview", "go-live" or "rc" and its newest release is a prerelease. When no such channel
exists (today: .NET 11 is GA and .NET 12 has no preview), the lane is skipped with a notice.

Writes key=value lines to $GITHUB_OUTPUT (or stdout): found, channel, version, sdk, quality.
Always exits 0.
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from common import get_json, is_prerelease, parse_version  # noqa: E402

INDEX = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json"


def pick(index):
    """Returns the output dict for a parsed releases-index document (None when unreachable)."""
    out = {"found": "false", "channel": "", "version": "", "sdk": "", "quality": "preview", "reason": ""}
    if not index:
        out["reason"] = "release index unreachable"
    else:
        candidates = []
        for ch in index.get("releases-index", []):
            phase = str(ch.get("support-phase", "")).lower()
            rel = str(ch.get("latest-release", ""))
            if phase in ("preview", "go-live", "rc") or (rel and is_prerelease(rel)):
                key = parse_version(str(ch.get("channel-version", "")))
                if key:
                    candidates.append((key, ch))
        if candidates:
            _, ch = max(candidates, key=lambda c: c[0])
            out.update(found="true", channel=str(ch["channel-version"]), version=str(ch.get("latest-release", "")),
                       sdk=str(ch.get("latest-sdk", "")))
        else:
            out["reason"] = "no .NET major has a preview or RC channel"
    return out


def main():
    out = pick(get_json(INDEX))
    line = "\n".join(f"{k}={v}" for k, v in out.items())
    target = os.environ.get("GITHUB_OUTPUT")
    if target:
        with open(target, "a", encoding="utf-8") as fh:
            fh.write(line + "\n")
    print(line)


if __name__ == "__main__":
    main()
