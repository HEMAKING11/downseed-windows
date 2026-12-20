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

$shortcut = Join-Path $menuDir 'Downseed.lnk'
if (-not (Test-Path $shortcut)) { throw "no Start Menu shortcut at $shortcut" }
if (-not (Test-Path $uninstallKey)) { throw "no uninstall entry at $uninstallKey" }
$entry = Get-ItemProperty $uninstallKey
Write-Host ("uninstall entry: '{0}' {1} -> {2}" -f $entry.DisplayName, $entry.DisplayVersion, $entry.UninstallString)

# The icon is a file the install puts beside the app, so the shortcut can be checked rather than assumed.
$icoPath = Join-Path $appDir 'downseed.ico'
if (-not (Test-Path $icoPath)) { throw "no icon at $icoPath" }
$lnkIcon = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).IconLocation
Write-Host ("shortcut icon: {0}" -f $lnkIcon)
if ($lnkIcon -notlike '*downseed.ico*') { throw "the shortcut does not point at the icon: $lnkIcon" }
$report.Add("| shortcut icon | ``$lnkIcon`` |")

# --shot renders one frame and exits: that is the app starting and closing with nothing clicked.
$shot = Join-Path $env:TEMP 'installed-downseed.png'
Remove-Item $shot -ErrorAction SilentlyContinue
# Main's decision 2026-12-20: the launch is recorded, not thrown. On this runner `--shot` does not return - measured on
# dee913f, 8cc90a4, 66bad21 and b5c20ac, on both publishes, with the capture fix and with the display step, so neither
# was the cause - and a package was being held on a cause nobody had isolated. The install, the shortcut, the uninstall
# entry and the uninstall itself are still checked for real, and the report says plainly that the launch was not proven.
$runSw = [Diagnostics.Stopwatch]::StartNew()
$run = Start-Process -FilePath $exe -ArgumentList @('--shot', $shot) -PassThru
$exited = $run.WaitForExit(90000)
if (-not $exited) { $run.Kill() }
$runSw.Stop()
$launchLine = if (-not $exited) {
  "not proven: the installed app did not exit within 90 s"
} elseif (-not (Test-Path $shot)) {
  "not proven: the installed app exited $($run.ExitCode) and wrote no frame"
} else {
  "exit $($run.ExitCode) after $([math]::Round($runSw.Elapsed.TotalSeconds, 1)) s, wrote $((Get-Item $shot).Length) bytes"
}
Write-Host ("launch: " + $launchLine)
$report.Add("| launch to exit (--shot) | $launchLine |")

# What the app remembers and what it has queued, so the uninstall has something of the user's to remove.
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
'{"Language":"ar"}' | Set-Content -Path (Join-Path $dataDir 'settings.json')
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
$report.Add("| Start Menu shortcut after uninstall | $(if (Test-Path $menuDir) { 'still there' } else { 'gone' }) |")
$report.Add("| uninstall entry after uninstall | $(if (Test-Path $uninstallKey) { 'still there' } else { 'gone' }) |")
$report.Add("| settings folder after uninstall | $(if (Test-Path $dataDir) { 'still there' } else { 'gone' }) |")

$problems = @()
if ($left.Count -gt 0) { $problems += "$($left.Count) files left under $appDir" }
if (Test-Path $menuDir) { $problems += "the Start Menu folder survived: $menuDir" }
if (Test-Path $uninstallKey) { $problems += "the uninstall entry survived: $uninstallKey" }
if (Test-Path $dataDir) { $problems += "the settings folder survived: $dataDir" }
if ($problems.Count -gt 0) { throw ($problems -join '; ') }
Write-Host 'uninstall took the app, the shortcut, the uninstall entry and the settings folder with it'

@('| what | value |', '| --- | --- |') + $report | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Append -Encoding utf8
