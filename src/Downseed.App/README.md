# Downseed.App

The WinUI 3 window. Everything a person sees and touches, and nothing that another project could own.

## Read first

`ShellView.xaml.cs` is 8,910 lines and holds every screen. Start from `InitializeAsync` (`:180`), then `WireEngine`
(the engine events), then `ShowPage` (navigation), then `ScanButton_Click` (the one workflow). The rest of the project is
separated by job; the list is below.

## Inputs and outputs

- In: the engine's snapshots, the site's records, `AppSettings` from disk, the command line (the harness modes).
- Out: a window, rows, dialogs, toasts, a tray icon, taskbar progress, and files opened or revealed.

## The files

| File | What it owns |
|---|---|
| `App.xaml.cs` | Process lifetime: the single-instance mutex, the command line, the unhandled-exception path. |
| `App.xaml` | Every token: colour, size, radius, spacing, the two font families, control brushes. Nothing else may hold a literal. |
| `MainWindow.xaml(.cs)` | The window, its size and place, closing to the tray, the minimum size. |
| `ShellView.xaml(.cs)` | The shell: six screens, the row list, dialogs, settings, the paint pass, the harness. |
| `BrowseScreenView.cs`, `SearchScreenView.cs`, `HomeHeader.cs`, `GroupHeaderVm.cs`, `Look.cs` | The screens that are built in code rather than XAML, and the one card they share. |
| `Notifier.cs`, `TrayIcon.cs`, `TaskbarProgress.cs` | The OS surfaces: a toast with actions, a tray icon that states the queue, the taskbar's progress. |
| `PosterLoader.cs`, `PosterDiskCache.cs` | Posters: fetch, decode, cache on disk with a 60 MB cap. |
| `SettingsStore.cs` | `settings.json`, and every field the app remembers. |
| `Diag.cs`, `Native.cs` | The log file, and the few P/Invokes. |
| `Converters.cs`, `Motion.cs`, `Shortcuts.cs`, `WrapPanel.cs` | Small UI helpers. |
| `QueueGroupsProposal.cs`, `SavedAnswer.cs`, `ChallengeProbe.cs` | Harness only, behind `#if DOWNSEED_SHOTS`. |
| `LoopbackMany.cs` | A loopback server for the perf harness. **Not guarded: it ships.** |

## Changing it safely

- The window is the only project that may reference `Microsoft.UI.*`.
- A new screen: a pane in Core, a view here, a destination in `ShowPage`/`ShowBrowse` and an entry in the rail.
  `handler-check`, `bind-check`, `resource-check`, `a11y-check` and `style-check` will each name what is missing.
- A new setting: `AppSettings`, `EngineSettings` if the engine needs it, the row and its helper, and `docs/SETTINGS.md`.
- The app cannot be built on Linux. `tools/api-check.sh` compiles the window's C# against a stubbed XAML, which catches a
  type error in a second; the real build runs on a Windows runner (`compile.yml`, or the `xaml` and `build` jobs).

## Traps

- The scan → quality → enqueue flow lives here, so it can only be tested through a still. Anything worth testing belongs
  in Core (`docs/ARCHITECTURE.md` section 9).
- `LoopbackMany` and the `--scroll-perf` path ship in a release build (`docs/DEAD-CODE.md` section 2).
- An unhandled exception ends the run: it is logged to the diag file and the process exits. Nothing is said to the person
  first, so a crash looks like a window that vanished. Do not set `Handled = true` to keep the app alive instead.
