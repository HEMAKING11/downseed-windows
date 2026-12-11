#!/usr/bin/env python3
"""Accessibility / RTL / contrast gate for the Downseed WinUI shell.

Static checks over the app's XAML and C# that fail loudly on the things a
screen reader, a keyboard and an Arabic reader all depend on:

  1. every interactive control has an accessible name (AutomationProperties.Name
     or a visible text label), and icon-only buttons are named explicitly;
  2. the row list exposes a name per row and a real progress value;
  3. no Arabic UI string is hardcoded outside the Text catalogue, and the Arabic
     and English catalogues carry the same keys;
  4. text that holds a file path is pinned LTR inside an RTL line;
  5. every foreground/background pair in the palette meets WCAG AA.

Usage:  python3 a11y-check.py <repo-root>
Exit code 0 when clean, 1 when anything failed. No dependencies.
"""
import os
import re
import sys

FAIL = []


def fail(check, where, msg):
    FAIL.append((check, where, msg))


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


# --------------------------------------------------------------------------- xaml
CONTROL_TAGS = ["Button", "TextBox", "NumberBox", "CheckBox", "ComboBox",
                "ToggleSwitch", "RadioButton", "Slider", "ListView", "HyperlinkButton"]
# Controls whose accessible name cannot come from their own text content.
ICON_ONLY = re.compile(r"<(Button|HyperlinkButton)\b[^>]*>\s*<FontIcon\b", re.S)


def xaml_controls(src, name):
    """Yield (tag, line, block) for each interactive control in a XAML file."""
    for m in re.finditer(r"<(%s)\b(.*?)(/>|>(.*?)</\1>)" % "|".join(CONTROL_TAGS),
                         src, re.S):
        tag, attrs, block = m.group(1), m.group(2), m.group(4) or ""
        line = src[: m.start()].count("\n") + 1
        yield tag, line, attrs, block, m.group(0)


def has_name(attrs, block):
    if "AutomationProperties.Name" in attrs:
        return True
    # A control whose content is plain text gets its name from that text.
    text = re.sub(r"<[^>]+>", "", block).strip()
    return bool(text)


def check_names(root):
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml")
    src = read(path)
    for tag, line, attrs, block, whole in xaml_controls(src, path):
        if tag in ("ListView",):
            continue
        if not has_name(attrs, block):
            kind = "icon-only" if re.search(r"<FontIcon\b", block) else "no label"
            fail("A1 name", "%s:%d" % (path, line),
                 "<%s> has no accessible name (%s)" % (tag, kind))

    # Rows: the ListViewItem container needs a name of its own; a DataTemplate root
    # does not become the item's name.
    if "AutomationProperties.Name" not in src.split("<ListView.ItemContainerStyle>")[1].split("</ListView.ItemContainerStyle>")[0] \
            if "<ListView.ItemContainerStyle>" in src else True:
        fail("A2 row name", "%s" % path,
             "ListViewItem container style sets no AutomationProperties.Name: rows "
             "are announced from the data object (no ToString) or not at all")

    # Progress: a drawn bar reports no value to UIA.
    if "<ProgressBar" not in src and "ShowProgressBar" in src:
        fail("A3 progress", "%s" % path,
             "the row progress is drawn from two Borders, not a ProgressBar, so UIA "
             "gets no RangeValuePattern and the bar has no name")

    # Tab stops per row.
    tpl = src.split("<ListView.ItemTemplate>")[1].split("</ListView.ItemTemplate>")[0] \
        if "<ListView.ItemTemplate>" in src else ""
    stops = len(re.findall(r"<Button\b", tpl))
    if stops > 2:
        fail("A4 tab stops", "%s" % path,
             "%d tab-stoppable buttons inside every row template: a list of 30 rows is "
             "%d Tab presses end to end" % (stops, stops * 30))

    # Row keyboard: no context menu, no Enter/Space handling.
    if "MenuFlyout" not in src:
        fail("A5 keyboard", "%s" % path,
             "no MenuFlyout anywhere: Shift+F10 / the Menu key opens nothing on a row")
    code = read(os.path.join(root, "src/Downseed.App/ShellView.xaml.cs"))
    if not re.search(r"(RowsList|ListView)[^\n]*KeyDown|KeyboardAccelerator", code + src):
        fail("A5 keyboard", "src/Downseed.App/ShellView.xaml.cs",
             "nothing handles Enter/Space/Shift+F10 on the row list")


def check_rtl(root):
    app = os.path.join(root, "src/Downseed.App/ShellView.xaml")
    src = read(app)
    # Path text inside an RTL line must be pinned LTR or bidi reorders it.
    for m in re.finditer(r'<TextBlock[^>]*x:Name="(FolderText|PathText)"[^>]*>', src):
        if "FlowDirection" not in m.group(0):
            fail("R1 bidi path", "%s:%d" % (app, src[: m.start()].count("\n") + 1),
                 "<TextBlock x:Name=\"%s\"> holds a file path but keeps the RTL flow "
                 "direction: bidi reorders the segments" % m.group(1))
    # A ContentDialog is not in the page's flow-direction tree.
    code = read(os.path.join(root, "src/Downseed.App/ShellView.xaml.cs"))
    dialogs = code.count("new ContentDialog")
    withdir = len(re.findall(r"new ContentDialog\s*\{[^}]*FlowDirection", code, re.S))
    if dialogs and withdir < dialogs:
        fail("R2 dialog rtl", "src/Downseed.App/ShellView.xaml.cs",
             "%d of %d ContentDialogs set no FlowDirection: they open LTR inside an "
             "Arabic window" % (dialogs - withdir, dialogs))
    # The title bar is chrome: it must not mirror, and it must reserve the caption area.
    tb = src.split('x:Name="TitleBar"')[0].rsplit("<Grid", 1)[-1]
    if 'FlowDirection="LeftToRight"' not in src.split('x:Name="TitleBar"')[1][:400]:
        fail("R3 titlebar", "%s" % app,
             "the title bar grid mirrors with the content; its controls move under the "
             "system caption buttons (right on LTR Windows, left on RTL Windows)")
    if "RightInset" not in code and "LeftInset" not in code:
        fail("R3 titlebar", "src/Downseed.App/ShellView.xaml.cs",
             "nothing reserves AppWindow.TitleBar.LeftInset/RightInset: title-bar "
             "content sits under the caption buttons")


def check_copy(root):
    code = read(os.path.join(root, "src/Downseed.App/ShellView.xaml.cs"))
    # Demo rows exist only for the screenshot run; their titles are not UI copy.
    seed = code.split("private void SeedStates()")[-1]
    seed_start = code[: code.index("private void SeedStates()")].count("\n") + 1
    seed_end = code.index("private void SeedStates()") + len(seed)
    arabic = re.compile(r'"([^"\n]*[\u0600-\u06FF][^"\n]*)"')
    offset = 0
    for i, line in enumerate(code.split("\n"), 1):
        start = offset
        offset += len(line) + 1
        if line.strip().startswith("//"):
            continue
        if seed_start <= i <= code.count("\n"):
            # inside the screenshot seeds: demo titles, not shipped copy
            if start >= code.index("private void SeedStates()"):
                continue
        for m in arabic.finditer(line):
            if "ArabicButton.Content" in line or "EnglishButton.Content" in line:
                continue  # a language's own name is the same in both
            fail("C1 hardcoded", "src/Downseed.App/ShellView.xaml.cs:%d" % i,
                 "Arabic UI text outside the Text catalogue: %s" % m.group(1)[:40])
        for m in re.finditer(r'_text\.IsArabic\s*\?\s*"', line):
            fail("C1 hardcoded", "src/Downseed.App/ShellView.xaml.cs:%d" % i,
                 "language picked inline instead of a Text key")

    text = read(os.path.join(root, "src/Downseed.Core/Text.cs"))
    ar = text.split("private static string Arabic")[1].split("private static string English")[0]
    en = text.split("private static string English")[1]
    akeys = set(re.findall(r'"([a-z][\w.]*)"\s*=>', ar))
    ekeys = set(re.findall(r'"([a-z][\w.]*)"\s*=>', en))
    for k in sorted(akeys - ekeys):
        fail("C2 parity", "src/Downseed.Core/Text.cs", "key %r is Arabic-only" % k)
    for k in sorted(ekeys - akeys):
        fail("C2 parity", "src/Downseed.Core/Text.cs", "key %r is English-only" % k)

    # Engine reasons reach the row as Arabic sentences only.
    if "ReasonArabic" in read(os.path.join(root, "src/Downseed.Core/DownloadRowVm.cs")):
        fail("C3 reason", "src/Downseed.Core/DownloadRowVm.cs",
             "ReasonText returns the engine's Arabic sentence for both languages: "
             "English rows show Arabic failure reasons")


# --------------------------------------------------------------------------- colour
def hexes(src):
    return {m.group(1): m.group(2) for m in
            re.finditer(r'x:Key="([\w]+)"\s+Color="(#[0-9A-Fa-f]{6,8})"', src)}


def lum(h):
    h = h.lstrip("#")
    if len(h) == 8:
        h = h[2:]
    r, g, b = (int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))
    f = lambda c: c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4
    return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b)


def contrast(a, b):
    la, lb = lum(a), lum(b)
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)


PAIRS = [
    ("TextPrimary", "AppBackground", 4.5),
    ("TextSecondary", "Surface", 4.5),
    ("TextMuted", "Surface", 4.5),
    ("TextMuted", "AppBackground", 4.5),
    ("TextMuted", "SidebarBackground", 4.5),
    ("Accent", "AccentSoft", 4.5),          # the quality chip
    ("Accent", "Surface", 4.5),             # the error status line
    ("SurfaceHover", "Surface", 1.0),       # placeholder, keeps the table honest
]


def check_colour(root):
    app = read(os.path.join(root, "src/Downseed.App/App.xaml"))
    pal = hexes(app)
    for fg, bg, need in PAIRS:
        if fg not in pal or bg not in pal:
            continue
        r = contrast(pal[fg], pal[bg])
        if r < need:
            fail("K1 contrast", "src/Downseed.App/App.xaml",
                 "%s %s on %s %s = %.2f:1, needs %.1f:1" % (fg, pal[fg], bg, pal[bg], r, need))
    # White text on a filled accent button.
    if "Accent" in pal:
        r = contrast("#FFFFFF", pal["Accent"])
        if r < 4.5:
            fail("K1 contrast", "src/Downseed.App/App.xaml",
                 "white on Accent %s = %.2f:1, needs 4.5:1 for the 13px button label"
                 % (pal["Accent"], r))
    # The bar's empty track against the card it sits on.
    m = re.search(r'Background="#([0-9A-Fa-f]{6})"[^>]*CornerRadius="2"', app + read(
        os.path.join(root, "src/Downseed.App/ShellView.xaml")))
    if m and "Surface" in pal:
        r = contrast("#" + m.group(1), pal["Surface"])
        if r < 3.0:
            fail("K2 contrast", "src/Downseed.App/ShellView.xaml",
                 "progress track #%s on Surface = %.2f:1, needs 3:1 to read as a track"
                 % (m.group(1), r))


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "."
    check_names(root)
    check_rtl(root)
    check_copy(root)
    check_colour(root)
    by = {}
    for c, w, m in FAIL:
        by.setdefault(c, []).append((w, m))
    for c in sorted(by):
        print("\n== %s (%d)" % (c, len(by[c])))
        for w, m in by[c]:
            print("   %s  %s" % (w, m))
    print("\n%d finding(s)" % len(FAIL))
    return 1 if FAIL else 0


if __name__ == "__main__":
    sys.exit(main())
