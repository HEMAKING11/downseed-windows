# Downseed UX standard v1

Written 16 Dec 2026 against head `b4dbd3d`. This is the document every critic, every reviewer and every
implementer measures the Windows app against. It does not replace `docs/STYLE.md` (the visual system) or
`docs/search-and-settings-spec.md` (search states and settings behaviour). It folds them in, adds the rules
they leave unstated, and records where the three disagree in section 21. The repository's copy of this document
is a verbatim copy and is never edited by hand: a change is made here and the copy is replaced whole (SSOT-4).
Every value it quotes comes from the tokens in `src/Downseed.App/App.xaml`, and section 34 says why.

A rule in this document is checkable by someone who did not write it. If a rule cannot be checked, it is
not a rule and it is not in this document. The short form is section 32: four principles, each with the test that
applies it.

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

Where a rule needs a product to point at rather than a principle, section 31 names the benchmark set. No rule in
this document rests on a legacy download manager's look.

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
| LAY-7 | Row heights are tokens: queue row 58, queue row carrying a two-line sentence 78, settings row 52 with a helper line and 48 without. | Exact | Source. See sections 23.1 and 23.5 for the arithmetic. The value is written once, in `Downseed.Size.Row`; a two-line row is that plus `Downseed.Size.Row.Line`; every other mention names the tokens (SSOT-1). |
| LAY-8 | The sidebar has one width, 220, at every window size, and no icon-only mode. Content width is therefore monotonic in window width. | 220 at every size | Source, plus section 23.2 for what the row does with the width it has. |
| LAY-9 | The documented drop order is the only drop order. | Columns leave in the named sequence | Source and frame. |
| LAY-10 | No element is positioned by a magic number. | Every offset is a token or arithmetic from one | Source. |
| LAY-11 | The row's foot carries exactly one boundary. The 6px band is the row's last band and its bottom edge is the row's edge; where the band draws a fill or a track, no 1px line is drawn under it. Where the band draws nothing (done, failed), a 1px line at the band's bottom is the row's edge. | 0 rows show a line beside a drawn band, in any state, at any scaling | Frame at 100%, 125% and 150%: nine stacked rows, two of them running. Source: the item container's `BorderThickness` is 0 and the line lives in the template. Ruling 11, 18 Dec. See 23.1. |
| LAY-12 | Only rows carry a foot band. A group header has no band: its progress is drawn inline, beside its own count line, so the bar sits next to the text it describes. | 0 bands in a header; 0 bands anywhere but a row's last 6px | Source: a 6px bar outside the row template. Frame: no band sits between two things it could belong to. Ruling 12, 18 Dec, written because a header's band at its foot read as the first row's. It supersedes the 4px-clearance fallback in 23.1, and the row stays 58. |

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
| COL-10 | An error has a shape and a word, not only a colour: a leading bar or an icon plus the state word, so a failed row is identifiable with the colour removed. Red stays the app's primary; the failure is never carried by the red alone. | Identifiable in greyscale | Desaturate the frame and read it. |
| COL-8 | No colour literal outside `App.xaml`, with one exception: an overlay scrim (the darkening under text on a poster) is a value rather than a role, so it is declared once per file as a named constant and used from there. | 0 literals, 0 unnamed scrims | Grep `Color.FromArgb`, `#` in the app files. |
| COL-9 | A separator may be quieter than 3:1 only when it is not the only thing carrying a boundary. | Justified in writing | The 1px `#1A1E25` separator measures 1.17:1 on the page; it is allowed because row grouping is also carried by alignment, not because it is a component. It is drawn only where nothing else carries the row's edge: in a state that draws the band there is no separator at all (LAY-11), because the band is the boundary. |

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
| R2 | Row title 17 or 15 | 17 on its own line, the bar band under it, numbers on the third line: 58, and 78 when the sentence needs two lines | TYP-9, LAY-7, section 23.1 |
| R3 | Sidebar width and icon-only mode | One width, 220, at every size, no icon-only mode | LAY-8, section 23.2 |
| R4 | Command row | 36 tall, radius 8 | Section 23.3 |
| R5 | Text tiers | Three, with `TextMuted` at `#8A929C` | COL-6 |
| R6 | Radii | 12 for posters only, 8 everywhere else, no pills | Section 23.3 |
| R7 | Weights | 600 is the ceiling | TYP-3 |
| R8 | Empty states | Title, one sentence, one press; the library gets its press | STA-3 |
| R9 | Row heights | 52 with a helper line, 48 without. 44 closes only with a 20px label line, and the label is 17/24 | LAY-7, 23.5 |
| R10 | Quality dialog | Built as designed, not kept stock | DLG-1 to DLG-5, section 23.4 |
| R11 | The row's foot | The 6px band is the row's last band and its edge. No 1px line under a drawn band; a 1px line only where the band is empty. | LAY-11, 23.1 |
| R12 | Group headers | Only rows carry a foot band. A header has no band; its progress is inline beside its own count line. The row stays 58; the 62px fallback is dead. | LAY-12, 23.6 |

**R2 was confirmed at 51 on 16 Dec and has moved twice since**, each time because the row was re-measured rather
than re-argued: 53 when the bar moved inside the row, 58 when it moved to the row's foot and the 1px rule was
retired (18 Dec). The 49 alternative stays closed: 49 needs a 22px line that nothing else in the app uses. Section
23.1 carries the arithmetic and the history, and the number R2 now carries is 58.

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

The row's bands, top to bottom, with the bar at the row's foot (critic's pass 7, 18 Dec):

| Band | Height |
|---|---|
| Padding above | 4 |
| Name, 17/24 at 600 | 24 |
| The sentence and the numbers, 15/20 | 20 |
| Gap above the band | 4 |
| The band: 6px, the row's last band, its bottom edge is the row's edge | 6 |
| Padding below | 0 |
| **Row** | **58** |

A row whose sentence needs two lines: 4 + 24 + 40 + 4 + 6 = **78**. The band is the row's last 6px in every
state, so a download starting or finishing never moves the list.

**How the number got here, because each step was measured rather than chosen.**

| Was | Why it moved |
|---|---|
| 45 | One line at a 15px title, 18px line boxes. |
| 49 | The font draws a 20px line box at 15px, measured on the still of `3d00bd4`. A token that says 18 while the text draws 20 is a lie. |
| 53 | The title moved to 17/24 (R2), so the first band became 24. |
| 58 | The bar moved to the row's foot (critic's pass 7, 18 Dec) and took the 1px rule's place: the numbers keep their 20, the band adds 6, and the 4 that was bottom padding became the gap above the band. 53 + 5 = 58. |

**Why 50 is not the number, though the critic's arithmetic is honest for the layout it describes.** 50 is
20 + 6 + 16 + 8, and each of its three smaller numbers is refused by a clause already in force:

- **20 for the name** means a 15px name, which contradicts R2 and TYP-9 (17/24). With the ruled name the band is
  24, and the same layout is 54.
- **16 for the numbers line** contradicts TYP-4 (a line is at least 1.15x its size, so 17.25 at 15px) and the
  `3d00bd4` measurement, where the font drew a 20px box at 15px. With a 20px numbers line the same layout is 58.
- **12px numbers**, which the frames are also being asked about, is refused outright by TYP-1 and TYP-2: at 12px
  Noto Sans Arabic merges the dot of ن with the dot pair of ي and closes the hook of ح, and that measurement is the
  reason the type scale exists.

So the numbers are: 50 at a 15px name and a 16px numbers line; 54 at the ruled name and a 16px numbers line; 58 at
the ruled name and the measured numbers line. The frame at 1366 and 1024 can settle the middle term, the numbers
line, and nothing else: it cannot settle the name, which R2 has already fixed. If it shows 15px Arabic holding in a
16px box without clipping a dot or a hook, the row is 54 and this paragraph gets a fourth row in the history table.

**The floor is 54**, with 2px of padding above and below instead of 4, at the ruled name and the measured numbers
line. Anything under 54 needs a smaller name or a smaller numbers line, and both are refused above.

**The row's foot carries exactly one boundary, and the band is it** (Ruling 11, 18 Dec). The band is the row's
last band, its bottom edge is the row's edge, and nothing is drawn under it:

| Row state | What the foot carries |
|---|---|
| Running, verifying, waiting on the site | The 6px bar: track and fill. No line. |
| Queued | The 6px track. No line. |
| Paused | The track with the fill frozen at its fraction, in the muted fill. No line. |
| Done, failed | Nothing in the band, and a 1px `#1A1E25` line at the band's bottom. |

The band is reserved in every state, so the row is 58 whether or not it has a bar, and the foot is at the same y
in every state, which is LAY-3.

**Why the line goes rather than getting lighter.** A line under a drawn band is the only place in the app where a
separator touches a fill, and both readings of it are wrong. On the page it measures 1.17:1 against `#0B0C0F` and
1.08:1 against the row's own surface, so at 100% scaling it is invisible and does nothing; against the accent fill
it measures 2.75:1, so the only place it can be seen is as a 1px dark seam clipped to the bottom of every running
bar, which reads as a shadow or a rendering fault rather than as a rule. At 125% and 150%, where most Windows
laptops run, a 1 DIP line lands on a fraction of a device pixel and is snapped, so its weight alternates between
one and two device pixels down the list, and under a saturated bar that alternation is visible. Against the queued
track it is 1.46:1, mild, and it still breaks the track's own edge for nothing. On hover the row fill `#191C22`
measures 1.02:1 against the line, so the line vanishes exactly when the row is being pointed at. Lighter would not
help: its only job here is to double a boundary the band already draws.

**The one thing the line was doing** is defining the row's edge, so the bar reads as inside its row rather than as
a header over the next one. The band keeps that by being the row's last 6px with nothing below it and by sitting
4px under the numbers it describes. Frame test for pass 7, at 1366 and 1024: with nine rows stacked and two of
them running, the bar must read as belonging to the row above it. If it reads as a header over the name below, the
answer is not more clearance: LAY-12 removes every band that is not a row's foot, so there is no band left to be
misread. The 4px-clearance fallback this paragraph used to offer, a 62px row, is superseded by Ruling 12 and is
named here only so that a reader who remembers it knows it is dead. The row is 58 and does not move again.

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

### 23.6 The group header

A queue groups its rows, and a group header is not a row: it has no foot band, no 1px rule of its own, and no
state. Its progress is drawn inline, beside the count line it belongs to, because a bar inside a line of text is
read as part of that text and a bar under a header is read as part of whatever comes next.

| Band | Height |
|---|---|
| Padding above | 8 |
| Name, 17/24 at 600 | 24 |
| Count line at 15/20, with the inline bar beside it | 20 |
| Padding below | 4 |
| **Header** | **56** |

The inline bar is 6px tall, 2px radius, and its width is the room the count line leaves it; it sits on the line's
baseline block, vertically centred on the 20px line. The count line carries the numbers the bar is drawn from
(`1 في الانتظار · الباقي 1.3 GB`), so the bar never carries a fact alone (COL-7).

**Why the header is not a 58px row with a band.** Ruling 12, 18 Dec: the frame at `d749afe` showed a header
carrying its own 3px band at its foot, and because that band sits between the header and the first row under it,
it read as the row's bar. That is the failure LAY-11 removed one level down, and the fix is the same: a band only
ever sits at the foot of the thing it describes. A header that needs to show progress shows it next to its words.
This also keeps one band type in the list, which is what makes the foot rule checkable by looking.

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

## 26. The alignment grid (GRID)

Everything sits on the 4px grid, and horizontal alignment is decided by one of three lines, never by an eyeball.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| GRID-1 | Every element's leading edge sits on a 4px multiple of the content edge. | 0 elements off it | Frame, both languages, at 900, 1024 and 1366. |
| GRID-2 | Content begins at 24 from the window edge on the content side, and a page that caps its measure starts the cap at that same edge. | 24 | Frame. |
| GRID-3 | In a table, columns are laid out once and every row uses the same definitions. A row that changes a column's width is a different table. | 1 definition per table | Source and frame. |
| GRID-4 | A column's width comes from the longest real value in it at the current type scale, not from a guess. | Named per column | Frame with the longest value in place. |
| GRID-5 | Two elements that are the same kind of thing share an edge: every button in a command row, every number in a column, every card in a row. | 1 edge per group | Frame. |
| GRID-6 | A centered block is allowed only inside an empty state. Every other block is leading-aligned. | 0 centered blocks outside empty states | Frame. |
| GRID-7 | Nothing overlaps at any size, in either language. | 0 overlaps | Frame at 900x480, 1024x700, 1366x768. |

---

## 27. Icons (ICO)

| ID | Rule | Threshold | Check |
|---|---|---|---|
| ICO-1 | One family: Segoe Fluent Icons. Never mixed with MDL2, never an image glyph in a list. | 1 family | Source. |
| ICO-2 | Sizes: 14 (row actions), 16 (command row, nav, dialog), 20 (empty state, dialog leading icon). Nothing else. | 14, 16, 20 | Grep `FontSize` on `FontIcon`. |
| ICO-3 | Stroke: the font's own weight, Regular. A drawn glyph (a bar, a checkmark) is never thinner than 1.5px at 1:1 and never has a hairline outline. | ≥ 1.5px | Frame at 100% scaling. |
| ICO-4 | Hit box: 32x32 for a row action, 36x36 in a command row, 40x40 for a nav item, 28x28 absolute minimum. | Per surface | Source. |
| ICO-5 | Icon to label gap: 8. | 8 | Frame. |
| ICO-6 | Every icon-only control has a name and a tooltip, and the tooltip names its key when it has one. | 100% | Source and tree. |
| ICO-7 | Filled only for the selected nav item. Never two weights in one list. | 1 weight per list | Frame. |
| ICO-8 | A directional icon mirrors (chevron, back). A meaning icon does not (play, download, folder). | 100% | Frame, both languages. |

---

## 28. Control heights (CTL)

| Control | Height | Notes |
|---|---|---|
| Command row: field, primary button, combo | 36 | Radius 8 |
| Row action button | 32x32 | Inside a row of 53 |
| Nav item | 40 | Full width of the rail |
| Tab | 32 | One word, 12 horizontal padding |
| Chip | 32 | Radius 8, 8 apart |
| Quiet command in a header bar | 32 | 12 horizontal padding |
| Settings row | 52 with a helper line, 48 without | Section 23.5 |
| Dialog option | 44 | Section 23.4 |
| Toast action | Platform | Not the app's to set |

A control's height is one of these or it is a defect. A 30 or a 26 is not a smaller control, it is a control
that is hard to hit.

---

## 29. Control states (STATE)

Every interactive control has eight states, and a control that has not been designed in all eight is not
finished. This is the matrix every lane is measured against.

| State | What changes | Where it is defined |
|---|---|---|
| Rest | The token values | `App.xaml` |
| Hover | `SurfaceHover` fill at 90ms, or a 36-alpha white edge on a card | Section 6 (MOT), COL |
| Focus | 2px `AccentRim` ring, radius = control radius + 2, keyboard only, never on a pointer press | COL-3, KBD-2 |
| Pressed | `SurfaceHover` darkened 4%, scale 0.99, 90ms | MOT-1 |
| Disabled | 40% opacity on the label, no hover, no focus ring, and a reason somewhere the person can read | FBK-5 |
| Loading | The control's own shape holds its size, and the work is shown in one place on the surface | STA-2, FBK-1 |
| Empty | The surface says what it is for and offers one press | STA-3 |
| Error | The failure is named in words in the place the person is looking, and one press retries | STA-4, FBK-5 |

Two rules that keep the matrix honest:

- **A disabled control is never the only explanation.** If a control cannot be pressed, the reason is written
  somewhere visible, in words, without hovering.
- **A state is never carried by colour alone.** Hover, focus, selected and error each have a second signal
  (edge, ring, bar, word), because one person in twelve cannot separate the colours this app uses.

---

## 30. Where visual authority comes from (BENCH)

The app is judged as premium software, so its visual rules answer to premium software. A legacy download
manager is a reference for behaviour and never for look: the queue's semantics (resume, retry, priority,
bandwidth policy) may cite one, its appearance may not.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| BENCH-1 | A visual clause cites a named principle from section 1 or one of the products below. A clause with no authority is taste and does not ship. | 1 authority per clause | Read the clause. |
| BENCH-2 | The benchmark set is these five, and each is authority for one thing only. | 5 named | This table. |
| BENCH-3 | When two benchmarks disagree, the platform wins for anything the operating system draws or a Windows user expects (focus, title bar, dialogs, control heights). The product benchmarks win for anything this app invents (the queue, the search screen, the cards, the hero). | 1 winner per question | Read the clause. |
| BENCH-4 | "Premium" is not a finding. A review that says premium, or cheap, or modern resolves to a numbered clause here, or it is not a finding. | 0 unnumbered claims | Review. |
| BENCH-5 | Behaviour keeps its own references. A download manager may be cited for what a queue must do, never for how it looks. | 0 visual citations to a legacy manager | Grep the documents. |

**The five, and what each is authority for.**

| Benchmark | Authority for | What it decides here |
|---|---|---|
| Windows 11 Fluent | The platform's own conventions | The 4px grid, the 8px radius on controls, Mica as the frame and Acrylic only for transient surfaces, control heights, the focus visual, the title bar, the dialog's chrome |
| Linear | Density and tables | Rows at 40 to 56, right-aligned numerals in fixed columns, hairline separators, one accent used only for state, a keyboard path for every action. Its hairlines are allowed because nothing else draws its rows' edge; where a bar does, the hairline goes (LAY-11). |
| Raycast | Command surfaces and overlays | The field as the primary object on a search screen, 8 to 12 radius, one accent, elevation only on the floating layer, a dialog that is one question |
| Arc | Restraint in motion and depth | One transition per change, no idle animation, depth only where a surface floats, motion that can be explained in one sentence |
| Spotify | Dark surfaces and art | Neutral surfaces with the artwork carrying the colour, an 8px radius on cards, a scrim under text that sits on art, empty states that are quiet rather than illustrated |

**What this replaced.** Until 18 Dec the visual benchmark in this project's history was the set of download
managers the queue's layout was chosen from (IDM, FDM, JDownloader, Motrix, XDM, Gopeed, EagleGet). Their
behaviour is still a fair reference for what a queue must do. Their look is not a reference for anything, and
no clause in this document now rests on it.

---

## 31. Materials (MAT)

Glass is a platform material, not a decoration. It is allowed exactly where Windows puts it and nowhere else.

| ID | Rule | Threshold | Check |
|---|---|---|---|
| MAT-1 | Mica is the frame: the title bar and the seam between the rail and the content, and nowhere else. | 1 region | Frame. |
| MAT-2 | Acrylic is transient surfaces only: dialogs, flyouts, menus, tooltips. Never a row, a card, a panel, the rail or the page. | 0 content surfaces | Grep the content area for a translucent brush. |
| MAT-3 | No element inside the content area has a translucent fill. Text sits on an opaque surface, so every contrast number in this document is fixed rather than dependent on someone's wallpaper. | 0 translucent content fills | Frame over a light wallpaper and over a dark one. |
| MAT-4 | With Windows transparency effects off, the app looks the same. Nothing depends on translucency for meaning. | 0 differences that carry meaning | Frame with the setting on and off. |

The rule of thumb: if the surface carries text, it is opaque. If it floats over the app for a moment and then
goes, it may be Acrylic.

---

## 32. The four principles

Everything above is one of these four, made checkable. Each carries the test that applies it, because a principle
without a test is admired and not applied. The wording is the playbook's where its test is runnable, and the
standard's where it said the same thing with less.

**P1. One job per surface.**
Rule: a screen does one job, and every element on it serves that job.
Test: list every element on the screen that is not the screen's job. Pass = none. Counting rule: if removing it
would not change what the person can do on this screen, it fails.
Implemented by: NAV-1, NAV-4, STA-1, and section 9's "never on any screen".

**P2. The states are the product.**
Rule: no control ships until hover, focus, pressed and disabled exist, and no surface ships until loading, empty,
no-results, failed and ready exist.
Test: 5 of 5 states on every surface, the KBD-2 ring on 100% of focusable controls, and the frame still readable
with the colour removed and with animations off.
Implemented by: STA-1 to STA-7, STATE (section 29), COL-10, MOT-2.

**P3. Hierarchy comes from contrast, space and weight, never decoration, and never below the script's floor.**
Rule: one 600 title per screen, three text tiers, separation by the 4px set or one separator, nothing below 15px at
600, and one accent, which is the thing to press.
Test: list every element whose only difference from its neighbour is a border or a shadow (pass = none beyond the
one separator COL-9 justifies); count filled accents (pass = 1); grep every font size (pass = 0 below 15).
Implemented by: TYP-1 to TYP-9, COL-4, COL-5, COL-6, LAY-1, LAY-2, section 23.3.

**P4. Feedback is immediate, honest and never faster than the eye can read.**
Rule: a press answers in 100ms, an unknown value is omitted rather than shown as zero, numbers change at most four
times a second, and nothing is lit, tinted or moved unless it marks a change of state.
Test: the FBK-1 timing log for the press; a grep for any state that renders 0 KB/s, infinity or a placeholder inside
a numeric field (pass = zero); animations off and the app loses nothing.
Implemented by: FBK-1 to FBK-6, MOT-1 to MOT-5, PRF-1 to PRF-3, ACT-3.

**What each draft contributed.** Eight principles were written between the two lanes. Each landed in one of the
four above, and none was dropped.

| Draft | Its principle | Landed in |
|---|---|---|
| Standard P1 | One accent, one action | P3, as the accent count |
| Standard P2 | Arabic first, then density | P3, as the script's floor |
| Standard P3 | One idea per surface | P1, the same rule; the playbook's test is runnable, so its wording won |
| Standard P4 | Light and motion explain state | P4, as the second half of its test, and P2, as the greyscale check |
| Playbook P1 | One job per surface | P1 |
| Playbook P2 | The states are the product | P2 |
| Playbook P3 | Hierarchy from contrast and space | P3 |
| Playbook P4 | Feedback immediate, honest, readable | P4 |

---

## 33. What this standard does not cover

Product direction, brand, feature scope, the engine, and anything about the Android app. Section 21 records
the rulings; a person makes them, not this document.

---

## 34. One home per fact (SSOT)

The queue row's height has now been written in four places at once, and three of them were wrong at the same
moment: the token said 49, this document's own repository copy said 51, the audit copy said 51 and 69, and
`docs/STYLE.md` said 53 and 73. Every copy looked right where it stood. That is not a proofreading problem, it is a
structural one, and it has now happened three times with three different facts.

**The rule: a fact is written once, and every other mention is derived from it or removed.**

| ID | Rule | Threshold | Check |
|---|---|---|---|
| SSOT-1 | A dimension's value is written once, in the token block of `App.xaml`. Every other mention either names the token without a number, or names the token and the number on the same line, and then the number must equal the token. | 0 dimension numbers on a line that does not name its token; 0 cited numbers that disagree with the token | Strip every `~~struck~~` span, then scan `docs/*.md` for the row, settings and sidebar numbers. A struck value is history and passes. |
| SSOT-2 | A cited number is checked against the token, never trusted. A document that quotes a value is a reader of the token, not a second authority. | Every quoted number equals its token | Gate check 8 compares each cited number with the token it names. |
| SSOT-3 | A count derived from a dimension is computed where it is used, never copied. | 0 counts without their division shown | The line shows the viewport and the pitch it divided. The queue's 11 rows at 1024 was right for a 45px row and was never recomputed when the pitch moved twice; 524 divided by 58 is 9. |
| SSOT-4 | `docs/UX-STANDARD.md` and `docs/UX-AUDIT-*.md` in the repository are verbatim copies of the standard lane's files. Nobody edits a copy: a change is made in the source and the copy is replaced whole. | Byte-identical, and the copy's 23.1 row total equals `Downseed.Size.Row` | Gate check 8, below. |
| SSOT-5 | A string has one home, the copy catalogue generator. No Arabic literal in a `.cs` file, and none in a harness. | 0 | Grep `[\u0600-\u06FF]` across `src/`. At `c7b37ce` it is 0, and that is the model the other facts follow. |
| SSOT-6 | When a second copy appears, the fix is to remove it, not to update it. Two copies that agree today are a defect with a delay. | 0 second copies | The gate names the file and the number. |
| SSOT-7 | A name is checked against what it returns. A token, a helper or a flag whose name claims a property has a test that fails when the property is violated, and a document may only cite a name that exists in the tree. | 0 names without their check | Gate check 8 fails a cited name that is not in `App.xaml`; a helper's own test must fail when its claimed property is broken. |
| SSOT-8 | A descriptor that describes a structure is asserted against the structure: same count, every named part present, every declared size equal to the token it names. The assertion runs where the descriptor and the structure meet, so it fails at the first mismatch rather than at the first look. | 0 silent skips; 0 count mismatches | Source: the assertion sits at the consumer, not only in a test. A `continue` or a `default` that absorbs a missing part is the failure, not the guard. |

**The second half: a name is checked against what it returns.** The row's height was written as
`Downseed.Size.Row.Tall` in four places, and that token has never existed in the tree: `Row.Tall` returns nothing,
and the real keys are `Downseed.Size.Row`, `Row.Line`, `Row.Bar` and `Row.Pad`. The document and the check both
agreed with a name nobody defined, so both looked correct while reading nothing. In the same night the engine's
`SafeHost` helper returned the host name itself, and four prints used it, so the word "safe" was the leak. A helper
called safe, a token called Tall, and a document that agrees with both is how three wrong things look right at the
same time. The rule is that a name carries a test of what it returns, and a document may only cite a name the tree
actually has, which is what check 8's first loop does.

**A descriptor is a name pointing at a structure.** `Downseed.Core.RowColumns` describes the queue row's ten columns
as a function of the window width. The code that applies it says: if the grid has fewer columns than the descriptor,
skip the row. Nothing failed, nothing logged, and the row went on drawing whatever widths the template happened to
have while the table meant to govern it did nothing. No frame could have shown it, because the template's fixed widths
fit the window by accident. That is the same shape as `Row.Tall` in four documents and `SafeHost` returning the host:
a thing whose name asserts a relationship that nobody tests. A descriptor and the structure it describes are two homes
for one fact, and the second home is a table rather than a sentence, which drifts just as quietly.

**The sentence, and the shape of the assertion.** A descriptor asserts itself where it meets its structure. For the
row: the grid's `ColumnDefinitions.Count` equals `RowColumns.For(width).Length`; each descriptor entry's width equals
the width the template declares at that index; the four named columns (`BarColumn`, `SpeedColumn`, `EtaColumn`,
`StateColumn`) resolve by name; and a mismatch throws in Debug, logs in Release and fails the gate. The same sentence
covers the next descriptor anyone writes, a menu, a toolbar, a set of settings slots: count, names and sizes, asserted
at the join, never absorbed. In `ApplyRowLayout` the line to replace is
`if (grid.ColumnDefinitions.Count < columns.Length) continue;`, which is the whole reason a layout table can be dead
for a night without one frame showing it.

**The four facts this has already cost us, and where each one now lives.**

| Fact | Its one home | The second copies that drifted | What catches it |
|---|---|---|---|
| The queue row's height | `Downseed.Size.Row` in `App.xaml`, with `Row.Line`, `Row.Bar` and `Row.Pad` beside it | The repository's `docs/UX-STANDARD.md` (51), its `docs/UX-AUDIT` (51 and 69), `docs/STYLE.md` (53 and 73) | Gate check 8 for the copies, SSOT-1 for prose |
| The row's floor, as composed | The same tokens, composed by the gate | The row's own XAML grid, which carried 20 / 1 / 20 by hand | Gate check 2 composes from the tokens and refuses a literal |
| The row's words | The copy catalogue generator | The engine's Arabic table and the harness | SSOT-5; 0 at `c7b37ce` |
| The row's column layout | `RowColumns.For`, one descriptor | The row template's `ColumnDefinitions`, which the apply loop skipped in silence when the counts disagreed | SSOT-8's assertion at the join |
| The sidebar width | `RowColumns.Sidebar`, 220 | `docs/STYLE.md` said 228, then 200, and its narrowing rule still instructed a drop to 200 | LAY-8, and SSOT-1's grep |

**Gate check 8, which is the one that would have caught today.** It reads the token, then reads every document
that is allowed to carry the number, and fails when a copy disagrees with the token or when prose states a live
value. It is a standalone function so it can be dropped into `tools/style-check.py` without touching the checks
already there:

```python
import re, sys, pathlib

ROW_NUMBERS = (49, 51, 53, 58, 69, 73, 78)
TOKEN = re.compile(r'x:Key="(Downseed\.Size\.[A-Za-z.]+)">([0-9.,]+)<')
COPIES = ("docs/UX-STANDARD.md", "docs/UX-AUDIT-2026-12-16.md")
REQUIRED = ("Downseed.Size.Row", "Downseed.Size.Row.Line")

def unstrike(text):
    """Blank everything between ~~ pairs, keeping line and column positions."""
    out = []
    inside = False
    for chunk in re.split(r"(~~)", text):
        if chunk == "~~":
            inside = not inside
            out.append("  ")
        else:
            out.append("".join(c if c == "\n" else " " for c in chunk) if inside else chunk)
    return "".join(out)

def check_one_home(root):
    fails = []
    xml = (root / "src/Downseed.App/App.xaml").read_text(encoding="utf-8")
    tokens = dict(TOKEN.findall(xml))                  # every Downseed.Size.* key, as written
    for key in REQUIRED:                               # the check needs a token, not a name
        if key not in tokens:
            fails.append(f"App.xaml: {key} is missing")
    if fails:
        return fails
    row = float(tokens["Downseed.Size.Row"])
    line = float(tokens["Downseed.Size.Row.Line"])
    allowed = {"Downseed.Size.Row": {row, row + line},   # 58, and the two-line 78
               "Downseed.Size.Row.Line": {line}}
    for key, values in tokens.items():                 # any other Row token may be cited as itself
        if key.startswith("Downseed.Size.Row.") and "," not in values:
            allowed[key] = {float(values)}
    for name in COPIES:                                # SSOT-4: the copy agrees with the token
        text = (root / name).read_text(encoding="utf-8")
        m = re.search(r"^\| \*\*Row\*\* \| \*\*(\d+)\*\* \|", text, re.M)
        if m and int(m.group(1)) != row:
            fails.append(f"{name}: row is {m.group(1)}, the token is {row:g}")
    for doc in sorted((root / "docs").glob("*.md")):   # SSOT-1, SSOT-2, SSOT-7
        if doc.name.startswith(("UX-STANDARD", "UX-AUDIT")):
            continue
        for n, src in enumerate(unstrike(doc.read_text(encoding="utf-8")).splitlines(), 1):
            live = src                                  # struck values are history
            named = re.findall(r"Downseed\.Size\.[A-Za-z.]+", live)
            for tok in named:                          # a name is checked against the tree
                if tok not in tokens:
                    fails.append(f"{doc.name}:{n}: names {tok}, which is not in App.xaml")
            if not any(w in live.lower() for w in ("row", "pitch", "queue")):
                continue
            ok = set().union(*(allowed.get(t, set()) for t in named)) if named else set()
            for num in re.findall(r"(?<![\d.])(%s)(?![\d.])" % "|".join(map(str, ROW_NUMBERS)), live):
                if not named:
                    fails.append(f"{doc.name}:{n}: row number {num} with no token named on the line")
                elif float(num) not in ok:
                    fails.append(f"{doc.name}:{n}: says {num}, the tokens on the line give {sorted(ok) or 'nothing'}")
    return fails
```

Run against the tree at `c7b37ce` it fails on every copy: the repository's copy of this document says 51 where the
token says 49, and `docs/STYLE.md` states 53 and 73 with no token named, carries a count of 11 rows for 1024 that was
right for a 45px row and was never recomputed, and puts the bar at a fixed 140 wide with radius 3 where the tree
sizes it from the row. Each of those is the defect, not the check.

**Proof that it is a check and not a gate-shaped decoration.** Three runs, same script: with `Downseed.Size.Row` at
58, the value the tree ships, it returns nothing. With the token planted at 50 it names every line that says 58 or
78. With a document citing `Downseed.Size.Row.Tall`, a name that was never defined, it fails on the name before it
reaches a number. A check that cannot be made to fail on a real tree is not a check.

**Why the copy is not deleted.** `docs/` is what a person reads in the repository, and a link that leaves the
repository is worse than a copy that is checked. So the copy stays and the gate holds it to the token. The
catalogue generator is the same arrangement one step further on: a source file, a generated output, and a check
that the output was regenerated.
