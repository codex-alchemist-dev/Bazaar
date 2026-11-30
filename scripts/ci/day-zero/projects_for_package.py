#!/usr/bin/env python3
"""Lists the projects to build and test when one NuGet package moves to a preview.

Finds every csproj that references the package, then walks the project-reference graph in
reverse to find the test projects that depend on those projects. Prints two lists:
  build=<space-separated csproj paths that reference the package>
  test=<space-separated test csproj paths that reach them>
Writes the same to $GITHUB_OUTPUT when set. When nothing references the package, both are empty.
"""
import os
import re
import sys

REF = re.compile(r'<ProjectReference\s+Include="([^"]+)"')


def main():
    package = sys.argv[1]
    root = sys.argv[2] if len(sys.argv) > 2 else "."
    projects = []
    for base in ("src", "tests"):
        for d, _, files in os.walk(os.path.join(root, base)):
            projects += [os.path.join(d, f) for f in files if f.endswith(".csproj")]
    uses_pkg = re.compile(r'<PackageReference\s+[^>]*Include="' + re.escape(package) + r'"', re.I)
    direct, rdeps = [], {}
    for p in projects:
        with open(p, encoding="utf-8", errors="replace") as fh:
            text = fh.read()
        if uses_pkg.search(text):
            direct.append(p)
        for ref in REF.findall(text):
            target = os.path.normpath(os.path.join(os.path.dirname(p), ref.replace("\\", "/")))
            rdeps.setdefault(target, set()).add(os.path.normpath(p))
    seen, stack = set(os.path.normpath(p) for p in direct), [os.path.normpath(p) for p in direct]
    while stack:
        for parent in rdeps.get(stack.pop(), ()):
            if parent not in seen:
                seen.add(parent)
                stack.append(parent)
    tests = sorted(p for p in seen if re.search(r"[/\\]tests[/\\]", p) or p.endswith(".Tests.csproj"))
    out = {"build": " ".join(sorted(os.path.normpath(p) for p in direct)), "test": " ".join(tests)}
    lines = "\n".join(f"{k}={v}" for k, v in out.items())
    if os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as fh:
            fh.write(lines + "\n")
    print(lines)


if __name__ == "__main__":
    main()
