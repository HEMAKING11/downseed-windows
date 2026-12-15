# Downseed for Windows: visual style system v1

Applies to the WinUI 3 app from the next build. Replaces every size, gap, radius, icon size and accent use currently in `App.xaml` and `ShellView.xaml`.

Dark theme only in v1. Arabic RTL is the source of truth; English is a mirror of the same layout, never a second layout.

> **Revised 15 Dec 2026 for the premium direction.** Hema's instruction (a professional, premium UI with light, transparency, blur and motion) outranks v1 of this document. Sections 0.4, 3, 5 and 6 changed: light, glass, accent gradient, coloured halo and a wider motion set are now specified rather than banned. The skin is not invented here — it is the one he already approved in the QML build, translated to WinUI 3 in `downseed-visual-language.md` §8.7. Everything not changed by this revision still holds.

**How to read this:** every number here is exact and final. If a value is not in this document it does not exist, and nobody adds one without changing this document first. "About 12" is not a value in this system.

---

## 0. The five rules

1. **Restraint.** One accent, one primary action per screen, and elevation only where section 3 names it.
2. **One idea per screen.** The downloads screen is a queue. Nothing else lives on it.
3. **Rhythm.** Everything sits on a 4px grid, and the same distance means the same thing everywhere.
4. **Motion and light explain.** Motion that cannot be explained in one sentence does not ship, and data never animates. Light may decorate only where it marks state: the active navigation item, the primary action, and a running transfer.
5. **Typography carries hierarchy.** Six sizes, two weights, one color per role.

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
| Screen title | 20 / 28 | 20 / 26 | 600 | TextPrimary | The page name. One per screen. |
| Dialog title | 18 / 26 | 18 / 24 | 600 | TextPrimary | Quality dialog, message dialogs. Always one step below the screen title. |
| Row title | 14 / 22 | 13 / 18 | 600 | TextPrimary | A download's name, one line. Also the empty-state title. |
| Body / label | 13 / 22 | 13 / 18 | 400 | TextPrimary | Buttons, inputs, dialog options, settings values, nav labels. |
| Section label | 12 / 20 | 11 / 16 | 600 | TextSecondary | Sidebar groups, settings card headings. |
| Number | 12 / 18 | 12 / 16 | 400 | TextPrimary | Percent, size, speed, ETA. Right-aligned in its column. |
| Status | 12 / 20 | 11 / 16 | 400 | state color | "جار التحميل", "فشل التحميل". |
| Caption | 11 / 18 | 11 / 16 | 400 | TextMuted | Version, free space, folder path, helper text. |

Six sizes exist: 20, 18, 14, 13, 12, 11. There is no seventh.
The current build ships eight (24, 19, 18, 15, 14, 13, 12, 11) and three weights, which is why three different "titles" (18 on Downloads, 24 on Settings, 20 in the dialog) currently disagree about what a title is.

**Retired on purpose:** 24 (Settings title), 19 (wordmark text), 15 (empty state, nav glyphs).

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

## 8. Density: twenty rows on a 768-tall screen

**Target:** 20 rows fully visible at 1366x768 with the app's own chrome.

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

20 rows in 592px is a pitch of 29.6. So:

**Row height 28, separator 1, pitch 29. Twenty rows = 580px.** Twelve pixels to spare, which is the margin for a scrollbar that appears.

At 1024x700 the same stack gives a 524px viewport: **18 rows**, not 20. That is the documented answer for the smaller window, not a bug.

The current build cannot get there: rows are 80px cards with a 6px gap (pitch 86), so 6 rows fit and the seventh is cut at 76 of 80px. Two-line cards with a poster column are a phone feed, and 20 of them need 1,720px of height. The row has to become one line.

### Row anatomy (single line, 28px)

Logical order, right to left in Arabic:

| Cell | Width | Content | Type |
|---|---|---|---|
| State glyph | 16 | only for failed, paused, queued; nothing while downloading | icon 14 |
| Title | 1* | the download's name, one line, trimmed | 14/22 600 TextPrimary |
| Quality | 56 | "1080p", no chip fill, right-aligned | 12/18 400 TextSecondary |
| Size | 72 | "2.1 جيجا", right-aligned | Number |
| Bar | 140 | 3px, radius 2, centered vertically | accent fill on `#21252C` track |
| Percent | 44 | "62%", right-aligned | Number, TextPrimary |
| Speed | 72 | "12.0 ميجا/ث", right-aligned | Number, TextSecondary |
| ETA | 64 | "باقي 1:08", right-aligned | Number, TextMuted |
| Actions | 56 | one 32x32 icon button, revealed on hover and focus; everything else in the context menu | icon 14 |

Fixed columns total 520, gaps 8 x 12 = 96, so the title gets 474 of the 1090 content width at 1366.

**The poster is not in the list.** A queue is text. The poster belongs in the quality dialog and the details pane. Removing it also removes the current 40x56 hole that sits empty at the right end of five rows out of seven.

**States on the row:**

| State | What changes |
|---|---|
| Rest | title, quality, size; bar, percent, speed, ETA appear only while downloading |
| Hover | row fill `#15181E` at 90ms, the action button fades in at 150ms |
| Focus | 2px accent ring inset 2px around the row, radius 4 |
| Selected | 2px accent bar at the leading edge, fill `#15181E` |
| Failed | bar, percent, speed and ETA are empty; the reason is drawn across that 320px region in one line, `ErrorText`, trimmed, full sentence in a tooltip; a 2px `ErrorSoft` bar at the leading edge |
| Done | size and date only, no bar, no "100%", no duplicated status |
| Queued | empty track at 1px `#262B33`, percent `TextMuted` |

**Narrowing:** at 1024 to 1199 the sidebar drops to 200 and the content is 776. Drop in this order, and only this order:
1. ETA (64 + 12 gap)
2. Speed (72 + 12)
3. Quality folds into the title as a suffix: "… · 1080p"
4. The bar narrows to 96

After step 2 the title still holds 332px, which fits every title in the current seed data at 14px.

---

## 9. Screen composition

**Sidebar:** 228 wide (200 at 1024 to 1199), `SidebarBackground`, 1px `Line` on the leading edge, no shadow, 12px padding.
- Wordmark: the app mark at 20x20 plus "Downseed" at 14/22 600. **One wordmark.** The current build has two, one of them next to a 14px accent dot in the title bar that reads as a recording light.
- Nav: 32px items, 2px apart, icon 16 plus label 13/22, gap 8. Selected: 2px accent bar at the leading edge, label 600 TextPrimary, icon Filled. Unselected: TextSecondary.
- Footer: one caption line, 11/18 TextMuted: "v0.2.0 · مساحة فاضية 25.0 جيجا". Not two lines, not right at the window edge.

**Header:** screen title 20/28 600 at the content edge. Then 16. Then the command row. **No subtitle.** A sentence that explains the screen belongs in the empty state, where someone who has never used the app will actually read it.

**Command row:** 36 tall. Field 1* (radius 6, 1px `Line`, `Surface`, placeholder 13 TextMuted), with a 28x28 paste button *inside* the field at its end. 12. Primary button, 36 tall, min width 96. One accent on the row.

**List:** one surface. Separators, no cards, no gaps, no radius.

**Empty state:** centered in the list area, max width 320: title 14/22 600 TextSecondary, 8px, body 12/20 TextMuted, 16px, one quiet 36px button. Nothing else.

**Never on any screen:** a second accent, a second wordmark, a decorative dot in the title bar, a glyph floating in a gutter without a surface, a live summary inline with the title, two 12px lines of different meaning 3px apart.

---

## 10. The quality dialog

This is the app's one decision, so it gets the app's one accent and all of the information the decision needs.

- **Size:** 480 wide (400 minimum), height = content + 24 + 24. Radius 8. Surface `#14161B`, the same surface as every card, 1px `Line`. Scrim 60% black.
- **Title:** 18/26 600, the question: "اختار الجودة".
- **Item line:** 8px under the title, 13/22 TextSecondary, one line, trimmed: "فيلم Clayface 2026 مترجم".
- **Options:** 8px apart. Each is 44 tall, radius 6, hover `#191C22`, selected `#1E0F11` with a 2px accent bar at the leading edge.
  - Radio: 20px. Checked = accent fill, `#3A4049` stroke when unchecked. No blue, ever.
  - Quality: 56 wide, 13/22 600 TextPrimary.
  - Size: 88 wide, Number, right-aligned, so the decimal points line up.
  - Note: 1*, 11/18 TextMuted. One word, on the recommended option only: "الأفضل".
- **Recommendation:** the highest quality is preselected and marked. Never a silent default, never an unexplained first item.
- **Footer:** the destination path, 11/18 TextMuted, one line, trimmed, at the start of the footer. Buttons 32 tall, 8 apart: quiet "إلغاء", primary **"تحميل 1080p · 1.6 جيجا"** so the button names its own outcome.
- **No dead space.** If there are more than 6 options, the list scrolls at 6 rows; the dialog does not grow past the content.

Measured in the current dialog: 320 wide, 298 tall, a 20px title (larger than the 18px screen title it covers), a 14px subtitle, three 13px radio rows on a 36px pitch, two 30px buttons, 56px of empty space above them, and a surface that renders `#202227`, which is 12 units lighter than every card in the app. The size is WinUI's default minimum, not a decision.

---

## 11. How to check a build

Ten checks, all mechanical. A build that fails any of them is not done.

1. **Accent count:** at most one accent button and one accent progress family per screen, plus the selection marker. Count the pixels if you have to.
2. **Row pitch:** 29. Two rows at the same percent draw bars of the same length.
3. **Column edges:** every cell in a column shares one right edge, in every row, in every state, including rows with no poster and rows with no speed.
4. **Sizes:** only 20, 18, 14, 13, 12, 11. Search the XAML for `FontSize="` and fail on anything else.
5. **Spacing:** only 2, 4, 8, 12, 16, 24, 32. Search `Spacing=`, `Margin=`, `Padding=` and fail on anything else.
6. **Radii:** only 2, 4, 6, 8. Search `CornerRadius`.
7. **Density:** 20 rows visible at 1366x768, 18 at 1024x700.
8. **Color literals:** none outside `App.xaml`.
9. **No system blue:** check the checked radio, the focus rect and the indeterminate bar.
10. **Icons:** every glyph at 14, 16 or 20; every icon-only button at least 28x28 with a name and a tooltip.

---

## 12. What this system refuses

- Decoration that carries no information: a red chip that is red for every quality, a dot in the title bar, a gradient that is not the primary button, a poster that is empty on five rows out of seven.
- Two objects of the same weight saying different things: a 12px live summary and a 12px subtitle 3px apart; a 12px status and a 12px size in the same row.
- A modal that outranks the screen under it.
- Motion that cannot be explained in one sentence to the person watching it.
- Any number in this document replaced by a feeling.
