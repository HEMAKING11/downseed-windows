#!/usr/bin/env python3
"""Property elements must come before content in a XAML element.

WMC0035 ("duplicate assignment to Children") is what the compiler says when a content child sits above a
property element like <Grid.RowDefinitions>: the parser accepts it, so a parse check and every static gate
pass, and only the XAML compiler fails. This check reads the same rule the compiler enforces.

Paths are expanded here rather than by the shell: pwsh does not glob a pattern it hands to a native command, so
`python3 tools/xaml-order-check.py src/*.xaml` reached this script as the literal string on the Windows runner and
died on it instead of reading a file. A directory argument reads every .xaml under it, and a pattern is globbed.
"""
import glob
import os
import sys
import xml.etree.ElementTree as ET


def targets(args):
    found = []
    for arg in args:
        if os.path.isdir(arg):
            # Only files, and never a build output: a directory called Microsoft.UI.Xaml matches *.xaml and is not a
            # document - the first version of this walked into bin\ and died opening it.
            hits = glob.glob(os.path.join(arg, "**", "*.xaml"), recursive=True)
            found.extend(sorted(h for h in hits
                                if os.path.isfile(h)
                                and os.sep + "bin" + os.sep not in h
                                and os.sep + "obj" + os.sep not in h))
        else:
            hits = [h for h in glob.glob(arg) if os.path.isfile(h)]
            found.extend(hits if hits else [arg])
    return found


# Only the properties that collide with a content child reproduce WMC0035. The first version flagged every property
# element that followed content, and it failed this tree on a <Button.Flyout> under a button that builds green - a gate
# that rejects a valid file is a gate somebody switches off. These two are the ones the compiler refuses: a Grid's own
# RowDefinitions or ColumnDefinitions after a child is "duplication assignment to Children".
COLLIDING = ('RowDefinitions', 'ColumnDefinitions', 'Children')


def check(path):
    bad = []
    tree = ET.parse(path)
    for parent in tree.iter():
        seen_content = False
        for child in list(parent):
            name = child.tag.split('}')[-1]
            is_property = '.' in name
            if is_property and seen_content and name.split('.')[-1] in COLLIDING:
                bad.append((path, parent.tag.split('}')[-1], name))
            elif not is_property:
                seen_content = True
    return bad


files = targets(sys.argv[1:])
if not files:
    # A gate that reads nothing is not a green gate.
    print('xaml-order: FAILED - no .xaml file was named, so nothing was read')
    sys.exit(1)

rc = 0
for path in files:
    try:
        for path, parent, prop in check(path):
            print(f'{path}: <{prop}> comes after content inside <{parent}>  (WMC0035 class)')
            rc = 1
    except ET.ParseError as e:
        print(f'{path}: not readable as XML ({e}) - the XAML compiler would reject it too')
        rc = 1
    except OSError as e:
        print(f'{path}: could not be read ({e})')
        rc = 1
print(f'xaml-order: read {len(files)} file(s), ' + ('clean' if rc == 0 else 'FAILED'))
sys.exit(rc)
