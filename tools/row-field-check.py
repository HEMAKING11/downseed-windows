#!/usr/bin/env python3
"""A variable that holds the result of EnqueueAsync is a DownloadRow, which has no .Row.

The shots pass died twice on app-side C# that cannot be compiled on this machine: the XAML compiler is a Windows
binary, so nothing reaches Csc locally and the runner's xaml job is the first compiler to see the file. This is the
one mistake that cost two runs, so it gets a check that runs here in a second: `probe?.Row.State` on a value returned
by EnqueueAsync is always wrong - the value IS the row.
"""
import re, sys, pathlib

root = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else '.')
bad = []
for path in root.glob('src/Downseed.App/*.cs'):
    text = path.read_text(encoding='utf-8')
    holders = set()
    for m in re.finditer(r'(\w+)\s*=\s*await\s+EnqueueAsync\(', text):
        holders.add(m.group(1))
    for name in holders:
        for m in re.finditer(re.escape(name) + r'\s*\??\.\s*Row\b', text):
            line = text[:m.start()].count('\n') + 1
            bad.append(f"{path}:{line}: {name} holds a DownloadRow and has no .Row")
for b in bad:
    print(b)
print(f"row-field-check: {len(bad)} problem(s)")
sys.exit(1 if bad else 0)
