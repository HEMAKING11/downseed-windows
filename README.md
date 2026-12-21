# Downseed for Windows (WinUI 3)

The Windows app: WinUI 3 on Windows App SDK 2.7.2, C# on .NET 8. Arabic RTL by default, English available.
Dark Fluent shell, right-side navigation, downloads built from rows.

## Projects

| Project | Target | What it is |
| --- | --- | --- |
| `src/Downseed.App` | net8.0-windows | The WinUI 3 window: six screens, dialogs, tray, notifications, posters, settings, the screenshot harness. |
| `src/Downseed.Core` | net8.0 | The row view model, the panes, and the small rules with no UI in them. Tested on Linux. |
| `src/Downseed.Site` | net8.0 | The site integration: transport, page reading, search, browse feeds, series and seasons, the quality gateway chain. |
| `src/Downseed.Engine` | net8.0 | The download engine behind `IDownloadEngine`: queue, transfer, resume, integrity, retries, mirrors, host policy. |
| `src/Downseed.Copy` | net8.0 | The copy catalogue: every sentence, in Arabic and English, plus number and duration formatting. |
| `src/Downseed.Copy.Generator` | netstandard2.0 | The source generator that turns catalogue keys into typed members, so a missing key is a compile error. |
| `src/Downseed.Harness` | net8.0 | `downseed-engine`: the engine without a window, for CI. |
| `tests/*` | net8.0 | xunit: the Core, Site and Engine suites, all green on Linux. |

The shell talks to the engine only through `IDownloadEngine`: rows arrive as immutable snapshots on a worker
thread, and the window never derives a state from counters. How the projects relate, who owns which state, and where
each kind of change belongs: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Documentation

| Start here | What it is |
| --- | --- |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | The layers, the dependency direction, who owns state, the flows, the extension points, the invariants. |
| [docs/DECISIONS.md](docs/DECISIONS.md) | Every decision that shaped the tree, with the rejected alternative and what would reopen it. |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | What changed, per release. |
| [docs/DEAD-CODE.md](docs/DEAD-CODE.md) | What is dead, prepared and unreachable, or written twice, with locations. |
| [docs/README.md](docs/README.md) | Every other document, and when to read it. |

Each module has its own README: `src/*/README.md`, `tests/README.md`, `tools/README.md`, `installer/README.md`,
`.github/workflows/README.md`.

## Build

WinUI 3 cannot be built on Linux. The build runs on a Windows runner:

```
dotnet publish src/Downseed.App/Downseed.App.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

`.github/workflows/windows.yml` restores, runs the tests, publishes the app, takes the 1366x768 Arabic
screenshot and uploads both as the `downseed-win-x64` artifact.

## Git hooks

One guard, optional, for anyone who works on `main`:

    git config core.hooksPath tools/hooks

`tools/hooks/pre-push` refuses a push to `main` when you are standing on another branch, when the tree has uncommitted changes, or when `main` on the remote moved since your last fetch. It says which one failed. Other branches push as before. Nothing installs itself: a fresh clone has no hook until that one command runs.

## Installer

`installer/downseed.iss` (Inno Setup 6) turns the self-contained publish folder into
`DownseedSetup-<version>.exe`: a per-user install with no admin prompt, a Start Menu shortcut, an uninstall
entry and an uninstaller. The `build` and `package` jobs both make it, then install it silently, start the
installed copy, close it and uninstall it, and fail on anything left behind. Why an installer and not MSIX, and what the
SmartScreen warning means for a new user: [docs/INSTALLER.md](docs/INSTALLER.md).

## Screenshot mode

`Downseed.exe --shot <path.png> [--lang ar|en]` renders the downloads screen with three demo rows and exits.
It exists so the CI can capture the layout without a person clicking.
