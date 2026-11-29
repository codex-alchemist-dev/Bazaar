#!/usr/bin/env python3
"""Fail if any GitHub workflow file repeats a key in the same mapping.

GitHub rejects a workflow file with a duplicate key, and then the whole file
runs no jobs. This check parses every file in .github/workflows and reports
each duplicate with its file and line, so the error shows on the PR before merge.
"""
import glob
import sys

import yaml


class StrictLoader(yaml.SafeLoader):
    pass


def construct_mapping(loader, node, deep=False):
    seen = set()
    for key_node, _ in node.value:
        key = loader.construct_object(key_node, deep=True)
        if key in seen:
            raise yaml.constructor.ConstructorError(
                None, None,
                f"duplicate key '{key}'",
                key_node.start_mark)
        seen.add(key)
    return loader.construct_mapping(node, deep)


StrictLoader.add_constructor(
    yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, construct_mapping)

failures = 0
for path in sorted(glob.glob('.github/workflows/*.yml') + glob.glob('.github/workflows/*.yaml')):
    try:
        with open(path, encoding='utf-8') as handle:
            yaml.load(handle, Loader=StrictLoader)
    except yaml.YAMLError as error:
        failures += 1
        mark = getattr(error, 'problem_mark', None) or getattr(error, 'context_mark', None)
        where = f":{mark.line + 1}" if mark else ""
        print(f"::error file={path}{where}::{error.problem or error}")
    except OSError as error:
        failures += 1
        print(f"::error file={path}::{error}")

if failures:
    print(f"{failures} workflow file(s) have duplicate or invalid keys.")
    sys.exit(1)
print("All workflow files parse with no duplicate keys.")
