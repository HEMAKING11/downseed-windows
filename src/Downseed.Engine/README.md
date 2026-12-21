# Downseed.Engine

The download engine: every byte, the queue, and the reasons a download stops. No window, no site, no sentences a screen
reads (with one exception, below).

## Its contract

`IDownloadEngine` in `Types.cs`. Four events (`RowAdded`, `RowChanged`, `RowRemoved`, `RowsReloaded`), add and preflight,
pause/resume per row and in bulk, restart, cancel, remove, clear and undo, retarget, completed-file lookups, settings,
shutdown. A row is an immutable `DownloadRow` snapshot: the window binds to the snapshot and never reads engine state.

## Inputs and outputs

- In: a `DownloadRequest` (a direct address, or a page address plus the quality the person picked), `EngineSettings`, and
  an optional `ILinkResolver` (the site layer) and `IMirrorSource`.
- Out: `DownloadRow` snapshots on a worker thread, `CompletedFile` records, `EngineDiagnostic` lines, and files on disk.
- On disk: the file itself, a `.part` file beside it while it runs, and the queue file
  (`%LOCALAPPDATA%\Downseed\queue.json`, or `EngineSettings.QueueFile`).

## The files

| File | What it owns |
|---|---|
| `DownloadManager.cs` | The loop, the tick, the transfer plan, the retry ladder, the commit, the queue file. 4,298 lines; read it with `Job.cs` open. |
| `Job.cs` | One download's mutable state, and the derived facts a row publishes (`StatusKey`, `CanPause`, `ResumeStateOf`). |
| `QueueStore.cs` | The queue file: version 2, temp + fsync + move, offsets read before the flush. |
| `RangeClient.cs` | The HTTP side of a transfer: ranges, one connection's lifetime, a fresh connection when a pooled one dies. |
| `ConnPolicy.cs` | How many connections a file gets, per host, with a ceiling and a step-down. Persists what a host allows. |
| `RetryLadder.cs`, `BusyBreaker.cs` | When to try again, and when a host has had enough. |
| `MirrorSource.cs` | The next server for a file when the one in use is gone. |
| `Integrity.cs` | Is this file what it says it is: container, length, tail, hash. |
| `FileNames.cs` | The final name: legal, unique, reserved, and long enough for the folder. |
| `AutoQuality.cs` | Ranking the qualities a page offers, for the "highest / lowest" setting. |
| `ScheduleWindow.cs` | Is the clock inside the person's start/stop window. |
| `Arabic.cs` | An Arabic sentence per reason code. **See the trap below.** |
| `WireTrace.cs` | One log sink that both HTTP stacks write to. The site layer references the engine only for this. |
| `Types.cs` | The public records and the interface. |

## Changing it safely

- A change to the transfer path: `tests/Downseed.Engine.Tests` (about 330 tests) runs against a local fake server and covers
  resume after a kill, disk full, a 404 mid-file, a refused range, a host that stops answering, and the integrity gate.
- A new reason code: add it to `Arabic.cs` **and** to `Text.cs` in both languages, or `placeholder-check` and `copy-check`
  fail. See `docs/ARCHITECTURE.md` section 7.
- Do not add a UI type, a page reader, or a package reference. The engine has no package references at all, and that is
  what lets it be tested on Linux in a second.

## Traps

- `Arabic.cs` is a second catalogue: 89 Arabic sentences, Arabic only. The window prefers `Text.cs` and falls back to this
  one, which is why an English failure with no catalogue row reads `Stopped: code.` (`docs/DEAD-CODE.md` section 3).
- `Downseed.Engine.csproj` references `Downseed.Copy` and no engine file uses it.
- `DownloadManager` owns ten jobs and `HandleFailureAsync` is over 500 lines. Extract before adding an eleventh
  (`docs/ARCHITECTURE.md` section 9).
