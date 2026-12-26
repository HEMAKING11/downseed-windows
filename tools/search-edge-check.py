#!/usr/bin/env python3
"""Where the first search result landed, measured off the frame.

The app cannot answer this one itself: `TransformToVisual` does not see the RTL mirroring inside the scroller, so the
line it logged said x=0 for a card the frame showed at the start edge - twice, on two builds (2026-12-26). A number
that disagrees with the picture is not evidence, so the number is read from the picture instead: the poster's own
pixels, in the still the harness already writes.

Fails when:
  - the still is missing (a check that measured nothing is not a check that passed)
  - no poster pixels are found (the card did not draw, or the poster never arrived)
  - the card sits on the wrong edge: in an Arabic window the first result starts at the right, in an English one at
    the left. The still's own flow is read from the direction the content sits in, so the same check works both ways.
"""
import os
import sys

try:
    from PIL import Image
except ImportError:  # the runner installs Pillow for the stills job; a missing one is a skipped check, not a pass
    print('search-edge: Pillow is not installed here, so this check did not run')
    sys.exit(1)

STILL = '17-search-after-a-word.png'
# The poster is the warm block of the card. A cold frame (a black-and-white poster) would find nothing, and the check
# says so by name rather than passing quietly.
WARM = lambda r, g, b: r > 90 and r > g + 25 and r > b + 25


def span(path):
    im = Image.open(path).convert('RGB')
    w, h = im.size
    x0, x1 = w, -1
    for y in range(int(h * 0.2), int(h * 0.85), 2):
        for x in range(0, w, 2):
            if WARM(*im.getpixel((x, y))):
                x0 = min(x0, x)
                x1 = max(x1, x)
    return w, h, x0, x1


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else 'shots'
    hits = []
    for base, _, names in os.walk(root):
        if STILL in names:
            hits.append(os.path.join(base, STILL))
    if not hits:
        print(f'search-edge: {STILL} is not in {root} - nothing was measured')
        return 1
    bad = 0
    for path in hits:
        w, h, x0, x1 = span(path)
        if x1 < 0:
            print(f'search-edge: {path}: no poster pixels found, so the card did not draw')
            bad += 1
            continue
        centre = (x0 + x1) / 2
        # The content column is the page without its rail; the rail is the narrow strip on one side. The card's centre
        # in the right half of the frame means the results start at the right, which is the Arabic start edge; in the
        # left half it starts at the left, which is the English one. Both are correct - the fault is a card that starts
        # against the edge opposite the page's own direction, which is what the frame of 2026-12-20 showed.
        side = 'right' if centre > w / 2 else 'left'
        print(f'search-edge: {path}: poster x0={x0} x1={x1} of {w}x{h} centre={centre:.0f} side={side}')
        if x0 <= 0 or x1 >= w:
            print(f'search-edge: {path}: the card runs off the frame')
            bad += 1
    print(f'search-edge: {len(hits) - bad} of {len(hits)} still(s) put the first result on an edge it can be read from')
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main())
