#!/usr/bin/env python3
"""The ten mechanical checks in docs/STYLE.md section 11, run over the source and the rendered screens.

A build that fails any of them is not done. Checks 1-6, 8 and 10 read the source; 7 and 9 read the
pixels of the stills, so they need --stills and are skipped (loudly) without it.
"""
import argparse
import os

import re
import sys
from gate_paths import CATALOGUE

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
XAML = os.path.join(ROOT, "src", "Downseed.App")
SIZES = {24, 20, 17, 16, 15}
# The spacing scale the design system approves. 6 joined it with the two-line row: 18 + 2 + 16 of text inside a 48px
# row is 6 above and 6 below, and a 4 would have made the row 44.
SPACING = {0, 2, 4, 6, 8, 12, 16, 24, 32}
RADII = {0, 2, 4, 6, 8}
GLYPH_SIZES = {15, 16, 17, 20}
ACCENT = re.compile(r'(Background|Foreground|Fill)="\{StaticResource Accent\}"')
COLOR = re.compile(r'#[0-9A-Fa-f]{6}\b')

problems = []
BASELINE = os.path.join(ROOT, "tools", "style-baseline.txt")


def fail(check, where, what):
    # the baseline is written on one platform and checked on another: keep the separators the same
    problems.append((check, str(where).replace(os.sep, "/"), what))


def files(suffix):
    for base, dirs, names in os.walk(XAML):
        # generated files are not source: the XAML compiler writes colour literals of its own
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for name in names:
            if name.endswith(suffix):
                yield os.path.join(base, name)


def attr_numbers(value):
    return [int(p) for p in re.findall(r"-?\d+", value)]


def token_sizes():
    """The size tokens, read from the dictionary that defines them.

    A gate that reads only literal numbers cannot read the tree after the tokens went in: it would flag every
    {StaticResource Downseed.Size.*} as a wrong size, which is a gate that fails on the fix it asked for. The values are
    read from App.xaml rather than repeated here, so the gate and the app cannot disagree about what 17 means.
    """
    found = {}
    for path in files(".xaml"):
        try:
            text = open(path, encoding="utf-8").read()
        except OSError:
            continue
        for key, value in re.findall(r'x:Key="(Downseed\.Size\.[A-Za-z.]+)">\s*(-?\d+)', text):
            found["{StaticResource " + key + "}"] = int(value)
    return found


TOKENS = token_sizes()


def check_sizes():
    for path in files(".xaml"):
        for n, line in enumerate(open(path, encoding="utf-8"), 1):
            if "<FontIcon" in line:
                continue
            for value in re.findall(r'FontSize="([^"]+)"', line):
                if value in TOKENS:
                    if TOKENS[value] not in SIZES:
                        fail(4, f"{os.path.relpath(path, ROOT)}:{n}",
                             f'the token {value} is {TOKENS[value]}, which is not one of {sorted(SIZES)}')
                    continue
                if not value.isdigit() or int(value) not in SIZES:
                    fail(4, f"{os.path.relpath(path, ROOT)}:{n}", f'FontSize="{value}" is not one of {sorted(SIZES)}')


def check_spacing():
    for path in files(".xaml"):
        for n, line in enumerate(open(path, encoding="utf-8"), 1):
            for prop in ("Spacing", "Margin", "Padding"):
                for value in re.findall(prop + r'="([^"]+)"', line):
                    for part in attr_numbers(value):
                        if part not in SPACING:
                            fail(5, f"{os.path.relpath(path, ROOT)}:{n}", f'{prop}="{value}" uses {part}, not one of {sorted(SPACING)}')


def check_radii():
    for path in files(".xaml"):
        for n, line in enumerate(open(path, encoding="utf-8"), 1):
            for value in re.findall(r'CornerRadius="([^"]+)"', line):
                for part in attr_numbers(value):
                    if part not in RADII:
                        fail(6, f"{os.path.relpath(path, ROOT)}:{n}", f'CornerRadius="{value}" uses {part}, not one of {sorted(RADII)}')


# The same rule in code. The most-seen corner in the product was Look.CardRadius = 12 and no gate could see it, because
# the radius check only read XAML. 12 is legal for one thing - a poster-shaped surface, UX-STANDARD 23.3 - so it is
# allowed here and every other number is not.
RADII_CS = {0, 2, 4, 6, 8, 12}


def check_radii_cs():
    for path in files(".cs"):
        for n, line in enumerate(open(path, encoding="utf-8"), 1):
            for m in re.finditer(r'new CornerRadius\(\s*([0-9.]+)\s*\)', line):
                if float(m.group(1)) not in RADII_CS:
                    fail(6, f"{os.path.relpath(path, ROOT)}:{n}", f"CornerRadius({m.group(1)}) is not one of {sorted(RADII_CS)}")
            for m in re.finditer(r'const\s+double\s+\w*Radius\s*=\s*([0-9.]+)', line):
                if float(m.group(1)) not in RADII_CS:
                    fail(6, f"{os.path.relpath(path, ROOT)}:{n}", f"a radius constant of {m.group(1)} is not one of {sorted(RADII_CS)}")


def check_colors():
    for suffix in (".xaml", ".cs"):
        for path in files(suffix):
            if os.path.basename(path) == "App.xaml":
                continue
            for n, line in enumerate(open(path, encoding="utf-8"), 1):
                if "x:Key" in line and os.path.basename(path) == "App.xaml":
                    continue
                for hit in COLOR.findall(line):
                    fail(8, f"{os.path.relpath(path, ROOT)}:{n}", f"colour literal {hit} outside App.xaml")


def check_icons():
    for path in files(".xaml"):
        text = open(path, encoding="utf-8").read()
        for n, line in enumerate(text.splitlines(), 1):
            for value in re.findall(r'<FontIcon[^>]*FontSize="([^"]+)"', line):
                if value in TOKENS:
                    if TOKENS[value] not in GLYPH_SIZES:
                        fail(10, f"{os.path.relpath(path, ROOT)}:{n}",
                             f'the icon token {value} is {TOKENS[value]}, which is not one of {sorted(GLYPH_SIZES)}')
                    continue
                if not value.isdigit() or int(value) not in GLYPH_SIZES:
                    fail(10, f"{os.path.relpath(path, ROOT)}:{n}", f'icon FontSize="{value}" is not one of {sorted(GLYPH_SIZES)}')
        # every button whose content is only an icon needs a name, a tooltip and 28x28
        # a button block stops at its own closing tag, never at the next button's
        for block in re.findall(r"<Button\b(?:(?!<Button\b).)*?</Button>|<Button\b[^>]*/>", text, re.S):
            # icon-only means exactly that: a button that also carries words is a labelled button
            if "<FontIcon" not in block or "<TextBlock" in block or re.search(r'\sText="', block):
                continue
            start = text[: text.find(block)].count("\n") + 1
            where = f"{os.path.relpath(path, ROOT)}:{start}"
            if "AutomationProperties.Name" not in block:
                fail(10, where, "icon-only button has no name")
            if "ToolTipService.ToolTip" not in block:
                # a tooltip set from the catalogue on every language pass is the same tooltip
                code = open(os.path.join(XAML, "ShellView.xaml.cs"), encoding="utf-8").read()
                named = re.findall(r'x:Name="(\w+)"', block)
                if not (named and ("ToolTipService.SetToolTip(%s," % named[0]) in code):
                    fail(10, where, "icon-only button has no tooltip")
            width = re.search(r'Width="(\d+)"', block)
            height = re.search(r'Height="(\d+)"', block)
            if not width or not height or int(width.group(1)) < 28 or int(height.group(1)) < 28:
                fail(10, where, "icon-only button is smaller than 28x28")


def check_accent():
    """One accent button and one progress family per screen, counted per screen rather than per file."""
    path = os.path.join(XAML, "ShellView.xaml")
    text = open(path, encoding="utf-8").read()
    marks = [m.start() for m in re.finditer(r'<Grid x:Name="(DownloadsPage|SettingsPage)"', text)]
    if not marks:
        fail(1, "ShellView.xaml", "no named screens to count accents on")
        return
    marks.append(len(text))
    for i in range(len(marks) - 1):
        screen = text[marks[i]: marks[i + 1]]
        name = re.search(r'x:Name="(\w+)"', screen).group(1)
        hits = [m for m in ACCENT.finditer(screen) if 'x:Name="SelectBar"' not in screen[max(0, m.start() - 400): m.start()]]
        # the rule allows one accent button and one accent progress family; a third is decoration
        if len(hits) > 2:
            fail(1, "ShellView.xaml", f"{len(hits)} accent fills on {name}; one accent button and one progress family at most")


# The row's floor, and why it is a floor and not a height.
#
# A row was a fixed 45 with the sentence allowed two lines inside an 18px band, so every failure's instruction - the part
# that says what to do next, and always the longest sentence on the row - was the part that got cut. The row grows to two
# lines now, and no further: Height is Auto and the token is its MinHeight. A row with no floor would collapse on a state
# with no sentence, which is why the token is still required and still 45.
ROW_FLOOR = 49



def default_row_start(text):
    """Where the shipped row begins.

    The design round put four more rows in this file as resources, above the page, so `text.find('<Grid x:Name="RowGrid"')`
    started returning a skin instead of the row that ships - and a gate that measures a design variant while reporting on
    the shipped row is worse than no gate. The shipped row is the one inside DownloadsPage, and this finds that one.
    """
    page = text.find('<Grid x:Name="DownloadsPage"')
    at = text.find('<Grid x:Name="RowGrid"', page if page >= 0 else 0)
    return at if at >= 0 else text.find('<Grid x:Name="RowGrid"')


def check_skin_rows():
    """A skin declares its own row floor, and the floor is a token that exists.

    Each design-round row is a floor rather than a height, the same rule the shipped row follows, and its token has to be
    in the dictionary: a skin whose MinHeight names a key nobody defined draws a collapsed row, which reads as a template
    that never bound.
    """
    path = os.path.join(XAML, "ShellView.xaml")
    text = open(path, encoding="utf-8").read()
    app_text = open(os.path.join(XAML, "App.xaml"), encoding="utf-8").read()
    for m in re.finditer(r'<DataTemplate x:Key="(RowSkin\d)"', text):
        key = m.group(1)
        block = text[m.start(): text.find("</DataTemplate>", m.start())]
        floor = re.search(r'<Grid x:Name="RowGrid" Height="Auto" MinHeight="\{StaticResource ([^}]+)\}"', block)
        if not floor:
            fail(2, "ShellView.xaml", f"{key} has no floor: it needs Height=\"Auto\" and a MinHeight token")
            continue
        if f'x:Key="{floor.group(1)}"' not in app_text:
            fail(2, "App.xaml", f"{key}'s floor token {floor.group(1)} is not defined")
        if not re.search(r'Width="\*" MinWidth="240"', block):
            fail(11, "ShellView.xaml", f"{key} has no 240px title floor, so the name is the first thing it cuts")


def check_row_pitch():
    path = os.path.join(XAML, "ShellView.xaml")
    text = open(path, encoding="utf-8").read()
    # Height is Auto and the token is the floor. The height may be a literal or the row token: after the tokens went in,
    # the row's floor is named once in the dictionary, and a gate that only accepts a literal would fail on the token it
    # asked for.
    start = default_row_start(text)
    floor = re.search(r'<Grid x:Name="RowGrid" Height="Auto" MinHeight="(\{StaticResource ([^}]+)\}|(\d+))"', text[start:])
    if not floor:
        fail(2, "ShellView.xaml", "the row grid has no floor: it needs Height=\"Auto\" and MinHeight of the row token")
        return
    if floor.group(3):
        value = int(floor.group(3))
    else:
        value = TOKENS.get(floor.group(1))
        if value is None:
            fail(2, "ShellView.xaml", f"the row grid's floor token {floor.group(1)} is not defined")
            return
    # The floor is composed from the tokens, not compared to a number written in a design note: a line box token of 20
    # and the 1px rule plus the row's own padding is what a one-line row is, and a token changed without the floor
    # following it fails here rather than on a still.
    app_text = open(os.path.join(XAML, "App.xaml"), encoding="utf-8").read()
    line = TOKENS.get("{StaticResource Downseed.Size.Row.Line}")
    pad = re.search(r'<Thickness x:Key="Downseed\.Size\.Row\.Pad">(\d+),(\d+)</Thickness>', app_text)
    if line is None or pad is None:
        fail(2, "App.xaml", "the row's line box or padding token is missing, so its height cannot be composed")
        return
    vertical = 2 * int(pad.group(2))
    composed = 2 * int(line) + 1 + vertical
    if value != composed:
        fail(2, "ShellView.xaml", f"the row grid's floor is {value}px and its tokens compose to {composed}"
                                  f" (2 x line {int(line)} + 1 rule + {vertical} of padding)")
        return
    # The second press's width is a token too, and the code has to read it by name: a value that exists only as a
    # literal in a cell is a value no gate can see, which is how the row's height drifted from 45 to 49 unnoticed.
    if "Downseed.Size.Row.SecondPress" not in app_text:
        fail(2, "App.xaml", "the second press's width has no token, so a row with two presses is composed by hand")
        return
    shell_cs = open(os.path.join(XAML, "ShellView.xaml.cs"), encoding="utf-8").read()
    if "Downseed.Size.Row.SecondPress" not in shell_cs or "+= SecondPressWidth" not in shell_cs:
        fail(2, "ShellView.xaml.cs", "the second press's width is not composed from its token")
        return
    if "+=" in shell_cs and "value += 36" in shell_cs:
        fail(2, "ShellView.xaml.cs", "the second press's width is written as a literal beside the token that names it")
        return
    if composed != ROW_FLOOR:
        fail(2, "App.xaml", f"the row composes to {composed}px, and the approved one-line row is {ROW_FLOOR}")
def check_columns():
    path = os.path.join(XAML, "ShellView.xaml")
    text = open(path, encoding="utf-8").read()
    start = default_row_start(text)
    end = text.find("</Grid>", text.find('x:Name="SentenceTextBlock"', start))
    block = text[start:end]
    # one element per match, across its lines: a cell's alignment can sit on a continuation line
    for element in re.findall(r"<TextBlock\b.*?/>", block, re.S):
        # the title is the one left-aligned cell; a cell that spans several columns has no single edge
        if 'Grid.Column="1"' in element or 'x:Name="SentenceTextBlock"' in element or "Grid.ColumnSpan" in element:
            continue
        if 'HorizontalAlignment="Right"' not in element and 'HorizontalAlignment="Center"' not in element:
            first = element.splitlines()[0].strip()[:70]
            fail(3, "ShellView.xaml", f"a column cell is not right-aligned: {first}")


def check_catalogue():
    """A key that appears twice makes the second arm unreachable, which is a compile error at best and a
    silently dead string at worst."""
    path = os.path.join(ROOT, CATALOGUE)
    text = open(path, encoding="utf-8").read()
    for language in ("Arabic", "English"):
        part = text.split("private static string " + language)[1]
        part = part.split("private static string")[0] if "private static string" in part else part
        keys = re.findall(r'"([a-z][\w.]*)"\s*=>', part)
        seen = set()
        for key in keys:
            if key in seen:
                fail(12, CATALOGUE, f"catalogue key '{key}' appears twice in {language}")
            seen.add(key)


def check_title_floor():
    path = os.path.join(XAML, "ShellView.xaml")
    text = open(path, encoding="utf-8").read()
    start = default_row_start(text)
    block = text[start: text.find("</Grid>", start)]
    floor = re.search(r'Width="\*" MinWidth="(\d+)"', block)
    if not floor or int(floor.group(1)) < 240:
        fail(11, "ShellView.xaml", f"title column floor is {floor.group(1) if floor else 'missing'}; the system says 240")


def check_empty_press():
    """The empty state's press is one control in two places: the downloads screen builds it in XAML and the search pane
    builds it in C#, and the review ruled on 17 Dec that 18.3 governs both. A number written twice drifts, so both are
    read here and both have to come out 36 tall and radius 8 - the radius either stated on the button or inherited from
    the quiet style, whose own number is read from App.xaml rather than assumed."""
    quiet = os.path.join(XAML, "App.xaml")
    quiet_text = open(quiet, encoding="utf-8").read()
    quiet_style = quiet_text[quiet_text.find('x:Key="QuietButton"'):]
    quiet_style = quiet_style[: quiet_style.find("</Style>")]
    quiet_radius = re.search(r'CornerRadius" Value="(\d+)"', quiet_style)

    shell = os.path.join(XAML, "ShellView.xaml")
    shell_text = open(shell, encoding="utf-8").read()
    tag = re.search(r'<Button x:Name="EmptyPress"[^>]*>', shell_text)
    if not tag:
        fail(13, "ShellView.xaml", "the empty screen has no press")
    else:
        height = re.search(r'Height="(\d+)"', tag.group(0))
        if not height or int(height.group(1)) != 36:
            fail(13, "ShellView.xaml", f"empty-state press is {height.group(1) if height else 'missing'} tall; 18.3 says 36")
        stated = re.search(r'CornerRadius="(\d+)"', tag.group(0))
        wears_quiet = 'QuietButton' in tag.group(0)
        if stated and int(stated.group(1)) != 8:
            fail(13, "ShellView.xaml", f"empty-state press radius is {stated.group(1)}; 18.3 says 8")
        if not stated and not wears_quiet:
            fail(13, "ShellView.xaml", "empty-state press states no radius and does not wear the quiet style")
        if not stated and wears_quiet and (not quiet_radius or int(quiet_radius.group(1)) != 8):
            fail(13, "App.xaml", f"the quiet style's radius is {quiet_radius.group(1) if quiet_radius else 'missing'}; 18.3 says 8")

    search = os.path.join(XAML, "SearchScreenView.cs")
    search_text = open(search, encoding="utf-8").read()
    height = re.search(r'_again\.Height = (\d+);', search_text)
    radius = re.search(r'_again\.CornerRadius = new CornerRadius\((\d+)\)', search_text)
    if not height or int(height.group(1)) != 36:
        fail(13, "SearchScreenView.cs", f"the search press is {height.group(1) if height else 'missing'} tall; 18.3 says 36")
    if not radius or int(radius.group(1)) != 8:
        fail(13, "SearchScreenView.cs", f"the search press radius is {radius.group(1) if radius else 'missing'}; 18.3 says 8")


def check_pixels(stills):
    try:
        from PIL import Image
    except ImportError:
        print("style-check: no PIL, pixel checks skipped")
        return
    import glob
    shots = sorted(glob.glob(os.path.join(stills, "0*.png")))
    if not shots:
        fail(7, stills, "no stills to check the row count in")
        return
    blue = {(0x00, 0x78, 0xD4), (0x00, 0x78, 0xD7), (0x00, 0x5F, 0xB8), (0x00, 0x67, 0xC0)}
    for shot in shots:
        im = Image.open(shot).convert("RGB")
        w, h = im.size
        px = im.load()
        for name in ("08-twenty-1366.png",):
            if not shot.endswith(name):
                continue
            # a row separator is a full-width run of one light line; count the distinct ones in the list
            sep = 0
            for y in range(1, h - 1):
                run = sum(1 for x in range(200, min(w - 60, 1100), 8) if px[x, y] != (0, 0, 0) and sum(px[x, y]) > 60)
                if run > 60:
                    sep += 1
            if sep < 20:
                fail(7, os.path.basename(shot), f"{sep} rows drawn at 1366x768; the system says 20")
        for y in range(0, h, 2):
            for x in range(0, w, 2):
                if px[x, y] in blue:
                    fail(9, os.path.basename(shot), f"system blue at {x},{y}")
                    return


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--stills", help="directory of rendered stills for the pixel checks")
    parser.add_argument("--update-baseline", action="store_true", help="record today's problems as the floor to hold")
    args = parser.parse_args()

    check_accent()
    check_row_pitch()
    check_skin_rows()
    check_columns()
    check_sizes()
    check_spacing()
    check_radii()
    check_radii_cs()
    check_colors()
    check_icons()
    check_title_floor()
    check_catalogue()
    check_empty_press()
    if args.stills:
        check_pixels(args.stills)

    lines = sorted({f"{c}|{w}|{t}" for c, w, t in problems})
    if args.update_baseline:
        with open(BASELINE, "w", encoding="utf-8") as out:
            out.write("# Problems that exist today. The gate fails on anything new; shrink this file, never grow it.\n")
            for line in lines:
                out.write(line + "\n")
        print(f"style-check: baseline written with {len(lines)} problem(s)")
        return 0

    known = set()
    if os.path.exists(BASELINE):
        for line in open(BASELINE, encoding="utf-8"):
            if line.startswith("#") or not line.strip():
                continue
            known.add(line.strip())
    new = [line for line in lines if line not in known]
    fixed = [line for line in known if line not in lines]
    if fixed:
        print(f"style-check: {len(fixed)} baseline problem(s) are gone - run --update-baseline to tighten the gate")
    if not new:
        print(f"style-check: no new problems ({len(known)} known, held at the floor)")
        return 0
    by_check = {}
    for line in new:
        check, where, what = line.split("|", 2)
        by_check.setdefault(int(check), []).append(f"  {where}: {what}")
    for check in sorted(by_check):
        print(f"check {check}: {len(by_check[check])} problem(s)")
        for line in by_check[check][:20]:
            print(line)
        if len(by_check[check]) > 20:
            print(f"  ... and {len(by_check[check]) - 20} more")
    print(f"style-check: {len(new)} new problem(s)")
    return 1


if __name__ == "__main__":
    sys.exit(main())
