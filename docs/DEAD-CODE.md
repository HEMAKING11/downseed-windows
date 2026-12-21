# Dead code, half-built paths, and code written twice

Written 21 Dec 2026 at `47a0a13`. **Nothing in this file is fixed here.** It is the list a person needs before they trust
the tree: what is dead, what is prepared and unreachable, what was specified and never built, and what exists twice. Each
item has its location so it can be checked, and each one says what it would take to remove it.

## 0. How this list was made, and how to re-run it

- Every private and public member of `ShellView.xaml.cs` was counted against its uses in `src`, `tests` and the XAML. A
  member with one occurrence (its declaration) and no XAML reference is dead; a member referenced only from XAML is a
  handler and is not dead.
- Every catalogue key in `Text.cs` was checked for a literal use in `src`, `tests` and the XAML, and for the two keys that
  are built at runtime (`"status." + StatusKey`, `"reason." + code`), against the values the engine can actually produce.
- Every project reference was checked for a use of the referenced assembly.
- Every `#if DOWNSEED_SHOTS` region was listed, and every harness entry point was checked for a guard.
- The settings screen was compared against `docs/UX-AUDIT-2026-12-16.md` section 11.2 ("Never built").

To re-run the member scan, from the repository root:

```
python3 - <<'PY'
import re, glob
src = {p: open(p, encoding="utf-8").read() for p in glob.glob("src/**/*.cs", recursive=True)}
all_text = "\n".join(src.values()) + "".join(open(p, encoding="utf-8").read() for p in glob.glob("src/**/*.xaml", recursive=True))
t = src["src/Downseed.App/ShellView.xaml.cs"]
names = {m.group(1) for m in re.finditer(r"^\s*(?:private|public|internal|protected)(?:\s+(?:static|readonly|sealed|async|partial|override|extern))*\s+[\w\.<>\[\]\(\), ?]+?\s+(\w+)\s*(?:\(|=>|;|=)", t, re.M)}
print(sorted(n for n in names if len(re.findall(r"\b" + re.escape(n) + r"\b", all_text)) <= 1))
PY
```

Anything that prints here is either dead or an XAML handler whose name is spelled differently in the XAML. Check the XAML
before deleting.

## 1. Dead members (verified)

| Where | What | Why it is dead | To remove |
|---|---|---|---|
| `src/Downseed.Core/DownloadRowVm.cs:697` | `public bool ShowPausedBars => false;` | A constant `false`. It is in the PropertyChanged batch (`:869`) and nothing binds it: no XAML file mentions it and no code reads it. It used to be bound and the binding went. | Delete the property and its `nameof` entry. If the paused-bars state comes back, put it in the template behind a converter, not as a property that always says no. |
| `src/Downseed.Core/CompletedRowVm.cs:43` | `public string FolderActionName => _text["files.openFolder"];` | Nothing reads it, in `src`, `tests` or the XAML. `bind-check` proves a bound name exists; nothing proves a property is bound. | Delete, or bind it where the finished row's folder button names itself. |
| `src/Downseed.App/ShellView.xaml.cs:4308` | `private void RowsList_ItemClick` | An empty handler, wired in the template. It exists to document that a single click on a row selects and does nothing else. | Remove the `ItemClick` attribute from the `ListView` and keep the comment where the behaviour is decided (`RowsList_KeyDown` and `Card_DoubleTapped`). |
| `src/Downseed.Engine/Downseed.Engine.csproj:13` | `<ProjectReference Include="..\Downseed.Copy\Downseed.Copy.csproj" />` | No engine file names `Downseed.Copy`. The edge exists and carries nothing. It is also the edge that makes the "the two cannot call each other" comment in `Text.cs` wrong. | Delete the reference, or have the engine read the catalogue instead of carrying its own (`Engine/Arabic.cs`). |

### 1.1 Catalogue keys nothing reads: 31

Both languages carry each of these, so the Arabic/English parity gate passes and the copy gate has nothing to object to. A
key is dead when nothing in `src`, `tests` or the XAML names it and it is not one of the two keys the app builds at runtime.

| Key | Where it lives |
|---|---|
| `downloads.subtitle` | `Text.cs` |
| `eta.left` | `Text.cs` |
| `nav.library` | `Text.cs` |
| `notif.blocked.policy` | `Text.cs` |
| `notif.unavailable` | `Text.cs` |
| `quality.scanFailed` | `Text.cs` |
| `quality.subtitle` | `Text.cs` |
| `reason.schedule_closed_noStart` | `Text.cs` |
| `restart.body` | `Text.cs` |
| `restart.cancel` | `Text.cs` |
| `restart.title` | `Text.cs` |
| `row.interrupted` | `Text.cs` |
| `row.pausedNote` | `Text.cs` |
| `row.restart` | `Text.cs` |
| `scan.noPage.body` | `Text.cs` |
| `scan.noPage.title` | `Text.cs` |
| `schedule.next.soon` | `Text.cs` |
| `schedule.next.today` | `Text.cs` |
| `schedule.stop.soon` | `Text.cs` |
| `schedule.stop.today` | `Text.cs` |
| `series.pickNone` | `Text.cs` |
| `series.qualityIs` | `Text.cs` |
| `series.qualityReset` | `Text.cs` |
| `settings.posterCache` | `Text.cs` (the row was removed; the cache stays) |
| `settings.posterCache.clear` | `Text.cs` |
| `settings.posterCache.cleared` | `Text.cs` |
| `settings.posterCache.note` | `Text.cs` |
| `settings.save` | `Text.cs` (`settings.saveFailed` is the one in use) |
| `shutdown.noChannel` | `Text.cs` |
| `shutdown.refused` | `Text.cs` |
| `summary.active`, `summary.downloads`, `summary.oneDownload` | `Text.cs` (three of the four `summary.*` keys) |

Two more are reachable and must not be deleted: `status.connecting` and `status.downloading` are built at runtime from
`Job.StatusKey`.

Removing a dead key means removing it from **both** tables, or the parity gate fails. That is the gate doing its job.

## 2. Prepared and unreachable (half-built)

| What | Where | State |
|---|---|---|
| The challenge solver | `src/Downseed.Site/ChallengeSession.cs` (`IChallengeSolver`, `Use`, `HasSolver`), `src/Downseed.Site/PageFetch.cs:99` | The interface, the session and the branch that uses it are all in place, and **nothing in the app registers a solver**: `ChallengeSession.Use` is called only from `tests/Downseed.Site.Tests/PageFetchRetryTests.cs`. So `HasSolver` is always false in the shipping app and the challenge branch never runs. The hidden WebView2 solver was removed on 17 Dec (commit `b5e2e26`), which was the right call; what is left is a socket with no plug. Either the next solver registers here or the branch goes with it. |
| A loopback HTTP server in the release build | `src/Downseed.App/LoopbackMany.cs` (122 lines) | **Not guarded by `#if DOWNSEED_SHOTS`.** Its only caller is `PerfMockAsync` (`ShellView.xaml.cs:5820`), which is reached from `--scroll-perf` (`App.xaml.cs:177-188`). A measurement harness and a socket server ship in every release. Guard the file and the method, the way `QueueGroupsProposal`, `SavedAnswer` and `ChallengeProbe` already are. |
| The perf mock path | `ShellView.PerfMockAsync`, `App.ScrollPerfDir` / `ScrollPerfBare` / `ScrollNoPaint` / `ScrollPerfRows` | The same: command-line flags and a code path in the shipping assembly. It is the one place the app opens a listener. |
| The row-details flyout | specified in `docs/UX-AUDIT-2026-12-16.md` section 17.4 | Not built. A running row opens its details, and there is no details surface; the smallest version is written down and waiting. |
| Settings features from the spec | `docs/UX-AUDIT-2026-12-16.md` section 11.2 | Built since the audit: notifications, speed cap, connections per file, the refused-notification state, the failed-save state. Still absent: **auto clean** (no row, and no copy in the catalogue at all), the **poster-cache row** and its clear button (the cache itself works; its four sentences are dead keys above), the "no saved posters" state, and the settings card's disk-space line. |
| The proposal screen | `src/Downseed.App/QueueGroupsProposal.cs` | A second implementation of the downloads list, drawn so the grouped list could be judged before it was wired. It is behind `#if DOWNSEED_SHOTS` and reachable only from `--shot-groups`, so it costs nothing in a release build. It is **not** dead; it is a proposal that should be deleted once the grouped list has been photographed and accepted. |

## 3. One behaviour, two implementations (live)

These are not dead: both copies run. They are the shape the review found two thirds of the UI defects in, so they are
listed with what would collapse them.

1. **Two catalogues for the same 89 sentences.** `src/Downseed.Engine/Arabic.cs` carries an Arabic sentence for every
   reason code; `src/Downseed.Copy/Text.cs` carries `reason.*` in both languages. The app prefers the catalogue
   (`Text.Reason`) and falls back to the engine's sentence, which is why `Text.Reason` has to take a sentence at all. The
   fallback in English is `"Stopped: code."` (`Text.cs:677`) for any code without a row, and `placeholder-check` cannot see
   a missing row for the 63 of 89 codes that carry no value.
   Collapse: the engine publishes the code and its values, the catalogue renders both languages, and the engine's Arabic
   catalogue is deleted.

2. **Sentences built in code, outside the catalogue gate.** `src/Downseed.Core/Resolving.cs` (`Working`, `Retrying`,
   `LongWait`, `ServerMark`) writes user-visible Arabic and English inline; so does `DownloadRowVm.ProgressAutomationName`
   (`DownloadRowVm.cs:670`). The C1 "no Arabic outside the catalogue" gate reads only `src/Downseed.App/*.cs`
   (`tools/a11y-check.py`, `app_cs`), so none of this copy is checked by it, by `copy-check`, or by `placeholder-check`.
   Collapse: take a `Text` instead of a `bool arabic`, and widen `app_cs` to `src/**/*.cs` minus the two catalogue files.

3. **A countdown with four renderers.** `Engine/Arabic.cs` (`Seconds`, `RetryCountdown`), `Copy/Text.cs` (`Countdown`),
   `Core/Resolving.cs` (`Retrying`) and the row's own `RetryText` all word a wait. The comment at `Text.cs:1240` says the
   two "cannot call each other", which is false: `Downseed.Engine.csproj` references `Downseed.Copy`, so the engine can call
   `Text.Countdown`. A test holds them together instead.
   Collapse: one renderer, in the catalogue, and the test becomes a test of the one.

4. **Two theme dictionaries that hold nothing.** `App.xaml` declares `Default` and `Light` dictionaries and leaves them
   empty, in an app whose `RequestedTheme` is `Dark`. Harmless, but it reads as a place where a light theme is half-done.
   Collapse: delete both, or fill them.

## 4. The one that will bite next: a new test class runs in no job

`windows.yml` jobs `engine-tests-a` (`:254`) and `engine-tests-b` (`:308`) select tests with a closed list of class names
inside `--filter "Category!=Soak&Category!=Timing&(FullyQualifiedName~A|FullyQualifiedName~B|...)"`. Today all 74
test-bearing classes in `tests/Downseed.Engine.Tests` appear in one of the two lists, so nothing is skipped now.

Add `ZebraTests.cs` and it is compiled, matched by neither shard, never executed, and CI stays green. `dotnet-gates` already
fails a test **project** that no job runs, with the comment "a test that runs nowhere is not a test"; the same rule is not
applied one level down, at the class.

Fix: a `tools/shard-check.py` that parses both filters and the `[Fact]`-bearing classes and fails by name on any class in no
shard, in the same style as the orphan-project check. Or replace the lists with a trait and one filter.

## 5. Documents that contradict the code

Not code, but the same class of problem: a reader trusts a document and is wrong.

| Where | What it says | What the code does |
|---|---|---|
| `docs/STYLE.md:29` | The family is `Segoe UI Variable Text` for everything, and "do not bundle a second display face in v1". | `App.xaml` bundles Noto Sans Arabic (OFL) and uses the brand face for Latin and digits. The 15px floor in the same document is measured on Noto, so the document's own measurements are of a face it says is not used. |
| `docs/STYLE.md:357, :382, :384` | Three captions at `11/18`. | Rule D in the same file forbids anything below 15px, and the gate enforces it. These three lines are the only places the retired size survives. |
| `docs/ARCHITECTURE.md` (this set) | Written against `47a0a13`. | It is a map. If a type moves, the map is wrong the moment it moves: fix it in the same commit. |
