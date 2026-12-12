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
    if "AutomationProperties.Name" not in style:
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
        # The screenshot and chain scaffolding builds demo rows, not shipped copy: skip those methods.
        seeds = []
        scaffold = re.compile(r"^    private (?:async )?(?:void|Task) "
                              r"(Seed\w*|ChainAsync|CompleteFilmRow|ShotsAsync|ShotAsync)\(", re.M)
        for m in scaffold.finditer(code):
            nxt = re.search(r"\n    (?:private|public|internal|protected) ", code[m.end():])
            seeds.append((m.start(), m.end() + (nxt.start() if nxt else len(code) - m.end())))
        offset = 0
        for i, line in enumerate(code.split("\n"), 1):
            start, offset = offset, offset + len(line) + 1
            if line.strip().startswith("//"):
                continue
            if any(a <= start < b for a, b in seeds):
                continue  # demo rows for the screenshots
            for m in arabic.finditer(line):
                if "ArabicButton" in line or "EnglishButton" in line:
                    continue  # a language's own name is the same in both
                fail("C1 hardcoded", "%s:%d" % (path, i),
                     "Arabic UI text outside the Text catalogue: %s" % m.group(1)[:40])
            if re.search(r'_text\.IsArabic\s*\?\s*"', line):
                fail("C1 hardcoded", "%s:%d" % (path, i),
                     "language picked inline instead of a Text key")

    # A literal in the XAML is only a problem when nothing overwrites it: this app keeps Arabic
    # defaults in the XAML and sets every name again in ApplyLanguage from the catalogue. So the
    # question is not "is the literal Arabic" but "is there a SetName for this control".
    xaml = read(os.path.join(root, "src/Downseed.App/ShellView.xaml"))
    named_in_code = set()
    for path, code in app_cs(root).items():
        named_in_code |= set(re.findall(r"AutomationProperties\.SetName\(\s*(\w+)", code))
    for m in re.finditer(r"<(\w+)\b([^>]*)>", xaml):
        attrs = m.group(2)
        line = xaml[: m.start()].count("\n") + 1
        tag_name = re.search(r'x:Name="(\w+)"', attrs)
        for prop, rule in (("AutomationProperties.Name", "C4 name language"),
                           ("ToolTipService.ToolTip", "C5 tooltip language")):
            lit = re.search(r'%s="([^"]*)"' % re.escape(prop), attrs)
            if not lit or not re.search(r"[\u0600-\u06FF]", lit.group(1)):
                continue
            if tag_name and tag_name.group(1) in named_in_code:
                continue  # replaced at startup from the catalogue
            what = "accessible name" if prop.startswith("Automation") else "tooltip"
            fail(rule, "src/Downseed.App/ShellView.xaml:%d" % line,
                 "the %s is frozen in Arabic (%r) and nothing sets it from the catalogue: it stays "
                 "Arabic after the English switch" % (what, lit.group(1)[:30]))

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


# ------------------------------------------------------------------ D: screens built in code
# The series dialog and the episode list are built in C#, so the XAML rules above never see them.

def catalogue(root):
    """key -> the strings that key can render, from both catalogues."""
    text = read(os.path.join(root, "src/Downseed.Core/Text.cs"))
    out = {}
    for m in re.finditer(r'"([a-z][\w.]*)"\s*=>\s*"([^"]*)"', text):
        out.setdefault(m.group(1), []).append(m.group(2))
    return out


def check_dialogs(root):
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    code = read(path)
    live = set(re.findall(r"SetLiveSetting\(\s*(\w+)", code))

    # D1 - a status line that changes while its screen is open must be a live region, or a screen
    # reader never hears the count move.
    # Per-item labels live inside a foreach: they are not status lines, and announcing them would
    # be noise (the item's own name carries them).
    per_item = []
    for loop in re.finditer(r"foreach \(var (\w+) in [^)]*\)\s*\n\s*\{", code):
        per_item.append((loop.start(), loop.start() + len(_block_after(code, code.index("{", loop.end() - 1)))))

    def in_item(pos):
        return any(a <= pos < b for a, b in per_item)

    dynamic = set()
    for name in set(re.findall(r"var (\w+) = new TextBlock \{ Text = \"\"", code)):
        dynamic.add(name)
    for name, count in [(n, len(re.findall(r"(?:^|\s)%s\.Text\s*=" % n, code))) for n in set(re.findall(r"(\w+)\.Text\s*=", code))]:
        if count >= 2:
            dynamic.add(name)
    for fn in re.finditer(r"^        (?:async )?void (\w+)\(", code, re.M):
        calls = len(re.findall(r"(?:^|[^\w.])%s\(\)" % fn.group(1), code)) - 1
        if calls < 2:
            continue
        body = code[fn.end(): fn.end() + 1600]
        for name in set(re.findall(r"(\w+)\.Text\s*=", body)):
            dynamic.add(name)
    reported = set()
    for name in sorted(dynamic):
        decl = code.find("var %s = new TextBlock" % name)
        if decl >= 0 and in_item(decl):
            continue
        if name not in live and name[0].islower() and name not in ("text",):
            line = code[: code.find("%s.Text" % name)].count("\n") + 1
            reported.add(name)
            fail("D1 live region", "%s:%d" % (path, line),
                 "%r changes while its screen is open but is not a live region: the new count, size "
                 "or season sentence is never announced" % name)

    # D2 - a disabled control cannot take focus. If the row's only control is disabled, the row is
    # skipped in silence, so it needs a name and a focusable way in.
    named = set(re.findall(r"AutomationProperties\.SetName\(\s*(\w+)", code))
    for m in re.finditer(r"(\w+)\.IsEnabled = false", code):
        name = m.group(1)
        declared = re.search(r"(?:var )?%s = new (\w+)" % name, code)
        if not declared or declared.group(1) not in ("CheckBox", "ComboBox", "Button", "RadioButton"):
            continue
        if name not in named:
            line = code[: m.start()].count("\n") + 1
            fail("D2 disabled row", "%s:%d" % (path, line),
                 "the %s %r is disabled with no accessible name: Tab skips it and a screen reader "
                 "never says why" % (declared.group(1), name))

    # D3 - a catalogue string with a placeholder used as a button's text prints the placeholder.
    cat = catalogue(root)
    for m in re.finditer(r'PrimaryButtonText = _text\["([\w.]+)"\]', code):
        for value in cat.get(m.group(1), []):
            if "{" in value:
                line = code[: m.start()].count("\n") + 1
                fail("D3 button text", "%s:%d" % (path, line),
                     "PrimaryButtonText takes %r, which is a format string (%r): the button would "
                     "read the braces" % (m.group(1), value))

    # D4 - a season switch rebuilds the episode list; the control that had focus is destroyed with it.
    for m in re.finditer(r"SelectionChanged \+= async \(_, _\) =>", code):
        body = code[m.end(): m.end() + 2200]
        if "Fill(" in body and ".Focus(FocusState." not in body:
            line = code[: m.start()].count("\n") + 1
            fail("D4 focus", "%s:%d" % (path, line),
                 "this handler rebuilds the list and restores no focus: the keyboard user is left "
                 "with focus nowhere after a season loads")

    # D6 - every status line the batch dialog shows in its own content must be announced. That is the
    # running count, the skipped-episode sentence ("2 episodes could not be read: 4, 9") and the
    # "size unknown for two episodes" note beside the total: all three change while the dialog is open.
    body = ""
    start = code.find("PickEpisodesAsync(SeriesResult series)")
    if start >= 0:
        nxt = re.search(r"\n    (?:private|public|internal|protected) ", code[start:])
        body = code[start: start + (nxt.start() if nxt else len(code) - start)]
    if body:
        lines = set(re.findall(r"var (\w+) = new TextBlock", body))
        shown = set()
        for name in lines:
            if re.search(r"content\.Children\.Add\(\s*%s\s*\)" % name, body):
                shown.add(name)
            for btn in re.findall(r"var (\w+) = new Button \{ Content = %s" % name, body):
                if re.search(r"content\.Children\.Add\(\s*%s\s*\)" % btn, body):
                    shown.add(name)
        for name in sorted(shown - live - reported):
            # Two shapes are legal, and both are single-voiced:
            #   a) the line itself is the live region and is raised (what the app does today), or
            #   b) the button that owns it is the region and is raised, and the button's Name carries
            #      the same sentence, so nothing is said twice.
            owner = re.search(r"var (\w+) = new Button \{ Content = %s" % name, body)
            if owner and owner.group(1) in live:
                continue
            line = code[: code.find("var %s = new TextBlock" % name)].count("\n") + 1
            fail("D6 dialog line", "%s:%d" % (path, line),
                 "%r is a status line in the batch dialog and is neither a live region itself nor the "
                 "content of a button that is one: the count, the skipped-episode sentence and the "
                 "unknown-size note are shown but never announced" % name)

        # D7 - when a button carries the line as its content, its name has to carry the same sentence:
        # a reader who tabs to it must hear what the line says, not just what the press does.
        for btn, line_var in re.findall(r"var (\w+) = new Button \{ Content = (\w+)", body):
            if line_var not in lines:
                continue  # the content is a string or a catalogue lookup, not a status line
            names_for_btn = re.findall(r"AutomationProperties\.SetName\(\s*%s\s*,\s*([^;]+)\);" % btn, body)
            if not any(re.search(r"\b%s\b" % line_var, n) for n in names_for_btn):
                l2 = code[: code.find("var %s = new Button { Content = %s" % (btn, line_var))].count("\n") + 1
                fail("D7 button name", "%s:%d" % (path, l2),
                     "the button %r carries %r as its content but its accessible name is not built from "
                     "it: a reader hears the press and never the sentence" % (btn, line_var))

    # D5 - a combo box built in code has no label text of its own to borrow a name from.
    for m in re.finditer(r"var (\w+) = new ComboBox", code):
        if m.group(1) not in named:
            line = code[: m.start()].count("\n") + 1
            fail("D5 combo name", "%s:%d" % (path, line),
                 "the ComboBox %r has no accessible name: a screen reader announces a combo box with "
                 "no idea what it chooses" % m.group(1))


# ------------------------------------------------------------------ E: names inside a list
# A control's name has to say which one it is. When the distinguishing information is painted
# beside the control instead of named on it, every item in the list is announced identically, and
# a screen-reader user cannot tell twenty episodes apart.

def _block_after(code, brace):
    """The text of the { ... } block that starts at `brace`."""
    depth = 0
    for i in range(brace, len(code)):
        if code[i] == "{":
            depth += 1
        elif code[i] == "}":
            depth -= 1
            if depth == 0:
                return code[brace:i + 1]
    return code[brace:]


def check_list_names(root):
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    code = read(path)
    cat = catalogue(root)
    states = {v for k, vs in cat.items() if k.startswith("status.") for v in vs}

    for loop in re.finditer(r"foreach \(var (\w+) in [^)]*\)\s*\n\s*\{", code):
        var = loop.group(1)
        block = _block_after(code, code.index("{", loop.end() - 1))
        painted_number = re.search(r"%s\.Number\b" % var, block) or re.search(r"%s\.Index\b" % var, block)

        for ctrl in re.finditer(r"var (\w+) = new (CheckBox|RadioButton|Button|ComboBox|ToggleSwitch)\b", block):
            name_var, kind = ctrl.group(1), ctrl.group(2)
            setname = re.search(r"AutomationProperties\.SetName\(\s*%s\s*,\s*([^;]+)\);" % name_var, block)
            if not setname:
                continue
            expr = setname.group(1)
            # follow one level of local variable, which is how these names are usually built
            for ident in set(re.findall(r"\b([a-z]\w*)\b", expr)):
                if ident in (name_var, var):
                    continue
                assigns = re.findall(r"(?:var\s+)?\b%s\s*=\s*([^;]+);" % ident, block)
                if assigns:
                    expr += " " + " ".join(assigns)
            line = code[: code.find(ctrl.group(0))].count("\n") + 1

            # E1 - the name does not depend on the item at all. Catalogue lookups are removed first:
            # "series.episode" is a key, not a mention of the loop variable.
            expr_var = re.sub(r'_text\["[^"]*"\]', "", expr)
            members = set(re.findall(r"\b%s\.(\w+)" % var, expr_var))
            DISTINCT = {"Number", "Index", "Title", "Name", "Label", "Url", "Path", "Id", "Key",
                        "Code", "EpisodeNumber", "Episode", "Season", "Line"}
            if members and not (members & DISTINCT):
                fail("E5 shared member", "%s:%d" % (path, line),
                     "the %s %r is named from %s only (%s), which is the same for every item: every "
                     "row in this list is announced identically"
                     % (kind, name_var, var, ", ".join(sorted(members))))
            elif not re.search(r"\b%s\b" % var, expr_var):
                fail("E1 same name", "%s:%d" % (path, line),
                     "the %s %r is named from something that never mentions %r: every item in this "
                     "list gets the same name" % (kind, name_var, var))
            # E2 - the item carries a number and the number is painted, not named
            elif painted_number and not re.search(r"%s\.(Number|Index)\b" % var, expr):
                fail("E2 name omits number", "%s:%d" % (path, line),
                     "the row paints %s.Number beside the %s but the name never carries it: every "
                     "item is announced the same, and the number is only visible"
                     % (var, kind))
            # E3 - a name that is a count or a state, not what the control is
            bare = expr.strip().strip('"')
            key = re.match(r'^_text\["([\w.]+)"\]$', expr.strip())
            if (bare.isdigit() or
                    (key and key.group(1).startswith("status.")) or
                    bare in states):
                fail("E3 name is a state", "%s:%d" % (path, line),
                     "the %s %r is named %r, which is a count or a state, not what it is"
                     % (kind, name_var, bare[:20]))

def check_row_notes(root):
    """A per-row note that is painted beside the control, never named on it, is invisible to a reader.

    The batch dialog keeps its rows in a list of tuples (episode, box, number, note, escape) and sets
    note.Text from the catalogue when the chosen quality is not offered for that episode. The note is
    the only place that says so, and it is not in the checkbox's name.
    """
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    code = read(path)

    fields = re.search(r"new List<\(([^)]*)\)>\(\)", code)
    if not fields:
        return
    names = [part.strip().split()[1] for part in fields.group(1).split(",")]
    for add in re.finditer(r"rows\.Add\(\(([^)]*)\)\)", code):
        args = [a.strip() for a in add.group(1).split(",")]
        if len(args) != len(names):
            continue
        block_start = code.rfind("foreach", 0, add.start())
        if block_start < 0:
            continue
        block = _block_after(code, code.index("{", block_start))
        ctrl = re.search(r"var (\w+) = new (CheckBox|RadioButton|Button)\b", block)
        if not ctrl:
            continue
        setname = re.search(r"AutomationProperties\.SetName\(\s*%s\s*,\s*([^;]+)\);" % ctrl.group(1), block)
        if not setname:
            continue
        expr = setname.group(1)
        for ident in set(re.findall(r"\b([a-z]\w*)\b", expr)):
            for a in re.findall(r"(?:var\s+)?\b%s\s*=\s*([^;]+);" % ident, block):
                expr += " " + a
        for field, arg in zip(names, args):
            if not re.search(r"\.%s\.Text\s*=[^;]*_text\[" % field, code):
                continue
            if re.search(r"\b%s\b" % arg, expr) or re.search(r"\b%s\b" % field, expr):
                continue
            # The name can also be updated after the row is built, by a helper that appends the note:
            # accept any call that passes the field and ends in SetName.
            folded = False
            for call in re.findall(r"(\w+)\([^)]*(?:row\.%s|\b%s\b)[^)]*\)" % (field, arg), code):
                fn = re.search(r"^\s*(?:private |async )?(?:void|Task|string) %s\(" % call, code, re.M)
                if not fn:
                    continue
                body = _block_after(code, code.index("{", fn.end()))
                if "AutomationProperties.SetName(" in body:
                    folded = True
                    break
            if folded:
                continue
            line = code[: block_start].count("\n") + 1
            fail("E4 note not named", "%s:%d" % (path, line),
                 "the row's %s carries catalogue text that changes per row, and the %s's name never "
                 "includes it: the note is only visible" % (arg, ctrl.group(2)))

def check_live_regions_speak(root):
    """A live region that never raises LiveRegionChanged is silent.

    Setting AutomationProperties.LiveSetting only marks the element; Microsoft's own Q&A on the
    property says the event is never raised for you ("No. You must always raise the event
    yourself"), and the new text has to be on the element before the event goes up.
    """
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    code = read(path)
    live = set(re.findall(r"SetLiveSetting\(\s*(\w+)", code))
    for name in sorted(live):
        ok = False
        for m in re.finditer(r"(?:FromElement|CreatePeerForElement)\(\s*%s\s*\)" % name, code):
            tail = code[m.end(): m.end() + 400]
            if "RaiseAutomationEvent" in tail and "LiveRegionChanged" in tail:
                ok = True
                break
        if not ok:
            for call in set(re.findall(r"(\w+)\(\s*%s\b" % name, code)):
                fn = re.search(r"^\s*(?:private |public |internal |static |async )*(?:void|Task) %s\(" % call, code, re.M)
                if fn:
                    body = _block_after(code, code.index("{", fn.end()))
                    if "RaiseAutomationEvent" in body and "LiveRegionChanged" in body:
                        ok = True
                        break
        if not ok:
            line = code[: code.find("SetLiveSetting(%s" % name)].count("\n") + 1
            fail("G1 silent live region", "%s:%d" % (path, line),
                 "%r is marked as a live region but nothing raises LiveRegionChanged for it: setting "
                 "LiveSetting alone never speaks (Microsoft: 'You must always raise the event "
                 "yourself'), so the change is shown and never announced" % name)


def check_flyout_pickers(root):
    """A set of choices kept in a flyout lives in a separate popup root, outside the tree the page
    or dialog is walked from. A control that owns its items (ComboBox, ListView) is reachable from
    the dialog itself; a MenuFlyout used as a value picker is not."""
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    code = read(path)
    # Whole app. A menu of fixed actions (the row's context menu) is not a value picker: the rule
    # only fires when the items are built from a data collection inside a foreach.
    for m in re.finditer(r"var (\w+) = new MenuFlyout\(\)", code):
        body = code[m.end(): m.end() + 1500]
        for loop in re.finditer(r"foreach \(var (\w+) in [^)]*\)", body):
            var = loop.group(1)
            if re.search(r"new MenuFlyoutItem \{[^}]*Text =[^}]*\b%s\b" % var, body):
                line = code[: m.start()].count("\n") + 1
                fail("F1 flyout picker", "%s:%d" % (path, line),
                     "this MenuFlyout is a value picker: its items are the %r collection. The choices "
                     "live in a popup root, so they are outside the tree the dialog is walked from; a "
                     "control that owns its items (ComboBox) is what a keyboard and a reader reach"
                     % var)
                break

def check_repaint_coalescing(root):
    """A data event that repaints the visual tree once per event stalls the window.

    The engine raises RowChanged many times a second on a fast transfer. The repaint has to go through
    a method that holds one pending repaint at a time (a _queued flag around TryEnqueue), not straight
    into a walk over every realised container.
    """
    path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    code = read(path)

    methods = {}
    for m in re.finditer(r"^    private (?:static |async )?(?:void|Task|bool) (\w+)\(", code, re.M):
        methods[m.group(1)] = _block_after(code, code.index("{", m.end()))

    coalescing = {n for n, b in methods.items()
                  if re.search(r"if \(\s*_\w*[Qq]ueued\s*\)\s*return;", b) and "TryEnqueue" in b}
    tree_walk = {n for n, b in methods.items()
                 if "ContainerFromIndex(" in b or "ContentTemplateRoot" in b or "Walk(" in b}

    for m in re.finditer(r"_engine\.\w+ \+=", code):
        line = code[: m.start()].count("\n") + 1
        window = code[m.start(): m.start() + 400]
        called = set(re.findall(r"\b([A-Z]\w+)\(", window))
        bad = set()
        for name in called:
            if name in coalescing:
                continue
            if name in tree_walk:
                bad.add(name)
                continue
            body = methods.get(name, "")
            for inner in set(re.findall(r"\b([A-Z]\w+)\(", body)):
                if inner in tree_walk and inner not in coalescing:
                    bad.add(inner)
        if bad:
            fail("H1 repaint per event", "%s:%d" % (path, line),
                 "this engine event reaches %s, which walks the visual tree, without going through a "
                 "coalescing method: a fast transfer queues one full repaint per progress event"
                 % ", ".join(sorted(bad)))

def main():
    root = sys.argv[1] if len(sys.argv) > 1 else "."
    check_names(root)
    check_copy(root)
    check_rtl(root)
    check_colour(root)
    check_dialogs(root)
    check_list_names(root)
    check_row_notes(root)
    check_live_regions_speak(root)
    check_flyout_pickers(root)
    check_repaint_coalescing(root)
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
