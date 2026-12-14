# The installer

Downseed ships as one `.exe` a person double-clicks. That is the whole install: no folder to unpack, no runtime
to add first, no administrator prompt, no certificate to trust.

`installer/downseed.iss` is the Inno Setup script. `.github/workflows/windows.yml` compiles it on the Windows
runner from the self-contained `publish` folder the same job produces, then installs the result silently, runs
the installed copy, closes it and uninstalls it, and fails the job on anything the uninstall left behind.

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

From the `windows` job on 2026-12-14, Windows Server runner, app version 0.2.0:

| | |
| --- | --- |
| Installer | `DownseedSetup-0.2.0.exe`, 62.3 MB |
| Compiling it (Inno Setup, LZMA2) | 45 s |
| Silent install, `/VERYSILENT` | 7.9 s |
| Installed size | 527 files, 235.4 MB in `%LOCALAPPDATA%\Programs\Downseed` |
| Start Menu shortcut icon | `%LOCALAPPDATA%\Programs\Downseed\downseed.ico`, read back from the shortcut |
| Installed copy starting and closing (`--shot`) | 1.9 s, exit code 0, wrote its frame |
| Silent uninstall | 1.1 s |
| Left behind | nothing: no files in the install folder, no Start Menu folder, no uninstall entry, no settings folder |

The 235 MB is the price of self-contained: .NET 8, the Windows App SDK, DirectML and the ONNX runtime all ship
inside. A framework-dependent build would be 29 MB installed but would need the .NET and Windows App SDK
runtimes installed first, which is the prerequisite step this installer exists to avoid.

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
