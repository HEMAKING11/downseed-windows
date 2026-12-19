#!/usr/bin/env python3
"""No colour is written as a number in the window's code.

Main's order 2026-12-19: the 24 colours hardcoded in src/Downseed.App move to App.xaml resources and a gate keeps them
there. A colour literal is invisible to every other gate and cannot be shared: a card scrim in four stops and a badge
in another file had to agree by eye.

Two exemptions, both named here rather than kept as a list of files:
  * Ink.cs is the table that reads the resources, so it holds their values by construction;
  * the diagnostic border frame paints in green and magenta on purpose - a colour that cannot be mistaken for the
    design is the whole point of that frame.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
APP = os.path.join(ROOT, "src", "Downseed.App")
LITERAL = re.compile(r"Color\.FromArgb\(")
DIAGNOSTIC = {"(255, 0, 255, 0)", "(255, 255, 0, 255)"}

problems = []


def main():
    for base, dirs, names in os.walk(APP):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for name in sorted(names):
            if not name.endswith(".cs") or name == "Ink.cs":
                continue
            path = os.path.join(base, name)
            rel = os.path.relpath(path, ROOT).replace(os.sep, "/")
            for number, line in enumerate(open(path, encoding="utf-8"), start=1):
                if not LITERAL.search(line):
                    continue
                if any(d in line for d in DIAGNOSTIC):
                    continue
                problems.append(f"{rel}:{number} builds a colour from numbers; use Ink.Color(\"...\")")

    if problems:
        for p in problems:
            print(p, file=sys.stderr)
        print(f"color-literal-check: {len(problems)} problem(s)", file=sys.stderr)
        return 1
    print("color-literal-check: every colour comes from a resource")
    return 0


if __name__ == "__main__":
    sys.exit(main())
