#!/usr/bin/env python3
"""Every animation in the window asks Motion, and takes its duration from Motion.

Two rules, both from docs/STYLE.md section 6 and from main's standing line that the person's own setting outranks the
design:

1. A file that animates anything (`DoubleAnimation`, a `Storyboard`) must ask `Motion.Enabled` before it runs. The
   reduced-motion promise is not a preference about taste; a build that animates anyway tells someone their setting was
   ignored. On 2026-12-22 four sites animated and three of them asked, and nothing could see the fourth.
2. A file that animates must not write its own duration for the animation. The allowed durations are 90/120/150/200/250/300/1600 and the
   sweep's 1.4s, they live in Motion.cs, and a call site with its own number is a duration nobody reviews - two of them
   drifting apart is how one screen starts feeling different from the one beside it.

Motion.cs itself is the one file allowed to hold the numbers, because it is where they are defined.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
APP = os.path.join(ROOT, "src", "Downseed.App")
TABLE = "Motion.cs"
ANIMATES = re.compile(r"\bDoubleAnimation\b|new\s+Storyboard\b")
GATE = re.compile(r"\bMotion\.Enabled\b")
DURATION = re.compile(r"new\s+Duration\s*\(\s*TimeSpan\.From|Duration\s*=\s*[^;]*TimeSpan\.From")

problems = []


def main():
    for base, dirs, names in os.walk(APP):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for name in sorted(names):
            if not name.endswith(".cs") or name == TABLE:
                continue
            path = os.path.join(base, name)
            rel = os.path.relpath(path, ROOT).replace(os.sep, "/")
            lines = list(open(path, encoding="utf-8"))
            if not any(ANIMATES.search(line) for line in lines):
                continue
            if not any(GATE.search(line) for line in lines):
                problems.append(f"{rel}: animates and never asks Motion.Enabled")
            for number, line in enumerate(lines, start=1):
                if DURATION.search(line):
                    problems.append(f"{rel}:{number}: a duration is written at the call site - take it from Motion")

    if problems:
        for p in problems:
            print(p, file=sys.stderr)
        print(f"motion-check: {len(problems)} problem(s)", file=sys.stderr)
        return 1
    print("motion-check: every animation asks Motion and takes its duration from it")
    return 0


if __name__ == "__main__":
    sys.exit(main())
