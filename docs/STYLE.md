# Downseed for Windows: visual style system v1

Applies to the WinUI 3 app from the next build. Replaces every size, gap, radius, icon size and accent use currently in `App.xaml` and `ShellView.xaml`.

Dark theme only in v1. Arabic RTL is the source of truth; English is a mirror of the same layout, never a second layout.

> **Revised again, 15 Dec 2026: the type scale moves.** Measured on the build, Noto Sans Arabic cannot draw ن against ي, or ح against ع, below 15px at 1:1 (rule D). Every size in §1 and every row height in §8 was rewritten for that floor: four sizes (24, 20, 17, 15), one-line rows at a 45px pitch, and twenty rows replaced by thirteen. Nothing else in this document changed. **(The row pitch and the row count are both superseded: the row is 58, a two-line row is 78, the queue shows 10 rows at 1366 and 9 at 1024, and the numbers live in `Downseed.Size.Row` and `Downseed.Size.Row.Line`, and UX-STANDARD LAY-7 and 23.1 own the arithmetic. This document states no live dimension; see UX-STANDARD SSOT-1.)**

> **Revised 15 Dec 2026 for the premium direction.** Hema's instruction (a professional, premium UI with light, transparency, blur and motion) outranks v1 of this document. Sections 0.4, 3, 5 and 6 changed: light, glass, accent gradient, coloured halo and a wider motion set are now specified rather than banned. The skin is not invented here — it is the one he already approved in the QML build, translated to WinUI 3 in `downseed-visual-language.md` §8.7. Everything not changed by this revision still holds.

**How to read this:** every number here is exact and final. If a value is not in this document it does not exist, and nobody adds one without changing this document first. "About 12" is not a value in this system.

---

## 0. The five rules

1. **Restraint.** One accent, one primary action per screen, and elevation only where section 3 names it.
2. **One idea per screen.** The downloads screen is a queue. Nothing else lives on it.
3. **Rhythm.** Everything sits on a 4px grid, and the same distance means the same thing everywhere.
4. **Motion and light explain.** Motion that cannot be explained in one sentence does not ship, and data never animates. Light may decorate only where it marks state: the active navigation item, the primary action, and a running transfer.
5. **Typography carries hierarchy.** Four sizes, two weights, one color per role, and nothing below 15px.

Every rule below is one of these five, made checkable.

---

## 1. Typography

**Family:** `Segoe UI Variable Text` for everything; `Segoe UI Variable Display` for the screen title only; `Segoe UI` as fallback. Arabic uses the same family. Do not bundle a second display face in v1.

**Weights:** 400 Regular and 600 SemiBold. That is all.
Banned: 300, 500, 700, 800, 900. SemiBold Arabic at 700 clogs the counters at 12 to 14px, which is where most of this UI lives.

**Line height is set explicitly on every TextBlock.** Never leave it auto: WinUI's default is font-metric dependent and Arabic needs more room than Latin.

**Numbers that change live** (percent, speed, ETA) are placed by their column, never by their string width. Each sits right-aligned in a fixed-width column (see section 8).

**Never:** letter spacing (CharacterSpacing 0 everywhere), italics, uppercase in English (Arabic has no equivalent, so it cannot be part of a shared system), wrapping inside a list row.

**Trimming:** a row title trims with CharacterEllipsis at one line. A failure reason trims at one line and carries the full sentence in a tooltip. A folder path trims at one line from the start.

### The scale

| Role | Arabic size / line | English size / line | Weight | Color | Used for |
|---|---|---|---|---|---|
| Hero | 24 / 32 | 24 / 30 | 600 | TextPrimary | The home hero title. One per app. |
| Screen title | 20 / 28 | 20 / 26 | 600 | TextPrimary | The page name, and the dialog title. One per screen. |
| Section header | 17 / 24 | 16 / 22 | 600 | TextPrimary | Card titles, group headings, settings card headings. |
| Row title | 17 / 24 | 16 / 22 | 600 | TextPrimary | A download's name, a nav label, a tab, a button label, the empty-state title. |
| Body | 17 / 24 | 16 / 22 | 400 | TextPrimary | Long body copy, dialog options, input text. |
| Number | 15 / 20 | 15 / 20 | 600 | TextPrimary | Percent, size, speed, ETA. Right-aligned in its column. |
| Status | 15 / 20 | 15 / 20 | 600 | state color | "جار التحميل", "فشل التحميل". |
| Caption | 15 / 20 | 15 / 20 | 600 | TextMuted | Version, free space, folder path, helper text. |
| Badge | 15 / 20 | 15 / 18 | 600 | TextSecondary | Quality chip, counts. |

Four sizes exist: 24, 20, 17, 15. There is no fifth, and nothing is smaller. The v1 scale (20, 18, 14, 13, 12, 11) and the build's eight sizes both die at rule D: at 11 to 14px this font cannot draw a two-pixel dot or a ح hook, so ن reads as ي and ح reads as ع. A size the alphabet cannot survive is not a size.

**Retired on purpose:** 18 (dialog title, folded into 17), 14 (row title), 13 (body), 12 (number, status), 11 (caption), and the build-only 24, 19, 15.

**Why so little Regular:** at 400 weight nothing below 16px survives the floor, and 16/400 sits one pixel from 17/600, so the two tiers would read as the same tier. Supporting text therefore takes 600 at 15px, and 400 survives only for long body copy at 17. Hierarchy comes from 24/20/17/15, then weight, then color.

---

## 2. Spacing

Base unit **4**. Allowed values, all of them: **2, 4, 8, 12, 16, 24, 32**.

2 exists for one job only: optical pairing inside a control (chip padding, icon next to a badge). If a design wants 6, 10, 14, 18, 20 or 28, the design is wrong, not the grid.

| Distance | Value |
|---|---|
| Window edge to content (all four sides) | 24 |
| Screen title to command row | 16 |
| Command row to list | 16 |
| List to bottom edge | 24 |
| Sidebar edge to nav | 12 |
| Between nav items | 2 |
| Between list rows | 0 (a 1px separator does the work) |
| Between row columns | 12 |
| Inside a card / panel | 16 |
| Label to its control | 8 |
| Inside a button, horizontal | 16 |
| Inside a chip, horizontal | 8 |
| Dialog edge to content | 24 |
| Dialog title to content | 16 |
| Between dialog options | 8 |
| Dialog content to buttons | 16 |

Current build uses 2, 3, 4, 6, 8, 10, 12, 14, 18, 20, 28 in one screen: eleven values where seven are allowed.

---

## 3. Elevation and borders

Five levels. A shadow exists to separate a surface from the one behind it, and every level names where it is allowed and where it is not.

**Level 0: page.** Nothing. No border, no shadow, no fill change. List rows, separators, chips, the list surface itself.

**Level 1: surface.** A 1px hairline `Line #22262E` on all four sides, plus a 1px inner top highlight `rgba(255,255,255,.07)` — the light source is above. Cards, the command field, settings cards. The sidebar gets the hairline on its leading edge only.

**Level 1.5: lift.** `0 22px 55px rgba(0,0,0,0.55)` — the site's own hover shadow. **One element at a time**, only under the pointer, only on a card outside a scrolling viewport at rest.

**Level 2: floating.** `0 8px 24px rgba(0,0,0,0.45)` plus a 1px hairline `#2A2F38`. Context menus, tooltips, flyouts.

**Level 2h: accent halo.** `0 5px 18px rgba(239,44,44,0.40)` — a **coloured** shadow, permitted in exactly one place: under the active sidebar item. It is the only coloured shadow in the app.

**Level 3: dialog.** `0 16px 48px rgba(0,0,0,0.50)` plus `0 4px 12px rgba(0,0,0,0.40)`. Dialogs only.

Rules:
- Two shadows stack only at Level 3. Everywhere else it is one.
- A shadow may appear on hover (Level 1.5) and under the active navigation item (Level 2h). **Never on a row inside a scrolling list at rest** — six shadows in a scroll cost 3 to 5ms a frame and the list drops frames.
- A glow is the accent halo and nothing else. No white glow, no glow on a button, no glow on a poster.
- A gradient border is permitted only as the 1px inner top highlight, and only on a surface at Level 1 or above.
- A hairline is 1px. A selected state is never a thicker border: that moves the layout by a pixel and makes the list twitch.
- Between list rows, use a 1px inset separator `#1A1E25` and no fill change, so the list reads as one surface rather than a stack of objects.

---

## 4. Corner radii

| Value | Use |
|---|---|
| 2 | progress track and fill |
| 4 | chips, poster thumbnails, checkboxes |
| 6 | inputs, buttons, nav items, icon buttons, dialog options |
| 8 | cards, panels, dialogs |
| 999 | never. This app has no pills. |

Banned: 3, 5, 7, 10. The current build uses 2, 3, 5, 6, 7, 8 and 10, which is why nothing looks like it belongs to the same family.

---

## 5. Color

The tokens are right. The roles are what changes.

| Token | Hex | Role |
|---|---|---|
| AppBackground | `#0B0C0F` | The window. Nothing else. |
| SidebarBackground | `#101216` | Sidebar only. |
| Surface | `#14161B` | Every card, panel, field and dialog. One surface color, everywhere, including inside dialogs. |
| SurfaceHover | `#191C22` | Hover on a row, a button, a nav item. |
| Line | `#22262E` | Level 1 hairlines. |
| Separator | `#1A1E25` | Between list rows. |
| TextPrimary | `#EDEEF1` | Titles, numbers, values. |
| TextSecondary | `#98A0AA` | Status, units, secondary values. |
| TextMuted | `#8A929C` | Captions, ETA, paths. |
| Accent | `#C93A3F` | See the five uses below. |
| AccentSoft | `#1E0F11` | Selected dialog option fill only. |
| ErrorSoft | `#1E1113` | A failed row's leading bar. |
| ErrorText | `#F2A6A9` | Failure reason and failure status (9.31:1 on Surface). |

### The accent: exactly six permitted uses

1. **The one primary button on a screen.** Vertical gradient `#DB1616` (top) → `#C80101` (bottom), 1px inner top rim `#EF2C2C`, white label. Measured: white on the top stop 5.07:1, on the bottom stop 6.07:1. The light end `#EF2C2C` never carries text — white on it is 4.14:1.
2. **The progress fill of an active download** (downloading or verifying). 3px, radius 2.
3. **The selection marker.** A 2px bar on the leading edge of the selected nav item, and the fill of a checked radio.
4. **The keyboard focus ring.** 2px, inset 2, radius = control radius + 2. Keyboard focus only. Never on a pointer click.
5. **The failed row's leading bar.** 2px, `ErrorSoft` behind it. The error *text* is `ErrorText`, never the accent.
6. **The halo under the active sidebar item.** `0 5px 18px rgba(239,44,44,.40)`, one per screen. Approved at .24; raised to .40 because .24 composites to 1.13:1 over `#0B0C0F` and reads as nothing, and .40 measures 1.60:1.

### Three rules that keep the accent legible on any wallpaper

**A. Accent is a fill, never an edge.** `#C80101` fills; every edge, bar, ring and icon is `AccentRim #EF2C2C`; accent text at 15px and up is `#FF6B6B`. This is not a preference — it is what the measurements allow, on the surfaces an edge actually lands on:

| Surface | `#C80101` as an edge | `#EF2C2C` as an edge | `#FF6B6B` as text |
|---|---|---|---|
| page `#0B0C0F` | 3.22 | 4.72 | 7.05 |
| Surface `#14161B` | **2.98 ✗** | 4.37 | 6.52 |
| open row `#17191F` | **2.90 ✗** | 4.24 | 6.33 |
| SurfaceHover `#191C22` | **2.81 ✗** | 4.12 | 6.15 |
| AccentSoft `#1E0F11` | 3.06 | 4.48 | 6.69 |
| ErrorSoft `#1E1113` | 3.02 | 4.43 | 6.61 |

A focus indicator or a state bar needs 3:1. `#C80101` clears it on three surfaces by 0.02 to 0.06 and fails on the three a row actually uses. The three that scrape past are not exceptions: the first hover or the first background change takes them under. Reversing the rule costs the white label its 6.07 (an `#EF2C2C` fill puts it at 4.14), so it is not reversible.

**B. The progress bar's 1.88:1 fill against its track is deliberate and must not be "fixed".** `#C80101` on the `#353A44` track measures 1.88:1. Raising that needs a lighter track, and a lighter track breaks the 1.59:1 the track needs against the row — the track would stop reading as a track. The two constraints cannot both hold, so they don't: the bar stays at 1.88 fill-against-track and 1.59 track-against-row, and **the percent text is what carries the meaning, so it is never optional** in any state that shows a bar. The failure mode here is a well-meaning audit that lightens the track to reach 3:1; it will make the row look broken and it must be refused with this paragraph.

**C. Materials.** **Mica is the frame**: the title bar and the 1px seam between the sidebar and the content, and nowhere else. **Acrylic is dialogs and flyouts only.** **No glass on any content surface** — page, panels, rows, cards and the sidebar are all opaque (`#0B0C0F`, `#14161B`, `#101216`). When Acrylic ships, the floor on it is: `#EDEEF1` (11.07:1 over the worst composite) or `#B0B7C0` (6.35:1) at **15px or larger**, no accent of any kind, no `#98A0AA`, nothing below 15px. Reason: over glass on a light wallpaper the accent measures 1.17 to 1.72:1 and secondary text 2.69, so the app's legibility would otherwise depend on someone's desktop picture. Opaque content makes every ratio in this document fixed.

**D. The Arabic floor is 15px, and 15px only holds at weight 600.** Measured on Noto Sans Arabic at 1:1, on the glyphs themselves: the dot above ن, the dot pair above ي, the hook of ح against the bare bowl of ع.

| Size | ن dot / gap at 400 | ن dot / gap at 600 | ي pair at 400 | Reads as |
|---|---|---|---|---|
| 11-13 | 1 / 1 | 2 / 0 | merged | ع, ى |
| 14-15 | 1 / 1 | 2 / 1 | merged | ى |
| 16 | 2 / 1 | 2 / 1 | merged | ن |
| 17 | 2 / 1 | 3 / 0 | merged | ن |
| 19-20 | 2 / 2 | 3 / 1 | two dots | ن / ي |
| 22 | 3 / 1 | 3 / 1 | two dots | ن / ي |

**The rule: 15px at weight 600, 16px at weight 400, and nothing below 15 at any weight.** The measured threshold at 600 is 14px (dot two pixels, gap one); the rule takes 15 so there is a pixel of margin, because the pair still merges at isolated sizes and 14 is where the body of ح and ع starts to close. Below 15px the dot is one pixel and the gap is one pixel, so ن and ي and ح and ع collapse into each other at every weight, at every size in that range; 15px is the first size where the dot reaches two pixels with a real gap, and only at 600. Above 15 the dot is two or three pixels but the pair still merges at isolated sizes (18 at 600, 20 at 400) because of pixel phase, so no size is certified for a word whose whole meaning hangs on one dot pair. That is what the 17px row title is: the size where the dot is two to three pixels at both weights.

**This is a 100%-scaling rule.** At 1.25x a 15px label renders at 18.75 physical pixels and at 1.5x at 22.5, where even a 400-weight dot is two to three pixels. Nothing in the scale changes with DPI, because the floor only binds at 100%, which is exactly the QA runner's 1024x768 configuration and why the app looks fine on a 125% laptop and falls apart in the frames.

**As built, measured on the frames:** nav label 17/600 (71px wide, 16px ink) passes; screen title 20 passes; row title 15/600 passes at the floor and not above it; row secondary and state 12/400 fails; settings row label 13/400 fails; card meta and chips 11 to 12 fail. The scale moves, not the rule.

### Banned outright

- **Accent on metadata.** Quality, size, speed, percent, status text, chips. The build currently paints seven quality chips `AccentSoft` with `AccentText` labels; the tint carries no information (720p, 1080p and 2160p are the same red) so it is decoration, and on a failed row it fights the red error text 12px below it.
- **A second accent button** in the same view.
- **Accent gradients anywhere except the primary button**, and **any glow except the nav halo**. No accent gradient on a card, a chip, a row, a poster overlay or a border.
- **Accent as hover or pressed state.** Hover is `SurfaceHover`. Pressed is `SurfaceHover` darkened 4%.
- **System blue, anywhere.** The checked radio's default ring, the focus rect, hyperlinks, the indeterminate ring. Set `RadioButtonOuterEllipseCheckedStroke`, `RadioButtonOuterEllipseCheckedFill`, `RadioButtonOuterEllipseStroke` and the focus visual explicitly. Measured in the current quality dialog: the checked radio draws a light blue outer ring around the red dot.
- **Error text in accent.** Use `ErrorText`.

### State colors

| State | Status text | Numbers | Row chrome |
|---|---|---|---|
| Downloading | TextSecondary | percent TextPrimary, speed TextSecondary, ETA TextMuted | progress fill accent |
| Queued | TextSecondary | percent TextMuted | empty track only |
| Paused | TextSecondary | percent TextSecondary | fill accent at 40% opacity |
| Verifying | TextSecondary | none | indeterminate sweep (see 6) |
| Failed | ErrorText | none | 2px error bar, no progress element |
| Done | TextSecondary | size only | no progress element, no bar, no "100%" |

---

## 6. Motion

**Durations:** 90ms (press), 120ms (hover), 150ms (reveal), 200ms (surface enter and exit), 250ms (list item enter), 300ms (page to detail). Nothing else. No 400.

**Curves:** enter `cubic-bezier(0.1, 0.9, 0.2, 1)`; exit `cubic-bezier(0.7, 0, 1, 0.5)`; move `cubic-bezier(0.2, 0, 0, 1)`.

| Animate | How | Duration |
|---|---|---|
| Hover on a row or button | opacity of a hover layer over `SurfaceHover`, never a color jump | 90 |
| Row actions reveal | opacity 0 to 1, plus 2px slide from the row edge | 150 |
| Dialog in | opacity 0 to 1, scale 0.98 to 1 | 200 |
| Dialog out | opacity to 0 | 150 |
| Nav selection marker | x and width of the 2px bar | 150 |
| Row insertion | opacity 0 to 1 only. The list does not push rows down | 150 |
| Tooltip | opacity | 150 |
| Card hover lift | translateY −2px, shadow to Level 1.5 | 120 |
| Press | scale 0.99 | 90 |
| List item enter | opacity 0 to 1 plus 8px rise, 40ms stagger, capped at 8 items | 250 |
| List to detail | connected animation on the poster, fade for the rest | 300 |
| Running transfer pulse | fill opacity 0.82 to 1.0, linear, forever | 1600 |

**The pulse is the only looping animation in the app, and it is bounded:** running rows only (at most the concurrency limit), off when the window is not focused, off when `AnimationsEnabled` is false.

**Never animate:** progress length (it follows received bytes, updates at most 10 per second, linear, no easing), any number, text color, the accent color, layout on window resize, scroll position, sidebar width, row height, the language switch.

**Looping:** one exception. The indeterminate bar is a 1.2s linear sweep confined to a 30% segment of the track. It must never paint the full width, which is exactly what the current verifying row does.

**Reduced motion:** when `UISettings.AnimationsEnabled` is false, every duration becomes 0 and the indeterminate sweep becomes a static 30% fill. This is not optional; it is a two-line check.

---

## 7. Icons

- **One family:** Segoe Fluent Icons (Windows 11). Never mixed with Segoe MDL2 or with an image glyph in the same list.
- **Sizes:** 14 (row actions), 16 (command row, nav, dialog), 20 (empty state, dialog leading icon). Banned: 13, 15, 18. They land off the pixel grid at 100% scaling and render soft, which is the single cheapest way to make an app look amateur.
- **Weight:** Regular (line) everywhere. Filled only for the selected nav item. Never two weights in one list.
- **Hit boxes:** 32x32 for row actions, 36x36 for the command row, 40x40 for nav items, 28x28 absolute minimum. A 26x32 box with a 13px glyph (current build) is a target you have to aim at.
- **Icon to label gap:** 8. Never 10, never 12.
- Every icon-only button has an accessible name and a tooltip.
- A destructive action (delete, cancel) is never the first icon in a cluster and never shares the cluster's color with benign actions.

---

## 8. Density: what actually fits at 1366x768

**Twenty rows is retired.** It was arithmetic for 14/12/11 text, and rule D says that text cannot be drawn. One legible Arabic line at 17/24 is a 24px line box; twenty rows in a 592px viewport is a 29.6px pitch, which leaves 5px for two paddings and a separator. There is no layout that does it. The row moves, and the count moves with it.

**The arithmetic at 768 tall:**

```
768  window client height
-32  title bar
-24  top padding
-28  screen title line (20/28)
-16  gap
-36  command row
-16  gap
-24  bottom padding
= 592  list viewport
```

| Row shape | Pitch | Rows at 592 |
|---|---|---|
| One line, 17/24 text, 10px above and below, 1px separator (retired) | ~~45~~ | ~~13~~ |
| Two lines, 17/24 + 15/20, 4px gap, 8px above and below, 1px separator (retired) | ~~57~~ | ~~10~~ |
| The row that ships, `Downseed.Size.Row`: 4 padding + 24 name + 20 numbers + 4 gap + 6 band (`Row.Bar`) | 58 | **10** |

**The queue ships the one-line row: ~~45px pitch, 13 rows~~ ~~53px pitch, 11 rows~~ 58px pitch, 10 rows** (superseded 18 Dec: the row is 4 + 24 + 20 + 4 + 6 once its title is 17/24 and the bar is the row's last band; `Downseed.Size.Row` is the value and `Row.Line` is the 20 that makes a two-line row 78, with UX-STANDARD LAY-7 and 23.1 owning the arithmetic). The queue is a table. Every fact a second line would carry already has a column, and paying 12px per row for a line that repeats the columns halves the visible queue. At 1024x700 the viewport is 524 and the same row gives **9** rows; the 11 that stood here was right for a 45px row and was never recomputed when the pitch moved, and 524 divided by 58 is 9, which is what SSOT-3 is for.

The current build cannot get there: rows are 80px cards with a 6px gap (pitch 86), so 6 rows fit and the seventh is cut at 76 of 80px. Two-line cards with a poster column are a phone feed, and 20 of them need 1,720px of height. The row has to become one line.

### Row anatomy (the live heights are `Downseed.Size.Row`, and two lines is that plus `Downseed.Size.Row.Line`)

**Revised 16 Dec 2026, twice, and the second time is a measurement.** First the row's height became a floor rather than a
height: it was a fixed 45 with the sentence allowed two lines inside an 18px band, so the instruction on a failed row -
the longest sentence a row ever carries, and the one that says what to do next - was the part that got cut.

Then the number itself was wrong. Measured on the still of 3d00bd4, where the harness prints the failed row's geometry:
a one-line row came out at ~~49~~ and the sentence block's own height read 20 per line, not the 18 the token claimed.
The font draws 20 at 15px. So the line box token is 20, the row was ~~49~~, and a two-line row was ~~69~~ - measured,
not predicted. **Superseded 18 Dec, twice: the title is 17/24 (UX-STANDARD TYP-9 and R2), and the bar moved to the
row's foot and took the 1px rule's place (UX-STANDARD LAY-11). `Downseed.Size.Row` is 58 and a two-line row is
`Downseed.Size.Row` plus `Downseed.Size.Row.Line`, 78; those two tokens are the only place the heights are written, and the measurement
below stands while the title size and the rule it was taken with do not.**

| Row | Height | Composed from |
|---|---|---|
| One line of sentence | ~~49~~ ~~53~~ 58 | 4 padding + 24 name + 20 numbers + 4 gap + 6 band, as `Downseed.Size.Row` |
| Two lines (a failure's instruction) | ~~69~~ ~~73~~ 78 | 4 padding + 24 name + 40 numbers + 4 gap + 6 band, as `Downseed.Size.Row` plus `Downseed.Size.Row.Line` |

The band is the row's last 6px and its bottom edge is the row's edge, so the item draws no 1px rule of its own: the
bar where there is one, a 1px line at the band's bottom where there is not (UX-STANDARD LAY-11).

Nothing grows past two lines. The gate (`tools/style-check.py`, check 2) composes the floor from the tokens themselves -
label line, gap, band and the row's vertical padding, with no rule - and refuses both a fixed height and a token
changed without the floor following it.

Logical order, right to left in Arabic:

| Cell | Width | Content | Type |
|---|---|---|---|
| State glyph | 18 | only for failed, paused, queued; nothing while downloading | icon 16 |
| Title | 1* | the download's name, one line, trimmed | 17/24 600 TextPrimary |
| Quality | 64 | "1080p", no chip fill, right-aligned | 15/20 600 TextSecondary |
| Size | 88 | "2.1 جيجا", right-aligned | 15/20 600 TextPrimary |
| Bar | ~~140~~ 1* (min 36) | 6px, radius ~~3~~ 2, the row's last band, its bottom edge is the row's edge | `Accent` fill on the `TrackFill` track |
| Percent | 52 | "62%", right-aligned | 15/20 600 TextPrimary |
| Speed | 88 | "12.0 ميجا/ث", right-aligned | 15/20 600 TextSecondary |
| ETA | 76 | "باقي 1:08", right-aligned | 15/20 600 TextMuted |
| Actions | 56 | one 32x32 icon button, revealed on hover and focus; everything else in the context menu | icon 16 |

Fixed columns total 582, gaps 8 x 12 = 96, so the title gets 412 of the 1090 content width at 1366.

**Measured on the build, not on the tokens:** the bar renders 6px tall, not the 3px v1 asked for, and it is right. A 1.88:1 fill-against-track has no height to spare, and a 6px bar on a row of `Downseed.Size.Row` still reads as a rule rather than a block. Keep 6.

**The poster is not in the list.** A queue is text. The poster belongs in the quality dialog and the details pane. Removing it also removes the current 40x56 hole that sits empty at the right end of five rows out of seven.

**States on the row:**

| State | What changes |
|---|---|
| Rest | title, quality, size; bar, percent, speed, ETA appear only while downloading |
| Hover | row fill `SurfaceHover` at 90ms, the action button fades in at 150ms |
| Focus | 2px `AccentRim` ring on the row's own bounds, radius 4, one ring for the whole row and never on an inner element. Measured on the build: `#EF2C2C` on the row `#0B0C0F` = 4.72:1, where `#C80101` gave 2.98 and failed. |
| Selected | 2px accent bar at the leading edge, fill `SurfaceHover` |
| Failed | bar, percent, speed and ETA are empty; the reason is drawn across that 320px region in one line, `ErrorText`, trimmed, full sentence in a tooltip; a 2px `ErrorSoft` bar at the leading edge |
| Done | size and date only, no bar, no "100%", no duplicated status; the 1px line at the band's bottom is the row's edge (LAY-11) |
| Queued | empty track at 6px `TrackFill` (1.71:1 against the row), percent `TextMuted`; no 1px line under the track (LAY-11) |

**Narrowing:** at 1024 to 1199 ~~the sidebar drops to 200 and the content is 776~~ the sidebar stays 220 and the content is 756 (UX-STANDARD LAY-8). Drop in this order, and only this order:
1. ETA (64 + 12 gap)
2. Speed (72 + 12)
3. Quality folds into the title as a suffix: "… · 1080p"
4. The bar narrows to 96

After step 2 the title still holds 332px, which is 24 characters of Noto Sans Arabic at 17px: enough for every title in the seed data, and the title trims with CharacterEllipsis at one line when it is not.

---

## 9. Screen composition

**Sidebar:** ~~228 wide (200 at 1024 to 1199)~~ **220 wide at every window size, with no icon-only mode** (superseded 18 Dec: UX-STANDARD LAY-8 and R3), `SidebarBackground`, 1px `Line` on the leading edge, no shadow, 12px padding.
- Wordmark: the app mark at 20x20 plus "Downseed" at 17/24 600. **One wordmark.** The current build has two, one of them next to a 14px accent dot in the title bar that reads as a recording light.
- Nav: 32px items, 2px apart, icon 18 plus label 17/24, gap 8. Selected: 2px accent bar at the leading edge, label 600 TextPrimary, icon Filled. Unselected: TextSecondary.
- Footer: one caption line, 11/18 TextMuted: "v0.2.0 · مساحة فاضية 25.0 جيجا". Not two lines, not right at the window edge.

**Header:** screen title 20/28 600 at the content edge. Then 16. Then the command row. **No subtitle.** A sentence that explains the screen belongs in the empty state, where someone who has never used the app will actually read it.

**Command row:** 36 tall. Field 1* (radius 6, 1px `Line`, `Surface`, placeholder 13 TextMuted), with a 28x28 paste button *inside* the field at its end. 12. Primary button, 36 tall, min width 96. One accent on the row.

**List:** one surface. Separators, no cards, no gaps, no radius.

**Empty state:** centered in the list area, max width 320: title 17/24 600 TextSecondary, 8px, body 15/20 TextMuted, 16px, one quiet 36px button. Nothing else.

**Never on any screen:** a second accent, a second wordmark, a decorative dot in the title bar, a glyph floating in a gutter without a surface, a live summary inline with the title, two 12px lines of different meaning 3px apart.

---

## 10. The quality dialog

This is the app's one decision, so it gets the app's one accent and all of the information the decision needs.

- **Size:** 480 wide (400 minimum), height = content + 24 + 24. Radius 8. Surface `#14161B`, the same surface as every card, 1px `Line`. Scrim 60% black.
- **Title:** 18/26 600, the question: "اختار الجودة".
- **Item line:** 8px under the title, 15/20 600 TextSecondary, one line, trimmed: "فيلم Clayface 2026 مترجم".
- **Options:** 8px apart. Each is 44 tall, radius 6, hover `#191C22`, selected `#1E0F11` with a 2px accent bar at the leading edge.
  - Radio: 20px. Checked = accent fill, `#3A4049` stroke when unchecked. No blue, ever.
  - Quality: 64 wide, 15/20 600 TextPrimary.
  - Size: 88 wide, Number, right-aligned, so the decimal points line up.
  - Note: 1*, 11/18 TextMuted. One word, on the recommended option only: "الأفضل".
- **Recommendation:** the highest quality is preselected and marked. Never a silent default, never an unexplained first item.
- **Footer:** the destination path, 11/18 TextMuted, one line, trimmed, at the start of the footer. Buttons 32 tall, 8 apart: quiet "إلغاء", primary **"تحميل 1080p · 1.6 جيجا"** so the button names its own outcome.
- **No dead space.** If there are more than 6 options, the list scrolls at 6 rows; the dialog does not grow past the content.

Measured in the current dialog: 320 wide, 298 tall, a 20px title (larger than the 18px screen title it covers), a 14px subtitle, three 13px radio rows on a 36px pitch, two 30px buttons, 56px of empty space above them, and a surface that renders `#202227`, which is 12 units lighter than every card in the app. The size is WinUI's default minimum, not a decision.

---

## 11. How to check a build

This section used to prescribe a retired scale - sizes 20/18/14/13/12/11, a row pitch of 29, radii up to 6 - and
contradicted sections 1 and 8 of this same file. It is gone rather than kept in step, because two scales in one
document is how the wrong one gets built.

The rule that replaced it is `docs/UX-STANDARD.md` section 22, and the gates point there:

| Check | Gate |
|---|---|
| Sizes 24/20/17/15 only, two weights, line heights | `tools/style-check.py` |
| Spacing, radii, colour literals | `tools/style-check.py` |
| Copy: forbidden words, units, glued text, long words | `tools/copy-check.py` |
| Reason templates carry their values | `tools/placeholder-check.py` |
| Every resource a XAML file asks for exists | `tools/resource-check.py` |
| Bindings resolve | `tools/bind-check.py` |
| Names, live regions, label associations | `tools/a11y-check.py` |
| The window's own C# compiles against the WinUI surface | `tools/api-check.sh` |
| A framework control names its own template brushes, and no switch carries the framework's words | `tools/control-accent-check.py` |

All of them, in one command: `sh tools/gates.sh`.

---

## 12. What this system refuses

- Decoration that carries no information: a red chip that is red for every quality, a dot in the title bar, a gradient that is not the primary button, a poster that is empty on five rows out of seven.
- Two objects of the same weight saying different things: a 12px live summary and a 12px subtitle 3px apart; a 12px status and a 12px size in the same row.
- A modal that outranks the screen under it.
- Motion that cannot be explained in one sentence to the person watching it.
- Any number in this document replaced by a feeling.

---

## 13. A framework control's colours belong on the control

A WinUI control template resolves its own brushes inside itself. A value declared in `App.xaml`'s theme dictionaries
does not reach that lookup, and the control then paints with the system accent while every gate here stays green,
because the key exists and nothing asks where it was declared. Measured twice in one day: the text field's underline,
and then the toggle switch, whose fill was the system's accent and whose knob the framework's on-accent colour on the
a0c1116 still.

So the rule is a location, not a value:

- **A key a control template uses is named in that control's own `Resources`**, in XAML, or through the factory that
  creates the control in code. `tools/control-accent-check.py` refuses both shapes of the mistake: a template key
  declared at application level, and a checkbox or radio button built with `new` instead of its factory.
- **The switch carries no `OnContent` or `OffContent`.** The framework's words are English in an Arabic screen, and a
  switch in a row already means on or off. Its name for a screen reader comes from the catalogue.
- **A framework control's built-in strings are in the machine's language, not the app's.** The number field's two
  buttons are named from the catalogue for that reason; anything else the framework names itself needs the same
  treatment the first time it appears on a screen.

The same rule covers the focus ring and the text field's underline, which is where it was learned first.
