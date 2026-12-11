# Downseed for Windows (WinUI 3)

The Windows app: WinUI 3 on Windows App SDK 2.7.2, C# on .NET 8. Arabic RTL by default, English available.
Dark Fluent shell, right-side navigation, downloads built from rows.

## Projects

| Project | Target | What it is |
| --- | --- | --- |
| `src/Downseed.App` | net8.0-windows | The WinUI 3 window, navigation, downloads screen, settings. |
| `src/Downseed.Core` | net8.0 | Row view models, copy (Arabic/English), number formatting. No UI dependency, tested on Linux. |
| `src/Downseed.Site` | net8.0 | The site integration: page fetch, download page, quality list, gateway chain, direct CDN link. |
| `src/Downseed.Engine.Contracts` | net8.0 | The download-engine contract the shell codes against. |
| `src/Downseed.Engine.Fake` | net8.0 | Simulated engine used for shell development until the real engine lands. |
| `tests/*` | net8.0 | Unit tests (26 green on Linux). |

The real engine (`Downseed.Engine`) is written by another agent behind `IDownloadEngine`; the shell is built
against the contract and the fake until it lands.

## Build

WinUI 3 cannot be built on Linux. The build runs on a Windows runner:

```
dotnet publish src/Downseed.App/Downseed.App.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

`.github/workflows/windows.yml` restores, runs the tests, publishes the app, takes the 1366x768 Arabic
screenshot and uploads both as the `downseed-win-x64` artifact.

## Screenshot mode

`Downseed.exe --shot <path.png> [--lang ar|en]` renders the downloads screen with three demo rows and exits.
It exists so the CI can capture the layout without a person clicking.
