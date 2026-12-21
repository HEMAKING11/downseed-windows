# Decisions

Written 21 Dec 2026 at `47a0a13`. One entry per decision that shaped the tree, with the alternative that was rejected and
the thing that would reopen it. A decision here is not a preference: it is the reason a future change must argue with
something, and the entry says what it has to argue with.

Format: **D-nn** title. Why. Rejected. Where. Reopens if.

---

**D-01 WinUI 3 and C# on .NET 8 for the Windows app.**
Why: the engine, the site reader and the window are one language, so the Python engine could be ported and proven test by
test on Linux, and the window is a real Windows app with a tray icon, toast notifications and a one-file installer.
Rejected: the earlier Python + PySide6 build, whose QML layer was retired in Dec 2026 (its skin survives as the source of the
visual language in `STYLE.md`); a WebView or Electron shell, which is a browser engine to ship a downloader.
Where: `src/Downseed.App/Downseed.App.csproj`, `README.md`.
Reopens if: WinUI stops shipping, or a non-Windows build is wanted. Nothing in Copy, Engine, Site or Core would change.

**D-02 The engine runs in process, behind `IDownloadEngine`.**
Why: the bytes have to come from the person's own machine (the CDN wants the site as Referer), the queue has to survive a
kill, and every failure needs a sentence that names what actually happened. A downloader outside the process owns none of
that.
Rejected: handing downloads to IDM (removed Dec 2026), spawning an external downloader, letting a browser do it.
Where: `src/Downseed.Engine/Types.cs` (`IDownloadEngine`), `DownloadManager`.
Reopens if: a second platform needs the same engine. It would become a library, not change shape.

**D-03 A row is an immutable snapshot, published on a worker thread; the window marshals.**
Why: a half-written job cannot be drawn, and a screen that derives a state from counters invents one. This is the rule the
whole shell is built on.
Rejected: a shared mutable model, or `INotifyPropertyChanged` on the engine's own object.
Where: `DownloadRow` in `Types.cs`; `WireEngine`/`Dispatch` in `ShellView.xaml.cs`.
Reopens if: never for this engine. Any UI wants snapshots.

**D-04 The queue file is versioned, written temp + fsync + move, and its offsets are read before the flush.**
Why: a kill or a power cut must cost at most the bytes since the last save, never the file. A record written by a newer build
is never overwritten, because it is the only copy of the state. This was learned the hard way: the record once claimed bytes
the disk did not have, and a finished file carried a run of zeros that nothing could see.
Rejected: writing the record in place; `Flush(false)` on the writing handle.
Where: `Engine/QueueStore.cs`, `DownloadManager.SaveNow`.
Reopens if: the state moves into a database, in which case the durability rules move with it.

**D-05 The copy catalogue is C# code, and a source generator makes the keys compile-checked.**
Why: a missing key used to be painted and spoken as the key itself, and English could lag Arabic silently. With generated
members, a key that does not exist is a compile error at the call site.
Rejected: `.resw` resources; string literals at the call site; a dictionary looked up by string.
Where: `src/Downseed.Copy/Text.cs`, `src/Downseed.Copy.Generator/TextKeysGenerator.cs`.
Reopens if: the copy is handed to someone who does not build the app. Then a `.resw`/`.po` handoff is the right shape and the
generator reads that file instead.

**D-06 Arabic is the source of truth, English is a full second set.**
Why: the person who reads this app reads Arabic, and a machine translation of a failure sentence is worse than no second
language. English is written as English, never translated word for word.
Where: the two tables in `Text.cs`; the C2 parity gate in `tools/a11y-check.py`.
Reopens if: a third language is added. The tables become one table per language and the generator is unchanged.

**D-07 The Arabic type floor is 15px at weight 600.**
Why: measured on Noto Sans Arabic at 1:1, below 15px the dot above ن merges with the dot pair above ي, and the hook of ح
closes into ع. A size the alphabet cannot survive is not a smaller version of the app.
Rejected: the 11-14px scale that fitted twenty rows. Twenty rows at a legible pitch does not fit 768px, so the count moved
with the size.
Where: `STYLE.md` section 1 and section 5 D; `UX-STANDARD.md` TYP; the size tokens in `App.xaml`; `tools/style-check.py`.
Reopens if: a different Arabic face is chosen. Re-measure; do not reuse these numbers.

**D-08 The queue row is two lines, 45px at rest and 52 when it has a sentence to carry.**
Why: ten columns on one line forced the title to be cut ("متوقف مؤ…"), and English is longer still. The numbers moved to a
second line, and the drop order for a narrow window follows from that.
Rejected: one line with ten columns; a card with a poster (a phone feed at desktop density).
Where: the row template in `ShellView.xaml`; `UX-STANDARD.md` 23.1 and 23.2; `Core/RowColumns.cs`.
Reopens if: the row needs a fourth fact, or the window's minimum width drops below the row's own minimum.

**D-09 One accent, from a closed list of uses; every other colour, size, radius and spacing comes from a token.**
Why: the accent was decoration on seven quality chips, where it carried no information and fought the error text below it.
Rejected: a per-quality colour; a second accent button; a literal colour in a view.
Where: `STYLE.md` section 5; `App.xaml`; `tools/style-check.py`, `tools/control-accent-check.py`.
Reopens if: never. A new use is a change to `STYLE.md` first.

**D-10 The door: a page from a site the app does not read is refused before anything is created for it.**
Why: a row that exists and cannot work is a defect the person has to clean up. The refusal is a sentence on the line above
the list, in place, not a dialog.
Rejected: create the row and fail it later.
Where: `Core/Door.cs`, `ScanButton_Click`, catalogue key `link.unsupported`.
Reopens if: a second site is supported. The door becomes a list of sites, not a single host.

**D-11 The site's own access check is not faked.**
Why: a solver that pretends to solve is worse than a sentence that says the site refuses us. The experiment on 15 Dec
(`docs/cloudflare-session.md`) proved the runner's address is not challenged and could not prove anything about the user's
network, so nothing was built on its silence. On 17 Dec the hidden WebView2 solver was removed: a check that asks for a
person is not answered by a browser nobody can see.
Rejected: a fake solver; a visible browser; a diagnostic build in the user's hands; replaying a cookie we cannot read.
Where: `Site/ChallengeSession.cs` (the extension point and the rules it keeps), `Site/PageFetch.cs`. **The interface has no
production implementation today** (see `docs/DEAD-CODE.md` section 2), **and it stays on purpose**: the branch it guards is
the one place a future solver plugs in, and deleting it would mean writing the same three pieces again the day the site
starts challenging the user's own network (main's decision, 2026-12-21). It is a seam with a written reason, not a
half-built feature.
Reopens if: the site answers a plain client on the person's own network, proven by a probe on that network.

**D-12 A test that no job runs is not a test, and the build fails on one.**
Why: the site tests were compiled on every push for hours and run by nothing; the Core tests ran only on a developer's
machine. Both are now jobs, and a test project that no job runs fails `dotnet-gates` by name.
Where: `windows.yml`, job `dotnet-gates`.
Reopens if: never.

**D-13 The engine suite is sharded by a closed list of test class names.**
Why: a class belongs to a shard by its name and never by chance, so the split is stable and a slow class can be moved by
hand. The alternative, splitting by measured duration, moves between runs and hides a regression inside a shard boundary.
Cost: a new test class has to be added to one of the two filters by hand, and nothing checks that it was. That is recorded in
`docs/DEAD-CODE.md` section 4.
Where: `windows.yml`, jobs `engine-tests-a` and `engine-tests-b` (lines 253-360).
Reopens if: the filters are generated from the test assembly, or a trait replaces the list.

**D-14 A push costs Linux minutes; a Windows run is asked for.**
Why: GitHub bills a Windows runner at twice the minutes, and a month went in a day because every push ran the library tests
and the compile check on Windows. `linux.yml` runs on every push; `windows.yml` is dispatch-only.
Where: `docs/COST.md`, `linux.yml`, `windows.yml`, `compile.yml`.
Reopens if: the allowance changes, or a Windows-only failure starts reaching main.

**D-15 Inno Setup, per user, no elevation.**
Why: MSIX with a self-signed certificate asks a first-time user for an administrator prompt and a certificate import before
anything runs. An unsigned `.exe` asks for one SmartScreen warning and then installs. The full comparison is in the document.
Rejected: MSIX (the certificate step), a portable zip alone (no shortcut, no uninstaller).
Where: `installer/downseed.iss`, `docs/INSTALLER.md`.
Reopens if: a code-signing certificate is bought. Then MSIX and a signed `.exe` both become viable and the table is re-run.

**D-16 One instance, a tray icon, and closing the window hides it while there is work.**
Why: a queue that keeps downloading with the window closed is the point of a download manager, and a second instance would
fight over the queue file. Quitting is a separate, deliberate action.
Rejected: closing exits; a second instance opening a second window; a service.
Where: the named mutex in `App.xaml.cs`, `TrayIcon.cs`, the `AppWindow.Closing` handler in `MainWindow.xaml.cs`.
Reopens if: the queue moves out of the process.

**D-17 Shutdown-when-done is off at every launch, and its countdown is never zero.**
Why: a silent shutdown is the one bug that loses someone's unsaved work. The switch lives on the window for the session and
is never written to disk (ruling 12), so a launch cannot inherit it. Cancelling also turns it off, because "not now" means
not now.
Rejected: persisting the switch; a zero-second countdown; shutting down without a cancellable countdown.
Where: `Core/ShutdownWatch.cs`, the comment on `AppSettings`, the settings row.
Reopens if: never. A person can turn it on again in one press.

**D-18 The schedule is two wall-clock times, checked as "did the moment pass", not "does the hour match".**
Why: a window that crosses midnight (start 01:00, stop 07:00) is the ordinary case, and a laptop asleep through the exact
minute must still fire on wake.
Rejected: comparing hour and minute equality; a scheduled task in Windows; a service.
Where: `Core/Schedule.cs`, `Engine/ScheduleWindow.cs`, the two `TimePicker` rows.
Reopens if: the app needs more than one window per day.

**D-19 The screenshot harness lives in the app, behind `DOWNSEED_SHOTS`.**
Why: a still is the only regression test the layout has, and it has to come from the real tree, not a mock. The harness also
drives the app (the films: paste, press, watch a file land), so the modes are part of the app's own code path.
Rejected: manual screenshots; a separate mock app; a UI automation script outside the tree.
Where: the `ShotsHarness` property and `DOWNSEED_SHOTS` constant in `Downseed.App.csproj`; the harness methods in
`ShellView.xaml.cs`; `tools/site-server.py` and `tools/film-server.py` for the pages and the bytes.
Cost: three harness files are guarded and compile out; `LoopbackMany` and the `--scroll-perf` path are **not** guarded and
ship (see `docs/DEAD-CODE.md` section 2).

**D-20 The gates are static checks that run in seconds, not a review by eye.**
Why: every rule the standards lane wrote is a rule a person will break by accident. A static check names the file and the
line in a second, before a Windows runner is spent, and `tools/gates.sh` runs the whole list so a gate is not something to
remember.
Rejected: a screenshot-only review; a checklist in a document; a gate that only runs in one dispatch mode.
Where: `tools/*.py`, `tools/gates.sh`, the `gates` job.
Reopens if: a rule cannot be expressed statically. Then it becomes a frame a person reads, and the standard says which.

**D-21 The copy project is called `Copy`, not `Text`.**
Why: it holds the type `Text`, and a namespace named `Downseed.Text` shadows that type in every file inside `Downseed.X`
(CS0118). Six files failed that way on the first build.
Rejected: renaming the type; a `using` alias in every consumer.
Where: `src/Downseed.Copy/Downseed.Copy.csproj`, which says this in a comment so nobody "tidies" the name back.
