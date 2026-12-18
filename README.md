# Downseed for Windows (WinUI 3)

The Windows app: WinUI 3 on Windows App SDK 2.7.2, C# on .NET 8. Arabic RTL by default, English available.
Dark Fluent shell, right-side navigation, downloads built from rows.

## Projects

| Project | Target | What it is |
| --- | --- | --- |
| `src/Downseed.App` | net8.0-windows | The WinUI 3 window, navigation, downloads screen, settings. |
| `src/Downseed.Core` | net8.0 | Row view models, copy (Arabic/English), number formatting. No UI dependency, tested on Linux. |
| `src/Downseed.Site` | net8.0 | The site integration: page fetch, download page, quality list, gateway chain, direct CDN link. |
| `src/Downseed.Engine` | net8.0 | The download engine behind `IDownloadEngine`, with 312 tests of its own. |
| `tests/*` | net8.0 | Unit tests: 276 for Core and 298 for Site, all green on Linux. |

The shell talks to the engine only through `IDownloadEngine`: rows arrive as immutable snapshots on a worker
thread, and the window never derives a state from counters.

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

`Downseed.exe --mini-probe <dir>` does the same for the tray's panel, which is a borderless window of its own and so
never appears in a capture of the main window: two stills, one with a running queue and one with an empty one. What
the tray is for, and the rules it follows: [docs/TRAY.md](docs/TRAY.md).
