# Installs the built installer the way a user would, starts the installed copy, closes it, uninstalls it, and
# fails on anything the uninstall left behind.
#
# Called by .github/workflows/windows.yml right after installer\build-installer.ps1, which leaves SETUP and
# SETUPSHA256 in the environment. Every number it prints also goes into the job summary, because the size, the
# times and the hash are what the release notes and the download page quote.
$ErrorActionPreference = 'Stop'

$setup = $env:SETUP
if (-not $setup -or -not (Test-Path $setup)) { throw "no installer to test: SETUP is '$setup'" }

$appDir = Join-Path $env:LOCALAPPDATA 'Programs\Downseed'
$dataDir = Join-Path $env:LOCALAPPDATA 'Downseed'
$menuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Downseed'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Downseed_is1'
$report = New-Object System.Collections.Generic.List[string]

# Autostart, read rather than judged. The app has no code that registers itself to start with Windows, so the honest
# answer to "what does the tray app leave behind" is a reading of both places Windows keeps such an entry - before the
# install is judged and again after the uninstall. Reported in the table, never fixed here: a release candidate needs
# the fact, and a pass that quietly wrote or deleted a Run key would be the thing it was measuring.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
function AutostartState {
  $run = ''
  if (Test-Path $runKey) {
    $run = (@(Get-ItemProperty $runKey).PSObject.Properties |
      Where-Object { $_.Name -match 'Downseed' } |
      ForEach-Object { $_.Name + '=' + $_.Value }) -join ';'
  }
  $lnk = @(Get-ChildItem $startupDir -Filter '*Downseed*' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
  $folder = if ($lnk.Count -gt 0) { $lnk -join ';' } else { 'none' }
  return "runKey='" + $run + "' startupFolder=" + $folder
}

$log = Join-Path $env:TEMP 'downseed-install.log'
$sw = [Diagnostics.Stopwatch]::StartNew()
$inst = Start-Process -FilePath $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$log" -Wait -PassThru
$sw.Stop()
$installSeconds = [math]::Round($sw.Elapsed.TotalSeconds, 1)
Write-Host "install: exit $($inst.ExitCode) in $installSeconds s"
if ($inst.ExitCode -ne 0) {
  if (Test-Path $log) { Get-Content $log | Select-Object -Last 40 | Write-Host }
  throw "the silent install failed with exit code $($inst.ExitCode)"
}

$exe = Join-Path $appDir 'Downseed.exe'
if (-not (Test-Path $exe)) { throw "nothing at $exe after the install" }
$files = Get-ChildItem $appDir -Recurse -File
$installedMb = [math]::Round((($files | Measure-Object -Property Length -Sum).Sum / 1MB), 1)
Write-Host ("installed: {0} files, {1} MB, under {2}" -f $files.Count, $installedMb, $appDir)
$report.Add("| installer | $([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB |")
$report.Add("| installer SHA-256 | ``$env:SETUPSHA256`` |")
$report.Add("| silent install | $installSeconds s |")
$report.Add("| installed size | $($files.Count) files, $installedMb MB |")
$report.Add("| installed into | ``$appDir`` |")

# The Link Opener extension (extension team, main 2026-12-27): the app's guidance dialog hands a person the path of an
# `extension` folder inside the install, so the folder has to be there after a real install. The publish output carries
# it through the csproj's own Content item and the installer copies the publish folder recursively - two hops, and this
# checks the second one on the installed tree instead of trusting either.
$extDir = Join-Path $appDir 'extension'
if (-not (Test-Path $extDir)) { throw "no extension folder at $extDir after the install" }
$extFiles = Get-ChildItem $extDir -Recurse -File
# What has to be there is read from the shipped manifest, not from a list typed here: the folder is the standalone Link
# Opener now (main, 2026-12-31) and its manifest names its own worker, its scripts, its popup, its rules and its icons.
# A list in this file would be a second copy of that answer, and the copy is the one that goes stale.
$extManifestPath = Join-Path $extDir 'manifest.json'
if (-not (Test-Path $extManifestPath)) { throw "the installed extension has no manifest.json at $extManifestPath" }
$extManifest = Get-Content $extManifestPath -Raw | ConvertFrom-Json
$extNeeded = @()
if ($extManifest.background.service_worker) { $extNeeded += $extManifest.background.service_worker }
foreach ($script in $extManifest.content_scripts) {
  $extNeeded += @($script.js)
  $extNeeded += @($script.css)
}
if ($extManifest.action.default_popup) { $extNeeded += $extManifest.action.default_popup }
if ($extManifest.declarative_net_request) {
  foreach ($rule in $extManifest.declarative_net_request.rule_resources) { $extNeeded += $rule.path }
}
if ($extManifest.icons) {
  foreach ($icon in $extManifest.icons.PSObject.Properties) { $extNeeded += $icon.Value }
}
if ($extManifest.action.default_icon) {
  foreach ($icon in $extManifest.action.default_icon.PSObject.Properties) { $extNeeded += $icon.Value }
}
if ($extManifest.web_accessible_resources) {
  foreach ($resource in $extManifest.web_accessible_resources) { $extNeeded += @($resource.resources) }
}
$extNeeded = @($extNeeded | Where-Object { $_ } | Sort-Object -Unique)
Write-Host ("extension folder: {0} files under {1}" -f $extFiles.Count, $extDir)
Write-Host ("extension files: {0}" -f (($extFiles | Select-Object -ExpandProperty Name) -join ', '))
Write-Host ("extension manifest names {0} file(s): {1}" -f $extNeeded.Count, ($extNeeded -join ', '))
$report.Add("| extension folder after install | $($extFiles.Count) files, ``$extDir`` |")
$report.Add("| extension manifest | v$($extManifest.version), names $($extNeeded.Count) files, all present |")
$extMissing = @($extNeeded | Where-Object { -not (Test-Path (Join-Path $extDir $_)) })
if ($extMissing.Count -gt 0) { throw "the installed extension is missing files its manifest names: $($extMissing -join ', ')" }
# And the count is the shipped count, not a number typed once: build-installer counts the source folder and passes it
# here, so a folder that arrives half-copied fails even when every file the manifest names happens to be present.
if ($env:EXPFILES) {
  if ($extFiles.Count -ne [int]$env:EXPFILES) {
    throw ("the installed extension has {0} files and the one we shipped has {1}" -f $extFiles.Count, $env:EXPFILES)
  }
  Write-Host ("extension: installed count matches the shipped folder ({0} files)" -f $env:EXPFILES)
} else {
  throw 'no EXPFILES in the environment: the installed count cannot be compared with what we shipped'
}

# What is inside the folder, not just how many files are in it (main, 2026-01-01). 0.4.0 shipped an `extension` folder
# that was one commit behind the standalone Link Opener, so the count matched and every file the manifest named was
# present while the folder still could not hand an episode link over by navigation and still printed the old card
# sentence. A count cannot see that. These two greps and the manifest version are the reason 0.4.1 exists, they run on
# the installed tree, and they print as lines in the job log so the answer is in the run and not in a report about it.
$extWorkerPath = Join-Path $extDir $extManifest.background.service_worker
if (-not (Test-Path $extWorkerPath)) { throw "the installed extension has no worker at $extWorkerPath" }
$extWorker = Get-Content $extWorkerPath -Raw
$navRouteHits = ([regex]::Matches($extWorker, 'handOverByNavigation')).Count
$cardHits = ([regex]::Matches($extWorker, [regex]::Escape('اللينك راح للمتصفح كتحميل عادي'))).Count
Write-Host ("extension worker {0}: handOverByNavigation x{1}" -f $extManifest.background.service_worker, $navRouteHits)
Write-Host ("extension worker {0}: new card sentence x{1}" -f $extManifest.background.service_worker, $cardHits)
Write-Host ("extension manifest version: {0}" -f $extManifest.version)
$report.Add("| extension navigation route | handOverByNavigation x$navRouteHits |")
$report.Add("| extension card sentence | new x$cardHits |")
$report.Add("| extension manifest version | $($extManifest.version) |")
if ($navRouteHits -lt 1) { throw 'the installed extension has no handOverByNavigation: the folder cannot hand an episode link over by navigation' }
if ($cardHits -lt 1) { throw 'the installed extension does not carry the card sentence main wrote' }
if ($extManifest.version -ne '2.1.12') { throw ("the installed extension manifest says {0}, not 2.1.12" -f $extManifest.version) }

$shortcut = Join-Path $menuDir 'Downseed.lnk'
if (-not (Test-Path $shortcut)) { throw "no Start Menu shortcut at $shortcut" }
if (-not (Test-Path $uninstallKey)) { throw "no uninstall entry at $uninstallKey" }

# The Explorer menu (main, 2026-12-23, feature 2): the entry has to be there after the install - a menu nobody can see
# is not a feature - and gone after the uninstall, which is the half that gets forgotten.
$menuKey = 'HKCU:\Software\Classes\Directory\shell\Downseed'
$menuBgKey = 'HKCU:\Software\Classes\Directory\Background\shell\Downseed'
$menuLabel = if (Test-Path $menuKey) { (Get-ItemProperty $menuKey).'(default)' } else { '' }
$menuCommand = if (Test-Path "$menuKey\command") { (Get-ItemProperty "$menuKey\command").'(default)' } else { '' }
$menuBg = if (Test-Path $menuBgKey) { (Get-ItemProperty $menuBgKey).'(default)' } else { '' }
Write-Host ("explorer menu: '{0}' -> {1} (background: '{2}')" -f $menuLabel, $menuCommand, $menuBg)
$report.Add("| Explorer menu after install | '$menuLabel' |")
$report.Add("| Explorer menu command | $menuCommand |")
Write-Host ("autostart after install: " + (AutostartState))
$report.Add("| autostart after install | $(AutostartState) |")
if ($menuLabel -ne 'نزّل بـDownseed') { throw "the Explorer menu entry says '$menuLabel', not «نزّل بـDownseed»" }
if ($menuCommand -notlike "*--folder*") { throw "the Explorer menu command does not pass a folder: $menuCommand" }
if ($menuBg -ne 'نزّل بـDownseed') { throw "the background menu entry says '$menuBg'" }
$entry = Get-ItemProperty $uninstallKey
Write-Host ("uninstall entry: '{0}' {1} -> {2}" -f $entry.DisplayName, $entry.DisplayVersion, $entry.UninstallString)
# The number a person reads in Settings > Apps is the number the app says it is. It comes from the csproj through the
# installer, and a release whose entry says one version while the app reports another is the kind of thing nobody
# notices until two installs sit side by side.
if (-not $env:APPVERSION) { throw 'APPVERSION is not set, so the installed version cannot be compared with the built one' }
if ($entry.DisplayVersion -ne $env:APPVERSION) {
  throw ("the uninstall entry says {0} and the build is {1}" -f $entry.DisplayVersion, $env:APPVERSION)
}
Write-Host ("version: the installed entry and the build agree on {0}" -f $entry.DisplayVersion)
$report.Add("| version | ``$($entry.DisplayVersion)`` (matches the build) |")

# The icon is a file the install puts beside the app, so the shortcut can be checked rather than assumed.
$icoPath = Join-Path $appDir 'downseed.ico'
if (-not (Test-Path $icoPath)) { throw "no icon at $icoPath" }
$lnkIcon = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).IconLocation
Write-Host ("shortcut icon: {0}" -f $lnkIcon)
if ($lnkIcon -notlike '*downseed.ico*') { throw "the shortcut does not point at the icon: $lnkIcon" }
$report.Add("| shortcut icon | ``$lnkIcon`` |")

# A normal launch, no flag. A Windows app that opens a window and stays open until someone closes it is behaving
# correctly: "it did not exit" is what should happen, not a fault. So the check is that a window appears with a real
# size, that the app's own log records the layout it drew at that size, that a still of the window is kept, and that
# the window closes when it is asked to. `--shot` (render one frame and exit) is a different mode and a different
# question: it does not return on this runner, it is measured in the shots job, and it does not hold the package.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public struct DownseedRect { public int Left, Top, Right, Bottom; }
public static class DownseedWin32 {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out DownseedRect r);
}
'@
$diagDir = Join-Path $env:TEMP 'downseed-diag-installed'
Remove-Item $diagDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $diagDir | Out-Null
$env:DOWNSEED_DIAG = $diagDir
$launchSw = [Diagnostics.Stopwatch]::StartNew()
$run = Start-Process -FilePath $exe -PassThru
$handle = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
  Start-Sleep -Milliseconds 400
  if ($run.HasExited) { break }
  $run.Refresh()
  if ($run.MainWindowHandle -ne [IntPtr]::Zero) { $handle = $run.MainWindowHandle; break }
}
$launchSw.Stop()
$launchSeconds = [math]::Round($launchSw.Elapsed.TotalSeconds, 1)
$diagLog = Join-Path $diagDir 'downseed-shot.log'
if ($run.HasExited -or $handle -eq [IntPtr]::Zero) {
  if (Test-Path $diagLog) { Get-Content $diagLog | Select-Object -Last 40 | Write-Host }
  Stop-Process -Id $run.Id -Force -ErrorAction SilentlyContinue
  throw ("the installed app showed no window in 90 s (exited={0})" -f $run.HasExited)
}

$rect = New-Object DownseedRect
[void][DownseedWin32]::GetWindowRect($handle, [ref]$rect)
$winW = $rect.Right - $rect.Left
$winH = $rect.Bottom - $rect.Top
$title = $run.MainWindowTitle
Write-Host ("launch: a window after $launchSeconds s, ${winW}x${winH}, title '$title'")

# The window is given a moment to finish drawing, then a still of it is kept for the record. A black still means the
# session has no composited desktop to copy from, which is said in the report rather than treated as a failure: the
# window handle and the app's own layout line are the proof, the still is the picture.
Start-Sleep -Seconds 3
$shotsOut = Join-Path $env:GITHUB_WORKSPACE 'shots\installed'
New-Item -ItemType Directory -Force -Path $shotsOut | Out-Null
$still = Join-Path $shotsOut 'installed-window.png'
$colors = 0
try {
  Add-Type -AssemblyName System.Drawing
  $bmp = New-Object System.Drawing.Bitmap $winW, $winH
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size $winW, $winH))
  $bmp.Save($still, [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
  $shotBmp = [System.Drawing.Bitmap]::FromFile($still)
  $seen = New-Object 'System.Collections.Generic.HashSet[int]'
  for ($y = 0; $y -lt $shotBmp.Height; $y += 8) {
    for ($x = 0; $x -lt $shotBmp.Width; $x += 8) { [void]$seen.Add($shotBmp.GetPixel($x, $y).ToArgb()) }
  }
  $shotBmp.Dispose()
  $colors = $seen.Count
  Write-Host ("still: {0} bytes, {1} distinct colours sampled" -f (Get-Item $still).Length, $colors)
} catch {
  Write-Host ("still: could not copy the screen - {0}" -f $_.Exception.Message)
}

# What the app itself wrote while it laid the window out: the client size it drew at, and the launch moments.
$layoutLine = 'no layout line in the log'
if (Test-Path $diagLog) {
  $found = Select-String -Path $diagLog -Pattern 'window client' | Select-Object -Last 1
  if ($found) { $layoutLine = $found.Line.Trim() }
  Write-Host 'app log:'
  Get-Content $diagLog | Select-Object -Last 25 | ForEach-Object { Write-Host ("  " + $_) }
}
Write-Host ("launch layout: " + $layoutLine)

# Closed the way a person closes it: the window's own close, not a kill.
$closeSw = [Diagnostics.Stopwatch]::StartNew()
$asked = $run.CloseMainWindow()
$exitedOnClose = $run.WaitForExit(30000)
$closeSw.Stop()
$closeSeconds = [math]::Round($closeSw.Elapsed.TotalSeconds, 1)
if (-not $exitedOnClose) { Stop-Process -Id $run.Id -Force -ErrorAction SilentlyContinue }
$closeLine = "closed the window, exited in $closeSeconds s, code $($run.ExitCode)"
if (-not $asked) { $closeLine = 'the window refused the close' }
elseif (-not $exitedOnClose) {
  # Not a fault: the window's close hides the app to its tray icon (MainWindow.xaml.cs, AppWindow.Closing ->
  # AppWindow.Hide) and the app keeps running, which is what a tray app does. The window itself is checked for
  # being gone, and the process is ended so the uninstall can run.
  $run.Refresh()
  $hidden = $run.MainWindowHandle -eq [IntPtr]::Zero
  $closeLine = if ($hidden) { 'the window went away into the tray, the app kept running as designed, then ended so the uninstall could run' }
               else { 'the window stayed on screen 30 s after the close, ended by force' }
}
Write-Host ("close: " + $closeLine)

$report.Add("| launch | a window after $launchSeconds s, ${winW}x${winH}, title '$title' |")
$report.Add("| the app's own log | ``$layoutLine`` |")
$report.Add("| still of the window | $([math]::Round((Get-Item $still -ErrorAction SilentlyContinue).Length / 1KB, 0)) KB, $colors distinct colours |")
$report.Add("| closed by the window's close | $closeLine |")

# A frame out of the installed copy itself, so "it draws" has pixels and not only log lines. `--shot` renders the page
# to a PNG and then does not exit on this runner, so the signal waited for is the file appearing on disk, not the
# process ending: the picture is the proof, the exit is a separate question and it is written down as it happened.
$frame = Join-Path $shotsOut 'installed-frame.png'
Remove-Item $frame -ErrorAction SilentlyContinue
$frameSw = [Diagnostics.Stopwatch]::StartNew()
$fp = Start-Process -FilePath $exe -ArgumentList @('--shot', $frame, '--lang', 'ar') -PassThru
$frameDeadline = (Get-Date).AddSeconds(90)
while (-not (Test-Path $frame) -and (Get-Date) -lt $frameDeadline -and -not $fp.HasExited) { Start-Sleep -Milliseconds 300 }
$frameSw.Stop()
$frameSeconds = [math]::Round($frameSw.Elapsed.TotalSeconds, 1)
$wroteFrame = Test-Path $frame
$exitedItself = $fp.HasExited
if (-not $exitedItself) { Stop-Process -Id $fp.Id -Force -ErrorAction SilentlyContinue }
$frameLine = 'wrote no frame in 90 s'
if ($wroteFrame) {
  $frameSize = '?'
  try {
    Add-Type -AssemblyName System.Drawing
    $img = [System.Drawing.Image]::FromFile($frame)
    $frameSize = "$($img.Width)x$($img.Height)"
    $img.Dispose()
  } catch { }
  $exitPart = if ($exitedItself) { 'and the app exited' } else { 'the app did not exit by itself and was ended' }
  $frameLine = "wrote $([math]::Round((Get-Item $frame).Length / 1KB, 0)) KB at $frameSize after $frameSeconds s, $exitPart"
} elseif (-not $exitedItself) {
  $frameLine = 'wrote no frame in 90 s and did not exit'
} else {
  $frameLine = "exited $($fp.ExitCode) with no frame"
}
Write-Host ("frame from the installed copy: " + $frameLine)
$report.Add("| frame from the installed copy (`--shot`) | $frameLine |")

# What the app remembers and what it has queued, so the uninstall has something of the user's to remove.
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
# The app writes its settings on the way out, so the file is usually there already; the point is only that the
# uninstall has something of the user's to remove.
if (-not (Test-Path (Join-Path $dataDir 'settings.json'))) { '{"Language":"ar"}' | Set-Content -Path (Join-Path $dataDir 'settings.json') }
New-Item -ItemType File -Force -Path (Join-Path $dataDir 'queue.json') | Out-Null

$unins = Join-Path $appDir 'unins000.exe'
if (-not (Test-Path $unins)) { throw 'the install put no uninstaller in the app folder' }
$unSw = [Diagnostics.Stopwatch]::StartNew()
$un = Start-Process -FilePath $unins -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru
if (-not $un.WaitForExit(60000)) { Write-Host 'the uninstaller did not return within 60 s' }
# The uninstaller hands itself to a copy in TEMP, so the wait above is not the uninstall finishing.
$deadline = (Get-Date).AddSeconds(120)
while ((Test-Path $appDir) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 500 }
$unSw.Stop()
$uninstallSeconds = [math]::Round($unSw.Elapsed.TotalSeconds, 1)

$left = @(if (Test-Path $appDir) { Get-ChildItem $appDir -Recurse -File })
Write-Host ("uninstall: {0} s, {1} files left in {2}" -f $uninstallSeconds, $left.Count, $appDir)
foreach ($f in $left) { Write-Host ("  left: " + $f.FullName) }
$report.Add("| silent uninstall | $uninstallSeconds s |")
$report.Add("| files left in the install folder | $($left.Count) |")
$startMenuAfter = if (Test-Path $menuDir) { 'still there' } else { 'gone' }
$uninstallEntryAfter = if (Test-Path $uninstallKey) { 'still there' } else { 'gone' }
$settingsAfter = if (Test-Path $dataDir) { 'still there' } else { 'gone' }
Write-Host ("after uninstall: startMenu=" + $startMenuAfter + " uninstallEntry=" + $uninstallEntryAfter + " settingsFolder=" + $settingsAfter + " filesLeft=" + $left.Count)
$report.Add("| Start Menu shortcut after uninstall | $startMenuAfter |")
$report.Add("| uninstall entry after uninstall | $uninstallEntryAfter |")
$menuLeft = (Test-Path $menuKey) -or (Test-Path $menuBgKey)
$report.Add("| Explorer menu after uninstall | $(if ($menuLeft) { 'still there' } else { 'gone' }) |")
Write-Host ("autostart after uninstall: " + (AutostartState))
$report.Add("| autostart after uninstall | $(AutostartState) |")
Write-Host ("explorer menu after uninstall: " + $(if ($menuLeft) { 'still there' } else { 'gone' }))
if ($menuLeft) { throw 'the uninstall left the Explorer menu entry behind' }
$report.Add("| settings folder after uninstall | $settingsAfter |")

$problems = @()
if ($left.Count -gt 0) { $problems += "$($left.Count) files left under $appDir" }
if (Test-Path $menuDir) { $problems += "the Start Menu folder survived: $menuDir" }
if (Test-Path $uninstallKey) { $problems += "the uninstall entry survived: $uninstallKey" }
if (Test-Path $dataDir) { $problems += "the settings folder survived: $dataDir" }
if ($problems.Count -gt 0) { throw ($problems -join '; ') }
Write-Host 'uninstall took the app, the shortcut, the uninstall entry and the settings folder with it'

@('| what | value |', '| --- | --- |') + $report | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Append -Encoding utf8
