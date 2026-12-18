# Downseed design playbook

Status: v2, 18 Dec 2026. Companion to `docs/UX-STANDARD.md` (16 Dec 2026) and `docs/STYLE.md`.

**Precedence.** `UX-STANDARD.md` owns every number and every rule ID. `STYLE.md` section 5C owns materials. This document supplies the published source behind each family of rules, and the rules the standard does not yet cover. Where this document and the standard disagree, the standard wins; the disagreements are listed in the reconciliation sent with this patch, and nothing here may be used to overturn a settled ruling.

**How to read a rule.** Each rule ends with a source key `[SRC]` that resolves to a URL in section 5, and either `std: <ID>` (the standard already owns this rule; the ID is the one to cite in a review) or `new` (the rule is additive, and this document is its home until the standard absorbs it).

---

## 1. The four principles, each with a test

**P1. One job per surface.**
Source: Apple HIG, *Purpose* ("Keep focused… a product with a clear use is more effective") and *Simplicity* ("Include just what's necessary") [APPLE]; Stripe dashboard teardown: "show what the user needs to act, not everything that exists" [TD-STRIPE].
For Downseed: the Downloads screen is a list of transfers with one action per row, and it carries no stats strip, no recommendations and no watch button.
Test: list every element on the screen that is not the screen's job. Pass = none. (Counting rule: if removing it would not change what the person can do on this screen, it fails.)

**P2. The states are the product.**
Source: Apple HIG, *Craft* ("every element of your design shows people how much you care") [APPLE]; Material 3, "apply states consistently across components" [M3-STATES]; Linear's redesign, which spent its effort on chrome, alignment and contrast rather than new features [TD-LINEAR].
For Downseed: no control ships until hover, focus, pressed and disabled exist, and no surface ships until loading, empty, no-results, failed and ready exist.
Test: `STA-1` five states per surface, and every focusable control shows the `KBD-2` ring. Pass = 5 of 5 states, 100% of controls.

**P3. Hierarchy comes from contrast and space, not decoration.**
Source: Refactoring UI, "use colour and weight to create hierarchy instead of size", "use fewer borders" [RUI]; Linear, "reduce visual noise, maintain visual alignment, increase hierarchy" [TD-LINEAR].
For Downseed: one 600-weight title per screen, three text tiers, separation by the 4px spacing set or one separator, never border plus shadow plus a different fill on one element.
Test: screenshot the screen, list every element whose only difference from its neighbour is a border or a shadow. Pass = none beyond the one separator per group that `COL-9` justifies.

**P4. Feedback is immediate, honest, and never faster than the eye can read.**
Source: NN/g's 0.1s / 1s / 10s limits, including the warning that feedback can be too fast and break "display inertia" [NN-RT]; Apple HIG *Loading*, "the best content-loading experience finishes before people become aware of it" [APPLE-LOAD].
For Downseed: a press answers in 100ms, an unknown value is omitted rather than shown as zero, and a running transfer's numbers change at most four times a second.
Test: `FBK-1` timing log for the press, plus a grep for any state that renders `0 KB/s`, `∞` or a placeholder in a numeric field. Pass = 100ms, and zero faked values.

---

## 2. Rules

### 2.1 Navigation

N1 · A page transition is content-only and 200ms; the sidebar and title bar never move. `new` [M3-MOTION][WIN-MOTION]
N2 · Back restores the previous scroll position and the previous query, not just the previous screen. `new` (extends NAV-5) [APPLE]
N3 · An overlay closes on Escape and returns focus to the control that opened it. `std: KBD-3` [WIN-KEY]
N4 · The destination paints its frame before its content; nothing navigates to a blank surface. `std: PRF-3` [APPLE-LOAD]

### 2.2 The row

N5 · Exactly one action per state: downloading → pause, paused → resume, failed → retry, verifying → disabled, complete → open folder. No state shows two competing actions. `new` [TD-LINEAR2][WIN-PRIN]
N6 · Secondary actions (cancel, remove, copy link, refresh link) live in the context menu and the overflow button, never inline beside the primary. `std: TGT-7` [RUI]
N7 · An unknown value is omitted, and the column keeps its width. No `0 KB/s`, no `∞`, no "calculating". `new` [FBK-6][TD-STRIPE]
N8 · A failure is one sentence naming the cause and the fix, then the retry press. The words "فشل التحميل" alone are not a message. `std: STA-4` [TD-STRIPE]
N9 · A series is one folder row with its count and total size; expanding lists episode rows that follow the same anatomy. `new` [WIN-CONTENT]
N10 · Row hover raises the fill one step and reveals the overflow button, and moves nothing. `std: MOT-4` [VERCEL]
N11 · Numbers are tabular so digits do not jitter, and they share one edge in every state. `std: TYP-6` [WIN-TYPE]

### 2.3 Search

N12 · Typing is debounced at 250ms; the four states of `search-and-settings-spec.md` are the only states. `new` [NN-RT]
N13 · The active query and the result count sit above the results, so a bad query is distinguishable from a bad index. `new` [NN-EMPTY]
N14 · Recent searches are three, per the spec, and are written when a search starts, not on every keystroke. `std: spec` [APPLE-SEARCH]
N15 · Keyboard: up/down move the highlight, Enter opens, Escape clears the query, Escape again leaves search. Pointer hover and keyboard highlight are the same visual. `new` (extends KBD-5) [WIN-KEY][M3-STATES]
N16 · The search field takes focus on arrival and its indicator lives inside the field. `std: spec` [APPLE-SEARCH]

### 2.4 Empty and loading

N17 · A skeleton is used only for a full-surface load; a download, a verification or a link resolution always uses a progress bar. `new` [NN-SKEL][WIN-PROGRESS]
N18 · A skeleton's geometry is the final geometry, in both languages. `std: STA-7` [NN-SKEL]
N19 · A skeleton animates by opacity only, never a shimmer sweep, and stops under reduced motion. `new` [NN-SKEL][MOT-2]
N20 · Nothing claims an outcome before it exists: no "no results" while a request is running, no "done" before verification. `std: STA-6` [NN-EMPTY]

### 2.5 Dialogs

N21 · A dialog is one blocking question. Anything else is an inline state or a flyout. `std: DLG-1` [WIN-DIALOG]
N22 · Never stack a dialog on a dialog, never open one at launch, and never use one for a transfer error: errors live in the row. `new` [WIN-DIALOG]
N23 · Destructive confirmation only for irreversible loss. Removing a row is reversible and gets no dialog. `std: FRM-3` [APPLE]

### 2.6 Motion

N24 · Enter decelerates, exit accelerates and is shorter than its enter. `new` [WIN-MOTION][M3-MOTION]
N25 · Nothing that a press triggers exceeds 300ms; 500ms view transitions are rejected because with a pointer they read as lag. `std: MOT-1` (upper bound) [WIN-MOTION][M3-MOTION]
N26 · Progress numbers and percentages never animate; they change in place at most four times a second. `new` [NN-RT]
N27 · Motion never carries meaning alone: every animated change also changes a word, an icon or a colour. `new` [APPLE-MOTION]

### 2.7 Typography

N28 · Arabic sets the size floor, not the platform ramp: 15px minimum, per `TYP-2`, because the face cannot hold the dots apart below it. `std: TYP-1, TYP-2` [WIN-TYPE]
N29 · Line height is set on every text element and is at least 1.15x the size. `std: TYP-4` [WIN-TYPE]
N30 · Line length 50 to 60 characters; a longer string truncates with an ellipsis and a tooltip. `std: TYP-7` [WIN-TYPE]
N31 · No letter spacing, no italics, no uppercase, and 600 is the weight ceiling. `std: TYP-3, TYP-8` [WIN-TYPE]

### 2.8 Colour and depth

N32 · Mica is the frame and Acrylic is dialogs and flyouts only; no glass on any content surface. This restates `STYLE.md` 5C and is not open for redesign. `std: STYLE 5C` [WIN-MICA][WIN-ACRYLIC]
N33 · Elevation is the five levels in `STYLE.md` 3 and no others; a shadow never appears on a row inside a scrolling list at rest. `std: STYLE 3` [VERCEL]
N34 · A shadow is layered, not one blurred blob: a tight contact shadow plus a wider ambient one, tinted toward the app's own hue rather than pure black. `new` [VERCEL][RUI]
N35 · A boundary is one separator, or one step of surface fill, or one shadow. Never two of the three on the same edge. `new` [RUI][VERCEL]
N36 · A child's radius never exceeds its parent's, and radii come from the settled set. `std: R6, 23.3` [WIN-GEO][VERCEL]
N37 · The accent is a fill, not an edge below 24px and not text below 15px; errors keep a red that is distinct by shape and icon as well as hue, so a failed row reads with colour removed. `std: COL-5, COL-7` [TD-STRIPE]
N38 · Contrast floors: 4.5:1 text, 3:1 large text and non-text state, measured on the actual surface, never eyeballed. `std: COL-1 to COL-3` [VERCEL]

### 2.9 Interaction density

N39 · Every action reachable by hover is also in the context menu and on the keyboard path. `std: TGT-7` [WIN-KEY]
N40 · Every shortcut is printed where it is used: in the menu beside the item and in the tooltip beside the button. `std: KBD-6` [TD-LINEAR2]
N41 · A disabled control stays visible and says why in its tooltip; a control that vanishes when unavailable is a defect. `new` [WIN-PRIN]
N42 · A row of many items is one tab stop with arrow keys inside it, and the tab order follows the reading order in both languages. `std: KBD-5, KBD-1` [WIN-FOCUS]
N43 · Right-click anywhere on a row opens the context menu at the pointer, in both languages. `new` [WIN-KEY]

---

## 3. What not to do

D1 · A card inside a card, or a shadow on a flat surface. The commonest tell of a generated dashboard. [RUI][VERCEL]
D2 · Glass on content. Blur behind rows makes text shimmer over posters and drops contrast below `COL-1`. [WIN-ACRYLIC]
D3 · Animated numbers. A rolling counter on a transfer costs legibility and buys nothing. [NN-RT]
D4 · A spinner where a bar is possible, or a skeleton for a download. [NN-SKEL]
D5 · A bare "فشل" or "حدث خطأ". Every failure names the cause and the next press. [TD-STRIPE]
D6 · Hover that moves layout, or reveals an action with no keyboard route. [VERCEL][TGT-7]
D7 · A second accent, a second radius scale or a second shadow recipe for one screen's special case. [WIN-PRIN]
D8 · The website's landing page inside the app: hero carousels, watch buttons, marketing rows. [TD-LINEAR]
D9 · Material's 48dp targets, spring motion or tonal elevation. Pointer-first Windows: `TGT-1` to `TGT-3` win. [WIN-SPACE]

---

## 4. The five changes that move this app furthest

1. **Make the row a state machine.** One action per state, the failure sentence, no faked values. Satisfies N5, N7, N8 and `STA-4`. This is the surface the person looks at every day.
2. **Finish the interaction states.** The `KBD-2` ring on everything, hover and pressed per `MOT-4`, the context menu, and shortcuts printed per `KBD-6`. Satisfies N39 to N43. Cheapest of the five to verify and the one that reads as "premium" fastest.
3. **Close the four search states.** Debounce, the query and count line, the keyboard map. Satisfies N12 to N16 and the spec's four states. Search is the app's front door.
4. **Put loading and empty on the timing table.** Shape at 300ms per `STA-2`, progress bars for transfers per N17, the three-part empty per `STA-3`. Satisfies N17 to N20.
5. **One motion pass.** Easing per N24, the counter cap per N26, the reduced-motion equivalent per `MOT-2`. Satisfies N24 to N27. Last because it depends on the states above existing.

---

## 5. Sources

| Key | Source | URL |
| --- | --- | --- |
| APPLE | Apple HIG, Design principles | https://developer.apple.com/design/human-interface-guidelines/design-principles |
| APPLE-SEARCH | Apple HIG, Searching | https://developer.apple.com/design/human-interface-guidelines/searching |
| APPLE-LOAD | Apple HIG, Loading | https://developer.apple.com/design/human-interface-guidelines/loading |
| APPLE-MOTION | Apple HIG, Motion | https://developer.apple.com/design/human-interface-guidelines/motion |
| WIN-PRIN | Windows 11 design principles | https://learn.microsoft.com/en-us/windows/apps/design/design-principles |
| WIN-GEO | Geometry, corner radii | https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/geometry |
| WIN-SPACE | Spacing and control sizing | https://learn.microsoft.com/en-us/windows/apps/design/style/spacing |
| WIN-CONTENT | Content basics, lists and type ramp | https://learn.microsoft.com/en-us/windows/apps/design/basics/content-basics |
| WIN-TYPE | Typography and the type ramp | https://learn.microsoft.com/en-us/windows/apps/design/style/typography |
| WIN-MOTION | Timing and easing | https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing |
| WIN-MICA | Mica material | https://learn.microsoft.com/en-us/windows/apps/design/style/mica |
| WIN-ACRYLIC | Acrylic material | https://learn.microsoft.com/en-us/windows/apps/design/style/acrylic |
| WIN-KEY | Keyboard interactions | https://learn.microsoft.com/en-us/windows/apps/design/input/keyboard-interactions |
| WIN-FOCUS | Focus navigation | https://learn.microsoft.com/en-us/windows/apps/design/input/focus-navigation |
| WIN-RTL | Layout, fonts and RTL | https://learn.microsoft.com/en-us/windows/apps/design/globalizing/adjust-layout-and-fonts--and-support-rtl |
| WIN-DIALOG | Dialog controls | https://learn.microsoft.com/en-us/windows/apps/design/controls/dialogs-and-flyouts/dialogs |
| WIN-PROGRESS | Progress controls | https://learn.microsoft.com/en-us/windows/apps/design/controls/progress-controls |
| M3-STATES | Material 3, States | https://m3.material.io/foundations/interaction/states |
| M3-MOTION | Material 3, Easing and duration | https://m3.material.io/styles/motion/easing-and-duration |
| NN-RT | NN/g, Response times: the 3 limits | https://www.nngroup.com/articles/response-times-3-important-limits/ |
| NN-EMPTY | NN/g, Designing empty states | https://www.nngroup.com/articles/empty-state-interface-design/ |
| NN-SKEL | NN/g, Skeleton screens 101 | https://www.nngroup.com/articles/skeleton-screens/ |
| RUI | Refactoring UI, 7 practical tips | https://medium.com/refactoring-ui/7-practical-tips-for-cheating-at-design-40c736799886 |
| VERCEL | Vercel web interface guidelines | https://vercel.com/design/guidelines |
| TD-STRIPE | Stripe dashboard teardown | https://www.925studios.co/blog/stripe-dashboard-design-breakdown |
| TD-LINEAR | Linear, how we redesigned the UI | https://linear.app/now/how-we-redesigned-the-linear-ui |
| TD-LINEAR2 | Linear product teardown | https://www.grayn.app/products/linear |
| TD-VERCEL | Vercel elevation teardown | https://www.shadcn.io/design/vercel/raw |
