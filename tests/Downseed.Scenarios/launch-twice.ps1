# The second open of the app, which nobody has measured.
#
# Every start-up number so far has been a cold one: the harness wipes the app's data folder between launches, so each
# launch is the first one. A person opens the app twice in an afternoon, and the second open is the one they see most
# often. This launches it, waits for it to settle, closes it, and launches it again with the data folder exactly as
# the first launch left it - then counts what the second open fetched from the network.
#
# The number that matters is the picture count in the second launch's own log. When the poster cache lands, the
# second launch must fetch nothing; until then it fetches everything again, and this is the line that will say which.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [string]$OutDir = 'scenario-out',
    [int]$SeedRows = 84,
    [string]$ScenariosExe = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$shotDir = Join-Path $OutDir 'shots'
New-Item -ItemType Directory -Force -Path $shotDir | Out-Null

$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appRoot = Join-Path $env:LOCALAPPDATA 'Downseed'
$appQueue = Join-Path $appRoot 'queue.json'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'
$appLog = Join-Path $OutDir 'downseed-shot.log'
$env:DOWNSEED_DIAG = $OutDir
$lines = New-Object System.Collections.ArrayList
$results = New-Object System.Collections.ArrayList

function Log([string]$line) {
    $stamp = (Get-Date -Format 'HH:mm:ss.fff')
    Write-Host ('TWICE ' + $stamp + ' ' + $line)
    [void]$lines.Add($stamp + ' ' + $line)
}

function Wait-Until([scriptblock]$condition, [int]$seconds, [int]$pollMs = 250) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { if (& $condition) { return $true }; Start-Sleep -Milliseconds $pollMs }
    return $false
}

function Stop-Hard($proc) {
    if ($null -eq $proc) { return }
    try { if (-not $proc.HasExited) { & taskkill.exe /PID $proc.Id /T /F 2>&1 | Out-Null } } catch { }
    try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
    try { $proc.WaitForExit(10000) | Out-Null } catch { }
}

function Start-TestServer([string]$dir) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, 'Segmented', '1', '200000') -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw 'the test server did not start' }
    return [pscustomobject]@{ Process = $proc; Url = 'http://127.0.0.1:' + (Get-Content $portFile -Raw).Trim() }
}

function Wait-Quiet([string]$logPath, [int]$quietSeconds, [int]$maxSeconds, $proc) {
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $lastLength = -1
    $quiet = 0
    $series = New-Object System.Collections.ArrayList
    $lastCpu = -1.0
    $cpuStart = -1.0
    while ($clock.Elapsed.TotalSeconds -lt $maxSeconds) {
        $length = 0
        try { if (Test-Path $logPath) { $length = (Get-Item $logPath).Length } } catch { }
        if ($length -eq $lastLength) { $quiet++ } else { $quiet = 0 }
        $lastLength = $length
        if ($null -ne $proc) {
            try {
                $proc.Refresh()
                $cpu = $proc.TotalProcessorTime.TotalSeconds
                if ($cpuStart -lt 0) { $cpuStart = $cpu }
                if ($lastCpu -ge 0) { [void]$series.Add([pscustomobject]@{ At = [math]::Round($clock.Elapsed.TotalSeconds, 1); CpuPercentOfOneCore = [math]::Round(100 * ($cpu - $lastCpu), 1) }) }
                $lastCpu = $cpu
            } catch { }
        }
        if ($quiet -ge $quietSeconds) { break }
        Start-Sleep -Milliseconds 1000
    }
    $clock.Stop()
    $totalCpu = if ($cpuStart -ge 0 -and $lastCpu -ge 0) { [math]::Round($lastCpu - $cpuStart, 2) } else { -1 }
    return [pscustomobject]@{ Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1); CpuSeconds = $totalCpu; Series = @($series) }
}

function Get-NetworkCounts([string]$logPath) {
    $counts = [ordered]@{ PosterFetch = 0; PosterDecode = 0; PageRequests = 0; BytesFetched = 0 }
    if (-not (Test-Path $logPath)) { return [pscustomobject]$counts }
    try {
        $text = Get-Content $logPath -Raw
        $counts.PosterFetch = ([regex]::Matches($text, 'poster: fetch ok')).Count
        $counts.PosterDecode = ([regex]::Matches($text, 'poster: decode ok')).Count
        $counts.PageRequests = ([regex]::Matches($text, 'wire req=page')).Count
        foreach ($m in [regex]::Matches($text, 'poster: fetch ok bytes=(\d+)')) { $counts.BytesFetched += [long]$m.Groups[1].Value }
    } catch { }
    return [pscustomobject]$counts
}

function Save-Frame($window, [string]$path) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [TwiceWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [TwiceWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc)
        if (-not $ok) { $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size([int]$r.Width, [int]$r.Height))) }
        $g.Dispose()
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        return $true
    } catch { return $false }
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TwiceWindow {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    public const uint RenderFullContent = 2;
}
'@
$TS = [System.Windows.Automation.TreeScope]

function Get-AppWindow([int]$processId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    for ($i = 0; $i -lt 60; $i++) {
        $found = $root.FindFirst($TS::Children, $cond)
        if ($null -ne $found) { return $found }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

# ---- the run ----------------------------------------------------------------------------------

$server = $null
$app = $null
try {
    Log ('app: ' + $exe)
    # One wipe, before the first launch and never again: everything after this sees the data the previous launch left.
    for ($i = 0; $i -lt 5; $i++) {
        try { if (Test-Path $appRoot) { Remove-Item $appRoot -Recurse -Force -ErrorAction Stop }; break } catch { Start-Sleep -Milliseconds 600 }
    }
    if (Test-Path $appFolder) { Remove-Item $appFolder -Recurse -Force -ErrorAction SilentlyContinue }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue

    if ($ScenariosExe -ne '') {
        $server = Start-TestServer $OutDir
        $seeder = Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, $server.Url, "$SeedRows") -PassThru -WindowStyle Hidden
        [void](Wait-Until { if (-not (Test-Path $appQueue)) { return $false }; try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }; return (@($doc.jobs).Count -ge $SeedRows) } 180 400)
        Start-Sleep -Milliseconds 800
        Stop-Hard $seeder
        Log ('seeded ' + $SeedRows + ' rows')
    }

    $launches = @('first', 'second')
    $index = 0
    foreach ($name in $launches) {
        $index++
        Remove-Item $appLog -Force -ErrorAction SilentlyContinue
        $app = Start-Process -FilePath $exe -PassThru
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
        $quiet = Wait-Quiet $appLog 5 150 $app
        $net = Get-NetworkCounts $appLog
        [void](Save-Frame $window (Join-Path $shotDir ('twice-' + $index + '-' + $name + '.png')))
        Log ($name + ' open: quiet after ' + $quiet.Seconds + ' s, ' + $quiet.CpuSeconds + ' CPU s; it fetched ' + $net.PosterFetch + ' pictures (' + $net.BytesFetched + ' bytes) and decoded ' + $net.PosterDecode + ', with ' + $net.PageRequests + ' page requests')
        Log ($name + ' open, CPU per second: ' + (($quiet.Series | ForEach-Object { $_.At.ToString() + 's:' + $_.CpuPercentOfOneCore + '%' }) -join ' '))
        [void]$results.Add([pscustomobject]@{
            Launch = $name; QuietSeconds = $quiet.Seconds; QuietCpuSeconds = $quiet.CpuSeconds
            PosterFetch = $net.PosterFetch; PosterDecode = $net.PosterDecode; PosterBytes = $net.BytesFetched; PageRequests = $net.PageRequests
        })
        try { Copy-Item $appLog (Join-Path $OutDir ('twice-' + $name + '.log')) -Force } catch { }
        Stop-Hard $app; $app = $null
        Start-Sleep -Seconds 2
    }
} catch {
    Log ('the two-launch run threw: ' + $_)
} finally {
    Stop-Hard $app
    Stop-Hard $server
    Set-Content -Path (Join-Path $OutDir 'launch-twice.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'launch-twice.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'launch-twice.json') -Raw | Write-Host
    exit 0
}
