# UX flow audit — 18 Dec 2026

Walked against `47a0a13`. **Every item is inferred from the XAML and the C# on that head, not seen in a running
app**: this lane has no Windows runner and no push credentials, so the WinUI shell lane builds and captures.
Each item carries the file and the line, the defect, and the fix.

Journey order: open → paste → quality → start → pause/resume → failure and retry → settings.

---

## 1. Open the app

**No defect found on this head.** The front door is still Downloads (`ShellView.xaml.cs:168`), but the empty
state now carries the three parts the standard asks for: mark, title, sentence and a press
(`ShellView.xaml:605-614`, `EmptyPress` → `EmptyPress_Click` at `:1058`). The command row above it is the
second way in. Nothing here blocks a first-timer.

## 2. Paste a link

**2.1 A text that is not a link is reported as a link from the wrong site.** `paste.invalid` fires only when
`LinkShape.Read` returns nothing (`ShellView.xaml.cs:2236`), while the wrong-site case has its own string
(`link.unsupported`, `Door.Refused`, `:2247`). So a person who pastes a sentence is told their link is from
an unsupported site, which is not what happened and sends them to check the site instead of the text.
**Fix: copy.** Applied in this patch — `paste.invalid` now says the text is not a link and names the two
things that work.

**2.2 The field is locked for the whole scan** (`LinkBox.IsEnabled = !scanning`, `:2549`) while the button
stays enabled and inert (`if (_scanning) return;`, `:2230`). The button's own label explains the wait
(«بيفحص الرابط...», `:2550`), so the inert press is defensible; the locked field is not: a typo cannot be
fixed until the scan ends, and a long fetch on a bad connection is a minute of a dead field. **Fix (shell):**
keep the field enabled and ignore edits, or cancel the scan on the first keystroke and say so in place.

## 3. Pick a quality

**3.1 The size is welded into the option's label with three spaces and a dot** (`label += "   ·   " + size`,
`ShellView.xaml.cs:2568`). DLG-2 asks for the size right-aligned in its own column, and in RTL a welded run
reorders, so the sizes do not line up and comparing 720p against 1080p costs a read per row instead of a
glance down a column. **Fix (shell):** each option becomes a two-column row — quality `1*`, size `88`
right-aligned, LTR-isolated — and the recommended one carries «الأفضل» (DLG-3, FRM-4).

**3.2 The default is chosen by index, not by name** (`radios[Math.Clamp(chosen, ...)].IsChecked = true`,
`:2584`). Whatever `chosen` resolves to, the person sees a pre-selected radio with nothing saying why it is
pre-selected. FRM-4: the default is marked **and named in one word**. **Fix (shell):** put the word on the
row that is selected.

## 4. Start a download

**4.1 The progress bar is a layout property.** The fill is two `Grid` column widths driven by a converter
from `BarFraction` (`ShellView.xaml:473-474`, and the group bar at `:352-353`), so every progress tick runs a
layout pass on the row and the bar steps from value to value instead of moving. **Fix (shell):** a fixed
track with a fill whose `Scale.X` is set on the compositor, eased over 200ms (MOT-1 allows 200); nothing
re-measures, and the bar glides between readings.

## 5. Pause and resume

**5.1 The destructive action shares the cell with three safe ones.** On a compressed row the same 32px cell
is resume on one row, retry on the next, cancel on the next and open-folder on the next
(`DownloadRowVm.PrimaryAction`). TGT-8: a destructive control is never in the same cluster as the safe ones.
A mis-click one row up cancels a download that was queued seconds ago, with no undo. **Fix (shell):** cancel
leaves the compressed cell entirely — it lives in the open row's buttons and in the row menu.

## 6. A failure and the retry

**6.1 "The file is gone" is delivered as a modal, four times.** `ShowMessageAsync(_text["reason.file_gone"])`
at `:2018`, `:2028`, `:4481`, `:4491`, while the row itself already carries that reason and its state word.
A modal on top of a row that already says it is a second, blocking copy of one fact, and it dims the queue
for a condition the person did not ask about. **Fix (shell):** say it in place (`SayInPlace` already exists
and is used for the door refusal at `:2247` and the network reasons at `:2721`), and keep the dialog for the
one case that needs a decision — the challenge, where it offers the press.

**6.2 The challenge was worded two ways for one fact.** The row said «الموقع طلب تحقق. جرّب تاني بعد شوية أو
افتح اللينك في المتصفح.» — which offers "try again later" as an alternative to the browser step, for a state
where the app will not retry — while the dialog said «افتح الرابط في المتصفح، عدّي التحقق، وجرّب تاني هنا.»
(CPY-7: one fact, one wording). **Fix: copy.** Applied in this patch: the row now says
«الموقع طلب تحقق. افتح الرابط في المتصفح، عدّيه، وجرّب تاني هنا.» — 11 words, inside the 12-word row limit
`copy-check.py` enforces, and the same instruction as the dialog.

**6.3 "No qualities" named a cause that is not the only one.** `quality.none` said «مفيش جودات ظهرت على
الصفحة. جرّب تحديث الصفحة على الموقع أو رابط تاني.» — two sentences, and "refresh the page on the site"
assumes the person is looking at the site, which they are not; the page may simply not carry a link.
**Fix: copy.** Applied: «الصفحة دي مفيهاش جودات، جرّب رابط تاني أو افتحها في المتصفح.» — one sentence, two
actions that exist.

## 7. Open settings

**No defect found on this head.** The three cards, the label 17/24 at 600, the helper 15/20 at 600 in
`TextMuted`, the folder row with its own press, the quality mode and the speed cap all match
`docs/SETTINGS.md` v4 (`ShellView.xaml:719-800`).

---

## What this patch changes

Copy only, both languages, `src/Downseed.Copy/Text.cs`:
`paste.invalid`, `quality.none`, `reason.access_challenge`.

Gates on this head after the change: `copy-check` 113 row sentences, 0 new problems · `a11y-check` 0
findings · `style-check` at the floor · `bind-check` 0 unknown · `api-check` compiles · Core tests green.

## What belongs to other lanes

- **Shell:** 2.2, 3.1, 3.2, 4.1, 5.1, 6.1.
- **Engine:** nothing found on this walk that is not already a shell-side presentation.
