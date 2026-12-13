#!/usr/bin/env python3
"""Every {x:Bind} name in the XAML must exist as a public property.

The WinUI XAML compiler reports an unknown x:Bind property as WMC9999 "could not find any
resources appropriate for the specified culture", which names nothing. This check names the
property and the file instead, in a second, before a Windows runner is spent on it.
"""
import os
import re
import sys
from gate_paths import CATALOGUE

ROOT = sys.argv[1] if len(sys.argv) > 1 else "."
XAML = ["src/Downseed.App/ShellView.xaml", "src/Downseed.App/MainWindow.xaml"]
SOURCES = ["src/Downseed.Core/DownloadRowVm.cs", "src/Downseed.Core/CompletedRowVm.cs",
           CATALOGUE, "src/Downseed.App/ShellView.xaml.cs"]

BIND = re.compile(r"\{x:Bind\s+([A-Za-z_][A-Za-z0-9_]*)")
PROP = re.compile(r"public\s+(?:[\w<>?\[\],\. ]+?)\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:\{|=>)")

known = set()
for path in SOURCES:
    full = os.path.join(ROOT, path)
    if not os.path.exists(full):
        continue
    for match in PROP.finditer(open(full, encoding="utf-8").read()):
        known.add(match.group(1))

failures = []

ATTR = re.compile(r'([A-Za-z_:][A-Za-z0-9_:.\-]*)\s*=\s*"')
for path in XAML:
    full = os.path.join(ROOT, path)
    if not os.path.exists(full):
        continue
    text = open(full, encoding="utf-8").read()
    for number, line in enumerate(text.splitlines(), 1):
        names = ATTR.findall(line)
        for attribute in sorted({a for a in names if names.count(a) > 1}):
            failures.append(f"{path}:{number}  attribute {attribute} appears twice on one element")
        for name in BIND.findall(line):
            if name not in known:
                failures.append(f"{path}:{number}  x:Bind {name} - no such public property")

for failure in failures:
    print("FAIL", failure)
print(f"{len(failures)} unknown binding(s)")
sys.exit(1 if failures else 0)
