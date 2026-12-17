#!/usr/bin/env python3
"""Every event handler a XAML file names must have the signature the event actually uses.

The XAML generator wires `Click="Foo_Click"` to a method and the compiler checks the delegate - but that generator
only runs on Windows, so a handler with the wrong argument type passes every local gate and fails at publish. It cost
two runs on 2026-12-16: a static member called through an instance (CS0176), and a TimePicker handler declared with the
wrong event-args type (CS0123).

This reads the events this app actually uses, with the type each one passes, and checks the method's second parameter.
A handler taking `object?`/`object` for the argument is accepted for events whose args the code never reads.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
XAML = sorted(ROOT.glob("src/**/*.xaml"))
CS = sorted(ROOT.glob("src/**/*.cs"))

# event name -> the args type WinUI passes. Only events this app wires.
ARGS = {
    "Click": "RoutedEventArgs",
    "Toggled": "RoutedEventArgs",
    "Checked": "RoutedEventArgs",
    "Unchecked": "RoutedEventArgs",
    "GotFocus": "RoutedEventArgs",
    "LostFocus": "RoutedEventArgs",
    "Loaded": "RoutedEventArgs",
    "Unloaded": "RoutedEventArgs",
    "SelectionChanged": "SelectionChangedEventArgs",
    "TextChanged": "TextChangedEventArgs",   # TextBox; AutoSuggestBox passes AutoSuggestBoxTextChangedEventArgs
    "QueryIcon": "RoutedEventArgs",
    "TimeChanged": "TimePickerValueChangedEventArgs",
    "ValueChanged": "NumberBoxValueChangedEventArgs",
    "KeyDown": "KeyRoutedEventArgs",
    "ItemClick": "ItemClickEventArgs",
    "DoubleTapped": "DoubleTappedRoutedEventArgs",
    "Tapped": "TappedRoutedEventArgs",
    "PointerPressed": "PointerRoutedEventArgs",
    "PointerReleased": "PointerRoutedEventArgs",
    "SuggestionChosen": "AutoSuggestBoxSuggestionChosenEventArgs",
    "QuerySubmitted": "AutoSuggestBoxQuerySubmittedEventArgs",
    "TextSubmitted": "AutoSuggestBoxTextChangedEventArgs",
    "DragOver": "DragEventArgs",
    "Drop": "DragEventArgs",
}

WIRE = re.compile(r'\b(' + "|".join(ARGS) + r')="([A-Za-z_][A-Za-z0-9_]*)"')
METHOD = re.compile(r'(?:private|public|protected|internal)\s+(?:async\s+)?void\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(([^)]*)\)')


def methods():
    found = {}
    for path in CS:
        for m in METHOD.finditer(path.read_text(encoding="utf-8", errors="ignore")):
            found.setdefault(m.group(1), []).append(m.group(2))
    return found


def main():
    declared = methods()
    problems = []
    checked = 0
    for path in XAML:
        for n, line in enumerate(path.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            for event, handler in WIRE.findall(line):
                checked += 1
                sigs = declared.get(handler)
                if not sigs:
                    # A handler the XAML names and no C# file declares used to be skipped here, on the belief that
                    # api-check caught it. It does not: api-check compiles the window's C# against XAML stubs, so the
                    # XAML is not read as XAML at all. A planted `Click="NoSuchHandlerAnywhere"` passed both gates and
                    # would have failed on the runner's XAML compiler, which is the exact cost this file exists to
                    # avoid. So it is a problem here now.
                    problems.append(
                        f"{path.relative_to(ROOT)}:{n}: {event}=\"{handler}\" names a method no C# file declares")
                    continue
                want = ARGS[event]
                # AutoSuggestBox raises TextChanged with its own args type, so either is right for that event.
                wants = {want, "AutoSuggestBoxTextChangedEventArgs"} if event == "TextChanged" else {want}
                ok = False
                for sig in sigs:
                    parts = [p.strip() for p in sig.split(",") if p.strip()]
                    if len(parts) != 2:
                        continue
                    tokens = parts[1].split()
                    second = tokens[-2] if len(tokens) >= 2 else tokens[-1]
                    # A fully qualified type names the same class: Microsoft.UI.Xaml.Input.KeyRoutedEventArgs is
                    # KeyRoutedEventArgs, and the delegate accepts either spelling.
                    second = second.rsplit(".", 1)[-1]
                    if second in wants or second in ("object", "object?"):
                        ok = True
                if not ok:
                    problems.append(
                        f"{path.relative_to(ROOT)}:{n}: {event}=\"{handler}\" passes {want}, "
                        f"and the method takes {sigs[0]!r}")
    for line in problems:
        print("FAIL " + line)
    print(f"handler-check: {checked} handler reference(s), {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
