#!/usr/bin/env python3
"""Property elements must come before content in a XAML element.

WMC0035 ("duplicate assignment to Children") is what the compiler says when a content child sits above a
property element like <Grid.RowDefinitions>: the parser accepts it, so a parse check and every static gate
pass, and only the XAML compiler fails. This check reads the same rule the compiler enforces.
"""
import sys, xml.etree.ElementTree as ET

def check(path):
    bad = []
    tree = ET.parse(path)
    for parent in tree.iter():
        seen_content = False
        for child in list(parent):
            name = child.tag.split('}')[-1]
            is_property = '.' in name
            if is_property and seen_content:
                bad.append((path, parent.tag.split('}')[-1], name))
            elif not is_property:
                seen_content = True
    return bad

rc = 0
for path in sys.argv[1:]:
    for path, parent, prop in check(path):
        print(f'{path}: <{prop}> comes after content inside <{parent}>  (WMC0035 class)')
        rc = 1
print('xaml-order: clean' if rc == 0 else 'xaml-order: FAILED')
sys.exit(rc)
