# Installer

`downseed.iss` (Inno Setup 6) turns the self-contained publish folder into `DownseedSetup-<version>.exe`: per user, no
administrator prompt, a Start Menu shortcut, an uninstall entry and an uninstaller.

## The scripts

| File | What it does |
|---|---|
| `downseed.iss` | The script. `AppId` is fixed: a new value installs a second copy beside the first instead of upgrading. |
| `build-installer.ps1` | Compiles the script against a published folder. |
| `verify-install.ps1` | Installs silently, starts the installed copy, closes it, uninstalls it, and fails on anything left behind. |

## Where things go

Program files in `%LOCALAPPDATA%\Programs\Downseed`; settings and the queue in `%LOCALAPPDATA%\Downseed`; downloads
wherever the person picked, and the uninstaller never touches them. The full table, and the SmartScreen warning a first-time
user sees, are in `docs/INSTALLER.md`.

## Why not MSIX

Because MSIX with a self-signed certificate asks for an administrator prompt and a certificate import before anything runs,
and an unsigned `.exe` asks for one SmartScreen warning. The comparison is in `docs/INSTALLER.md`.

## Changing it safely

Bump `<Version>` in `src/Downseed.App/Downseed.App.csproj` and the script follows it. Both the `build` and `package` jobs
run the verify script, so a broken installer fails the job, not the person.
