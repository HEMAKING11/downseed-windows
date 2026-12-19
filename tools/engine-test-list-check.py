#!/usr/bin/env python3
"""Every engine test class must be named by a CI filter, or it never runs.

The Windows job splits the engine suite into two jobs by class name, which means a class written after the list was
last edited is silently skipped: the job goes green, the suite grows a blind spot, and nothing fails. This check reads
the classes out of the built test assembly and the names out of the workflow, and fails when a class exists that no
filter selects. It is deliberately a list check and not a run: it costs a build, not a suite.

Usage: python3 tools/engine-test-list-check.py
"""
import os
import re
import subprocess
import sys

ASSEMBLY = "tests/Downseed.Engine.Tests/Downseed.Engine.Tests.csproj"
WORKFLOW = ".github/workflows/windows.yml"


def dotnet() -> str:
    """The same binary the gates use: the SDK the repo installs lives under the home directory, not on PATH."""
    local = os.path.join(os.path.expanduser("~"), "dotnet", "dotnet")
    return local if os.path.exists(local) else "dotnet"


def classes_in_assembly() -> set[str]:
    run = subprocess.run(
        [dotnet(), "test", ASSEMBLY, "--no-build", "--list-tests", "--nologo"],
        capture_output=True, text=True)
    if run.returncode != 0:
        print("engine-test-list-check: the test assembly could not be listed - build it first")
        print((run.stderr or run.stdout).strip()[:600])
        sys.exit(1)
    out = run.stdout
    found = set()
    for line in out.splitlines():
        line = line.strip()
        # Downseed.Engine.Tests.<Class>.<Method>
        m = re.match(r"^Downseed\.Engine\.Tests\.([A-Za-z0-9_]+)\.", line)
        if m:
            found.add(m.group(1))
    return found


def main() -> int:
    workflow = open(WORKFLOW, encoding="utf-8").read()
    named = set(re.findall(r"FullyQualifiedName~([A-Za-z0-9_]+)\.", workflow))
    classes = classes_in_assembly()
    if not classes:
        print("engine-test-list-check: no test classes found in the assembly - the check cannot see what it checks")
        return 1
    missing = sorted(classes - named)
    if missing:
        print("engine-test-list-check: %d test class(es) exist and no CI filter selects them:" % len(missing))
        for name in missing:
            print("  " + name)
        print("Add each one to a filter in %s, or it never runs." % WORKFLOW)
        return 1
    print("engine-test-list-check: %d test classes, all selected by a CI filter" % len(classes))
    return 0


if __name__ == "__main__":
    sys.exit(main())
