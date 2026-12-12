#!/usr/bin/env python3
"""Accessibility / RTL / contrast gate for the Downseed WinUI shell.

Static checks over the app's XAML and C# that fail loudly on the things a
screen reader, a keyboard and an Arabic reader all depend on:

  A  names      every interactive control has an accessible name, either
                AutomationProperties.Name in XAML (literal or binding) or
                AutomationProperties.SetName for it in code; rows carry their
                own name; progress is a real ProgressBar; the row does not
                cost a Tab stop per action; the row menu and the list keys exist.
  C  copy       no Arabic UI string hardcoded in C#, no accessible name frozen
                in Arabic in XAML, Arabic and English catalogues carry the same
                keys, and a row's reason goes through the catalogue.
  R  rtl        paths are pinned LTR, dialogs take the window's flow direction,
                the title bar does not mirror and reserves the caption insets.
  K  contrast   every foreground/background pair the app actually paints meets
                WCAG AA, including the converter's own colours, the accent as a
                fill, the progress fill against its track, and the selected
                navigation state.

Usage:  python3 a11y-check.py <repo-root>
Exit code 0 when clean, 1 when anything failed. No dependencies.
"""
import glob
import os
import re
import sys

FAIL = []
CONTROL_TAGS = ["Button", "TextBox", "NumberBox", "CheckBox", "ComboBox",
                "ToggleSwitch", "RadioButton", "Slider", "HyperlinkButton"]


def fail(check, where, msg):
    FAIL.append((check, where, msg))


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def app_cs(root):
    return {p: read(p) for p in glob.glob(os.path.join(root, "src/Downseed.App/*.cs"))}


# ------------------------------------------------------------------ A: names
def xaml_controls(src):
    for m in re.finditer(r"<(%s)\b(.*?)(/>|>(.*?)</\1>)" % "|".join(CONTROL_TAGS), src, re.S):
        yield m.group(1), src[: m.start()].count("\n") + 1, m.group(2), m.group(4) or ""


def check_names(root):
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml")
    src = read(path)
    code = "\n".join(app_cs(root).values())
    named_in_code = set(re.findall(r"AutomationProperties\.SetName\(\s*(\w+)", code))

    for tag, line, attrs, block in xaml_controls(src):
        if tag == "ListView":
            continue
        if "AutomationProperties.Name" in attrs:
            continue
        name = re.search(r'x:Name="(\w+)"', attrs)
        if name and name.group(1) in named_in_code:
            continue
        if re.sub(r"<[^>]+>", "", block).strip():
            continue  # its own text is its name
        kind = "icon-only" if re.search(r"<FontIcon\b", block) else "no label"
        fail("A1 name", "%s:%d" % (path, line), "<%s> has no accessible name (%s)" % (tag, kind))

    style = src.split("<ListView.ItemContainerStyle>")[1].split("</ListView.ItemContainerStyle>")[0] \
        if "<ListView.ItemContainerStyle>" in src else ""
    if "AutomationProperties.Name" not in style and "AutomationProperties.Name" not in src.split("<ListView.ItemContainerStyle>")[0]:
        fail("A2 row name", path,
             "the ListViewItem container style sets no AutomationProperties.Name: rows are "
             "announced from the data object, which has no ToString")

    if "<ProgressBar" not in src:
        fail("A3 progress", path,
             "the row progress is not a ProgressBar, so UIA gets no value for it")
    elif "AutomationProperties.Name" not in src.split("<ProgressBar", 1)[1][:400]:
        fail("A3 progress", path, "the ProgressBar carries no accessible name")

    tpl = src.split("<ListView.ItemTemplate>")[1].split("</ListView.ItemTemplate>")[0] \
        if "<ListView.ItemTemplate>" in src else ""
    stops = len(re.findall(r"<Button\b", tpl))
    if stops > 2:
        fail("A4 tab stops", path,
             "%d tab-stoppable buttons inside every row template: a list of 30 rows is %d Tab "
             "presses end to end" % (stops, stops * 30))

    if "MenuFlyout" not in code and "MenuFlyout" not in src:
        fail("A5 menu", path, "no MenuFlyout anywhere: a row has no context menu at all")
    keys = code + src
    if not re.search(r"(RowsList|ListView)[^\n]*KeyDown|KeyDown=\"RowsList|ContextRequested|KeyboardAccelerator", keys):
        fail("A5 keyboard", "src/Downseed.App/ShellView.xaml.cs",
             "nothing handles Enter/Space/Shift+F10 on the row list")
    if "VirtualKey.Menu" not in code and "VirtualKey.F10" not in code and "ContextRequested" not in code:
        fail("A5 keyboard", "src/Downseed.App/ShellView.xaml.cs",
             "the row menu has no keyboard route (Shift+F10 / the Menu key / ContextRequested)")


# ------------------------------------------------------------------ C: copy
def check_copy(root):
    for path, code in app_cs(root).items():
        arabic = re.compile(r'"([^"\n]*[\u0600-\u06FF][^"\n]*)"')
        seed = code.find("private void SeedStates()")
        for marker in ("private void SeedTwentyRows(", "private async Task ChainAsync("):
            at = code.find(marker)
            if at >= 0 and (seed < 0 or at < seed):
                seed = at
        for i, line in enumerate(code.split("\n"), 1):
            start = sum(len(x) + 1 for x in code.split("\n")[: i - 1])
            if line.strip().startswith("//") or "Diag.Log(" in line:
                continue
            if seed >= 0 and start >= seed:
                continue  # screenshot seeds are demo data, not shipped copy
            for m in arabic.finditer(line):
                if "ArabicButton" in line or "EnglishButton" in line:
                    continue  # a language's own name is the same in both
                fail("C1 hardcoded", "%s:%d" % (path, i),
                     "Arabic UI text outside the Text catalogue: %s" % m.group(1)[:40])
            if re.search(r'_text\.IsArabic\s*\?\s*"', line):
                fail("C1 hardcoded", "%s:%d" % (path, i),
                     "language picked inline instead of a Text key")

    xaml = read(os.path.join(root, "src/Downseed.App/ShellView.xaml"))
    for m in re.finditer(r'AutomationProperties\.Name="([^"]*)"', xaml):
        if re.search(r"[\u0600-\u06FF]", m.group(1)):
            start = xaml.rfind("<", 0, m.start())
            end = xaml.find(">", m.start())
            element = xaml[start: end + 1]
            if 'Tag="ar"' in element or 'Tag="en"' in element:
                continue  # a language's own name is the same in both languages
            named = re.findall(r'x:Name="(\w+)"', element)
            code = read(os.path.join(root, "src/Downseed.App/ShellView.xaml.cs"))
            if named and ("AutomationProperties.SetName(%s," % named[-1]) in code:
                continue  # set from the catalogue on every language pass
            fail("C4 name language", "src/Downseed.App/ShellView.xaml:%d"
                 % (xaml[: m.start()].count("\n") + 1),
                 "accessible name frozen in Arabic (%r): it stays Arabic after the English switch"
                 % m.group(1)[:30])

    text = read(os.path.join(root, "src/Downseed.Core/Text.cs"))
    ar = text.split("private static string Arabic")[1].split("private static string English")[0]
    en = text.split("private static string English")[1]
    akeys = set(re.findall(r'"([a-z][\w.]*)"\s*=>', ar))
    ekeys = set(re.findall(r'"([a-z][\w.]*)"\s*=>', en))
    for k in sorted(akeys - ekeys):
        fail("C2 parity", "src/Downseed.Core/Text.cs", "key %r is Arabic-only" % k)
    for k in sorted(ekeys - akeys):
        fail("C2 parity", "src/Downseed.Core/Text.cs", "key %r is English-only" % k)

    vm = read(os.path.join(root, "src/Downseed.Core/DownloadRowVm.cs"))
    reason = re.search(r"public string ReasonText[^\n]*", vm)
    if reason and "_text.Reason(" not in reason.group(0):
        fail("C3 reason", "src/Downseed.Core/DownloadRowVm.cs",
             "ReasonText does not go through the catalogue: English rows get the Arabic sentence")


# ------------------------------------------------------------------ R: rtl
def check_rtl(root):
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml")
    src = read(path)
    code = "\n".join(app_cs(root).values())

    for m in re.finditer(r'<TextBlock[^>]*x:Name="(FolderText|PathText)"[^>]*>', src):
        if "FlowDirection" not in m.group(0):
            fail("R1 bidi path", "%s:%d" % (path, src[: m.start()].count("\n") + 1),
                 "this TextBlock holds a file path but keeps the RTL flow direction: bidi "
                 "reorders the segments")

    dialogs = code.count("new ContentDialog")
    withdir = len(re.findall(r"new ContentDialog\s*\{[^}]*FlowDirection", code, re.S))
    if dialogs and withdir < dialogs:
        fail("R2 dialog rtl", "src/Downseed.App/ShellView.xaml.cs",
             "%d of %d ContentDialogs set no FlowDirection: they open LTR inside an Arabic "
             "window" % (dialogs - withdir, dialogs))

    title = src.split('x:Name="TitleBar"')[1][:300] if 'x:Name="TitleBar"' in src else ""
    if 'FlowDirection="LeftToRight"' not in title:
        fail("R3 titlebar", path,
             "the title bar mirrors with the content: its controls move under the system caption "
             "buttons (right on LTR Windows, left on RTL Windows)")

    # The caption insets can be reserved from any file in the app project, and with any of the
    # constructs WinUI offers: title-bar insets, drag rectangles, or the non-client input source.
    insets = re.compile(r"(LeftInset|RightInset|SetDragRectangles|InputNonClientPointerSource|"
                        r"NonClientRegionKind)")
    if not insets.search(code):
        fail("R3 titlebar", "src/Downseed.App/*.cs",
             "nothing reserves the caption-button area (AppWindow.TitleBar LeftInset/RightInset, "
             "SetDragRectangles or InputNonClientPointerSource)")


# ------------------------------------------------------------------ K: contrast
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


def palette(root):
    app = read(os.path.join(root, "src/Downseed.App/App.xaml"))
    return {m.group(1): m.group(2) for m in
            re.finditer(r'x:Key="([\w]+)"\s+Color="(#[0-9A-Fa-f]{6,8})"', app)}


def check_colour(root):
    pal = palette(root)
    TEXT = 4.5     # normal-size text
    UI = 3.0       # a component or state that must be perceivable

    # Pairs the shell actually paints as text.
    pairs = [
        ("TextPrimary", "Surface", TEXT),
        ("TextPrimary", "AppBackground", TEXT),
        ("TextSecondary", "Surface", TEXT),
        ("TextSecondary", "AppBackground", TEXT),
        ("TextMuted", "Surface", TEXT),
        ("TextMuted", "SidebarBackground", TEXT),
        ("TextMuted", "AppBackground", TEXT),
        ("AccentText", "AccentSoft", TEXT),
        ("ErrorText", "ErrorSoft", TEXT),
    ]
    for fg, bg, need in pairs:
        if fg in pal and bg in pal and contrast(pal[fg], pal[bg]) < need:
            fail("K1 contrast", "src/Downseed.App/App.xaml",
                 "%s %s on %s %s = %.2f:1, needs %.1f:1"
                 % (fg, pal[fg], bg, pal[bg], contrast(pal[fg], pal[bg]), need))

    if "Accent" in pal:
        if contrast("#FFFFFF", pal["Accent"]) < TEXT:
            fail("K1 contrast", "src/Downseed.App/App.xaml",
                 "white on Accent %s = %.2f:1, needs %.1f:1 for the button label"
                 % (pal["Accent"], contrast("#FFFFFF", pal["Accent"]), TEXT))
        for bg in ("Surface", "AppBackground"):
            if bg in pal and contrast(pal["Accent"], pal[bg]) < UI:
                fail("K1 contrast", "src/Downseed.App/App.xaml",
                     "the Accent fill %s on %s %s = %.2f:1, needs %.1f:1 as a button boundary"
                     % (pal["Accent"], bg, pal[bg], contrast(pal["Accent"], pal[bg]), UI))

    # The tone converter carries its own colours, outside the palette.
    conv = read(os.path.join(root, "src/Downseed.App/Converters.cs"))
    tones = re.finditer(
        r"(\w+)\s*=\s*new\(Microsoft\.UI\.ColorHelper\.FromArgb\(255,\s*(\d+),\s*(\d+),\s*(\d+)\)\)",
        conv)
    for m in tones:
        name = m.group(1)
        hexcol = "#%02X%02X%02X" % (int(m.group(2)), int(m.group(3)), int(m.group(4)))
        line = conv[: m.start()].count("\n") + 1
        if "Surface" in pal and contrast(hexcol, pal["Surface"]) < TEXT:
            fail("K1 contrast", "src/Downseed.App/Converters.cs:%d" % line,
                 "the %s tone %s on Surface = %.2f:1, needs %.1f:1 for a 12px status line"
                 % (name, hexcol, contrast(hexcol, pal["Surface"]), TEXT))

    # The progress bar: the fill against the track carries the value, so that pair must pass;
    # the track only has to be visible against the card it sits on.
    if "Accent" in pal and "Track" in pal:
        fill_vs_track = contrast(pal["Accent"], pal["Track"])
        track_vs_card = contrast(pal["Track"], pal["Surface"]) if "Surface" in pal else 9
        if fill_vs_track < UI:
            fail("K2 progress", "src/Downseed.App/App.xaml",
                 "progress fill %s on track %s = %.2f:1, needs %.1f:1: the filled part is "
                 "indistinguishable from the empty part" % (pal["Accent"], pal["Track"], fill_vs_track, UI))
        if track_vs_card < 1.15:
            fail("K2 progress", "src/Downseed.App/App.xaml",
                 "the progress track %s is %.2f:1 against the card: the bar's extent is invisible"
                 % (pal["Track"], track_vs_card))

    # The selected navigation state: its soft fill is far too close to the sidebar, so the
    # state has to be carried by something that passes on its own.
    shell = read(os.path.join(root, "src/Downseed.App/ShellView.xaml.cs"))
    if "AccentSoft" in pal and "SidebarBackground" in pal:
        if contrast(pal["AccentSoft"], pal["SidebarBackground"]) < UI:
            if not re.search(r"Nav\w+\.BorderBrush", shell):
                fail("K3 state", "src/Downseed.App/ShellView.xaml.cs",
                     "the selected nav fill %s is %.2f:1 against the sidebar and nothing else "
                     "marks the selected item" % (pal["AccentSoft"], contrast(pal["AccentSoft"], pal["SidebarBackground"])))
            elif "Accent" in pal and contrast(pal["Accent"], pal["SidebarBackground"]) < UI:
                fail("K3 state", "src/Downseed.App/App.xaml",
                     "the selected-state edge %s is %.2f:1 against the sidebar, needs %.1f:1"
                     % (pal["Accent"], contrast(pal["Accent"], pal["SidebarBackground"]), UI))


def check_reach(root):
    """D7: a control the dialog offers must be in the dialog's own tree.

    A MenuFlyout is its own popup root: a screen reader announces the button and never the list behind it,
    and anything walking the dialog cannot reach the choices. Any flyout built inside the episode dialog's
    builder is a finding; menus that belong to a row or the link bar are not this check's business.
    """
    for path in app_cs(root):
        src = read(path)
        if src is None:
            continue
        start = src.find("PickEpisodesAsync(SeriesResult")
        if start < 0:
            continue
        end = src.find("\n    /// <summary>", start)
        body = src[start:end if end > 0 else len(src)]
        for number, line in enumerate(body.splitlines(), 1):
            if "new MenuFlyout" in line:
                fail("D7", "%s: episode dialog" % os.path.basename(path),
                     "a flyout list inside the dialog is outside the dialog's automation tree; use a combo or a "
                     "control whose items the dialog owns")


def check_list_names(root):
    """D8: controls in one list must not share one name.

    Twenty episode boxes all called «حلقة» are twenty identical stops for a reader: the number is painted in a
    column the reader never hears. The name has to be built from the episode and the season, so the builder must
    use the sentence that carries both rather than the visible label alone.
    """
    for path in app_cs(root):
        src = read(path)
        if src is None:
            continue
        start = src.find("PickEpisodesAsync(SeriesResult")
        if start < 0:
            continue
        end = src.find("\n    /// <summary>", start)
        body = src[start:end if end > 0 else len(src)]
        names = [line for line in body.splitlines() if "AutomationProperties.SetName(box" in line]
        if not names:
            fail("D8", "%s: episode dialog" % os.path.basename(path), "the episode box has no accessible name")
        for line in names:
            if not any(token in line for token in ("series.episodeName", "boxName", "wanted")):
                fail("D8", "%s: episode dialog" % os.path.basename(path),
                     "an episode box is named without the episode and season sentence, so the list repeats one name")


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "."
    check_names(root)
    check_copy(root)
    check_rtl(root)
    check_colour(root)
    check_reach(root)
    check_list_names(root)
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
