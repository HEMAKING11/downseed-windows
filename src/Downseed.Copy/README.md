# Downseed.Copy

Every sentence the app can show, in Arabic and English, plus the number, size, duration and percentage formatting. No UI,
no decisions, no state beyond the language.

## Why the project is called Copy and not Text

It holds the type `Text`. A namespace named `Downseed.Text` shadows that type in every file inside `Downseed.X` (CS0118:
"'Text' is a namespace but is used like a type"). Six files failed that way on the first build. The `.csproj` says so, so
nobody renames it back.

## The files

| File | What it is |
|---|---|
| `Text.cs` | The type, the two tables (`Arabic`, `English`), `Pick`, `Reason`, `Say`, `Fill`, the Arabic count rules, `Size`, `Eta`, `Clock`, `Percent`, `Countdown`, and the placeholder rules. |
| `QueueTotals.cs` | The record the queue line is built from. |

## How to add a sentence

1. Add the key to **both** tables. The key is lowercase, dotted, and grouped by screen (`settings.`, `row.`, `reason.`).
2. Use the placeholders the sentence needs (`{count}`, `{folder}`, `{size}`, `{wait}`). A new placeholder needs a rule in
   `PlaceholderRules`, and a test fails if the catalogue asks for one that is not there.
3. Build. The generator turns the key into a typed member; a key that does not exist is a compile error at the call site.

`tools/copy-check.py` enforces the row-sentence rules (forbidden words, units, glued text, the twelve-word limit) and
`tools/a11y-check.py` enforces Arabic/English parity. Both run in `sh tools/gates.sh`.

## Changing it safely

- Never build a sentence in a view. `_text["key"]` or `_text.Say("key", values)`.
- Arabic counts have four shapes: one, two, three to ten, and eleven and up. `DownloadCount` is the one place that knows
  this for downloads; do not weld a numeral to a noun anywhere else.
- A reason sentence takes its values: `Text.Reason(code, values, arabicFallback)`.

## Traps

- `Text.Reason` falls back to `"Stopped: code."` in English when a code has no row, and `placeholder-check` only checks the
  26 codes that carry a value. A new code with no values and no row fails nothing and reads as a token
  (`docs/DEAD-CODE.md` section 3).
- 31 keys are in both tables and nothing reads them (`docs/DEAD-CODE.md` section 1.1).
