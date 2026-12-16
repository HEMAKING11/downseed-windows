#!/usr/bin/env python3
"""The controls the framework paints for itself carry the app's colours, on the control, not in App.xaml.

A toggle switch's on-state fill and knob, and a number box's focus edge, are looked up by the control's own template
from inside itself. A value declared in the application's theme dictionaries does not reach that lookup: on the a0c1116
stills the switch was the system's accent with the framework's knob, and every gate here was green, because the keys
existed and nothing asked where they were. That is the shape this checks.

Two rules, both of them about the same defect:

  1. No control's template keys are declared at application level. They look like a fix and are not one.
  2. Every ToggleSwitch and NumberBox names the keys its template uses in its own Resources, and every ToggleSwitch
     carries no OnContent or OffContent of its own: the framework's words are English in an Arabic app, and a switch
     in a row already means on or off.
  3. A checkbox or radio button built in code is built by the factory that paints it, never with new, because those two
     controls are created in a loop and have no XAML element to hang Resources on.

Plant a failure before trusting it: delete one brush from a toggle's Resources and this must say so.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
XAML = sorted(ROOT.glob("src/**/*.xaml"))

# What each control's template resolves inside itself, and so what the control has to name.
NEEDS = {
    "ToggleSwitch": [
        "ToggleSwitchFillOn",
        "ToggleSwitchFillOnPointerOver",
        "ToggleSwitchFillOnPressed",
        "ToggleSwitchStrokeOn",
        "ToggleSwitchStrokeOnPointerOver",
        "ToggleSwitchStrokeOnPressed",
        "ToggleSwitchKnobFillOn",
        "ToggleSwitchKnobFillOnPointerOver",
        "ToggleSwitchKnobFillOnPressed",
    ],
    "AutoSuggestBox": [
        "TextControlElevationBorderFocusedBrush",
        "TextControlBorderBrushFocused",
        "TextControlFocusBorderBrush",
        "ControlElevationBorderFocusedBrush",
        "SystemControlHighlightAccentBrush",
    ],
    "NumberBox": [
        "TextControlElevationBorderFocusedBrush",
        "TextControlBorderBrushFocused",
        "TextControlFocusBorderBrush",
        "ControlElevationBorderFocusedBrush",
        "SystemControlHighlightAccentBrush",
    ],
}

# The tag name has to be followed by a space, a slash or the end of the tag: without that this also matches
# <ToggleSwitch.Resources>, which is the very thing it is looking for and has no Resources of its own.
OPEN = re.compile(r"<(?P<tag>ToggleSwitch|NumberBox|AutoSuggestBox)(?=[\s/>])(?P<attrs>[^>]*?)(?P<close>/?)>", re.S)
APP_LEVEL = re.compile(r'x:Key="(ToggleSwitch[A-Za-z]+)"')


def element_body(text, start, tag, self_closing):
    if self_closing:
        return ""
    end = text.find("</%s>" % tag, start)
    return text[start:end] if end > 0 else ""


METHOD = re.compile(r"^\s*(?:private|internal|public|protected)\s[^;{]*\b(?P<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(")
CREATED = re.compile(r"new\s+(CheckBox|RadioButton)\b")


def code_problems():
    """A control created in code cannot carry XAML Resources, so it goes through the factory that paints it."""
    problems = []
    for path in sorted(ROOT.glob("src/**/*.cs")):
        current = ""
        for n, line in enumerate(path.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            m = METHOD.match(line)
            if m:
                current = m.group("name")
            for hit in CREATED.finditer(line):
                if not current.startswith("Accent"):
                    problems.append("%s:%d: %s is created with new outside an Accent factory; use the factory, "
                                    "which names the template's brushes on the control"
                                    % (path.relative_to(ROOT), n, hit.group(1)))
    return problems


def main():
    problems = []
    checked = 0

    app = ROOT / "src" / "Downseed.App" / "App.xaml"
    if app.exists():
        for n, line in enumerate(app.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            for key in APP_LEVEL.findall(line):
                problems.append(
                    "%s:%d: %s is declared at application level, where a control template cannot see it; "
                    "name it in the control's own Resources" % (app.relative_to(ROOT), n, key))

    for path in XAML:
        text = path.read_text(encoding="utf-8", errors="ignore")
        for m in OPEN.finditer(text):
            tag = m.group("tag")
            attrs = m.group("attrs")
            checked += 1
            body = element_body(text, m.end(), tag, m.group("close") == "/")
            where = "%s:%d" % (path.relative_to(ROOT), text.count("\n", 0, m.start()) + 1)

            own = "<%s.Resources>" % tag
            if own not in body:
                problems.append("%s: %s has no %s of its own, so its template paints with the framework's colours"
                                % (where, tag, own))
                continue
            resources = body[body.find(own):]
            for key in NEEDS[tag]:
                if 'x:Key="%s"' % key not in resources:
                    problems.append("%s: %s does not name %s in its own Resources" % (where, tag, key))

            if tag == "ToggleSwitch":
                for word in ("OnContent", "OffContent"):
                    if not re.search(r'\b%s=""' % word, attrs):
                        problems.append("%s: ToggleSwitch still carries the framework's %s words" % (where, word))

    problems.extend(code_problems())

    for line in problems:
        print("FAIL " + line)
    print("control-accent-check: %d control(s), %d problem(s)" % (checked, len(problems)))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
