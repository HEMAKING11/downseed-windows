#!/usr/bin/env python3
"""Every piece of text in the window's XAML carries a line height.

Main's order 2026-12-19: 42 elements set a size and no LineHeight, so a wrapped line fell back to the family's own
default leading and sat tighter than the same size drawn in C#. The size tokens already pair each size with its line
(Downseed.Size.Body 15 / Body.Line 20, Label 17/24, Title 20/28, Hero 24/32); this check makes the pair mandatory.

Two failures:
  * a tag that sets one of the text size tokens without the matching line token;
  * a literal FontSize number, which is a size outside the scale by construction (the tokens are the scale).
The icon size is not text and is exempt: a glyph is one line of its own and has no leading.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
XAML = os.path.join(ROOT, "src", "Downseed.App")

TEXT_SIZES = {
    "Downseed.Size.Body": "Downseed.Size.Body.Line",
    "Downseed.Size.Label": "Downseed.Size.Label.Line",
    "Downseed.Size.Title": "Downseed.Size.Title.Line",
    "Downseed.Size.Hero": "Downseed.Size.Hero.Line",
    "Downseed.Size.Row": "Downseed.Size.Row.Line",
    "Downseed.Size.Number": "Downseed.Size.Number.Line",
}
TAG = re.compile(r"<[A-Za-z][^<>]*?/?>", re.S)
SIZE = re.compile(r'FontSize="\{StaticResource ([A-Za-z0-9_.]+)\}"')
LITERAL = re.compile(r'FontSize="(\d+(?:\.\d+)?)"')

problems = []


def main():
    for base, dirs, names in os.walk(XAML):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for name in sorted(names):
            if not name.endswith(".xaml"):
                continue
            path = os.path.join(base, name)
            rel = os.path.relpath(path, ROOT).replace(os.sep, "/")
            text = open(path, encoding="utf-8").read()
            for m in TAG.finditer(text):
                tag = m.group(0)
                line = text.count("\n", 0, m.start()) + 1
                # Only a TextBlock takes a LineHeight. A TextBox, an AutoSuggestBox and a ComboBox set a size and draw
                # one line inside their own chrome, so a missing LineHeight there is not a defect.
                element = re.match(r"<([A-Za-z][\w.]*)", tag)
                text_element = bool(element) and element.group(1) in ("TextBlock", "RichTextBlock")
                for size in SIZE.finditer(tag):
                    token = size.group(1)
                    if token not in TEXT_SIZES or not text_element:
                        continue
                    if "LineHeight=" not in tag:
                        problems.append(f"{rel}:{line} sets {token} with no LineHeight")
                # LineHeight exists on TextBlock and RichTextBlock, not on a Button, a ComboBox or a TextBox: the first
                # pass of this check added it to those and the XAML compiler refused the build (2026-12-19, WMC0011).
                if "LineHeight=" in tag and element and element.group(1) not in ("TextBlock", "RichTextBlock"):
                    problems.append(f"{rel}:{line} sets LineHeight on {element.group(1)}, which has no LineHeight")
                for lit in LITERAL.finditer(tag):
                    problems.append(f"{rel}:{line} sets FontSize=\"{lit.group(1)}\" as a number, not a size token")

    if problems:
        for p in problems:
            print(p, file=sys.stderr)
        print(f"text-line-check: {len(problems)} problem(s)", file=sys.stderr)
        return 1
    print("text-line-check: every text size carries its line")
    return 0


if __name__ == "__main__":
    sys.exit(main())
