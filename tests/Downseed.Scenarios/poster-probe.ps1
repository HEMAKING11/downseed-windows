# Do the cards come on screen with their pictures, and what does a picture cost?
#
# fd2d0c1 fetches a card's picture when the card comes near the screen instead of fetching every picture at launch,
# and 1d6c08c makes two cards asking for the same picture wait on one fetch. Both are claims about what gets asked
# for, and when. A fixture whose rows carry no picture address cannot see either claim: the app logs
# "poster: frame=missing url=" and asks for nothing, which reads exactly like a fixed app and exactly like a broken
# one - the shell's own defect after a fast scroll was cards arriving as empty plates. So this probe measures two
# things on one build:
#
#   feed  the app's own home page, which is where its pictures come from. How many pictures the first screen costs,
#         how many scrolling that page to its end costs, and a frame of each, so whether the cards are drawn with
#         their pictures or as empty plates is something a person can see rather than something a count implies.
#   rows  a queue whose rows point at a real JPEG served by the test server, four of them at the same address. How
#         many requests arrive at the socket for 84 rows, and whether four cards sharing one address cost one fetch.
#
# Nothing here touches app code: it writes a queue, starts the app, scrolls it, and counts what was asked for.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int]$SeedRows = 84,
    [int]$FeedSteps = 40,
    [int]$RowSteps = 24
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
    Write-Host ('POSTER ' + $stamp + ' ' + $line)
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
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}

function Start-TestServer([string]$dir) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    Remove-Item ($portFile + '.requests.txt') -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, 'Segmented', '1', '200000') -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw 'the test server did not start' }
    return [pscustomobject]@{ Process = $proc; Url = 'http://127.0.0.1:' + (Get-Content $portFile -Raw).Trim(); Requests = ($portFile + '.requests.txt') }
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
public static class PosterInput {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);
    public const uint Wheel = 0x0800;
    public static void ScrollDown(int notches) { mouse_event(Wheel, 0, 0, -120 * notches, UIntPtr.Zero); }
}
public static class PosterWindow {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    public const uint RenderFullContent = 2;
}
'@

$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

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

function Invoke-Element($element) {
    try {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        return $true
    } catch { return $false }
}

function Find-ByName($root, [string]$name, $controlType) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)))
    return $root.FindFirst($TS::Descendants, $cond)
}

function Get-BiggestScroller($window) {
    # The page that is on screen owns the scroll. The biggest element that answers the scroll pattern is that page,
    # which is what makes this work on the home feed as well as on the downloads list.
    $best = $null
    $bestArea = 0
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)
    foreach ($el in $window.FindAll($TS::Descendants, $cond)) {
        try {
            $r = $el.Current.BoundingRectangle
            $area = $r.Width * $r.Height
            if ($area -gt $bestArea) { $best = $el; $bestArea = $area }
        } catch { }
    }
    return $best
}

function Get-ScrollState($window) {
    $el = Get-BiggestScroller $window
    if ($null -eq $el) { return $null }
    try {
        $p = $el.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        $before = $p.Current
        if ($before.VerticallyScrollable -and $before.VerticalScrollPercent -lt 0) {
            try { $p.SetScrollPercent(-1, 0) } catch { }
            Start-Sleep -Milliseconds 300
            $before = $p.Current
        }
        return [pscustomobject]@{
            Percent = [math]::Round($before.VerticalScrollPercent, 1)
            Scrollable = $before.VerticallyScrollable
            ViewHeight = $before.VerticalViewSize
            Rect = $el.Current.BoundingRectangle
            Element = $el
        }
    } catch { return $null }
}

function Get-Cards($window) {
    # Whatever the page draws one of per card. The feed and the list both draw their entries as list items.
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::ListItem)
    return @($window.FindAll($TS::Descendants, $cond))
}

function Save-Frame($window, [string]$path) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [PosterWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [PosterWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc)
        if (-not $ok) { $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size([int]$r.Width, [int]$r.Height))) }
        $g.Dispose()
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        return $true
    } catch {
        Log ('could not save a frame to ' + $path + ': ' + $_.Exception.Message)
        return $false
    }
}

function Get-FrameHash($window) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return '' }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [PosterWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [PosterWindow]::RenderFullContent)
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

function Get-PosterCounts([string]$logPath) {
    # The app's own account of what it asked for. A fetch line and a decode line are separate: a picture can be asked
    # for and then fail to decode, and that is exactly the empty plate the shell saw.
    $counts = [ordered]@{ FetchOk = 0; DecodeOk = 0; FetchFail = 0; DecodeFail = 0; MissingAddress = 0 }
    if (-not (Test-Path $logPath)) { return [pscustomobject]$counts }
    try {
        $text = Get-Content $logPath -Raw
        $counts.FetchOk = ([regex]::Matches($text, 'poster: fetch ok')).Count
        $counts.DecodeOk = ([regex]::Matches($text, 'poster: decode ok')).Count
        $counts.FetchFail = ([regex]::Matches($text, 'poster: fetch (failed|fail)')).Count
        $counts.DecodeFail = ([regex]::Matches($text, 'poster: decode (failed|fail)')).Count
        $counts.MissingAddress = ([regex]::Matches($text, 'poster: frame=missing')).Count
    } catch { }
    return [pscustomobject]$counts
}

function Get-ServedPosters([string]$requestLog) {
    # What arrived at the socket. The app's count is what it thinks it asked for; this is what was actually served,
    # so a request that never left the app cannot hide here.
    $out = [ordered]@{ Total = 0; Distinct = 0; Paths = '' }
    if (-not (Test-Path $requestLog)) { return [pscustomobject]$out }
    try {
        $paths = @(Get-Content $requestLog | Where-Object { $_ -match ' /poster/' } | ForEach-Object { ($_ -split ' ')[2] })
        $out.Total = $paths.Count
        $distinct = @($paths | Select-Object -Unique)
        $out.Distinct = $distinct.Count
        $out.Paths = (($distinct | Sort-Object) -join ',')
    } catch { }
    return [pscustomobject]$out
}

function Wait-Quiet([string]$logPath, [int]$quietSeconds, [int]$maxSeconds, $proc) {
    # The app's own log stops growing when it has stopped working. Waiting on that instead of on a sleep is the
    # difference between measuring the first screen and measuring the first screen plus whatever was still loading.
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
    return [pscustomobject]@{
        Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)
        CpuSeconds = $totalCpu
        Series = @($series)
    }
}

function Scroll-Page($window, $proc, [int]$steps) {
    # The wheel over the middle of the page, the way a person scrolls it. Every step is timed and hashed, so a page
    # that answers in one frame and a page that answers in ten can be told apart.
    # The home feed answers no scroll pattern at all, so the wheel is aimed at the page itself and the movement is
    # proved by the frames: a page that did not move hashes the same every step.
    $state = Get-ScrollState $window
    $r = $null
    if ($null -ne $state -and $state.Scrollable) { $r = $state.Rect }
    if ($null -eq $r) {
        try { $r = $window.Current.BoundingRectangle } catch { return $null }
    }
    if ($null -eq $r -or $r.Width -le 8 -or $r.Height -le 8) { return $null }
    [void][PosterInput]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds 400
    $proc.Refresh()
    $cpuBefore = $proc.TotalProcessorTime.TotalSeconds
    $latencies = New-Object System.Collections.ArrayList
    $frames = New-Object System.Collections.ArrayList
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $steps; $i++) {
        [PosterInput]::ScrollDown(3)
        $one = [System.Diagnostics.Stopwatch]::StartNew()
        try { $null = $window.Current.Name } catch { }
        $one.Stop()
        [void]$latencies.Add([math]::Round($one.Elapsed.TotalMilliseconds, 1))
        [void]$frames.Add((Get-FrameHash $window))
        Start-Sleep -Milliseconds 80
    }
    $clock.Stop()
    $proc.Refresh()
    $cpuAfter = $proc.TotalProcessorTime.TotalSeconds
    $wall = $clock.Elapsed.TotalSeconds
    $cpu = [math]::Round($cpuAfter - $cpuBefore, 2)
    $after = Get-ScrollState $window
    $sorted = $latencies | Sort-Object
    return [pscustomobject]@{
        Steps = $steps
        WallSeconds = [math]::Round($wall, 2)
        CpuSeconds = $cpu
        CpuPercentOfOneCore = if ($wall -gt 0) { [math]::Round(100 * $cpu / $wall, 1) } else { 0 }
        DistinctFrames = @($frames | Where-Object { $_ -ne '' } | Select-Object -Unique).Count
        LatencyP50 = if ($sorted.Count) { $sorted[[int]([Math]::Floor($sorted.Count * 0.5))] } else { 0 }
        LatencyP95 = if ($sorted.Count) { $sorted[[Math]::Min($sorted.Count - 1, [int]([Math]::Floor($sorted.Count * 0.95)))] } else { 0 }
        LatencyMax = if ($sorted.Count) { $sorted[$sorted.Count - 1] } else { 0 }
        OffsetBefore = $(if ($null -ne $state) { $state.Percent } else { -1 })
        OffsetAfter = $(if ($null -ne $after) { $after.Percent } else { -1 })
        Moved = (@($frames | Where-Object { $_ -ne '' } | Select-Object -Unique).Count -gt 1)
        WorkingSetMB = [math]::Round($proc.WorkingSet64 / 1MB, 1)
    }
}

function Invoke-FastScroll($window, [int]$steps, [int]$notches) {
    # A burst: the wheel turned as fast as the events can be sent, with nothing waited for in between. This is the
    # shape the shell's defect was found in - cards on screen before their pictures are, and if the fill waits on an
    # event that never comes, the plates stay empty.
    $state = Get-ScrollState $window
    $r = $null
    if ($null -ne $state -and $state.Scrollable) { $r = $state.Rect }
    if ($null -eq $r) { try { $r = $window.Current.BoundingRectangle } catch { return $false } }
    [void][PosterInput]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds 200
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $steps; $i++) { [PosterInput]::ScrollDown($notches) }
    $clock.Stop()
    return [pscustomobject]@{ Steps = $steps; Notches = $notches; Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 2) }
}

# ---- the run ----------------------------------------------------------------------------------

$server = $null
$app = $null
try {
    Log ('app: ' + $exe)

    # ---- feed: the app's own pictures, on the app's own page ----
    Reset-AppState
    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    [void](Wait-Until { $null -ne (Get-ScrollState $window) } 40 500)
    $quiet1 = Wait-Quiet $appLog 5 120 $app
    $first = Get-PosterCounts $appLog
    $cards1 = @(Get-Cards $window).Count
    $state1 = Get-ScrollState $window
    [void](Save-Frame $window (Join-Path $shotDir 'poster-01-feed-first.png'))
    Log ('feed, first screen: the app went quiet after ' + $quiet1.Seconds + ' s (' + $quiet1.CpuSeconds + ' CPU s); ' + $cards1 + ' cards on screen; it asked for ' + $first.FetchOk + ' pictures, decoded ' + $first.DecodeOk + ', failed ' + $first.FetchFail + ' fetches and ' + $first.DecodeFail + ' decodes, ' + $first.MissingAddress + ' cards had no picture address')
    $feedScroll = Scroll-Page $window $app $FeedSteps
    if ($null -eq $feedScroll) {
        Log 'feed: the page answers no scroll pattern, so scrolling it to the end could not be measured'
    } else {
        $quiet2 = Wait-Quiet $appLog 5 120 $app
        $after = Get-PosterCounts $appLog
        [void](Save-Frame $window (Join-Path $shotDir 'poster-02-feed-end.png'))
        Log ('feed, scrolled: ' + $feedScroll.Steps + ' wheel steps (moved: ' + $feedScroll.Moved + ') took it to ' + $feedScroll.OffsetBefore + '% -> ' + $feedScroll.OffsetAfter + '% in ' + $feedScroll.WallSeconds + ' s (cpu ' + $feedScroll.CpuSeconds + ' s, ' + $feedScroll.CpuPercentOfOneCore + '% of one core, ' + $feedScroll.DistinctFrames + ' distinct frames, p95 ' + $feedScroll.LatencyP95 + ' ms); after settling it had asked for ' + $after.FetchOk + ' pictures in all (' + ($after.FetchOk - $first.FetchOk) + ' of them after the scroll), decoded ' + $after.DecodeOk + ', failed ' + $after.FetchFail + ' fetches and ' + $after.DecodeFail + ' decodes, ' + $after.MissingAddress + ' cards had no picture address; the scroll itself settled in ' + $quiet2.Seconds + ' s at ' + $quiet2.CpuSeconds + ' CPU s')
        [void]$results.Add([pscustomobject]@{
            Variant = 'feed'; CardsOnScreen = $cards1
            FetchesFirstScreen = $first.FetchOk; FetchesAfterScroll = $after.FetchOk
            DecodesFirstScreen = $first.DecodeOk; DecodesAfterScroll = $after.DecodeOk
            FetchFailures = $after.FetchFail; DecodeFailures = $after.DecodeFail; CardsWithoutAddress = $after.MissingAddress
            QuietSeconds = $quiet1.Seconds; QuietCpuSeconds = $quiet1.CpuSeconds
            OffsetBefore = $feedScroll.OffsetBefore; OffsetAfter = $feedScroll.OffsetAfter
            ScrollCpuSeconds = $feedScroll.CpuSeconds; ScrollCpuPercent = $feedScroll.CpuPercentOfOneCore
            ScrollP95Ms = $feedScroll.LatencyP95; ScrollDistinctFrames = $feedScroll.DistinctFrames
        })
    }
    # ---- the burst: cards on screen before their pictures, which is where empty plates come from ----
    $burst = Invoke-FastScroll $window 6 5
    if ($null -ne $burst) {
        $nowCounts = Get-PosterCounts $appLog
        [void](Save-Frame $window (Join-Path $shotDir 'poster-05-feed-burst-now.png'))
        Start-Sleep -Seconds 3
        $laterCounts = Get-PosterCounts $appLog
        [void](Save-Frame $window (Join-Path $shotDir 'poster-06-feed-burst-3s.png'))
        Log ('feed, burst: ' + $burst.Steps + ' wheel steps of ' + $burst.Notches + ' notches sent in ' + $burst.Seconds + ' s with nothing waited for; at that moment the app had asked for ' + $nowCounts.FetchOk + ' pictures and decoded ' + $nowCounts.DecodeOk + ', and three seconds later ' + $laterCounts.FetchOk + ' asked for and ' + $laterCounts.DecodeOk + ' decoded (' + ($laterCounts.FetchOk - $nowCounts.FetchOk) + ' pictures asked for after the burst, ' + $laterCounts.FetchFail + ' fetch failures, ' + $laterCounts.DecodeFail + ' decode failures)')
        [void]$results.Add([pscustomobject]@{
            Variant = 'feed-burst'; BurstSteps = $burst.Steps; BurstNotches = $burst.Notches; BurstSeconds = $burst.Seconds
            FetchesAtBurst = $nowCounts.FetchOk; DecodesAtBurst = $nowCounts.DecodeOk
            FetchesThreeSecondsLater = $laterCounts.FetchOk; DecodesThreeSecondsLater = $laterCounts.DecodeOk
            FetchFailures = $laterCounts.FetchFail; DecodeFailures = $laterCounts.DecodeFail
        })
    }
    Stop-Hard $app; $app = $null

    # ---- rows: pictures on the queue's own rows, four of them sharing one address ----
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
    $sharing = 4
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        $jobs = @($doc.jobs)
        for ($i = 0; $i -lt $jobs.Count; $i++) {
            # The first four rows share one address: 1d6c08c says two cards asking for the same picture wait on one
            # fetch, and the socket is where that is either true or not.
            $n = if ($i -lt $sharing) { 0 } else { $i }
            $jobs[$i].posterUrl = $server.Url + '/poster/' + $n + '.jpg'
        }
        $doc.jobs = $jobs
        $doc | ConvertTo-Json -Depth 12 | Set-Content -Path $appQueue -Encoding UTF8
        Log ('every one of the ' + $jobs.Count + ' rows now points at a picture; the first ' + $sharing + ' share ' + $server.Url + '/poster/0.jpg')
    } catch {
        Log ('could not give the rows a picture address: ' + $_.Exception.Message)
    }
    Copy-Item $appQueue (Join-Path $OutDir 'seeded-queue.json') -Force

    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    $opened = $false
    foreach ($label in @('التحميلات', 'Downloads')) {
        $nav = Find-ByName $window $label $CT::Button
        if ($null -ne $nav) { [void](Invoke-Element $nav); Start-Sleep -Milliseconds 800; $opened = $true; break }
    }
    if (-not $opened) { Log 'rows: the downloads page could not be opened' }
    Start-Sleep -Seconds 2
    [void](Wait-Until { @(Get-Cards $window).Count -gt 0 } 20 300)
    $quiet3 = Wait-Quiet $appLog 5 120 $app
    $rowsFirst = Get-PosterCounts $appLog
    $servedFirst = Get-ServedPosters $server.Requests
    $cards2 = @(Get-Cards $window).Count
    [void](Save-Frame $window (Join-Path $shotDir 'poster-03-rows-first.png'))
    Log ('rows, first screen: quiet after ' + $quiet3.Seconds + ' s (' + $quiet3.CpuSeconds + ' CPU s); ' + $cards2 + ' rows on screen; the app asked for ' + $rowsFirst.FetchOk + ' pictures and decoded ' + $rowsFirst.DecodeOk + ' (' + $rowsFirst.FetchFail + ' fetch failures, ' + $rowsFirst.DecodeFail + ' decode failures); the server served ' + $servedFirst.Total + ' picture requests for ' + $servedFirst.Distinct + ' distinct addresses')
    $rowScroll = Scroll-Page $window $app $RowSteps
    if ($null -eq $rowScroll) {
        Log 'rows: the list answers no scroll pattern, so scrolling it to the end could not be measured'
    } else {
        $quiet4 = Wait-Quiet $appLog 5 120 $app
        $rowsAfter = Get-PosterCounts $appLog
        $servedAfter = Get-ServedPosters $server.Requests
        [void](Save-Frame $window (Join-Path $shotDir 'poster-04-rows-end.png'))
        Log ('rows, scrolled: ' + $rowScroll.Steps + ' wheel steps (moved: ' + $rowScroll.Moved + ') took it to ' + $rowScroll.OffsetBefore + '% -> ' + $rowScroll.OffsetAfter + '% in ' + $rowScroll.WallSeconds + ' s (cpu ' + $rowScroll.CpuSeconds + ' s, ' + $rowScroll.DistinctFrames + ' distinct frames, p95 ' + $rowScroll.LatencyP95 + ' ms); in all the app asked for ' + $rowsAfter.FetchOk + ' pictures and decoded ' + $rowsAfter.DecodeOk + '; the server served ' + $servedAfter.Total + ' picture requests for ' + $servedAfter.Distinct + ' distinct addresses of ' + $SeedRows + ' rows')
        Log ('rows: the addresses the server was asked for: ' + $servedAfter.Paths)
        [void]$results.Add([pscustomobject]@{
            Variant = 'rows'; CardsOnScreen = $cards2
            FetchesFirstScreen = $rowsFirst.FetchOk; FetchesAfterScroll = $rowsAfter.FetchOk
            DecodesFirstScreen = $rowsFirst.DecodeOk; DecodesAfterScroll = $rowsAfter.DecodeOk
            FetchFailures = $rowsAfter.FetchFail; DecodeFailures = $rowsAfter.DecodeFail; CardsWithoutAddress = $rowsAfter.MissingAddress
            ServedFirstScreen = $servedFirst.Total; ServedAfterScroll = $servedAfter.Total
            DistinctAddressesServed = $servedAfter.Distinct; RowsSeeded = $SeedRows; RowsSharingOneAddress = $sharing
            QuietSeconds = $quiet3.Seconds; QuietCpuSeconds = $quiet3.CpuSeconds
            OffsetBefore = $rowScroll.OffsetBefore; OffsetAfter = $rowScroll.OffsetAfter
            ScrollCpuSeconds = $rowScroll.CpuSeconds; ScrollCpuPercent = $rowScroll.CpuPercentOfOneCore
            ScrollP95Ms = $rowScroll.LatencyP95; ScrollDistinctFrames = $rowScroll.DistinctFrames
        })
    }
} catch {
    Log ('the poster probe threw: ' + $_)
} finally {
    Stop-Hard $app
    Stop-Hard $server
    Set-Content -Path (Join-Path $OutDir 'poster-probe.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'poster-probe.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'poster-probe.json') -Raw | Write-Host
    if ($results.Count -ge 1) { exit 0 } else { exit 1 }
}
