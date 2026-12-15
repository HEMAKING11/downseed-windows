# The row the site refused, and nothing else: does the network coming back wake it?
#
# "Refused" here is the site answering 429 with Retry-After on every request, which is what the app parks with a
# countdown ("السيرفر رفض، بنحاول تاني بعد N ثوان"). A 404 is terminal and never parks, so it cannot answer this.
#
# a06ce0d adds WakeWaitingOnNetwork, which is supposed to tell a row that is waiting on the connection from a row that
# is parked because the site refused it. Only the second half is still in question: a row that the site refused must
# not move when the network returns. This script seeds exactly one such row (a server that answers 404 every time),
# lets it be refused and parked, turns the machine's adapters off and on again, and reads the row's sentence, its
# bytes, and the engine's own wake lines before and after.
#
# Nothing here touches app code.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int]$RefusePort = 45778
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
$startedAt = Get-Date

function Log([string]$line) {
    $stamp = (Get-Date -Format 'HH:mm:ss.fff')
    Write-Host ('NET ' + $stamp + ' ' + $line)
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

function Start-TestServer([string]$dir, [string]$name, [string]$behavior, [int]$mb, [int]$rate, [int]$port) {
    $portFile = Join-Path $dir ($name + '-port.txt')
    $shaFile = Join-Path $dir ($name + '-sha.txt')
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, $behavior, "$mb", "$rate", "$port") -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw ('the ' + $name + ' server did not start') }
    $actual = (Get-Content $portFile -Raw).Trim()
    # The port it says it is on, against the port it was asked for. A server on a free port while the row points at
    # the one I asked for is exactly what made the last run's continuation unmeasurable.
    Log ($name + ' server: asked for port ' + $port + ', listening on ' + $actual + ', same=' + ("$port" -eq "$actual"))
    return [pscustomobject]@{ Process = $proc; Port = [int]$actual; Url = 'http://127.0.0.1:' + $actual }
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NetInput {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);
    public const uint RightDown = 0x0008;
    public const uint RightUp = 0x0010;
    public static void RightClick() { mouse_event(RightDown, 0, 0, 0, UIntPtr.Zero); mouse_event(RightUp, 0, 0, 0, UIntPtr.Zero); }
}
public static class NetWindow {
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

function Find-ByName($root, [string]$name, $controlType) {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)),
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $name)))
    return $root.FindFirst($TS::Descendants, $cond)
}

function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}

function Get-Rows($window) {
    $list = $null
    $condList = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::List)
    foreach ($l in $window.FindAll($TS::Descendants, $condList)) { try { if (-not $l.Current.IsOffscreen) { $list = $l; break } } catch { } }
    if ($null -eq $list) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::ListItem)
    return @($list.FindAll($TS::Descendants, $cond))
}

function Get-RowWord($window, [int]$index) {
    $rows = Get-Rows $window
    if ($rows.Count -le $index) { return '' }
    try { return $rows[$index].Current.Name } catch { return '' }
}

function Get-AppBytes([string]$needle) {
    # Both rows download /file?i=0, so the needle has to carry the port. -like cannot be used for it either: it
    # reads the ? in the URL as a wildcard.
    if (-not (Test-Path $appQueue)) { return -1 }
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        foreach ($job in (@($doc.jobs) + @($doc.history))) {
            if ($null -eq $job) { continue }
            if (('' + $job.Url).Contains($needle)) { return [long]$job.Bytes }
        }
    } catch { }
    return -1
}

function Get-QueueJobs {
    # What the queue file actually holds, as the proof that the row is in it before the app is opened. Both lists are
    # read: a job that failed its first attempt can move from jobs to history inside a second, and a reader that only
    # looked at jobs would say the queue is empty while the row is right there.
    if (-not (Test-Path $appQueue)) { return @() }
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        $out = New-Object System.Collections.ArrayList
        foreach ($job in @($doc.jobs)) {
            if ($null -eq $job) { continue }
            [void]$out.Add([pscustomobject]@{ List = 'jobs'; Url = ('' + $job.Url); Bytes = [long]$job.Bytes; Status = ('' + $job.Status) })
        }
        foreach ($job in @($doc.history)) {
            if ($null -eq $job) { continue }
            [void]$out.Add([pscustomobject]@{ List = 'history'; Url = ('' + $job.Url); Bytes = [long]$job.Bytes; Status = ('' + $job.Status) })
        }
        return @($out)
    } catch { return @() }
}

function Get-FromServer([string]$logPath) {
    # The engine's own count of what this session took from the server, which is not the same number as the bytes the
    # row shows: bytes carries what was already on the disk before the cut, fromServer carries this session only.
    if (-not (Test-Path $logPath)) { return -1 }
    try {
        $m = [regex]::Matches((Get-Content $logPath -Raw), 'fromServer=(\d+)')
        if ($m.Count -gt 0) { return [long]$m[$m.Count - 1].Groups[1].Value }
    } catch { }
    return -1
}

function Save-Frame($window, [string]$path) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [NetWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [NetWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc)
        if (-not $ok) { $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size([int]$r.Width, [int]$r.Height))) }
        $g.Dispose()
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        return $true
    } catch { return $false }
}

function Test-PortOpen([string]$url) {
    $u = [Uri]$url
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $task = $client.ConnectAsync($u.Host, $u.Port)
        if (-not $task.Wait(2000)) { return $false }
        return $client.Connected
    } catch { return $false } finally { try { $client.Close() } catch { } }
}

function Press-RowAction($window, [int]$index, [string]$what) {
    $rows = Get-Rows $window
    if ($rows.Count -le $index) { return $false }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
    foreach ($b in $rows[$index].FindAll($TS::Descendants, $cond)) {
        try {
            if ($b.Current.IsOffscreen) { continue }
            $name = $b.Current.Name
            if (Invoke-Element $b) { Log ($what + ': pressed "' + $name + '"'); return $true }
        } catch { }
    }
    return $false
}

function Get-MenuItems($window, [int]$index) {
    # The row's own menu, from a right click on the row: the keyboard route opens the window's menu instead.
    $rows = Get-Rows $window
    if ($rows.Count -le $index) { return @() }
    try {
        $rr = $rows[$index].Current.BoundingRectangle
        [void][NetInput]::SetCursorPos([int]($rr.X + 40), [int]($rr.Y + $rr.Height / 2))
        Start-Sleep -Milliseconds 200
        [NetInput]::RightClick()
    } catch { }
    Start-Sleep -Milliseconds 900
    $names = New-Object System.Collections.ArrayList
    $items = New-Object System.Collections.ArrayList
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::MenuItem)
    foreach ($item in $window.FindAll($TS::Descendants, $cond)) {
        try {
            if ($item.Current.IsOffscreen) { continue }
            if ($item.Current.Name.Length -eq 0) { continue }
            [void]$names.Add($item.Current.Name)
            [void]$items.Add($item)
        } catch { }
    }
    return [pscustomobject]@{ Names = @($names); Items = @($items) }
}


function Get-NetworkAttempts([string]$logPath) {
    # The engine writes one line per row it wakes on a network change. That line, not the byte count, is what says
    # whether the row moved: a refused row never receives a byte either way.
    if (-not (Test-Path $logPath)) { return @() }
    try { return @([regex]::Matches((Get-Content $logPath -Raw), '(?m)^.*network attempt=.*$') | ForEach-Object { $_.Value.Trim() }) } catch { return @() }
}

function Get-Countdown([string]$word) {
    # The seconds the row says it will wait, so an early jump can be told from the row's own rhythm.
    $m = [regex]::Match($word, 'بعد\s+(\d+)\s+ثوان')
    if ($m.Success) { return [int]$m.Groups[1].Value }
    return -1
}

# ---- the run ----------------------------------------------------------------------------------

$server = $null
$app = $null
$adapters = @()
try {
    Log ('app: ' + $exe)
    Reset-AppState

    $rowFile = 'http://127.0.0.1:' + $RefusePort + '/file?i=0'
    # The row is seeded while nothing is listening on its port: the seeder is an engine itself and starts downloading
    # the moment the job is added, so a live server would answer 404 and the job would be gone from the queue before
    # the record could be read. With no listener the attempt fails as retryable and the row is written as waiting.
    $seeder = Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, ('http://127.0.0.1:' + $RefusePort), '1') -PassThru -WindowStyle Hidden
    $seen = Wait-Until { if (-not (Test-Path $appQueue)) { return $false }; try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }; return ((@($doc.jobs) + @($doc.history) | Where-Object { $null -ne $_ -and ('' + $_.Url).Contains('/file?i=0') }).Count -ge 1) } 20 150
    Start-Sleep -Milliseconds 300
    Stop-Hard $seeder
    $queued = Get-QueueJobs
    Log ('seeded=' + $seen + '; the queue holds ' + $queued.Count + ' row(s) before the app opens: ' + (($queued | ForEach-Object { '[' + $_.List + '] ' + $_.Url + ' [' + $_.Status + ' ' + $_.Bytes + ']' }) -join ' | '))
    if ($queued.Count -lt 1) {
        $raw = if (Test-Path $appQueue) { (Get-Content $appQueue -Raw) } else { '(no queue file)' }
        Log ('the queue file: ' + $raw)
        throw 'the queue does not hold the refused row, so the question cannot be asked'
    }

    # Now the server that answers 404 comes up on the row's own port.
    # 429 with Retry-After on every request: the site refusing the request, which is the state the app parks with a
    # countdown. A 404 is a different thing entirely - "no file at this link" - and is terminal, so it never parks.
    $server = Start-TestServer $OutDir 'refuse' 'BusyAlways' 1 0 $RefusePort
    Log ('the refusing server: ' + $server.Url + '; the row asks for ' + $rowFile)

    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    $nav = Find-ByName $window 'التحميلات' $CT::Button
    if ($null -ne $nav) { [void](Invoke-Element $nav); Start-Sleep -Seconds 2 }
    $one = Wait-Until { (Get-Rows $window).Count -ge 1 } 40 300
    Start-Sleep -Seconds 1
    Log ('one row on screen=' + $one + ': "' + (Get-RowWord $window 0) + '"')
    if (-not $one) { throw 'the list did not show the row, so the question cannot be asked' }

    # Let it try, so it is parked on the site's own refusal and not on anything else. The restored row usually retries
    # by itself as soon as the app opens, so the resume press is only a nudge when it does not.
    $parked = Wait-Until { $w = Get-RowWord $window 0; return ($w -match 'رفض') -and ((Get-Countdown $w) -ge 0) } 10 500
    if (-not $parked) { [void](Press-RowAction $window 0 'resume the refused row') }
    $parked = Wait-Until { $w = Get-RowWord $window 0; return ($w -match 'رفض') -and ((Get-Countdown $w) -ge 0) } 90 500
    Start-Sleep -Seconds 1
    $before = Get-RowWord $window 0
    $bytesBefore = Get-AppBytes $rowFile
    $fromBefore = Get-FromServer $appLog
    $wakesBefore = Get-NetworkAttempts $appLog
    Log ('before the toggle: parked=' + $parked + '; row="' + $before + '"; countdown=' + (Get-Countdown $before) + ' s; bytes=' + $bytesBefore + '; fromServer=' + $fromBefore + '; network-wake lines so far=' + $wakesBefore.Count)
    if (-not $parked) { throw ('the row is not parked on the site''s refusal, so this run cannot answer the question: "' + $before + '"') }
    [void](Save-Frame $window (Join-Path $shotDir 'refused-01-before-toggle.png'))

    $adapters = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' } | ForEach-Object { $_.Name })
    Log ('adapters to toggle: ' + ($adapters -join ', '))
    if ($adapters.Count -eq 0) { throw 'no adapter to toggle, so there is no network change to test' }
    foreach ($name in $adapters) { try { Disable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop } catch { Log ('could not disable ' + $name + ': ' + $_.Exception.Message) } }
    Start-Sleep -Seconds 3
    $offWord = Get-RowWord $window 0
    Log ('while the network is off: row="' + $offWord + '"; bytes=' + (Get-AppBytes $rowFile) + '; fromServer=' + (Get-FromServer $appLog))
    foreach ($name in $adapters) { try { Enable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop } catch { Log ('could not enable ' + $name + ': ' + $_.Exception.Message) } }
    $enabledAt = Get-Date
    Log ('network back at ' + $enabledAt.ToString('HH:mm:ss.fff') + '; row="' + (Get-RowWord $window 0) + '"; bytes=' + (Get-AppBytes $rowFile))

    $moved = $false
    $movedAfter = -1
    $countdowns = New-Object System.Collections.ArrayList
    for ($i = 1; $i -le 60; $i++) {
        Start-Sleep -Milliseconds 250
        $word = Get-RowWord $window 0
        $bytes = Get-AppBytes $rowFile
        $secs = [math]::Round(((Get-Date) - $enabledAt).TotalSeconds, 2)
        [void]$countdowns.Add('' + $secs + 's:' + (Get-Countdown $word))
        if ($bytes -gt $bytesBefore -and -not $moved) { $moved = $true; $movedAfter = $secs }
        if ($i -le 24 -or $i % 4 -eq 0) { Log ('+' + $secs + 's: row="' + $word + '"; countdown=' + (Get-Countdown $word) + ' s; bytes=' + $bytes + '; fromServer=' + (Get-FromServer $appLog)) }
    }
    $wakesAfter = Get-NetworkAttempts $appLog
    $newWakes = @($wakesAfter | Where-Object { $wakesBefore -notcontains $_ })
    [void](Save-Frame $window (Join-Path $shotDir 'refused-02-after-toggle.png'))

    $after = Get-RowWord $window 0
    Log ('after: row="' + $after + '"; bytes=' + (Get-AppBytes $rowFile) + '; fromServer=' + (Get-FromServer $appLog) + '; new network-wake lines=' + $newWakes.Count)
    foreach ($line in $newWakes) { Log ('wake line: ' + $line) }
    Log ('countdown trace: ' + ($countdowns -join ' '))

    $verdict = if ($moved -or $newWakes.Count -gt 0) { 'the refused row woke' } else { 'the refused row stayed put' }
    Log ('verdict: ' + $verdict + ' (bytes ' + $bytesBefore + ' -> ' + (Get-AppBytes $rowFile) + '; fromServer ' + $fromBefore + ' -> ' + (Get-FromServer $appLog) + ')')
    [void]$results.Add([pscustomobject]@{
        RefusedRowBefore = $before
        RefusedRowAfter = $after
        BytesBefore = $bytesBefore
        BytesAfter = (Get-AppBytes $rowFile)
        FromServerBefore = $fromBefore
        FromServerAfter = (Get-FromServer $appLog)
        NewWakeLines = $newWakes.Count
        BytesMoved = $moved
        MovedAfterSeconds = $movedAfter
        Verdict = $verdict
    })
}
catch {
    Log ('the refused probe threw: ' + $_.Exception.Message)
}
finally {
    foreach ($name in $adapters) { try { Enable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop } catch { } }
    if ($null -ne $app) { Stop-Hard $app }
    if ($null -ne $server) { Stop-Hard $server.Process }
    $json = [pscustomobject]@{ results = @($results); machine = $env:COMPUTERNAME; startedAt = $startedAt.ToString('o') }
    $json | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'refused-probe.json') -Encoding UTF8
    $lines | Set-Content -Path (Join-Path $OutDir 'refused-probe.txt') -Encoding UTF8
}
