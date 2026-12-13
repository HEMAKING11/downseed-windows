#!/usr/bin/env python3
"""Measure a row action glyph's legibility in a Downseed still, and compare a before/after pair.

The claim under test: a stopped row's only way out is the retry glyph, and it must not be the dimmest
thing in the row. A glyph whose stroke is thinner than a pixel lands between pixels, so most of its lit
pixels are partial coverage: the brush can be #B0B7C0 (9.67:1 on the row) while the pixel the eye
actually gets is #5F6369 (3.24:1). The brush colour is a constant and can be asserted in a build. The
coverage and the blended pixel cannot: they only exist in the raster, so they are measured here.

Usage:
  python3 verify-retry.py FRAME.png                       # one still
  python3 verify-retry.py BEFORE.png AFTER.png            # a pair, with a verdict

Options: --content-left N  --content-right N  --row-height N

Only the failed row's action cell is read, so a still pair that differs elsewhere (an animating
indeterminate bar, a clock) cannot affect the verdict.
"""
import sys
from PIL import Image

LINE = (34, 38, 46)
ERROR_TEXT = (242, 166, 169)
BG = (11, 12, 15)
OLD_BRUSH = (176, 183, 192)   # RowIconButton foreground
NEW_BRUSH = (237, 238, 241)   # TextPrimary, what the patch draws on a retry
PASS_RATIO = 1.30             # how much the median lit pixel must rise, before -> after
PASS_BRIGHT = 200             # every channel of the brightest lit pixel, after the change


def lin(c):
    c = c / 255
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def contrast(rgb, bg=BG):
    def lum(c):
        return 0.2126 * lin(c[0]) + 0.7152 * lin(c[1]) + 0.0722 * lin(c[2])
    a, b = lum(rgb), lum(bg)
    hi, lo = max(a, b), min(a, b)
    return (hi + 0.05) / (lo + 0.05)


def near(c, t, tol=10):
    return all(abs(c[i] - t[i]) <= tol for i in range(3))


def measure(path, left, right, rh):
    im = Image.open(path).convert("RGB")
    q = im.load()
    w, h = im.size
    if right is None:
        right = w - 240

    seps = []
    for y in range(120, h - 4):
        n = sum(1 for x in range(left, right) if near(q[x, y], LINE, 10))
        if n > (right - left) * 0.7:
            seps.append(y)

    for y in seps:
        top, bot = y - rh, y - 1
        reason = [q[x, yy] for yy in range(top, bot) for x in range(left + 80, right - 240)]
        if sum(1 for c in reason if near(c, ERROR_TEXT, 10)) <= 20:
            continue
        cell = [q[x, yy] for yy in range(top, bot) for x in range(left + 18, left + 72)]
        lit = sorted((c for c in cell if sum(c) > 150), key=sum)
        if not lit:
            return None
        p50 = lit[len(lit) // 2]
        mean = tuple(round(sum(c[i] for c in lit) / len(lit)) for i in range(3))
        p75 = lit[int(len(lit) * 0.75)]
        mx = lit[-1]
        solid = sum(1 for c in lit if sum(c) >= 0.90 * sum(mx))
        return {
            "file": path.split("/")[-1],
            "row_bottom": y,
            "lit": len(lit),
            "solid_pct": 100.0 * solid / len(lit),
            "brightest": mx,
            "p75": p75,
            "p50": p50,
            "mean": mean,
            "c_mean": contrast(mean),
            "c_bright": contrast(mx),
            "c_p75": contrast(p75),
            "c_p50": contrast(p50),
        }
    return None


def main() -> int:
    raw = sys.argv[1:]
    files, skip = [], False
    for a in raw:
        if skip:
            skip = False
            continue
        if a.startswith("--"):
            skip = True
            continue
        files.append(a)
    left, right, rh = 24, None, 29
    args = sys.argv[1:]
    for i, v in enumerate(args):
        if v == "--content-left":
            left = int(args[i + 1])
        elif v == "--content-right":
            right = int(args[i + 1])
        elif v == "--row-height":
            rh = int(args[i + 1])
    if not files:
        print(__doc__)
        return 2

    results = []
    for f in files[:2]:
        r = measure(f, left, right, rh)
        if r is None:
            print(f"{f}: no failed row found (looked for #F2A6A9 reason text)")
            return 1
        results.append(r)

    for r in results:
        print(f"{r['file']}  failed row bottom y={r['row_bottom']}")
        print(f"  lit {r['lit']}px  solid coverage {r['solid_pct']:.0f}%")
        print(f"  brightest {r['brightest']} {r['c_bright']:.2f}:1   p75 {r['p75']} {r['c_p75']:.2f}:1")
        print(f"  p50 {r['p50']} {r['c_p50']:.2f}:1   mean {r['mean']} {r['c_mean']:.2f}:1")

    if len(results) == 2:
        a, b = results
        print("\nbefore -> after")
        print(f"  brightest {a['brightest']} -> {b['brightest']}")
        print(f"  p50       {a['c_p50']:.2f}:1 -> {b['c_p50']:.2f}:1   ({(b['c_p50'] / a['c_p50'] - 1) * 100:+.0f}%)")
        print(f"  mean      {a['c_mean']:.2f}:1 -> {b['c_mean']:.2f}:1")
        print(f"  coverage  {a['solid_pct']:.0f}% -> {b['solid_pct']:.0f}%")
        ok_bright = all(ch >= PASS_BRIGHT for ch in b["brightest"])
        ratio = b["c_p50"] / a["c_p50"]
        ok_p50 = ratio >= PASS_RATIO
        print(f"\nPASS conditions: brightest >= {PASS_BRIGHT} on every channel [{ok_bright}], median lit pixel up >= {PASS_RATIO:.2f}x [ratio {ratio:.2f} -> {ok_p50}]")
        print("VERDICT:", "PASS" if (ok_bright and ok_p50) else "FAIL")
        if not (ok_bright and ok_p50):
            print("A FAIL here means the brush did not reach the glyph, or the glyph's coverage dropped:")
            print("check that the after still was captured with the tone applied and that nothing else moved.")
            # A check that prints FAIL and exits 0 is not a check: the job went green on a pair that did not
            # change at all, and the only reason anyone noticed is that the numbers were printed beside it.
            return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
