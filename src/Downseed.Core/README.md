# Downseed.Core

What a screen is showing, and the small rules that decide it, with no XAML anywhere. This is the project the Linux tests
run against, so anything that can live here should.

## What is in it

| Type | What it decides |
|---|---|
| `DownloadRowVm` | One row: 100+ derived properties, the menu entries, the accessible name, the glyph and its tone. |
| `CompletedRowVm` | One finished file in the library. |
| `BrowsePane`, `SearchPane` | A screen's load state, its four states, and its failure as a key. |
| `RowColumns` | The row's one column rule: what each column is at a given window width. Under test. |
| `Press` (`PressDecision.cs`) | What a press does when the engine already holds a row for the same file. |
| `Door`, `LinkShape` | Whether a pasted address may enter, and what address a text means. |
| `QueueMath`, `QueueGrouping`, `BatchPlanner`, `SeasonHave` | Totals, groups, a series batch, "you have 3 of 8". |
| `Resolving` | The words and the timing of a row that is still finding its file. |
| `Schedule`, `ShutdownWatch`, `DoneBurst` | The start/stop window, the shutdown countdown, a burst of finishes as one notification. |
| `SiteReason`, `SpaceCheck`, `ChipNav`, `Sizing`, `PosterFiles` | Small adapters and rules. |

## Inputs and outputs

- In: `DownloadRow` snapshots from the engine, records from the site, a `Text` for the current language.
- Out: properties a XAML template binds to, catalogue keys, and booleans that decide what is drawn.

## Changing it safely

- Every rule here has a test in `tests/Downseed.Core.Tests` (about 300 tests). `RowVmTests.cs` (863 lines) is the row's.
- If a decision needs a window, a dispatcher or a brush, it belongs in `Downseed.App`, not here. The project may not
  reference `Microsoft.UI.*`.
- Copy comes from `Text`; a new sentence is a new key, in both languages.

## Traps

- `Resolving.cs` and `DownloadRowVm.ProgressAutomationName` build a few sentences in code rather than reading the
  catalogue, so the C1 copy gate (which reads only `Downseed.App`) does not see them (`docs/DEAD-CODE.md` section 3).
- `DownloadRowVm.ShowPausedBars` is a constant `false` nothing binds.
