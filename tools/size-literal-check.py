#!/usr/bin/env python3
"""No font size is written as a number in the window's code.

Main's decision 2026-12-20: the scale is {12, 15, 16, 17, 20, 24}, every size has its line token, and a size written as
a number is outside the scale by construction. 51 FontSize numbers were in src/Downseed.App and no gate could see them,
so a screen could drift to 14 or 18 and pass every check. The tokens live in App.xaml and are read in C# through
Downseed.App.Sizes; a literal FontSize is the failure.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
APP = os.path.join(ROOT, "src", "Downseed.App")
SCALE = {12, 15, 16, 17, 20, 24}
LITERAL = re.compile(r"FontSize\s*=\s*(\d+(?:\.\d+)?)")

problems = []


def main():
    for base, dirs, names in os.walk(APP):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for name in sorted(names):
            if not name.endswith(".cs") or name == "Sizes.cs":
                continue
            path = os.path.join(base, name)
            rel = os.path.relpath(path, ROOT).replace(os.sep, "/")
            for number, line in enumerate(open(path, encoding="utf-8"), start=1):
                for m in LITERAL.finditer(line):
                    problems.append(f"{rel}:{line} sets FontSize = {m.group(1)} as a number; use Sizes.*")

    if problems:
        for p in problems:
            print(p, file=sys.stderr)
        print(f"size-literal-check: {len(problems)} problem(s)", file=sys.stderr)
        return 1
    print("size-literal-check: every size comes from the scale")
    return 0


if __name__ == "__main__":
    sys.exit(main())
