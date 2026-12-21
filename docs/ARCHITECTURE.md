# Architecture

Written 21 Dec 2026 at `47a0a13`. The tree is 221 C# files and 53,795 lines. If a type named here has moved, the map
is stale: fix the map in the same commit that moves it, the same way the gates are fixed with the code they guard.

Read this before changing anything structural. Read `docs/DECISIONS.md` for why the shapes below are the shapes below,
and `docs/DEAD-CODE.md` for what is known to be dead or half-built.

## 1. What the app does

Downseed downloads films and series episodes from one Arabic site. A person pastes a link or browses the site inside
the app, picks a quality, and the engine downloads the file to a folder with resume, integrity checks and retries.
Windows, WinUI 3, Arabic RTL first, English a full second language.

## 2. The map

| Path | Lines | What it is |
|---|---|---|
| `src/Downseed.Copy` | 1,297 | The copy catalogue: every sentence the app can show, in Arabic and English, plus number and duration formatting. |
| `src/Downseed.Copy.Generator` | 224 | A Roslyn source generator that reads the catalogue and emits a typed key surface, so a missing key is a compile error. |
| `src/Downseed.Engine` | 8,565 | The download engine: queue, transfer, resume, integrity, retry ladder, mirrors, host policy, persistence. |
| `src/Downseed.Site` | 5,394 | The site: transport, page reading, search, browse feeds, series and seasons, the quality gateway chain. |
| `src/Downseed.Core` | 2,472 | Presentation state and pure rules: the row view model, the panes, and the small decisions with no UI in them. |
| `src/Downseed.App` | 13,673 | The WinUI 3 window: six screens, dialogs, tray, notifications, posters, settings, the screenshot harness. |
| `src/Downseed.Harness` | 598 | `downseed-engine`, a console front end that drives the engine from a script so CI can prove downloads without a window. |
| `tests/*` | 21,421 | xunit: about 300 tests in each of the three projects (the exact number moves with every commit). Every one runs on Linux except the engine's timing and soak categories. |
| `tools/` | gates and servers | 9 python gates plus `api-check.sh`, the film and site servers the harness uses, the wrapper probe, the pre-push hook. |
| `installer/` | Inno Setup | `downseed.iss` plus the build and verify scripts. |
| `.github/workflows/` | 3,014 | `linux.yml` (push), `compile.yml` (lane pushes), `windows.yml` (23 jobs, dispatch only), `watch.yml`. |

## 3. Dependency direction

Read `→` as "references". Nothing may reference `Downseed.App`; `Downseed.Copy` references nothing.

```
Downseed.Copy      → (nothing)
Downseed.Engine    → Copy            (declared, and unused: see the table)
Downseed.Site      → Engine          (WireTrace only)
Downseed.Core      → Copy, Engine, Site
Downseed.App       → Copy, Core, Site, Engine
Downseed.Harness   → Engine, Site
tests/*            → the project under test (Engine.Tests also → Harness, Core)
```

The rule, in one line: **Copy is the floor, Engine knows nothing about the site, Site knows nothing about the window,
Core knows no XAML, and App is the only project that may touch a window.**

What each edge means, and the two places the graph is thinner than it looks:

| Edge | State |
|---|---|
| App → Core, Site, Engine, Copy | Intended. App is the composition root. |
| Core → Site, Engine, Copy | Intended: a pane is a site answer in presentation form, and a rule like `Press` reads engine snapshots. |
| Site → Engine | **Declared for one type**: `WireTrace`, the log sink. Nothing else crosses. A shared diagnostics type would remove the edge. |
| Engine → Copy | **Declared and unused.** No engine file names `Downseed.Copy`. Either the engine starts reading the catalogue or the reference goes. |
| Engine → anything else | Nothing. The engine has no package references at all. |
| Copy → anything | Nothing. It is a leaf. |

## 4. The layers

### 4.1 Downseed.Copy: the words

Owns every sentence a person reads, in both languages, plus `Size`, `Eta`, `Clock`, `Percent`, `Countdown` and the Arabic
count rules. `Text` is a class with one instance per language; `Text.Pick` (the indexer) returns the key itself when a
lookup misses, which is why the generator exists.

Must not: know about downloads, files, the site, or XAML. It formats; it does not decide.

### 4.2 Downseed.Copy.Generator: the keys

Reads the two switch tables in `Text.cs` and emits `TextKeys` members, so `_text.RowPause` compiles and `_text["row.pause"]`
with a typo does not. It reports an error (DSC001) rather than generating nothing when it cannot read the tables, because an
empty surface would compile.

### 4.3 Downseed.Engine: the bytes

Owns the queue and every byte on disk. The public surface is `IDownloadEngine` in `Types.cs`: four events, add, preflight,
pause/resume/pause-rows/resume-rows, restart, cancel, remove, clear/undo, retarget, bulk, completed-file lookups, settings
and shutdown. A row is an **immutable `DownloadRow` snapshot**; the window binds to the snapshot and never reads engine state.

Inside, one class does most of the work: `DownloadManager` (4,298 lines) owns the loop, the tick, the transfer plan, the
retry ladder, the commit and the queue file. Its collaborators are already extracted: `ConnPolicy` (per-host connections and
ceilings), `RetryLadder`, `BusyBreaker`, `MirrorSource`, `Integrity`, `FileNames`, `RangeClient`, `QueueStore`, `Job`,
`AutoQuality`, `Arabic`, `WireTrace`.

Must not: name a UI type, read a page, or know what a screen looks like. It publishes state tokens (`StatusKey`,
`ReasonCode`) and values; the words are Copy's job, with the exception recorded in `docs/DEAD-CODE.md` §3.

Tested by: `tests/Downseed.Engine.Tests` (312 tests, 66 files) against a local fake server, and by `downseed-engine` in CI.

### 4.4 Downseed.Site: the page

Owns the site. `SiteHttp` is the only transport; `PageFetching` is the one place a page is fetched, retried and classified
(a fault is retried, an answer is not). `Gateway` walks the download page's servers to a direct address. `Search`,
`BrowseRows`, `FeedRows`, `Series`, `SeasonLoad`, `Listing`, `Discovery`, `Scraper` read markup into records. `SiteWorkflow`
is the facade the window calls, and it caches the links it has already read for a page.

State: almost none. `ChallengeSession` holds one cleared check per session; `ManualGate` holds one pending person decision.

Must not: touch a window, write a file, or format a sentence for a person. Failures come back as `SiteFailureKind`, which
Core turns into a catalogue key.

Tested by: `tests/Downseed.Site.Tests` (298 tests) over saved pages in `Fixtures/`, no network.

### 4.5 Downseed.Core: the screen's state, without the screen

Owns what a screen is showing and the small rules that decide it:

| Type | What it is |
|---|---|
| `DownloadRowVm` | One row's state and presentation: 100+ derived properties, the menu entries, the accessible name. |
| `BrowsePane`, `SearchPane` | A screen's load state, its four states, and its failure as a key. |
| `RowColumns` | The row's one column rule: what each column is at a given window width (see `docs/DEAD-CODE.md` for the history). |
| `Press`, `Door`, `LinkShape` | What a press does with a duplicate row; what a pasted address is; whether the door opens. |
| `QueueMath`, `QueueGrouping`, `BatchPlanner`, `SeasonHave` | Totals, groups, the series batch, the "you have 3 of 8" count. |
| `Resolving`, `Schedule`, `ShutdownWatch`, `DoneBurst` | The words and timing of a row that is still resolving; the start/stop window; the shutdown countdown; a burst of finishes as one notification. |
| `SiteReason`, `SpaceCheck`, `ChipNav`, `Sizing`, `PosterFiles`, `CompletedRowVm` | Small adapters and rules. |

Must not: reference `Microsoft.UI.*`. It is the boundary the shell tests run against on Linux.

Tested by: `tests/Downseed.Core.Tests` (276 tests), including `RowVmTests` (863 lines) for the row.

### 4.6 Downseed.App: the window

Owns the window and nothing else's state. `ShellView.xaml.cs` (8,910 lines) is a partial class holding every screen, the
engine wiring, the pending row's clock, the paint pass, the settings page, the tray, the notifications and the harness.
The rest of the project is separated: `MainWindow`, `App` (process lifetime, single instance, command line), `Notifier`,
`TrayIcon`, `TaskbarProgress`, `PosterLoader` + `PosterDiskCache`, `SettingsStore`, `Diag`, `Native`, `Look` (the one card),
`Converters`, `Motion`, `Shortcuts`, `WrapPanel`, `BrowseScreenView`, `SearchScreenView`, `HomeHeader`, `GroupHeaderVm`.

Must not: parse HTML, write the queue file, or hold a rule the tests could own. Everything that can live in Core should.

Harness-only files are compiled out of a release build with `#if DOWNSEED_SHOTS`: `QueueGroupsProposal`, `SavedAnswer`,
`ChallengeProbe`. `LoopbackMany` is **not** guarded and ships (see `docs/DEAD-CODE.md` §2).

Tested by: nothing directly. The window's logic is tested only through Core, which is why anything worth testing belongs there.

### 4.7 Downseed.Harness: the engine without a window

`downseed-engine` adds a download from the command line, watches it, prints one line per row and exits with a code. CI uses
it for the chain, the films, the archive proof and the kill/resume runs. It also serves files (`ServeCommand`) for those runs.

## 5. Who owns state

| State | Owner | Where | Lifetime |
|---|---|---|---|
| The queue, the bytes, the part files | Engine | `Job` (mutable, under `_lock`), `DownloadManager` | Process, persisted by `QueueStore` |
| The queue file | Engine | `%LOCALAPPDATA%\Downseed\queue.json` (or `EngineSettings.QueueFile`) | Disk, version 2, written temp + fsync + move |
| What a row looks like right now | Engine | `DownloadRow` snapshot, published on `RowChanged`/`RowAdded` | One event |
| What a screen shows | Core | `DownloadRowVm`, `BrowsePane`, `SearchPane` | Process |
| The person's settings | App | `%LOCALAPPDATA%\Downseed\settings.json` via `SettingsStore` | Disk |
| Window size and place | App | `AppSettings.WindowWidth/Height/X/Y` | Disk |
| Recent links | App | `AppSettings.RecentLinks` (five) | Disk |
| The poster cache | App | `PosterDiskCache` under the local app folder, 60 MB cap | Disk |
| A cleared site check | Site | `ChallengeSession` | Process |
| A pending person decision on the site | Site | `ManualGate` | Until answered |
| Shutdown-when-done | App | window field only, never written | Session |
| The harness's flags | App | `App` statics, parsed from the command line | Process |

## 6. The three flows

### 6.1 A press

1. `LinkBox` text → `LinkShape.Read` (what address does this text mean) → `Door.Allowed` (a file address, or a page on the
   site; anything else is refused here, before a row exists, with `Door.Refused`).
2. `ScanButton_Click` → `BeginResolving`: a **pending row** is drawn with its own clock (`RowClock`), because no bytes exist
   yet and a number that moves plus a sentence that names the work is the honest thing to show.
3. The scan runs in the site layer (`SiteWorkflow.ScanAsync` → `Gateway`), reporting a server marker as each server's walk
   starts. `Resolving.Working` words the row, changing at ten seconds and again at twenty.
4. `PickQualityAsync` opens the one dialog, preselecting with `AutoQuality.Pick` (the saved quality mode). A series goes
   `TrySeriesAsync` → `PickEpisodesAsync` (season and episodes) → one add per episode.
5. `EnqueueAsync` → `IDownloadEngine.AddAsync` → the engine's row **takes over** the pending row in place (`AddRow`), so the
   clock is continuous and the row does not vanish and reappear.
6. The engine runs the job, publishes `DownloadRow` snapshots; `UpdateRow` applies them to the row view model on the UI
   thread, and `QueuePaint` coalesces one paint pass per frame.

### 6.2 A restart

`StartAsync` reads the queue file, restores each record as **paused** (nothing resumes on its own), rebuilds chunks and byte
positions from the part file, and raises `RowsReloaded`. A record written by a newer build is never overwritten: it is put
aside and the row says so.

### 6.3 A finished file

The transfer ends → the integrity gate (`Integrity`) → a readback of the tail → `CommitAsync` reserves the final name and
moves the part file → `RecordCompleted` → `FileCompleted` → the shell refreshes the library. The row says done only after the
bytes are verified; a file that disappears later says so (`file_gone`).

## 7. Extension points

| I want to | Touch | What will tell me I got it wrong |
|---|---|---|
| Add a screen | a pane in Core, a view in App, a destination in `ShellView.ShowPage`/`ShowBrowse` and the nav rail | `bind-check`, `a11y-check`, `style-check`, `handler-check` |
| Add a sentence | both tables in `src/Downseed.Copy/Text.cs` | the generator (compile error), `a11y-check` C2 parity, `copy-check` |
| Add an engine reason | `Engine/Arabic.cs` **and** `Text.cs` `reason.*` in both languages | `placeholder-check`, `copy-check`, `a11y-check` |
| Add a setting | `AppSettings` (SettingsStore), `EngineSettings`, the row and its helper in the settings card, `docs/SETTINGS.md` | `resource-check`, `handler-check`, the settings tests |
| Add an engine capability | `IDownloadEngine` + `DownloadManager` | `tests/Downseed.Engine.Tests` |
| Add a site reader | `Downseed.Site` + a saved page under `tests/Downseed.Site.Tests/Fixtures` | `tests/Downseed.Site.Tests` |
| Change what a row shows | `DownloadRowVm` + the template in `ShellView.xaml` | `row-field-check`, `a11y-check` |
| Add a test class | `tests/...` **and** a shard filter in `windows.yml` | nothing (see `docs/DEAD-CODE.md` §4) |
| Add a colour, size, radius or spacing | the token block in `App.xaml` | `style-check`, `control-accent-check` |
| Add a XAML event handler | the XAML and the code-behind | `handler-check` |
| Add a `StaticResource` key | `App.xaml` | `resource-check` |

## 8. Invariants

1. **A row is a snapshot.** The window never reads engine state; it binds to `DownloadRow`. A half-written job cannot be drawn.
2. **One dispatch.** Every engine event is marshalled to the UI thread once, in `WireEngine`, through `Dispatch`.
3. **The queue file is durable.** Offsets are read before the flush; the file is written temp, fsynced, moved. A kill costs
   at most the bytes since the last save.
4. **Copy is owned by the catalogue.** A screen renders a key, not a sentence. The two known exceptions are in
   `docs/DEAD-CODE.md` §3.
5. **One accent, and tokens only.** No colour literal outside `App.xaml`; no size, radius or spacing outside the scale.
6. **Nothing below 15px**, and every text element sets its line height. The floor is measured on Noto Sans Arabic.
7. **Every interactive control has a name**, and the row's name carries its state and its reason.
8. **A page the app does not read is refused at the door**, before a row exists.
9. **Done means verified.** A row says done only after the integrity gate and the readback.
10. **The gates are the definition of done.** `sh tools/gates.sh` before a push; CI runs the same list.

## 9. Where the seams are thin

Recorded here rather than fixed here; the details and the locations are in `docs/DEAD-CODE.md`.

- `ShellView.xaml.cs` is 8,910 lines and is still the application layer: the scan → quality → enqueue flow lives in the
  window, so it can only be tested through a screenshot.
- `DownloadManager` is 4,298 lines and `HandleFailureAsync` is over 500 of them.
- The site layer references the engine for one log type.
- The engine references Copy and uses none of it.
- There are two catalogues for the same 89 sentences: `Engine/Arabic.cs` (Arabic only) and `Text.cs` (both languages).
- `Core/Resolving.cs` and `DownloadRowVm` build a few sentences in code rather than reading the catalogue.

## 10. Build, gates and CI

```
sh tools/gates.sh                      # every gate, in the order CI runs them
dotnet test tests/Downseed.Core.Tests  # the row and the rules
dotnet test tests/Downseed.Site.Tests  # the page readers, over saved pages
dotnet build Downseed.sln              # the library half; the App project is not in the solution
```

The window needs Windows:

```
dotnet build   src/Downseed.App/Downseed.App.csproj -c Release -p:Platform=x64
dotnet publish src/Downseed.App/Downseed.App.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

The gates: `style-check` (the ten mechanical checks), `a11y-check` (names, keyboard, RTL, contrast, copy), `copy-check`
(forbidden words and the twelve-word limit on row sentences), `placeholder-check` (a reason code's values reach the
catalogue), `bind-check` (`x:Bind` names exist), `resource-check` (`StaticResource` keys exist), `control-accent-check`,
`handler-check` (a XAML handler has a method with that signature), `api-check` (the window's C# compiles against a stubbed
XAML), and the two Linux test projects.

The workflows:

| File | Trigger | What it proves |
|---|---|---|
| `linux.yml` | push to main | gates, `api-check`, Core and Site tests. Costs 4 to 6 billed minutes (see `docs/COST.md`). |
| `compile.yml` | push to `lane/windows` | the app's C# compiles, nothing else. Exists so a shots cycle is not the first compiler. |
| `windows.yml` | dispatch only | 23 jobs: gates, the app build, the XAML compile, the two engine shards, timing, soak, challenge, probes, stills, package, announce, retry-tone, perf, chain, pages, wrapper, build, repeat, report, live-engine, speed, mem. |
| `watch.yml` | every 30 minutes | one link, one attempt: whether the site has started answering the wrapper at all. A red run here is the site answering, not a broken build. |

Packaging: `installer/downseed.iss` (Inno Setup 6) turns the self-contained publish folder into a per-user
`DownseedSetup-<version>.exe`. Why not MSIX, and what SmartScreen means for a first-time user: `docs/INSTALLER.md`.

## 11. The documents

| File | What it is |
|---|---|
| `docs/ARCHITECTURE.md` | This file. |
| `docs/DECISIONS.md` | Every decision that shaped the tree, with the rejected alternative and what would reopen it. |
| `docs/CHANGELOG.md` | What changed, per release, in Keep a Changelog form. |
| `docs/DEAD-CODE.md` | What is dead, half-built, or written twice, with locations. Not fixed here. |
| `docs/UX-STANDARD.md` | The 22-section UX standard, with the numbered rules (LAY, TYP, COL, FRM, KBD, CPY, ...). |
| `docs/UX-AUDIT-2026-12-16.md` | The scored audit of every screen against that standard. |
| `docs/STYLE.md` | The visual system: sizes, spacing, elevation, radii, colour, motion, icons, density. |
| `docs/SETTINGS.md` | The settings screen spec, in Arabic, which the screen is measured against. |
| `docs/search-and-settings-spec.md` | Search's four states and the settings rows, as ruled on 15 Dec. |
| `docs/INSTALLER.md` | The installer, and why it is not MSIX. |
| `docs/COST.md` | What a CI run costs, and the rule that follows. |
| `docs/cloudflare-session.md` | The site's access check: what was proven, what was not, and what was built instead. |
| `docs/after-tonight.md` | Where the grouped downloads list stopped on 15 Dec, and what is left. |
