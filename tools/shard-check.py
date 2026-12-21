#!/usr/bin/env python3
"""A test class that compiles and runs in no job is not a test.

`dotnet-gates` already fails a test *project* that no job runs. The engine tests are split across two shards by a closed
list of class names inside `--filter`, and that list is not checked against the classes that exist: add `ZebraTests.cs`
and it is compiled, matched by neither shard, never executed, and CI stays green. This is the same rule one level down
(dead-code item 4, 2026-12-21).

It reads the two filter strings out of `.github/workflows/windows.yml`, collects the class names they name, and fails by
name for every `[Fact]`/`[Theory]`-bearing class in the engine tests that neither shard would run.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WORKFLOW = os.path.join(ROOT, ".github", "workflows", "windows.yml")
TESTS = os.path.join(ROOT, "tests", "Downseed.Engine.Tests")


def named_in_shards(text):
    names = set()
    for m in re.finditer(r'FullyQualifiedName~([A-Za-z0-9_.]+)', text):
        names.add(m.group(1))
    return names


def test_classes():
    classes = {}
    for name in sorted(os.listdir(TESTS)):
        if not name.endswith(".cs"):
            continue
        code = open(os.path.join(TESTS, name), encoding="utf-8").read()
        # Top-level classes only, matched at column zero: a nested helper class sits inside its test class and would
        # otherwise inherit that class's [Fact] and be reported as a test class of its own.
        for m in re.finditer(r"(?m)^(?:public|internal)?\s*(?:sealed\s+|partial\s+)*class\s+(\w+)", code):
            start = m.end()
            nxt = re.search(r"(?m)^(?:public|internal)?\s*(?:sealed\s+|partial\s+)*class\s+\w+", code[start:])
            body = code[start: start + (nxt.start() if nxt else len(code) - start)]
            if re.search(r"\[(Fact|Theory)", body):
                classes[m.group(1)] = name
    return classes


def main():
    text = open(WORKFLOW, encoding="utf-8").read()
    shards = named_in_shards(text)
    if not shards:
        print("shard-check: no --filter shard list found in windows.yml")
        return 1
    classes = test_classes()
    missing = sorted(c for c in classes if c not in shards and not any(c in s for s in shards))
    for c in missing:
        print("shard-check: %s (%s) runs in no shard" % (c, classes[c]))
    print("shard-check: %d test class(es), %d named by a shard, %d in none" % (len(classes), len(classes) - len(missing), len(missing)))
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main())
