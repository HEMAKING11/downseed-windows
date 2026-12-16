#!/usr/bin/env python3
"""Every StaticResource and ThemeResource a XAML file asks for must be a key that exists.

The XAML compiles and the window does not open: that is what a missing key does, and no gate here could see it because
the keys are only resolved when the window parses - on the runner, after a ten minute wait. It cost a run twice today
({StaticResource Error} where the key is Downseed.Color.Error, and the same shape before it).

Keys come from App.xaml and from every ResourceDictionary the repo carries. System keys are allowed only when they are
names this app does not define but WinUI does, and that list is explicit so a typo cannot hide behind it.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
KEY = re.compile(r'x:Key="([^"]+)"')
USE = re.compile(r'\{(?:Static|Theme)Resource\s+([^}]+)\}')

# WinUI's own keys: theme brushes and styles a control template resolves without this app defining them.
SYSTEM = {
    "SystemControlBackgroundAccentBrush", "SystemControlForegroundBaseHighBrush",
    "DefaultTextForegroundThemeBrush", "ApplicationPageBackgroundThemeBrush",
    "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush",
    "SystemFillColorCriticalBrush", "ControlFillColorDefaultBrush", "SubtleFillColorSecondaryBrush",
    "AccentFillColorDefaultBrush", "CardBackgroundFillColorDefaultBrush", "DividerStrokeColorDefaultBrush",
    "SystemColorWindowColor", "SystemColorHighlightColor", "SystemColorWindowTextColor",
}


def defined_keys():
    keys = set()
    for path in list(ROOT.glob("src/**/*.xaml")):
        keys.update(KEY.findall(path.read_text(encoding="utf-8", errors="ignore")))
    return keys


def main():
    keys = defined_keys()
    problems = []
    checked = 0
    for path in sorted(ROOT.glob("src/**/*.xaml")):
        for n, line in enumerate(path.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            for name in USE.findall(line):
                name = name.strip()
                # {StaticResource Foo} only; a resource with a converter parameter is out of scope here
                if not re.fullmatch(r"[A-Za-z0-9_.]+", name):
                    continue
                checked += 1
                if name not in keys and name not in SYSTEM:
                    problems.append(f"{path.relative_to(ROOT)}:{n}: no resource named {name}")
    for line in problems:
        print("FAIL " + line)
    print(f"resource-check: {checked} resource reference(s), {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
