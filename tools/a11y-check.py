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
  I  identity   a name the code writes on a row is the row's own name, not a
                second one built beside it: the second one drops the reason and
                the numbers the row paints.
  R  rtl        paths are pinned LTR, dialogs take the window's flow direction,
                the title bar does not mirror and reserves the caption insets.
  K  contrast   every foreground/background pair the app actually paints meets
                WCAG AA, including the converter's own colours, the accent as a
                fill, the progress fill against its track, and the selected
                navigation state.

Usage:  python3 a11y-check.py <repo-root>
        python3 a11y-check.py --fixtures-only <repo-root>

The first form is the gate. The second form proves the gate can still fail: it copies this tree
to a temp dir once per fixture, applies one deliberate break, and asserts that exactly the named
check fires. It reads no fixture trees of its own, captures no stills and says nothing about
speech: a screenshot shows what is painted, and a reader session is the only thing that settles
what is spoken.

Exit code 0 when clean, 1 when anything failed, 2 when a fixture could not be applied. No
dependencies.
"""
import glob
import os
import re
import shutil
import sys
import tempfile
from gate_paths import CATALOGUE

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
    # A field can take its name from the label a person can see instead of a copy of the words. LabeledBy is the
    # mechanism the accessibility lane asked for, so a control wired to a visible label counts as named - and the
    # gate reads it here rather than asking for a second literal string that would stop following the copy.
    named_in_code = set(re.findall(r"AutomationProperties\.SetName\(\s*(\w+)", code))
    named_in_code |= set(re.findall(r"AutomationProperties\.SetLabeledBy\(\s*(\w+)", code))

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
    # A button built in code with an icon as its content has no text and no XAML to carry a name: the
    # same finding as an icon-only button in the markup, and the row's own buttons are built this way.
    for m in re.finditer(r"var (\w+) = new Button \{ Content = new (?:FontIcon|Image|Border|Grid|StackPanel)\b", code):
        if m.group(1) in named_in_code:
            continue
        line = code[: m.start()].count("\n") + 1
        fail("A1 name", "src/Downseed.App/ShellView.xaml.cs:%d" % line,
             "the button %r is built with an icon as its content and no accessible name" % m.group(1))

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
        # A file that only compiles when the shot harness asks for it is not shipped copy: the release build has no
        # line of it. Its Arabic is a label on a review frame, which belongs next to the frame and not in the
        # catalogue a person's app reads. Anything else in the app still has to come from the catalogue.
        if code.lstrip("\ufeff").lstrip().startswith("#if DOWNSEED_SHOTS"):
            continue
        arabic = re.compile(r'"([^"\n]*[\u0600-\u06FF][^"\n]*)"')
        # The screenshot and chain scaffolding builds demo rows, not shipped copy: skip those methods.
        seeds = []
        # WalkUncoveredAsync is the same kind of code as ShotsAsync: it labels review frames and types a malformed
        # search on purpose. Neither is copy a person's app reads (walk agent patch, 2026-12-21).
        scaffold = re.compile(r"^    private (?:async )?(?:void|Task) "
                              r"(Seed\w*|ChainAsync|CompleteFilmRow|ShotsAsync|ShotAsync|WalkUncoveredAsync)\(", re.M)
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

    text = read(os.path.join(root, CATALOGUE))
    ar = text.split("private static string Arabic")[1].split("private static string English")[0]
    en = text.split("private static string English")[1]
    akeys = set(re.findall(r'"([a-z][\w.]*)"\s*=>', ar))
    ekeys = set(re.findall(r'"([a-z][\w.]*)"\s*=>', en))
    for k in sorted(akeys - ekeys):
        if k.startswith("reason."):
            continue  # the engine owns the Arabic sentence for a reason; see C6
        fail("C2 parity", CATALOGUE, "key %r is Arabic-only" % k)
    for k in sorted(ekeys - akeys):
        if k.startswith("reason."):
            continue  # the engine owns the Arabic sentence for a reason; see C6
        fail("C2 parity", CATALOGUE, "key %r is English-only" % k)

    vm = read(os.path.join(root, "src/Downseed.Core/DownloadRowVm.cs"))
    # The expression spans several lines now that it passes the engine's values through, so the check reads the
    # whole property rather than its first line. Both shapes are read: an expression body, and a block body, which
    # the expression-only pattern used to skip in silence.
    reason = re.search(r"public string ReasonText\s*=>(.*?);\n", vm, re.S) \
        or re.search(r"public string ReasonText\s*\{(.*?)\n    \}", vm, re.S)
    if reason and "_text.Reason(" not in reason.group(1):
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
        # The boundary of an accent-filled control is whatever edge the design actually draws round it. The style
        # director's rule is that the dark accent fills and the light one rims, so when AccentRim exists the rim is the
        # boundary and it is measured here; the fill is measured only when nothing rims it. Measuring the fill anyway
        # would push the fill lighter than the label allows, which is the failure this gate exists to catch.
        edge = pal.get("AccentRim", pal["Accent"])
        # Say which element was measured. A green run that silently measured something other than the fill reads, to the
        # next person, as a fill that passed at a number it does not have.
        print("   K1 contrast: accent boundary measured on %s %s (the rim), fill %s is the label's ground only"
              % ("AccentRim" if "AccentRim" in pal else "Accent", edge, pal["Accent"]))
        for bg in ("Surface", "AppBackground"):
            if bg in pal and contrast(edge, pal[bg]) < UI:
                fail("K1 contrast", "src/Downseed.App/App.xaml",
                     "the accent edge %s on %s %s = %.2f:1, needs %.1f:1 as a button boundary"
                     % (edge, bg, pal[bg], contrast(edge, pal[bg]), UI))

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
    text = read(os.path.join(root, CATALOGUE))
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
    # Scoped to the method that builds it: two methods may both call their combo `box`, and one
    # of them naming its own does not name the other's.
    for m in re.finditer(r"var (\w+) = new ComboBox", code):
        name = m.group(1)
        if re.search(r"AutomationProperties\.SetName\(\s*%s\b" % name, _method_body_at(code, m.start())):
            continue
        line = code[: m.start()].count("\n") + 1
        fail("D5 combo name", "%s:%d" % (os.path.relpath(path, root), line),
             "the ComboBox %r has no accessible name in the method that builds it: a screen reader "
             "announces a combo box with no idea what it chooses" % name)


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

def _method_body_at(code, pos):
    """The body of the method declaration that contains `pos`; the whole file when there is none."""
    for m in re.finditer(r"^    (?:private|public|internal|protected)[^\n]*\)\s*$", code, re.M):
        brace = code.find("{", m.end())
        if brace < 0:
            continue
        body = _block_after(code, brace)
        if brace <= pos < brace + len(body):
            return body
    return code


def check_catalogue_keys(root):
    """C5 - a key the code looks up that no catalogue defines is rendered as the key itself.

    Text.Pick falls through to the key when a lookup misses, so a missing key is painted and
    spoken as `press.retargetUnavailable` in the middle of the Arabic UI.
    """
    text_path = os.path.join(root, CATALOGUE)
    if not os.path.exists(text_path):
        return
    text = read(text_path)
    cut = text.find("private static string English")
    if cut < 0:
        return
    tables = {
        "Arabic": set(re.findall(r'"([a-z][\w.]*)"\s*=>', text[:cut])),
        "English": set(re.findall(r'"([a-z][\w.]*)"\s*=>', text[cut:])),
    }
    for path in sorted(glob.glob(os.path.join(root, "src/**/*.cs"), recursive=True)):
        src = read(path)
        for m in re.finditer(r'_text\[\s*"([^"]+)"\s*\]', src):
            key = m.group(1)
            missing = [lang for lang in ("Arabic", "English") if key not in tables[lang]]
            if not missing:
                continue
            line = src[: m.start()].count("\n") + 1
            fail("C5 key missing", "%s:%d" % (os.path.relpath(path, root), line),
                 "the key %r has no entry in the %s catalogue, and a miss renders the key itself: "
                 "the line is painted and spoken as %r inside the UI" % (key, " and ".join(missing), key))


def check_row_container_name(root):
    """I1 - the name written on a row is the row's own name, not a second one built beside it.

    DownloadRowVm.RowAccessibleName carries the title, the state, the reason and the numbers. A
    container named from RowTitle + StatusText overrides it and drops the reason: a row stopped on
    a folder it cannot write to is announced as "paused", with nothing the person can act on.
    """
    vm_path = os.path.join(root, "src/Downseed.Core/DownloadRowVm.cs")
    if not os.path.exists(vm_path):
        return
    rich = re.findall(r"public string (\w*AccessibleName)", read(vm_path))
    if not rich:
        return
    for path in sorted(glob.glob(os.path.join(root, "src/Downseed.App/*.cs"))):
        code = read(path)
        for m in re.finditer(r"AutomationProperties\.SetName\(\s*(\w+)\s*,\s*([^;]+)\);", code):
            target, expr = m.group(1), " ".join(m.group(2).split())
            if not re.search(r"\bRowTitle\b", expr):
                continue
            if any(r in expr for r in rich):
                continue
            line = code[: m.start()].count("\n") + 1
            fail("I1 row name", "%s:%d" % (os.path.relpath(path, root), line),
                 "the row container %r is named from %r, a second name beside %s: a reader hears the "
                 "title and the state and never the reason or the numbers the row paints"
                 % (target, expr, "/".join(rich)))


def check_raise_when_visible(root):
    """G2 - LiveRegionChanged raised on a collapsed element is raised on nothing.

    A Collapsed element has no peer in the automation tree, so the raise reaches no listener. The
    line has to be Visible before the event goes up.
    """
    xaml_path = os.path.join(root, "src/Downseed.App/ShellView.xaml")
    if not os.path.exists(xaml_path):
        return
    collapsed = set()
    for m in re.finditer(r"<(\w+)\b([^>]*?)/?>", read(xaml_path), re.S):
        attrs = m.group(2)
        named = re.search(r'x:Name="(\w+)"', attrs)
        if named and re.search(r'Visibility="Collapsed"', attrs):
            collapsed.add(named.group(1))
    if not collapsed:
        return
    code = read(os.path.join(root, "src/Downseed.App/ShellView.xaml.cs"))
    for m in re.finditer(r"\bSay\(\s*(\w+)\s*\)", code):
        target = m.group(1)
        if target not in collapsed:
            continue
        if re.search(r"%s\.Visibility\s*=\s*Visibility\.Visible" % target, code[max(0, m.start() - 400): m.start()]):
            continue
        line = code[: m.start()].count("\n") + 1
        fail("G2 raise while collapsed", "src/Downseed.App/ShellView.xaml.cs:%d" % line,
             "Say(%s) raises LiveRegionChanged on %r, which the XAML declares Collapsed and nothing "
             "makes Visible first: the announcement reaches no peer" % (target, target))


# ------------------------------------------------------------------ fixtures
# A rule that has never fired is a rule nobody has proved. Each fixture below copies the tree to a
# temp dir, applies one break to one file, and asserts that exactly the named check fires on it and
# nothing else does. Run it on a clean tree: when a rule already fires there, the fixture is
# skipped, because the tree is the thing that needs fixing first.

FIXTURES = [
    # name, the check that must fire, file, pattern, replacement
    ("catalogue key removed", "C5 key missing", CATALOGUE,
     r'^\s*"quality\.noneForRow"\s*=>.*\n', ""),
    ("container name set again", "I1 row name", "src/Downseed.App/ShellView.xaml.cs",
     r'^(\s*var container = args\.ItemContainer;\n)',
     r'\1        AutomationProperties.SetName(container, vm.RowTitle + " · " + vm.StatusText);\n'),
    # The anchor follows the code it targets: the combo's own font size moved onto the four-size scale, and a fixture
    # that no longer matches anything is a self-test that passes by testing nothing.
    ("combo name removed", "D5 combo name", "src/Downseed.App/ShellView.xaml.cs",
     r'(var box = new ComboBox \{ FontSize = [^,]+, MinWidth = 220[^\n]*\n)(\s*AutomationProperties\.SetName\(box,[^\n]*\n)',
     r'\1'),
    ("raise before visible", "G2 raise while collapsed", "src/Downseed.App/ShellView.xaml.cs",
     r'(\n\s*)BatchNote\.Visibility = Visibility\.Visible;(\n\s*Say\(BatchNote\);)',
     r'\2'),
    ("reason sentence removed", "C6 reason sentence", CATALOGUE,
     r'^\s*"reason\.save_path_blocked"\s*=>.*\n', ""),
    # Anchored on SetNote's signature, not on a call site: the call sites move whenever the site path is
    # edited, and a fixture that follows them turns a product change into a gate failure. This plants a
    # call that is missing a value the sentence carries, inside a method that must exist.
    ("note value dropped", "C7 note values", "src/Downseed.Engine/Job.cs",
     r'(public void SetNote\(string code, Arabic\.Phrase phrase\)\n\s*\{\n)',
     '\\1        Arabic.Say("part_delete_failed", ("why", "x"));\n'),
    # Anchored on the property's own signature, not on one of its arms: the arms move whenever a row state is
    # added or reworded, and a fixture that follows them turns a product change into a gate failure.
    ("row action without a map", "A4 action maps", "src/Downseed.Core/DownloadRowVm.cs",
     r'(public string PrimaryAction => _isPending \? "cancel" : _row\.State switch\n\s*\{\n)',
     '\\1        DownloadState.Canceled => "unmapped",\n'),
    # Anchored on the line that builds the picker's footer, not on the press that used to wrap it: that press
    # became a toggle beside the line (main, 2026-12-23), and a fixture that follows one control turns a product
    # change into a gate failure.
    ("icon button built in code", "A1 name", "src/Downseed.App/ShellView.xaml.cs",
     r'(var footer = new StackPanel \{ Orientation = Orientation\.Horizontal, VerticalAlignment = VerticalAlignment\.Center \};)',
     'var orphan = new Button { Content = new FontIcon { Glyph = "P" } };\n        \\1'),
    ("expander out of the tab order", "A6 expander tab stop", "src/Downseed.App/ShellView.xaml",
     r'(<ScrollViewer x:Name="CategoriesPage")',
     r'<Expander x:Name="FixtureExpander" IsTabStop="False"><TextBlock Text="x" /></Expander>\n        \1'),
    ("panel opened by a pointer only", "A7 mouse-only panel", "src/Downseed.App/ShellView.xaml.cs",
     r'(private void Card_PointerPressed[^}]*?Resources\["RowPressed"\];)',
     r'\1 BatchNote.Visibility = Visibility.Collapsed;'),
    ("name carries a property dump", "B1 name is a label", "src/Downseed.App/ShellView.xaml",
     r'AutomationProperties\.Name="الرئيسية"',
     r'AutomationProperties.Name="الرئيسية Minimum1 Maximum4"'),
    ("one field in the tree twice", "B2 one field, one element", "src/Downseed.App/ShellView.xaml",
     r'(<ScrollViewer x:Name="CategoriesPage")',
     r'<Button AutomationProperties.Name="FixtureDup"><Button AutomationProperties.Name="FixtureDup" /></Button>\n        \1'),
    ("tooltip repeats a printed label", "B3 tooltip repeats the name", "src/Downseed.App/ShellView.xaml.cs",
     r'(AutomationProperties\.SetName\(FilesBox, _text\["settings\.filesAtOnce"\]\);)',
     r'\1\n        ToolTipService.SetToolTip(FilesBox, _text["settings.filesAtOnce"]);'),
    ("field named but not labelled", "B4 field is not labelled by its label", "src/Downseed.App/ShellView.xaml.cs",
     r'AutomationProperties\.SetName\(LinkBox, _text\["paste\.field"\]\);',
     r'AutomationProperties.SetName(LinkBox, _text["settings.filesAtOnce"]);'),

]


def save(path, text):
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


def run_checks(root):
    FAIL.clear()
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
    check_catalogue_keys(root)
    check_row_container_name(root)
    check_raise_when_visible(root)
    check_reason_sentences(root)
    check_row_action_maps(root)
    check_expandable_surfaces(root)
    check_accessible_names(root)
    check_names_and_labels(root)
    check_note_call_sites(root)
    return list(FAIL)


def run_fixtures(root):
    """--fixtures-only: prove each rule still bites, on this machine, without touching the tree."""
    found = run_checks(root)
    base = set(c for c, _, _ in found)
    print("baseline on %s: %d finding(s) across %d check(s)%s"
          % (root, len(found), len(base), ": " + ", ".join(sorted(base)) if base else ""))
    bad = 0
    for name, rule, rel, pattern, repl in FIXTURES:
        if rule in base:
            print("  skipped         %-24s %s already fires on this tree: fix the tree, then this "
                  "fixture proves the rule" % (name, rule))
            continue
        tmp = tempfile.mkdtemp(prefix="a11y-fx-")
        try:
            shutil.copytree(os.path.join(root, "src"), os.path.join(tmp, "src"))
            path = os.path.join(tmp, rel)
            if not os.path.exists(path):
                print("  NOT APPLICABLE  %-24s %s is missing" % (name, rel))
                bad = 2
                continue
            text, n = re.subn(pattern, repl, read(path), flags=re.M)
            if n == 0:
                print("  NOT APPLICABLE  %-24s the code it targets has moved in %s: update the fixture"
                      % (name, rel))
                bad = 2
                continue
            save(path, text)
            got = set(c for c, _, _ in run_checks(tmp))
            extra = got - base - {rule}
            if rule in got and not extra:
                print("  ok              %-24s %s fires" % (name, rule))
            elif rule in got:
                print("  PARTIAL         %-24s %s fires, but so does %s: the break is not one thing"
                      % (name, rule, ", ".join(sorted(extra))))
                bad = 1
            else:
                print("  FAILED          %-24s %s did not fire on a tree that breaks it" % (name, rule))
                bad = 1
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
    print("\n%s" % ("fixtures ok" if bad == 0 else "fixtures not ok"))
    return 0 if bad == 0 else (2 if bad == 2 else 1)


def check_reason_sentences(root):
    """C6 - every reason the engine can paint in Arabic needs an English sentence.

    The engine paints a reason line only when its own Arabic table has a sentence for the code, and
    the row then shows it through the catalogue. With no English key the catalogue falls back to
    "Stopped: <code>.", so an English window says "Stopped: user pause." under a row that already
    says "Paused". The Arabic side stays the engine's own sentence, which is why reason.* keys are
    exempt from C2 parity: the shell cannot fill the placeholders the engine's sentences carry, so
    an English entry must carry none.
    """
    engine = os.path.join(root, "src/Downseed.Engine/Arabic.cs")
    text_path = os.path.join(root, CATALOGUE)
    if not (os.path.exists(engine) and os.path.exists(text_path)):
        return
    codes = set(re.findall(r'\["([a-z0-9_]+)"\]\s*=', read(engine)))
    # A code the engine never emits needs no sentence: the table carries a few of those. Emitted means
    # it appears as a literal in the engine's own sources, outside the sentence table.
    emitted = set()
    for path in glob.glob(os.path.join(root, "src/Downseed.Engine/*.cs")):
        if path.endswith("Arabic.cs"):
            continue
        emitted |= set(re.findall(r'"([a-z][a-z0-9_]+)"', read(path)))
    codes &= emitted
    text = read(text_path)
    en = text.split("private static string English")[-1]
    have = set(re.findall(r'"reason\.([a-z0-9_]+)"\s*=>', en))
    for code in sorted(codes - have):
        fail("C6 reason sentence", CATALOGUE,
             "the engine paints a reason for %r and the English catalogue has no sentence for it: "
             "an English window says \"Stopped: %s.\"" % (code, code.replace("_", " ")))
    # A placeholder in an entry is legal: Text.Reason fills it from the values the engine publishes for that code and
    # falls back to the engine's own sentence when a value is missing, rather than printing a brace. What is not legal
    # is an entry asking for a value the engine never supplies for that code - a hole with no way to fill it.
    supplied = {}
    for m in re.finditer(r'\["([a-z0-9_]+)"\]\s*=\s*"((?:[^"\\]|\\.)*)"', read(engine)):
        supplied[m.group(1)] = set(re.findall(r"\{([a-z_]+)\}", m.group(2)))
    for m in re.finditer(r'"reason\.([a-z0-9_]+)"\s*=>\s*"([^"]*)"', text):
        asked = set(re.findall(r"\{([a-z_]+)\}", m.group(2)))
        missing = asked - supplied.get(m.group(1), set())
        if missing:
            fail("C6 reason sentence", CATALOGUE,
                 "reason.%s asks for %s, which the engine never supplies for that code"
                 % (m.group(1), ", ".join("{%s}" % n for n in sorted(missing))))


def check_row_action_maps(root):
    """A4 - every action the row can produce has a glyph and a name of its own.

    The row's press is an icon with no text, so its whole identity is the pair of maps beside it. An
    action missing from PrimaryGlyph is an empty square, and one missing from PrimaryActionName is
    announced by whatever the catch-all says - which named every unknown action "open folder", a button
    that lies about what it does. An action the row can produce and the maps do not know is a finding.
    """
    vm_path = os.path.join(root, "src/Downseed.Core/DownloadRowVm.cs")
    if not os.path.exists(vm_path):
        return

    def block(name):
        m = re.search(r"public string %s\b(.*?)(?=\n    public |\n})" % name, read(vm_path), re.S)
        return m.group(1) if m else ""

    action = block("PrimaryAction")
    glyph = block("PrimaryGlyph")
    named = block("PrimaryActionName")
    if not (action and glyph and named):
        return
    produced = set(re.findall(r'=>\s*"([a-z_]+)"', action)) | set(re.findall(r'\?\s*"([a-z_]+)"\s*:', action))
    produced.discard("")
    glyphs = set(re.findall(r'"([a-z_]+)"\s*=>', glyph))
    names = set(re.findall(r'"([a-z_]+)"\s*=>', named))
    for token in sorted(produced):
        if token not in glyphs:
            fail("A4 action maps", "src/Downseed.Core/DownloadRowVm.cs",
                 "the row can produce the action %r and PrimaryGlyph has no glyph for it: the press "
                 "draws an empty square" % token)
        if token not in names:
            fail("A4 action maps", "src/Downseed.Core/DownloadRowVm.cs",
                 "the row can produce the action %r and PrimaryActionName has no name for it: the press "
                 "is announced with the catch-all's text, which today is nothing" % token)
    catch_all = re.search(r'_\s*=>\s*"(row\.[a-zA-Z]+)"', named)
    if catch_all:
        fail("A4 action maps", "src/Downseed.Core/DownloadRowVm.cs",
             "PrimaryActionName's catch-all names every unmapped action %r: a press that does one thing "
             "and says another is worse than one that does not build" % catch_all.group(1))


FIELD_TAGS = {"NumberBox", "ComboBox", "TextBox", "AutoSuggestBox", "Slider"}
FOCUSABLE = {"Button", "CheckBox", "ComboBox", "TextBox", "NumberBox", "RadioButton", "Slider",
             "ToggleSwitch", "HyperlinkButton", "ToggleButton", "ListViewItem", "Expander", "AppBarButton"}
NAME_DUMP = re.compile(r"\b(Minimum|Maximum|Value|Width|Height|ActualWidth|ActualHeight|IsEnabled|IsTabStop|"
                       r"FontSize|Margin|Padding|Tag|Name)\s*[-:=]?\s*\d", re.I)
NAME_PROPERTY = re.compile(r"\.(Minimum|Maximum|ActualWidth|ActualHeight|IsEnabled|IsTabStop|Value|Width|Height)\b")


def _matching_close(text, start, tag):
    """The index of the close tag that ends the element opening at start, or None.

    A self-closing element opens and closes in the same tag, so it never changes the depth.
    """
    depth = 0
    for m in re.finditer(r"<(/?)(%s)\b([^>]*?)(/?)>" % re.escape(tag), text[start:]):
        if m.group(1):
            depth -= 1
            if depth == 0:
                return start + m.start()
        elif not m.group(4):
            depth += 1
    return None


def _xaml_tags(xaml):
    """x:Name to element tag, so a name in the code can be asked what kind of control it is."""
    tags = {}
    for m in re.finditer(r"<(\w+)\b([^>]*)>", xaml):
        n = re.search(r'x:Name="(\w+)"', m.group(2))
        if n:
            tags.setdefault(n.group(1), m.group(1))
    return tags


def check_expandable_surfaces(root):
    """A6/A7 - a surface a person has to open must be openable from the keyboard.

    An Expander opens from its header, which WinUI builds as a ToggleButton: Tab reaches it and Enter or Space
    toggles it, and the tree exposes ExpandCollapse and Toggle rather than Invoke. Setting IsTabStop false on the
    expander or its header removes the only way in. A panel whose Visibility is changed from a pointer handler on
    something that cannot take focus has the same problem one step earlier: there is no control to reach at all.
    """
    xaml_path = os.path.join(root, "src/Downseed.App/ShellView.xaml")
    app_path = os.path.join(root, "src/Downseed.App/App.xaml")
    code_path = os.path.join(root, "src/Downseed.App/ShellView.xaml.cs")
    if not (os.path.exists(xaml_path) and os.path.exists(code_path)):
        return
    xaml = read(xaml_path)
    code = read(code_path)

    for m in re.finditer(r"<Expander\b([^>]*)>", xaml):
        attrs = m.group(1)
        head = re.search(r"<Expander\.Header>(.*?)</Expander\.Header>", xaml[m.end(): m.end() + 2000], re.S)
        if re.search(r'IsTabStop="False"', attrs) or (head and re.search(r'IsTabStop="False"', head.group(1))):
            line = xaml[: m.start()].count("\n") + 1
            fail("A6 expander tab stop", "src/Downseed.App/ShellView.xaml:%d" % line,
                 "the expander's header is out of the tab order, and it is the only way into everything it holds: "
                 "a keyboard user cannot open it at all")
    if os.path.exists(app_path):
        app = read(app_path)
        for m in re.finditer(r'<Style TargetType="(Expander|ExpanderHeader)"[^>]*>(.*?)</Style>', app, re.S):
            if re.search(r'<Setter Property="IsTabStop" Value="False"', m.group(2)):
                fail("A6 expander tab stop", "src/Downseed.App/App.xaml",
                     "a style takes every %s out of the tab order" % m.group(1))

    for m in re.finditer(r"<(\w+)\b([^>]*?)\b(Tapped|PointerPressed|DoubleTapped|PointerReleased)="
                         r'"(\w+)"([^>]*)>', xaml, re.S):
        tag, handler = m.group(1), m.group(4)
        if tag in FOCUSABLE:
            continue
        fn = re.search(r"private void %s\(" % handler, code)
        if not fn:
            continue
        body = _block_after(code, code.index("{", fn.end()))
        if "Visibility =" not in body and "Visibility=" not in body:
            continue
        line = xaml[: m.start()].count("\n") + 1
        fail("A7 mouse-only panel", "src/Downseed.App/ShellView.xaml:%d" % line,
             "a <%s> that cannot take focus opens or closes a panel from a pointer handler (%s): there is no "
             "control a keyboard can reach to do the same thing" % (tag, handler))


def check_accessible_names(root):
    """B1/B2 - a name is the label a person reads, and one field is not in the tree twice."""
    app_dir = os.path.join(root, "src/Downseed.App")
    paths = sorted(glob.glob(os.path.join(app_dir, "*.xaml"))) + sorted(glob.glob(os.path.join(app_dir, "*.cs")))
    for path in paths:
        text = read(path)
        rel = os.path.relpath(path, root).replace(os.sep, "/")
        for m in re.finditer(r'AutomationProperties\.(?:Name|HelpText)\s*=\s*"([^"]*)"', text):
            if NAME_DUMP.search(m.group(1)):
                line = text[: m.start()].count("\n") + 1
                fail("B1 name is a label", "%s:%d" % (rel, line),
                     "the accessible name carries a property dump (%r): a reader says it on every focus, in the "
                     "middle of the label" % m.group(1)[:70])
        for m in re.finditer(r"AutomationProperties\.Set(?:Name|HelpText)\((.*?)\);", text, re.S):
            arg = m.group(1)
            if NAME_DUMP.search(arg) or NAME_PROPERTY.search(arg):
                line = text[: m.start()].count("\n") + 1
                fail("B1 name is a label", "%s:%d" % (rel, line),
                     "the accessible name is built from a control's own property: the reader announces the value "
                     "as part of the name")

    xaml_path = os.path.join(app_dir, "ShellView.xaml")
    if not os.path.exists(xaml_path):
        return
    xaml = read(xaml_path)
    for m in re.finditer(r'<(\w+)\b([^>]*AutomationProperties\.Name="([^"]+)"[^>]*)>', xaml):
        tag, name = m.group(1), m.group(3)
        if tag not in FOCUSABLE:
            continue
        close = _matching_close(xaml, m.start(), tag)
        if close is None:
            continue
        if re.search(r'<\w+\b[^>]*AutomationProperties\.Name="%s"' % re.escape(name), xaml[m.end(): close]):
            line = xaml[: m.start()].count("\n") + 1
            fail("B2 one field, one element", "src/Downseed.App/ShellView.xaml:%d" % line,
                 "two focusable elements announce the same name (%r): the field is in the tree twice and a "
                 "keyboard meets it twice" % name)


def check_names_and_labels(root):
    """B3/B4 - the words on screen and the words a reader hears are one thing, said once."""
    app = os.path.join(root, "src/Downseed.App")
    xaml_path = os.path.join(app, "ShellView.xaml")
    code_path = os.path.join(app, "ShellView.xaml.cs")
    if not (os.path.exists(xaml_path) and os.path.exists(code_path)):
        return
    tags = _xaml_tags(read(xaml_path))
    code = read(code_path)
    rel = "src/Downseed.App/ShellView.xaml.cs"
    name, tip, printed = {}, {}, {}
    for m in re.finditer(r'AutomationProperties\.SetName\((\w+),\s*_text\["([^"]+)"\]\);', code):
        name[m.group(1)] = (m.group(2), code[: m.start()].count("\n") + 1)
    for m in re.finditer(r'ToolTipService\.SetToolTip\((\w+),\s*_text\["([^"]+)"\]\);', code):
        tip[m.group(1)] = (m.group(2), code[: m.start()].count("\n") + 1)
    for m in re.finditer(r'(\w+)\.(?:Text|Content)\s*=\s*_text\["([^"]+)"\];', code):
        printed.setdefault(m.group(2), []).append(m.group(1))
    labeled = set(re.findall(r"SetLabeledBy\((\w+),", code))

    for ctl, (key, line) in sorted(tip.items()):
        named = name.get(ctl)
        if not named or named[0] != key or not printed.get(key):
            continue
        fail("B3 tooltip repeats the name", "%s:%d" % (rel, line),
             "%s's tooltip is the same words as its accessible name, and those words are already printed on screen: "
             "a reader says the label twice on every focus" % ctl)

    for ctl, (key, line) in sorted(name.items()):
        if tags.get(ctl) not in FIELD_TAGS or ctl in labeled:
            continue
        labels = [e for e in printed.get(key, []) if e != ctl]
        if not labels:
            continue
        fail("B4 field is not labelled by its label", "%s:%d" % (rel, line),
             "%s takes its name from the catalogue while %s prints the same words beside it, and there is no "
             "SetLabeledBy: the field and its label are two elements with nothing joining them" % (ctl, labels[0]))


def check_note_call_sites(root):
    """C7 - a call site has to pass every value the sentence it selects carries.

    Arabic.Say fills only the pairs it is handed and leaves the rest as a brace, and NoteValues carries
    only what was passed. So a missing pair is a brace on screen in Arabic, and in English it sends the
    row back to that same Arabic sentence. C6 reads the catalogue and cannot see this; the call sites are
    where it happens.
    """
    engine = os.path.join(root, "src/Downseed.Engine/Arabic.cs")
    if not os.path.exists(engine):
        return
    need = {c: set(re.findall(r"\{([a-z_]+)\}", s))
            for c, s in re.findall(r'\["([a-z0-9_]+)"\]\s*=\s*"([^"]*)"', read(engine))}
    for path in sorted(glob.glob(os.path.join(root, "src/Downseed.Engine/*.cs"))):
        if path.endswith("Arabic.cs"):
            continue
        src = read(path)
        for m in re.finditer(r'Say\(\s*"([a-z0-9_]+)"((?:\s*,\s*\S+\s*)*)\)', src):
            code, rest = m.group(1), m.group(2)
            passed = set(re.findall(r'\(\s*"([a-z_]+)"\s*,', rest))
            missing = need.get(code, set()) - passed
            if not missing:
                continue
            line = src[: m.start()].count("\n") + 1
            fail("C7 note values", "%s:%d" % (os.path.relpath(path, root), line),
                 "Say(%r) passes %s and the sentence for it carries %s: the missing pair prints as a "
                 "brace in Arabic and sends the English row back to the Arabic sentence"
                 % (code, sorted(passed) or "nothing", ", ".join("{%s}" % n for n in sorted(missing))))


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    root = args[0] if args else "."
    if "--fixtures-only" in sys.argv[1:]:
        return run_fixtures(root)
    found = run_checks(root)
    by = {}
    for c, w, m in found:
        by.setdefault(c, []).append((w, m))
    for c in sorted(by):
        print("\n== %s (%d)" % (c, len(by[c])))
        for w, m in by[c]:
            print("   %s  %s" % (w, m))
    print("\n%d finding(s)" % len(found))
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())

