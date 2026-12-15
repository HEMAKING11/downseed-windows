# What a scroll costs, and which part of the row it costs.
#
# The wheel scroll of 84 rows burns about 15 CPU seconds in 5.7 seconds of wall time - two and a half cores to move a
# list. That number is only useful if it can be split: is it the number of rows, the state the rows are in, or the
# rich template each row draws? So the same scroll is measured three times on the same build, same window, same
# 24 steps of the wheel:
#
#   as-seeded  84 rows exactly as the seeder leaves them (a note under every row, a paused state)
#   bare       84 rows with the note cleared and no size, which is the lightest shape the same template can take
#   short      12 rows as seeded, to separate "per row" from "per list"
#
# Nothing here touches app code: it writes a queue, starts the app, scrolls it, and reads the process.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int]$SeedRows = 84,
    [int]$ScrollSteps = 24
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
$env:DOWNSEED_DIAG = $OutDir
$lines = New-Object System.Collections.ArrayList
$results = New-Object System.Collections.ArrayList

function Log([string]$line) {
    $stamp = (Get-Date -Format 'HH:mm:ss.fff')
    Write-Host ('COST ' + $stamp + ' ' + $line)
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

function Reset-AppState {
    for ($i = 0; $i -lt 5; $i++) {
        try { if (Test-Path $appRoot) { Remove-Item $appRoot -Recurse -Force -ErrorAction Stop }; break } catch { Start-Sleep -Milliseconds 600 }
    }
    if (Test-Path $appFolder) { Remove-Item $appFolder -Recurse -Force -ErrorAction SilentlyContinue }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
    # The log goes too. It used to be left in place, so each variant's copy held every earlier variant's lines as
    # well and a count of picture fetches read 57, then 114, then 171 for four launches that each fetched 57.
    Remove-Item (Join-Path $OutDir 'downseed-shot.log') -Force -ErrorAction SilentlyContinue
}

function Start-TestServer([string]$dir) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, 'Segmented', '1', '200000') -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw 'the test server did not start' }
    return [pscustomobject]@{ Process = $proc; Url = 'http://127.0.0.1:' + (Get-Content $portFile -Raw).Trim() }
}

function Start-SeedMany([string]$url, [int]$count) {
    return Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, $url, "$count") -PassThru -WindowStyle Hidden
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CostInput {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);
    public const uint Wheel = 0x0800;
    public static void ScrollDown(int notches) { mouse_event(Wheel, 0, 0, -120 * notches, UIntPtr.Zero); }
}
public static class CostWindow {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    public const uint RenderFullContent = 2;
}
'@

$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

function Get-AppWindow([int]$processId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 200; $i++) {
        $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst($TS::Children, $condition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 100
    }
    return $null
}

function Find-ByName($root, [string]$name, $controlType) {
    if ($null -eq $root) { return $null }
    try {
        $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)
        $byType = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)
        return $root.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition($byName, $byType)))
    } catch { return $null }
}

function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}

function Get-RowList($window) {
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::List)
    foreach ($list in $window.FindAll($TS::Descendants, $condition)) {
        try { if (-not $list.Current.IsOffscreen) { return $list } } catch { }
    }
    return $null
}

function Get-RowItems($window) {
    $items = New-Object System.Collections.ArrayList
    $list = Get-RowList $window
    if ($null -eq $list) { return $items }
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::ListItem)
    foreach ($element in $list.FindAll($TS::Descendants, $condition)) {
        try { if (-not $element.Current.IsOffscreen) { [void]$items.Add($element) } } catch { }
    }
    return $items
}

function Get-FrameHash($window) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return '' }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [CostWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [CostWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc)
        if (-not $ok) { $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size([int]$r.Width, [int]$r.Height))) }
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Bmp)
        $g.Dispose(); $bmp.Dispose()
        $bytes = $ms.ToArray(); $ms.Dispose()
        $sha = [System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)
        return (($sha[0..7] | ForEach-Object { $_.ToString('x2') }) -join '')
    } catch { return '' }
}

function Open-DownloadsPage($window) {
    if ($null -ne (Get-RowList $window)) { return $true }
    foreach ($label in @('التحميلات', 'Downloads')) {
        $nav = Find-ByName $window $label $CT::Button
        if ($null -eq $nav) { continue }
        [void](Invoke-Element $nav)
        for ($i = 0; $i -lt 25; $i++) {
            Start-Sleep -Milliseconds 400
            if ($null -ne (Get-RowList $window)) { return $true }
        }
    }
    return ($null -ne (Get-RowList $window))
}

function Set-RowShape([string]$shape, [int]$rows) {
    # The queue as the seeder left it, cut down to the number of rows this variant wants, and for 'bare' stripped of
    # everything a row can do without: the note under it, the size, the bytes. Same template, less to draw.
    $doc = Get-Content (Join-Path $OutDir 'seeded-queue.json') -Raw | ConvertFrom-Json
    $jobs = @($doc.jobs)
    if ($rows -lt $jobs.Count) { $jobs = @($jobs[0..($rows - 1)]) }
    if ($shape -eq 'bare') {
        foreach ($job in $jobs) {
            $job.noteCode = ''
            $job.noteWhy = ''
            $job.noteSentence = ''
            $job.noteValues = $null
            $job.posterUrl = ''
            $job.synopsis = ''
            $job.sizeKnown = $false
            $job.expectedSize = 0
            $job.bytes = 0
        }
    }
    $doc.jobs = $jobs
    New-Item -ItemType Directory -Force -Path $appRoot | Out-Null
    $doc | ConvertTo-Json -Depth 12 | Set-Content -Path $appQueue -Encoding UTF8
    return $jobs.Count
}

function Wait-Quiet([string]$logPath, [int]$quietSeconds, [int]$maxSeconds, $proc) {
    # The app opens on the home feed and keeps fetching and decoding posters for the better part of a minute after the
    # window is up. A scroll measured during that is a scroll measured on a busy process, and the first three variants
    # were exactly that: stripping the rows changed the CPU by 7%, which is what a background load looks like when the
    # row gets the blame. So the app's own log is watched and the measurement waits until it stops growing.
    #
    # The wait itself is a measurement: the process's CPU is read once a second from the launch until it settles, so
    # "the app is busy for a minute after it opens" becomes seconds and a percentage rather than an impression. A fan
    # and a hot laptop are what that minute costs a person.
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
    $peak = 0
    foreach ($one in $series) { if ($one.CpuPercentOfOneCore -gt $peak) { $peak = $one.CpuPercentOfOneCore } }
    $totalCpu = if ($cpuStart -ge 0 -and $lastCpu -ge 0) { [math]::Round($lastCpu - $cpuStart, 2) } else { -1 }
    return [pscustomobject]@{
        Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)
        CpuSeconds = $totalCpu
        PeakPercentOfOneCore = $peak
        Series = $series
    }
}

function Measure-ScrollCost($window, $proc, [int]$steps, [bool]$capture) {
    $list = Get-RowList $window
    if ($null -eq $list) { return $null }
    $r = $list.Current.BoundingRectangle
    [void][CostInput]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds 400
    $proc.Refresh()
    $cpuBefore = $proc.TotalProcessorTime.TotalSeconds
    $latencies = New-Object System.Collections.ArrayList
    $frames = New-Object System.Collections.ArrayList
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $steps; $i++) {
        [CostInput]::ScrollDown(3)
        $one = [System.Diagnostics.Stopwatch]::StartNew()
        try { $null = $window.Current.Name } catch { }
        $one.Stop()
        [void]$latencies.Add([math]::Round($one.Elapsed.TotalMilliseconds, 1))
        if ($capture) {
            # PrintWindow asks the app to render the whole window for every capture, so the captures are part of what
            # this number costs. One variant runs without them so the instrument can be told apart from the scroll.
            [void]$frames.Add((Get-FrameHash $window))
            Start-Sleep -Milliseconds 40
            [void]$frames.Add((Get-FrameHash $window))
        } else {
            Start-Sleep -Milliseconds 100
        }
        Start-Sleep -Milliseconds 60
    }
    $clock.Stop()
    $proc.Refresh()
    $cpuAfter = $proc.TotalProcessorTime.TotalSeconds
    $wall = $clock.Elapsed.TotalSeconds
    $cpu = [math]::Round($cpuAfter - $cpuBefore, 2)
    $distinct = @($frames | Where-Object { $_ -ne '' } | Select-Object -Unique).Count
    $sorted = $latencies | Sort-Object
    return [pscustomobject]@{
        Steps = $steps; WallSeconds = [math]::Round($wall, 2)
        CpuSeconds = $cpu
        CpuPercentOfOneCore = if ($wall -gt 0) { [math]::Round(100 * $cpu / $wall, 1) } else { 0 }
        DistinctFrames = $distinct
        LatencyP50 = if ($sorted.Count) { $sorted[[int]([Math]::Floor($sorted.Count * 0.5))] } else { 0 }
        LatencyP95 = if ($sorted.Count) { $sorted[[Math]::Min($sorted.Count - 1, [int]([Math]::Floor($sorted.Count * 0.95)))] } else { 0 }
        LatencyMax = if ($sorted.Count) { $sorted[$sorted.Count - 1] } else { 0 }
        WorkingSetMB = [math]::Round($proc.WorkingSet64 / 1MB, 1)
    }
}

# ---- the run ----------------------------------------------------------------------------------

$server = $null
$app = $null
try {
    Log ('app: ' + $exe)
    Reset-AppState
    $server = Start-TestServer $OutDir
    Log ('test server: ' + $server.Url)
    $seeder = Start-SeedMany $server.Url $SeedRows
    $seeded = Wait-Until {
        if (-not (Test-Path $appQueue)) { return $false }
        try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }
        return (@($doc.jobs).Count -ge $SeedRows)
    } 180 400
    Start-Sleep -Milliseconds 800
    Stop-Hard $seeder
    if (-not $seeded) { throw 'the queue was not seeded' }
    Copy-Item $appQueue (Join-Path $OutDir 'seeded-queue.json') -Force
    Log ('seeded ' + $SeedRows + ' rows')

    $variants = @(
        @{ Name = 'as-seeded'; Shape = 'as-seeded'; Rows = 84; Capture = $true },
        @{ Name = 'as-seeded-no-capture'; Shape = 'as-seeded'; Rows = 84; Capture = $false },
        @{ Name = 'bare'; Shape = 'bare'; Rows = 84; Capture = $true },
        @{ Name = 'short'; Shape = 'as-seeded'; Rows = 12; Capture = $true }
    )
    foreach ($variant in $variants) {
        Stop-Hard $app; $app = $null
        Reset-AppState
        $written = Set-RowShape $variant.Shape $variant.Rows
        $app = Start-Process -FilePath $exe -PassThru
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
        $opened = Open-DownloadsPage $window
        if (-not $opened) { Start-Sleep -Seconds 2; $opened = Open-DownloadsPage $window }
        if (-not $opened) { Log ($variant.Name + ': the downloads page could not be opened'); continue }
        Start-Sleep -Seconds 2
        [void](Wait-Until { (Get-RowItems $window).Count -gt 0 } 20 300)
        $quietAfter = Wait-Quiet (Join-Path $OutDir 'downseed-shot.log') 5 150 $app
        # The app's log for this launch, kept. The wait is only useful if what it was waiting for can be read
        # afterwards: the first launch of a session spends fourteen seconds at a quarter of a core, and the log is
        # the only place that says what it was doing. Each variant deletes the log for the next one, so this is the
        # only copy.
        try { Copy-Item (Join-Path $OutDir 'downseed-shot.log') (Join-Path $OutDir ('scroll-cost-' + $variant.Name + '.log')) -Force } catch { }
        # The feed can take the page back while the app is settling, so the page is confirmed again after the wait.
        if ($null -eq (Get-RowList $window)) { [void](Open-DownloadsPage $window); Start-Sleep -Seconds 2 }
        Start-Sleep -Milliseconds 500
        $onScreen = @(Get-RowItems $window).Count
        $metrics = [pscustomobject]@{ QuietSeconds = $quietAfter.Seconds; QuietCpuSeconds = $quietAfter.CpuSeconds; QuietPeakPercent = $quietAfter.PeakPercentOfOneCore }
        $startupSeries = (($quietAfter.Series | ForEach-Object { $_.At.ToString() + 's:' + $_.CpuPercentOfOneCore + '%' }) -join ' ')
        Log ($variant.Name + ': the app went quiet after ' + $quietAfter.Seconds + ' s; it spent ' + $quietAfter.CpuSeconds + ' CPU seconds getting there (peak ' + $quietAfter.PeakPercentOfOneCore + '% of one core in a second); ' + $onScreen + ' rows on screen')
        Log ($variant.Name + ' startup, CPU per second from launch: ' + $startupSeries)
        $cost = Measure-ScrollCost $window $app $ScrollSteps ([bool]$variant.Capture)
        if ($null -eq $cost) { Log ($variant.Name + ': the row list was not found'); continue }
        $entry = [pscustomobject]@{
            Variant = $variant.Name; Rows = $written; RowsOnScreen = $onScreen; Captures = $variant.Capture
            QuietSeconds = $metrics.QuietSeconds; QuietCpuSeconds = $metrics.QuietCpuSeconds; QuietPeakPercent = $metrics.QuietPeakPercent
            Steps = $cost.Steps; WallSeconds = $cost.WallSeconds
            CpuSeconds = $cost.CpuSeconds; CpuPercentOfOneCore = $cost.CpuPercentOfOneCore
            DistinctFrames = $cost.DistinctFrames
            LatencyP50 = $cost.LatencyP50; LatencyP95 = $cost.LatencyP95; LatencyMax = $cost.LatencyMax
            WorkingSetMB = $cost.WorkingSetMB
        }
        [void]$results.Add($entry)
        Log ($variant.Name + ': ' + $written + ' rows (' + $onScreen + ' on screen), ' + $cost.Steps + ' wheel steps in ' + $cost.WallSeconds + ' s, cpu ' + $cost.CpuSeconds + ' s (' + $cost.CpuPercentOfOneCore + '% of one core), ' + $cost.DistinctFrames + ' distinct frames, p50 ' + $cost.LatencyP50 + ' ms p95 ' + $cost.LatencyP95 + ' ms max ' + $cost.LatencyMax + ' ms, working set ' + $cost.WorkingSetMB + ' MB')
        Stop-Hard $app; $app = $null
    }
} catch {
    Log ('the scroll cost run threw: ' + $_)
} finally {
    Stop-Hard $app
    Stop-Hard $server
    Set-Content -Path (Join-Path $OutDir 'scroll-cost.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'scroll-cost.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'scroll-cost.json') -Raw | Write-Host
    if ($results.Count -eq $variants.Count) { exit 0 } else { exit 1 }
}
