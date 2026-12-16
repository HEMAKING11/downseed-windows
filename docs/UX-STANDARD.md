# Downseed UX standard v1

Written 16 Dec 2026 against head `b4dbd3d`. This is the document every critic, every reviewer and every
implementer measures the Windows app against. It does not replace `docs/STYLE.md` (the visual system) or
`docs/search-and-settings-spec.md` (search states and settings behaviour). It folds them in, adds the rules
they leave unstated, and records where the three disagree in section 21.

A rule in this document is checkable by someone who did not write it. If a rule cannot be checked, it is
not a rule and it is not in this document.

---

## 0. The one rule

**Every clause carries a number, a way to measure it, and a pass mark.** A finding without a measurement is
an opinion and is not accepted in a review. "Feels cramped", "looks unprofessional", "too small" are not
findings. "Body text is 14px, the floor is 15px, `SearchScreenView.cs:31`" is a finding.

**A frame from the screenshot harness is evidence of the harness, not of the app.** The harness calls
functions the app may not call in the same order, at sizes the app may not open at. A layout claim is proven
on a frame from the launched window at a shipping size (1366x768 and 1024x700), in Arabic and in English.
`ShellView.xaml.cs` carries two layout functions that disagree today (`ApplyLayoutTo` at 3731 and
`ApplyRowLayout` at 3753); the harness called the second before every still, so the stills showed the layout
the app does not have. This rule exists because of that.

---

## 1. What this standard is built on

The rules are not taste. Each family below implements a named principle. When a rule and a principle
disagree in a review, the principle wins and the rule gets amended here.

| Principle | Source | What it decides in this app |
|---|---|---|
| Visibility of system status | Nielsen 1 | Feedback, progress, loading, the current location |
| Match to the real world | Nielsen 2 | Copy: the words a person uses, not the engine's words |
| User control and freedom | Nielsen 3 | Undo, Esc, cancel, back, no trap |
| Consistency and standards | Nielsen 4 | One card, one row, one button family, platform convention |
| Error prevention | Nielsen 5 | Validate before the network, mark the default, ask before destroying |
| Recognition over recall | Nielsen 6 | The current location, named controls, visible shortcuts, helper lines |
| Flexibility and efficiency | Nielsen 7 | Keyboard path for every pointer path, roving tab stops |
| Aesthetic and minimalist design | Nielsen 8 | One accent, one primary action, nothing decorative that carries no fact |
| Help users recover from errors | Nielsen 9 | Every failure names the cause and offers one press |
| Help and documentation | Nielsen 10 | Empty states teach, the shortcut list exists |
| Proximity, similarity, common region, continuity | Gestalt | Spacing rhythm, grouping by surface, column alignment |
| Contrast: 1.4.3 text, 1.4.11 non-text | WCAG 2.2 AA | Colour rules, focus ring, state markers |
| Reflow and no loss at 200% / small window | WCAG 2.2 AA 1.4.10 | Layout at 900x480 and 1024x700 |
| Pause, stop, hide | WCAG 2.2 AA 2.2.2 | The hero's auto advance |
| Target size: 24x24 minimum | WCAG 2.2 AA 2.5.8 | Every pressable control |
| Focus visible, focus order | WCAG 2.2 AA 2.4.3, 2.4.7 | Focus ring, tab order |
| Keyboard operable | WCAG 2.2 AA 2.1.1 | Every action |
| Error identification and suggestion | WCAG 2.2 AA 3.3.1, 3.3.3 | Field and scan failures |
| Fitts's law | Fitts 1954 | Targets in bars, at edges, in lists |
| Choice count | Hick 1952 | Navigation depth and item counts |
| Progressive disclosure | Nielsen, Cooper | What appears now and what waits |
| Response times 0.1s / 1s / 10s | Nielsen, Card et al. | Feedback thresholds and launch budget |

---

## 2. How a claim is measured

| ID | Rule | Pass mark |
|---|---|---|
| MS-1 | A layout claim names a frame from the launched app, the window size, and the language. | Frame exists, is attached, and its window size is recorded. |
| MS-2 | A source claim names the file and the line, and the number is arithmetic from that source (a token, a constant, a literal). | File:line and the number. |
| MS-3 | A contrast claim names both colours and computes WCAG relative luminance. No eyeballing. | Ratio to two decimals. |
| MS-4 | A claim about behaviour names the code path, not the screen: which function runs, and when. | Function name and line. |
| MS-5 | Every screen is checked in Arabic and English. | Both. |
| MS-6 | Every screen is checked at 1366x768 and at 1024x700 (the smallest window the app allows is 900 wide, `MinClientWidth`, ShellView.xaml.cs:4794). | Both. |

---

## 3. Layout and rhythm (LAY)

The base unit is 4. Allowed distances, all of them: **2, 4, 8, 12, 16, 24, 32**. 2 exists only for optical
pairing inside a control.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| LAY-1 | Every spacing value is on the grid. | Value ∈ {2,4,8,12,16,24,32} | Grep `Margin=`, `Padding=`, `Spacing=`, `RowSpacing=`, `ColumnSpacing=`, and the code equivalents. Any other number fails. |
| LAY-2 | Every page starts its content at the same edge. | 24 from the window edge on the content side, at every size | Frame. Settings at 32 and Search at 8 both fail against the other pages at 24. |
| LAY-3 | In a table, every cell of a column shares one edge in every state, including empty, failed and done. | 0px deviation | Frame, all states. A column that vanishes at a width is a failure of this rule, not a feature. |
| LAY-4 | The scroll extent ends at a real element, not at a spacer. | No spacer taller than 32 | Source and frame. A 300px bottom margin is a broken extent, not padding. |
| LAY-5 | One alignment model per page, and it is leading. A page may cap its measure (settings 720) but the cap starts at the leading edge; a centered column is not an alignment model, it is a second one. | One model, leading | Frame. |
| LAY-6 | Nothing overlaps and nothing clips at 900 wide in either language. | 0 overlaps, 0 clipped glyphs | Frame at 900x480, 1024x700, 1366x768. |
| LAY-7 | Row heights are tokens: queue row 51, queue row carrying a one-line sentence 51 and a two-line sentence 69, settings row 52 with a helper line and 48 without. | Exact | Source. See sections 23.1 and 23.5 for the arithmetic. |
| LAY-8 | The sidebar has one width, 220, at every window size, and no icon-only mode. Content width is therefore monotonic in window width. | 220 at every size | Source, plus section 23.2 for what the row does with the width it has. |
| LAY-9 | The documented drop order is the only drop order. | Columns leave in the named sequence | Source and frame. |
| LAY-10 | No element is positioned by a magic number. | Every offset is a token or arithmetic from one | Source. |

---

## 4. Typography (TYP)

The app ships four sizes: **24, 20, 17, 15**. Nothing else, in XAML or in code. The reason is measured, not
chosen: Noto Sans Arabic cannot draw the dot above ن apart from the dot pair above ي below 15px at weight
600, so 11 to 14px is not a smaller version of the app, it is a different and unreadable one (STYLE.md
section 5 D).

| ID | Rule | Threshold | Check |
|---|---|---|---|
| TYP-1 | Four sizes only. | FontSize ∈ {15,17,20,24} | Grep every `FontSize`. Any 14 or 16 fails. |
| TYP-2 | Nothing below 15px at any weight; 400 weight is never below 16px. | 15 at 600, 16 at 400 | Source. |
| TYP-3 | Two weights: 400 and 600. | No 700, no 300 | Grep `Bold`, `Light`, `FontWeights`. |
| TYP-4 | Every text element sets its line height, and the line height is at least 1.15x its size for Arabic. | ≥18 at 15, ≥20 at 17, ≥28 at 20, ≥32 at 24 | Source. A 16px line on 16px text is a failure. |
| TYP-5 | One family for Arabic, set once. A control that overrides `FontFamily` with a system face fails. | 0 overrides | Grep `FontFamily`. |
| TYP-6 | A number and its unit never split across lines, and live numbers sit right-aligned in a fixed column. | Column edge shared; no wrap | Frame and source. |
| TYP-7 | Truncation is one line with an ellipsis and the full text in a tooltip. A sentence that is an instruction wraps and is never cut mid-word. | Named per element | Frame. |
| TYP-8 | No letter spacing, no italics, no uppercase in English. | 0 | Source. |
| TYP-9 | The queue row's title is 17/24 at 600 on its own line, with the numbers on the second line. | Exact | Source and frame. Ruling 2, 16 Dec. |

---

## 5. Colour and contrast (COL)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| COL-1 | Body text contrast. | ≥ 4.5:1 | Formula, both colours named. |
| COL-2 | Large text (24px, or 20px at 600) contrast. | ≥ 3:1 | Formula. |
| COL-3 | Non-text contrast for anything that carries state or boundary: focus ring, selection marker, control edge, state bar. | ≥ 3:1 against both adjacent colours | Formula. `#C80101` measures 2.98:1 on Surface `#14161B`, 2.81:1 on hover `#191C22`, so accent edges use `#EF2C2C` (4.37:1). |
| COL-4 | One accent per screen: one filled primary action, one progress family, one selection marker. | Count = 1 each | Frame. |
| COL-5 | The accent is a fill, never an edge below 24px and never text below 15px. | Named uses only | Source. |
| COL-6 | Three text roles are three distinct values: primary `#EDEEF1`, secondary `#98A0AA`, muted `#8A929C`. | 3 distinct values, each ≥ 4.5:1 on Surface | Source and formula. Muted measures 5.75:1 on Surface and 6.21:1 on the page. The build sets muted and secondary to the same `#98A0AA` (`App.xaml:186-187`), so the third tier does not exist yet. |
| COL-7 | No colour carries meaning alone. State is a word and a colour; progress is a percent and a bar. | Every state has words | Frame and tree. |
| COL-8 | No colour literal outside `App.xaml`. | 0 literals | Grep `Color.FromArgb`, `#` in the app files. |
| COL-9 | A separator may be quieter than 3:1 only when it is not the only thing carrying a boundary. | Justified in writing | The 1px `#1A1E25` separator measures 1.17:1 on the page; it is allowed because row grouping is also carried by alignment, not because it is a component. |

---

## 6. Targets and pointer (TGT)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| TGT-1 | Absolute minimum target. | 24x24 (WCAG 2.5.8) | Source and frame. Nothing ships below this. |
| TGT-2 | A control inside a list row, a chip strip or a command bar. | 32x32 | Source. |
| TGT-3 | A navigation item and anything on the window edge. | 40x40, full width for the nav | Source. |
| TGT-4 | Space between adjacent targets. | ≥ 8px | Frame. |
| TGT-5 | Fitts: a control that is pressed often sits at an edge or a corner, and nothing it needs sits more than 24px away from its own centre. | Named per screen | Frame. |
| TGT-6 | Every icon-only control has an accessible name and a tooltip, and the tooltip names its shortcut when it has one. | 100% | Source and tree. |
| TGT-7 | No hover-only action: anything the pointer can reach is also in the context menu and in the keyboard path. | 100% | Source. |
| TGT-8 | A destructive control is never first in a cluster and never shares the cluster's colour. | Named | Frame. |

---

## 7. Navigation and information architecture (NAV)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| NAV-1 | One destination, one name, one place. A word that appears in two navigations leads to the same page from both. | 0 duplicates with different targets | Source and frame. A "Home" tab inside Films is a second name for the sidebar's Home. |
| NAV-2 | The current location is always visible and always matches what is on the screen. | Exactly one marked item, and it names the page | Frame. |
| NAV-3 | A page load never retargets a different destination. Only navigation sets the destination. | 0 | Source. |
| NAV-4 | Seven or fewer top level items, and no sub-level repeats a top level name. | ≤ 7, 0 repeats | Frame. |
| NAV-5 | Back exists on every pushed page, and does the same thing as Alt+Left. | 100% | Source and frame. |
| NAV-6 | A state reachable from two entry points shows the same content and the same title from both. | Identical | Frame. |
| NAV-7 | No dead end: every screen offers at least one way forward that is not the sidebar. | ≥ 1 | Frame. |

---

## 8. States (STA)

Every surface has five states. A screen that has not been designed in all five is not finished.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| STA-1 | Five states exist: loading, empty, no results, failed, ready. | 5 of 5 | Frame per screen. |
| STA-2 | Loading appears within 300ms and shows the shape of what is coming. | ≤ 300ms, shape matches the final layout | Frame and log. |
| STA-3 | An empty state is a title, one sentence and one press. Every screen with an empty state has all three, including the library. | 3 parts | Frame. |
| STA-4 | A failure says what happened, what still works, and offers one press that retries. | 3 parts | Frame. |
| STA-5 | "Nothing found" is not a failure and is never dressed as one. | Different words, no error colour | Frame. |
| STA-6 | Old content is either visibly stale (dimmed and unpressable) or gone. It never looks current while a new answer is coming. | One of the two, and the code agrees with the words | Frame and source. |
| STA-7 | A skeleton lands where the content will land, in both languages. | 0px jump | Frame, both languages. |

---

## 9. Feedback and latency (FBK)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| FBK-1 | Every press answers within 100ms; work over 1s shows progress; work over 10s shows a way out. | 100ms / 1s / 10s | Frame and log. |
| FBK-2 | Every status change a sighted person sees is announced once: a polite live region on the one element that changes, and the element is visible when it changes. | 1 announcement per change | Tree dump with a UIA client. |
| FBK-3 | A counter is not announced every tick. A live region that updates once a second is a region that talks over everything else. | Announce at start, at a change of stage, and at the end | Tree dump. |
| FBK-4 | Progress is shown as a percent and a bar. The bar is never the only reading. | Both | Frame. |
| FBK-5 | A refusal is not silent. A press that cannot act says why, in the row or beside the control. | 100% | Source. |
| FBK-6 | The app never claims success it has not verified. | 0 claims | Source and copy. |

---

## 10. Forms and input (FRM)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| FRM-1 | A field says what it wants before the first press, not after a failure. | Visible label or placeholder | Frame. |
| FRM-2 | Bad input is rejected before the network is touched. | 0 round trips for a local error | Source. |
| FRM-3 | A destructive press asks, or is undoable. | One of the two, proven | Source and frame. |
| FRM-4 | A default is never silent: the chosen option is marked and named in one word. When a control's label names where a press will take you (a language switch, a view toggle), the current state is named in the helper line, because the label has already spent its words on the destination. | Marked + named | Frame. |
| FRM-5 | The field remembers what the person typed and never loses it on a failure. | History survives a failed scan | Source. |
| FRM-6 | A setting that changes behaviour says what it does in one line under its label. | 1 helper line per non-obvious setting | Frame. |

---

## 11. Keyboard and focus (KBD)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| KBD-1 | Every action is reachable by keyboard, in an order that follows the visual order. | 100% | Walk with Tab only. |
| KBD-2 | Focus is always visible: a 2px ring at ≥ 3:1 on the element's own background. | Every focused element | Frame. |
| KBD-3 | Esc leaves the current surface from anywhere on it, not only from a text field. | Works with focus anywhere on the screen | Keyboard walk. |
| KBD-4 | One entry point per shortcut. A second handler for the same key is a defect. | 1 | Source. |
| KBD-5 | A row of many items is one tab stop with arrow keys inside it. | 1 stop per row | Keyboard walk. |
| KBD-6 | Shortcuts are discoverable: a key list exists in the app, and every tooltip that has a key names it. | List exists, 100% of tooltips | Frame and source. |
| KBD-7 | Nothing that holds the keyboard is disabled by a state change, unless focus moves somewhere deliberate. | 0 focus losses | Keyboard walk. |

---

## 12. Semantics and screen readers (SEM)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| SEM-1 | Every control's accessible name is its visible words. | 100% | Tree dump. |
| SEM-2 | Every list and table has a name, and every row's name starts with the row's own title. | 100% | Tree dump. |
| SEM-3 | No type name, class name or empty name in the tree. | 0 | Tree dump. |
| SEM-4 | Decoration is Raw; data is not. A picture that carries no fact is not in the tree. | 100% | Tree dump. |
| SEM-5 | Every state change a sighted person sees is available to a reader, by live region or by a property change event. | 100% | Tree dump. |

---

## 13. RTL and bidi (RTL)

The app is Arabic first. English is the mirror of the same layout, never a second layout.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| RTL-1 | Direction follows the language, never hardcoded. A control that sets `FlowDirection="RightToLeft"` fails in English. | 0 hardcoded directions | Grep `FlowDirection`. |
| RTL-2 | A grid mirrors through the layout engine. If a column is computed by arithmetic on the index, the arithmetic is conditional on the language and is tested in both. | 0 unconditional arithmetic | Source, both languages. |
| RTL-3 | A skeleton or placeholder lands where the content will land. | 0px jump between skeleton and first result | Frame, both languages. |
| RTL-4 | Numbers, units, times, paths and file names are pinned left to right inside RTL text. | 100% | Frame. |
| RTL-5 | A title's paragraph direction comes from its first strong character, and the runs inside it keep their own order. | Named function, both cases tested | Source and frame. |
| RTL-6 | Directional icons mirror (chevron, back). Meaning icons do not (play, download, folder). | 100% | Frame. |
| RTL-7 | The title bar, the window controls and the taskbar progress never mirror. | 100% | Frame. |
| RTL-8 | Arabic-Indic digits are used consistently, and a number is never reordered against its unit. | 100% | Frame. |

---

## 14. Copy (CPY)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| CPY-1 | One sentence per state, in the words a person would use. | 1 | Copy review. |
| CPY-2 | No template appends a unit to a placeholder that already carries one. | 0 | Grep every `{0}s` and every placeholder that receives a formatted quantity. |
| CPY-3 | No word is said twice by composition ("بعد" + "بعد ١٧ ثانية"). | 0 | Grep every template that embeds a phrase that begins with the same word. |
| CPY-4 | No "…" in text that carries information. | 0 | Grep the catalogue. |
| CPY-5 | Numbers use the catalogue's Arabic forms (dual, singular from eleven). | 100% | Copy review. |
| CPY-6 | A button names its outcome, not its mechanism. | 100% | Frame. |
| CPY-7 | The same fact is worded the same way on every screen. | 0 variants | Grep the catalogue for one fact. |
| CPY-8 | No raw engine word, reason code, HTTP status or exception name reaches the screen. | 0 | Source. |

---

## 15. Motion (MOT)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| MOT-1 | Durations from the set 90, 120, 150, 200, 250, 300ms. | 0 outside the set | Source. |
| MOT-2 | Every animation has a static equivalent under reduced motion. | 100% | Source, `Motion.Enabled`. |
| MOT-3 | Nothing auto-advances for more than 5s without a pause control that a keyboard and a reader can reach (WCAG 2.2.2). | A real pause control exists | Frame and tree. |
| MOT-4 | Motion never moves what the person is reading: no layout shift on hover, no list push on insert. | 0px shift | Frame. |
| MOT-5 | One looping animation in the app, and it is the running transfer. | 1 | Frame. |

---

## 16. Dialogs (DLG)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| DLG-1 | A dialog is one question with one primary answer, and the primary names the outcome. | Named outcome | Frame. |
| DLG-2 | Option numbers align: a size is right-aligned in a column of its own, in every row. | Shared right edge | Frame. |
| DLG-3 | The default is marked and explained in one word. | Marked + 1 word | Frame. |
| DLG-4 | Esc closes, and the second answer is a quiet close. | Both | Keyboard walk. |
| DLG-5 | The dialog never grows past its content and scrolls at six options. The quality dialog is 480 wide (400 minimum) with 44px options, the quality at 64 and the size at 88 right-aligned. | Exact | Frame and source. |
| DLG-6 | A dialog never outranks the screen under it: same surface colour, same type scale, one level of elevation. | Named tokens | Frame. |

---

## 17. Performance as UX (PRF)

A slow app is a UX defect, not an engineering one. These are the budgets a person feels.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| PRF-1 | Cold open to a useful first screen. | ≤ 2.0s on the CI runner, measured from process start to the first painted content | Log line and frame. |
| PRF-2 | A screen change paints within 300ms of the press. | ≤ 300ms | Log. |
| PRF-3 | The window is never blank and never white. | First frame shows the app surface | Frame. |
| PRF-4 | A list of 100 cards scrolls without a dropped frame at 1366x768. | Measured, not asserted | Harness measurement plus a launched-app frame. |
| PRF-5 | No work on the UI thread over 16ms per frame. | ≤ 16ms | Measurement. |
| PRF-6 | A picture is decoded at the size it is drawn and stored in a format that does not cost what it does not need. | Decode ≤ draw size, cache in a lossy format for opaque art | Source and log. |

---

## 18. Consistency (CON)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| CON-1 | One card, one row, one button family, one dialog. A screen that invents its own anatomy fails. | 1 implementation each | Source. |
| CON-2 | One implementation per behaviour. Two functions that both set the same layout are a defect even when they agree today. | 1 | Source. |
| CON-3 | A layout claim is proven on the launched app, not the harness. | See MS-1 | Frame provenance. |
| CON-4 | The same fact has the same shape everywhere: size, date, quality, percent. | 0 variants | Frame. |
| CON-5 | A control that looks like a label must not be a button, and a button must not look like a label. | 100% | Frame. |

---

## 19. The scorecard

Twelve checks, one per family, each scored **pass (1)**, **partial (0.5)** or **fail (0)**. A screen's score
is out of 12. A screen under 9 is not shippable.

| # | Check | Family |
|---|---|---|
| 1 | Layout and rhythm | LAY |
| 2 | Typography | TYP |
| 3 | Colour and contrast | COL |
| 4 | Targets and pointer | TGT |
| 5 | Navigation and IA | NAV |
| 6 | States | STA |
| 7 | Feedback and latency | FBK |
| 8 | Keyboard and focus | KBD |
| 9 | Semantics | SEM |
| 10 | RTL and bidi | RTL |
| 11 | Copy | CPY |
| 12 | Consistency and performance | CON, PRF, MOT |

---

## 20. Definition of done for a screen

A screen is done when all twelve checks pass at 1366x768 and 1024x700, in Arabic and English, from a frame
of the launched app, with the tree dump attached, and every rule that the screen touches has a pass line in
the audit file. Nothing ships on a partial. A partial is a named, dated, owned exception, recorded in the
audit file with the reason.

---

## 21. Rulings

Settled by the parent on 16 Dec 2026. These are decisions, not recommendations: the build follows them and
this document records them.

| # | Question | Ruling | Where it lands |
|---|---|---|---|
| R1 | STYLE.md section 11 contradicts sections 1 and 8 | Rewrite section 11 first | Section 22 is the replacement text |
| R2 | Row title 17 or 15 | 17 on its own line, numbers on the second line, 51 when the row carries a sentence and 69 when that sentence needs two lines | TYP-9, LAY-7, section 23.1 |
| R3 | Sidebar width and icon-only mode | One width, 220, at every size, no icon-only mode | LAY-8, section 23.2 |
| R4 | Command row | 36 tall, radius 8 | Section 23.3 |
| R5 | Text tiers | Three, with `TextMuted` at `#8A929C` | COL-6 |
| R6 | Radii | 12 for posters only, 8 everywhere else, no pills | Section 23.3 |
| R7 | Weights | 600 is the ceiling | TYP-3 |
| R8 | Empty states | Title, one sentence, one press; the library gets its press | STA-3 |
| R9 | Row heights | 52 with a helper line, 48 without. 44 closes only with a 20px label line, and the label is 17/24 | LAY-7, 23.5 |
| R10 | Quality dialog | Built as designed, not kept stock | DLG-1 to DLG-5, section 23.4 |

**R2 was confirmed at 51 on 16 Dec.** The 49 alternative is closed: with a 17/24 title the row is
24 + 1 + 18 + 8 = 51, and 49 would need a 22px line that nothing else in the app uses. Section 23.1 carries
the arithmetic.

---

## 22. The check list that replaces STYLE.md section 11

Twelve checks, all mechanical, each with the thing that proves it. A build that fails any of them is not done.
This is the text that replaces the stale list in STYLE.md section 11, which still asks for sizes 20, 18, 14,
13, 12 and 11 and twenty rows at a 29px pitch.

| # | Check | Pass mark | Proof |
|---|---|---|---|
| 1 | Type sizes | FontSize ∈ {15,17,20,24} | Grep every `FontSize` in the app |
| 2 | Line heights | Every text element sets one, ≥ 1.15x its size | Grep `LineHeight` |
| 3 | Weights | 400 and 600 only | Grep `Bold`, `Light`, `FontWeights` |
| 4 | Spacing | Values ∈ {2,4,8,12,16,24,32} | Grep `Margin`, `Padding`, `Spacing`, `RowSpacing`, `ColumnSpacing` |
| 5 | Radii | 2, 4, 8, and 12 on poster-shaped surfaces only | Grep `CornerRadius` |
| 6 | Colour literals | None outside `App.xaml` | Grep `#` and `Color.FromArgb` |
| 7 | Contrast | Text ≥ 4.5:1; focus ring, selection marker and state bar ≥ 3:1 | Formula on every pair |
| 8 | Targets | ≥ 32 in rows and bars, ≥ 40 for nav, ≥ 24 absolute | Source and frame |
| 9 | Row pitch | 51 queue, 52 and 44 settings | Source and frame |
| 10 | Row count at 1366x768 | 11 at the 51 pitch (592px viewport), stated, not guessed | Frame |
| 11 | Direction | No hardcoded `FlowDirection`; both languages checked | Grep and frame |
| 12 | States | Loading, empty, no results, failed and ready exist on every surface | Frame per screen |

---

## 23. The numbers the rulings settle

### 23.1 The queue row

| Line | Height |
|---|---|
| Title, 17/24 at 600 | 24 |
| Rule | 1 |
| Numbers, 15/18 | 18 |
| Padding above and below | 4 + 4 |
| **Row** | **51** |

A row that carries a sentence needs two lines for it: 24 + 1 + 36 + 8 = **69**. A row whose sentence fits on
one line stays **51**. There is no fifth line height: 51 and 69 are the only two sentence-row heights.

### 23.2 What the row does with the width it has, at a 220 sidebar

Content width is the window minus 220 (sidebar) minus 48 (24px page padding on each side).

| Window | Content | What fits |
|---|---|---|
| 900 | 632 | ETA, speed and the quality column all folded: the row's minimum becomes 584 |
| 1024 | 756 | ETA drops: the row's minimum becomes 752 |
| 1160 | 892 | The full row fits: minimum 860 |
| 1366 | 1098 | Full row, 238px of spare width for the title |

The row's minimum with every column present is 860: fixed columns 16 + 48 + 72 + 96 + 96 + 40 + 16 = 384,
star minimums 240 + 104 + 36 = 380, and eight 12px gaps = 96. Dropping ETA (96 and its gap) gives 752.
Dropping speed as well gives 644. Folding quality into the title (48 and its gap) gives 584. That is the drop
order, and it is the only one.

### 23.3 Radii and the command row

| Value | Use |
|---|---|
| 2 | Progress track and fill |
| 4 | Checkbox, poster thumbnail |
| 8 | Every control and every surface: buttons, inputs, nav items, chips, cards, panels, dialogs |
| 12 | Poster-shaped surfaces only: the feed card, the hero's poster plate |
| 17, 16, 10, 6 | Retired. No pills anywhere. |

The command row is 36 tall with radius 8: the field, the primary button and the quality combo.

### 23.4 The quality dialog

480 wide (400 minimum), options 44 tall, quality at 64 on the leading edge, size at 88 right-aligned, the
recommendation marked with one word, the destination path in the footer, the primary naming its outcome
(«تحميل 1080p · 1.6 جيجا»), and a scroll at six options.

---

### 23.5 The settings row

| Line | Height |
|---|---|
| Label, 17/24 at 600 | 24 |
| Helper, 15/20 | 20 |
| Gap between them | 4 |
| Padding above and below | 4 + 4 |
| **Row with a helper** | **52** |
| **Row without a helper** | **48** (24 + 12 + 12) |

The label is 17/24 and the helper is 15/20. At 15 for both, the label and the helper are the same size and the
same weight and the hierarchy rests on colour alone, which is the failure COL-6 exists to prevent. With a
17/24 label the row without a helper is 48, not 44: 44 would need a 20px label line, which no other label in
the app uses.

---

## 24. Notifications (NOT)

The tray balloon, the completion toast and the tray menu are surfaces a person meets when the window is not in
front of them. They follow the same rules as everything else, plus seven of their own.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| NOT-1 | A notification is a courtesy, never the record. The queue row, the library and the window title carry the fact; the notification repeats it. | 0 facts that exist only in a notification | Source and frame. |
| NOT-2 | Every sentence comes from the catalogue, in both languages. No literal in code, including a menu item. | 0 literals | Grep the app for quoted Arabic and quoted English. |
| NOT-3 | At most one notification per event and per burst: completions inside a 3 second window are one notification. | 1 | Source and log. |
| NOT-4 | A notification respects quiet time and the OS setting, and never fights Do Not Disturb. | 100% | Source. |
| NOT-5 | The app never claims it notified. If the OS dropped it, the app says so once, in Settings, and nowhere else. | 1 place | Frame and source. |
| NOT-6 | A notification carries at most two actions, and clicking its body opens the app at the thing it is about. | ≤ 2 actions, 1 destination | Frame. |
| NOT-7 | A notification is never the only way to learn something. Every fact it carries is visible in the app without it. | 100% | Frame. |

A notification surface is scored on the six families that apply to it (states, feedback, copy, semantics,
consistency, motion), not on the twelve used for screens.

---

## 25. Acts on the machine (ACT)

Shutting the computer down, restarting it, signing out or sleeping it are the highest-stakes sentences this
app can say. They are not settings; they are acts, and they get their own rules. Ruled 16 Dec 2026.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| ACT-1 | An act on the machine names its scope in words, where the person turns it on: the whole computer, not the app. | Named in the row and in the countdown | Frame. |
| ACT-2 | It has a cancel the app owns end to end and that the operating system cannot refuse, visible with the window closed. If that channel is unavailable, the act does not fire, and the control says why. | 1 app-owned channel, proven with notifications off | Source and frame. |
| ACT-3 | It counts down at least 60 seconds, and the countdown is announced at 60, 30, 10 and zero, never every second. | 4 announcements | Source and tree dump. |
| ACT-4 | It is per session and off at launch, every launch. A machine-level act is never inherited by a later run. | Off at every launch | Source. |
| ACT-5 | The app never claims it happened. The outcome is recorded, and the next launch says what happened to the work it interrupted. | 1 record, 1 sentence | Source and frame. |
| ACT-6 | Work that arrives during the countdown cancels it, because the condition that justified it is no longer true. | 1 rule, and it says so | Source and frame. |
| ACT-7 | An act on the machine is never a toggle's silent side effect: the control's own words carry the consequence, and a contradictory control is refused with its reason rather than half-honoured. | 0 contradictions | Frame and source. |
| ACT-8 | A failed row is not a finished one. The sentence names the failure instead of claiming that everything finished. | 0 false claims | Copy and frame. |
| ACT-9 | A control that is armed but waiting says waiting, with the count of what it waits for, not "on". | Named per state | Frame. |
| ACT-10 | A scheduled action with nothing to act on says so, rather than reading as though it has already happened. | Named per state | Frame. |

---

## 26. What this standard does not cover

Product direction, brand, feature scope, the engine, and anything about the Android app. Section 21 records
the rulings; a person makes them, not this document.
