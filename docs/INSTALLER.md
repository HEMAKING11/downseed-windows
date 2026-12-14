# The installer

Downseed ships as one `.exe` a person double-clicks. That is the whole install: no folder to unpack, no runtime
to add first, no administrator prompt, no certificate to trust.

`installer/downseed.iss` is the Inno Setup script; `installer/build-installer.ps1` compiles it and
`installer/verify-install.ps1` tests the result. Both Windows jobs that publish the app call them: `build` (the
full verification run) and `package` (the build a person is handed), so either dispatch gives a
`DownseedSetup-<version>.exe` artifact next to the zip. The test installs it silently, starts the installed
copy, closes it, uninstalls it, and fails the job on anything the uninstall left behind; the size, the times
and the installer's SHA-256 go into the job summary.

## Why Inno Setup and not MSIX

Both were on the table. The deciding question was what a first-time user has to do beyond double-clicking.

| | MSIX | Inno Setup |
| --- | --- | --- |
| Signature | Required. An unsigned package does not install at all. | Optional. Unsigned works. |
| Self-signed route | The user must import the certificate into **Local Machine → Trusted People** first, which needs an administrator, before the package will install. | Not needed. |
| Install rights | Package install; a per-user install is possible but the certificate step is not. | Per-user, no elevation (`PrivilegesRequired=lowest`). |
| Sideloading | On by default on Windows 10 2004+ and Windows 11. | n/a |
| App changes | Needs package identity (`WindowsPackageType=MSIX`), which changes how paths, settings and updates work. | None. The published folder is the app. |
| Uninstall | Clean, through Windows' own uninstaller. | Clean, through Inno's uninstaller. |
| Cost to the user | One admin prompt plus a certificate import, before anything runs. | One SmartScreen warning (see below), then it installs. |

MSIX's self-signed requirement is documented: the certificate must be imported into the Local Machine Trusted
People store by a user with administrator rights, and the App Installer refuses the package otherwise
([create-certificate-package-signing](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing),
[troubleshoot-appinstaller-issues](https://learn.microsoft.com/en-us/windows/msix/app-installer/troubleshoot-appinstaller-issues),
[msix-troubleshooting-guide](https://learn.microsoft.com/en-us/windows/msix/msix-troubleshooting-guide)).

A certificate from a trusted authority would remove that step, but buying one is out of scope here. Without it,
MSIX asks the user for more than an unsigned `.exe` does, so the `.exe` wins.

## What gets installed where

| | |
| --- | --- |
| Program files | `%LOCALAPPDATA%\Programs\Downseed` (about the size of the published folder; see the job summary) |
| Start Menu | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Downseed\Downseed.lnk` |
| Desktop icon | Optional, unchecked by default |
| Uninstall entry | `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Downseed_is1` |
| Settings and queue | `%LOCALAPPDATA%\Downseed\settings.json`, `queue.json` |
| Icon | `downseed.ico` beside the app, used by the shortcuts, the uninstall entry and the setup `.exe` itself |
| Downloads | Wherever the user picked in Settings. The installer and the uninstaller never touch them. |

Nothing else is written: no services, no drivers, no file associations, no scheduled tasks, no HKLM keys.

## What uninstall removes

The program folder, the Start Menu shortcut, the desktop icon if one was made, the uninstall entry, and the
settings and queue folder. Downloads stay where they are, and so does anything the user put in the program
folder by hand.

## Upgrading

`AppId` in the script is fixed, so a newer `DownseedSetup-x.y.z.exe` installs over the old copy in place and
keeps the settings and queue. Do not change `AppId`: a new value would install a second copy beside the first.

## Measured in CI

App version 0.2.0, Windows runner, 2026-12-14. Two dispatches build an installer, and they are not the same
file: `build` (the full verification run) installs the whole published app, and `package` (the build a person
is handed) leaves out the machine-learning runtimes the app never loads.

| | `build` | `package` |
| --- | --- | --- |
| Installer | `DownseedSetup-0.2.0.exe`, 62.3 MB | `DownseedSetup-0.2.0.exe`, 49.5 MB |
| Compiling it (Inno Setup, LZMA2) | 45 s | 44 s |
| Silent install, `/VERYSILENT` | 7.9 s | 8.1 s |
| Installed size | 527 files, 235.4 MB | 525 files, 195.1 MB |
| Silent uninstall | 1.1 s | 1.2 s |
| Left behind | nothing | nothing |

Both runs also read the Start Menu shortcut's icon back (`%LOCALAPPDATA%\Programs\Downseed\downseed.ico`) and
start the installed copy, which draws one frame and exits. The installer's SHA-256 goes into the job summary
of whichever job built it, for the download page.

The 195–235 MB is the price of self-contained: .NET 8, the Windows App SDK and the rest ship inside, so the
install never asks for a runtime first. A framework-dependent build would be 29 MB installed but needs the
.NET and Windows App SDK runtimes present, which is the prerequisite step this installer exists to avoid.

## The machine-learning runtimes the package build leaves out

Windows App SDK 2.7.2 pulls `Microsoft.Windows.AI.MachineLearning`, and that package brings `onnxruntime.dll`
and `DirectML.dll`: 40.3 MB of native inference engines. Nothing in Downseed uses them.

- No match for `onnx`, `directml`, `Windows.AI`, `MachineLearning` or `SemanticSearch` anywhere in `src/`,
  `tests/` or `tools/`.
- The only `PackageReference`s are `Microsoft.WindowsAppSDK`, `Microsoft.Windows.SDK.BuildTools` and
  `SixLabors.ImageSharp` (`src/Downseed.App/Downseed.App.csproj:24-26`) and `AngleSharp`
  (`src/Downseed.Site/Downseed.Site.csproj:8`).
- Every P/Invoke in the app is `user32.dll` (`src/Downseed.App/Native.cs:16-30`).
- The repo carries no model files: no `*.onnx`, no `*.ort`.

They arrive because the Windows App SDK ships them, and the app's embedded manifest registers their WinRT
activatable classes. A registration loads a DLL only when something activates that class, and nothing in
Downseed does. So the `package` job deletes the two DLLs from the published folder before zipping; that is
where the 40.3 MB between the two builds comes from, and the install sizes agree (235.4 MB against 195.1 MB).

What stays: 5.2 MB of the Windows App SDK's own AI plumbing, 24 files including `Microsoft.ML.OnnxRuntime.dll`
and the `Microsoft.Windows.AI.*` DLLs, in both builds. Removing those one by one would risk the SDK's
activation manifest for a few megabytes, so they stay.

**The warning that goes with it:** a future feature that uses Windows App SDK AI, OCR through
`Microsoft.Windows.AI.Imaging.TextRecognizer` for instance, would work in the `build` output and fail in the
`package` output. If that happens, that feature's job is to bring `onnxruntime.dll` and `DirectML.dll` back
into the distribution build, not to keep quiet about it.

## What a first-time Windows user sees

The file is unsigned, so Windows has no publisher to show.

- **SmartScreen** shows "Windows protected your PC" with publisher *Unknown publisher*. The path through it is
  *More info* → *Run anyway*. This is the standard warning for any app without a code-signing certificate, and
  it is the price of shipping without buying one.
- **Windows 11 with Smart App Control on** is worse: Smart App Control blocks unsigned code outright when its
  cloud service cannot predict the file is safe, and there is no per-app "run anyway"
  ([Smart App Control overview](https://learn.microsoft.com/en-us/windows/apps/develop/smart-app-control/overview)).
  A user who turned it on cannot install Downseed until it is off.
- A browser download also carries the Mark of the Web, which is what makes SmartScreen run the check at all.

Options, none of them free for an individual in Egypt
([code-signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)):

| Option | Cost | Effect on the warning |
| --- | --- | --- |
| Ship unsigned (today) | 0 | One SmartScreen click per download. |
| OV certificate | roughly $150–300 a year | Publisher name shown instead of "Unknown publisher"; reputation still builds over time, so early versions can warn. |
| Azure Artifact Signing (was Trusted Signing) | about $9.99 a month | Cheapest signing route, but individual identity validation is limited to the USA and Canada, so not available here. |
| Microsoft Store | 0 | No warning at all, but MSIX and Store review, and a store listing for a site downloader is a different decision. |

Until then, publish the installer's SHA-256 next to the download so a careful user can check the file they got.
