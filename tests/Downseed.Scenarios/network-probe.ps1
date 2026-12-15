# The connection comes back: which rows wake, how fast, and where they carry on from.
#
# a06ce0d adds WakeWaitingOnNetwork: when the network comes back, a row that is waiting because of the connection
# drops its countdown and tries again at that moment; a row parked because the site refused it is not woken. That is
# two behaviours that have to be seen separately, and only a real network change produces the event - a local server
# coming back on its port does not, so this script toggles the machine's own adapters.
#
# The row that is waiting on the connection is one I cut mid-transfer (its server is killed, then put back on the
# same port). The row that was refused by the site is seeded against a server that answers 404 every time. Both are
# in the list before the toggle, and both are read every half second afterwards.
#
# Nothing here touches app code.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int]$Megabytes = 40,
    [int]$BytesPerSecond = 400000,
    [int]$CutPort = 45777,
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
    # What the queue file actually holds, as the proof that both rows are in it before the app is opened.
    if (-not (Test-Path $appQueue)) { return @() }
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        $out = New-Object System.Collections.ArrayList
        foreach ($job in @($doc.jobs)) {
            if ($null -eq $job) { continue }
            [void]$out.Add([pscustomobject]@{ Url = ('' + $job.Url); Bytes = [long]$job.Bytes; Status = ('' + $job.Status) })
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

# ---- the run ----------------------------------------------------------------------------------

$serverA = $null
$serverB = $null
$app = $null
$adapters = @()
try {
    Log ('app: ' + $exe)
    Reset-AppState

    # The row that will be waiting on the connection, and the row the site refused.
    $serverA = Start-TestServer $OutDir 'cut' 'Segmented' $Megabytes $BytesPerSecond $CutPort
    $serverB = Start-TestServer $OutDir 'refuse' 'NotFoundAlways' 1 0 $RefusePort
    Log ('slow server: ' + $serverA.Url + '; refusing server: ' + $serverB.Url)
    # The slow row's own address, kept as a string: $serverA is set to null at the cut, and a null URL there would
    # have made the byte needle empty, which matches the first job in the queue - the refused row.
    $slowFile = 'http://127.0.0.1:' + $serverA.Port + '/file?i=0'

    # The refused row first, then the row that will be cut. Each seeder is an engine in its own right, so it starts
    # downloading the moment the job is added: it is killed as soon as its job is in the queue, which leaves the job
    # unfinished. The queue file is then read once, as the proof that both rows are in it before the app opens - the
    # queue is not a count to poll, because the engine moves jobs out of it as soon as it takes them.
    $seeded = @()
    foreach ($seedUrl in @($serverB.Url, $serverA.Url)) {
        $seeder = Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, $seedUrl, '1') -PassThru -WindowStyle Hidden
        $seen = Wait-Until { if (-not (Test-Path $appQueue)) { return $false }; try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }; return (@($doc.jobs | Where-Object { ('' + $_.Url).Contains($seedUrl) }).Count -ge 1) } 30 150
        Start-Sleep -Milliseconds 400
        Stop-Hard $seeder
        $seeded += $seen
        Log ('seeded ' + $seedUrl + ': ' + $seen)
        Start-Sleep -Milliseconds 300
    }
    $queued = Get-QueueJobs
    Log ('the queue holds ' + $queued.Count + ' rows before the app opens: ' + (($queued | ForEach-Object { $_.Url + ' [' + $_.Status + ' ' + $_.Bytes + ']' }) -join ' | '))
    if ($queued.Count -lt 2) { throw 'the queue does not hold both rows, so the two-row comparison cannot be made' }
    $refusedIndex = 0
    $slowIndex = 1
    if (-not $queued[0].Url.Contains($serverB.Url)) { $refusedIndex = 1; $slowIndex = 0 }
    Log ('row order in the queue: refused row at ' + $refusedIndex + ', slow row at ' + $slowIndex)

    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    $nav = Find-ByName $window 'التحميلات' $CT::Button
    if ($null -ne $nav) { [void](Invoke-Element $nav); Start-Sleep -Seconds 2 }
    $both = Wait-Until { (Get-Rows $window).Count -ge 2 } 40 300
    Start-Sleep -Seconds 2
    Log ('both rows on screen=' + $both + ' (' + (Get-Rows $window).Count + ' rows): 0="' + (Get-RowWord $window 0) + '" 1="' + (Get-RowWord $window 1) + '"')
    if (-not $both) { throw 'the list did not show both rows, so the two-row comparison cannot be made' }

    # Row 0 starts moving, and is cut three seconds in.
    [void](Press-RowAction $window $slowIndex 'resume the slow row')
    Start-Sleep -Seconds 3
    $atCut = Get-AppBytes $slowFile
    $cutUrl = $serverA.Url
    Stop-Hard $serverA.Process; $serverA = $null
    $dead = -not (Test-PortOpen $cutUrl)
    Log ('cut: ' + $cutUrl + ' dead=' + $dead + '; the slow row held ' + $atCut + ' bytes')
    Start-Sleep -Seconds 4
    $afterCut = Get-AppBytes $slowFile
    Log ('four seconds after the cut: ' + $afterCut + ' bytes; row says: ' + (Get-RowWord $window $slowIndex))

    # Row 1 is asked to start too, so it can park on the site's refusal.
    [void](Press-RowAction $window $refusedIndex 'resume the refused row')
    Start-Sleep -Seconds 6
    Log ('the refused row says: ' + (Get-RowWord $window $refusedIndex) + ' (bytes ' + (Get-AppBytes $slowFile) + ' for the slow row)')
    [void](Save-Frame $window (Join-Path $shotDir 'net-01-before-toggle.png'))

    # The slow server comes back on the same port, so a row that wakes can actually continue.
    $serverA = Start-TestServer $OutDir 'cut' 'Segmented' $Megabytes $BytesPerSecond $CutPort
    Log ('the slow server is back on ' + $serverA.Url + ' (answering=' + (Test-PortOpen $serverA.Url) + ')')

    # The real network change: the machine's own adapters off and on again.
    $adapters = @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' } | ForEach-Object { $_.Name })
    Log ('adapters to toggle: ' + ($adapters -join ', '))
    foreach ($name in $adapters) { try { Disable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop } catch { Log ('could not disable ' + $name + ': ' + $_.Exception.Message) } }
    Start-Sleep -Seconds 2
    $bytesBeforeWake = Get-AppBytes $slowFile
    $refusedBeforeWake = Get-RowWord $window $refusedIndex
    foreach ($name in $adapters) { try { Enable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop } catch { Log ('could not enable ' + $name + ': ' + $_.Exception.Message) } }
    $enabledAt = Get-Date
    Log ('network back at ' + $enabledAt.ToString('HH:mm:ss.fff') + '; slow row ' + $bytesBeforeWake + ' bytes, refused row says: ' + $refusedBeforeWake)

    $movedAfter = -1
    $refusedMoved = $false
    for ($i = 1; $i -le 30; $i++) {
        Start-Sleep -Milliseconds 500
        $now = Get-AppBytes $slowFile
        $refused = Get-RowWord $window $refusedIndex
        if ($movedAfter -lt 0 -and $now -gt $bytesBeforeWake) { $movedAfter = [math]::Round(((Get-Date) - $enabledAt).TotalSeconds, 1) }
        if ($refused -match 'قيد التحميل|في الانتظار') { $refusedMoved = $true }
        if ($i % 2 -eq 0) { Log ('+' + [math]::Round(((Get-Date) - $enabledAt).TotalSeconds, 1) + 's after the network came back: slow row ' + $now + ' bytes (fromServer ' + (Get-FromServer $appLog) + '), state "' + (Get-RowWord $window 1) + '", refused row "' + $refused + '"') }
    }
    [void](Save-Frame $window (Join-Path $shotDir 'net-02-after-toggle.png'))
    Log ('the slow row moved again ' + $movedAfter + ' s after the network came back, from ' + $bytesBeforeWake + ' bytes; the refused row started moving: ' + $refusedMoved)

    # The cancel, on a row that is moving again.
    $beforeCancel = Get-AppBytes $slowFile
    $menu = Get-MenuItems $window $slowIndex
    $hasCancel = @($menu.Names | Where-Object { $_ -match '^\s*إلغاء\s*$' }).Count -gt 0
    Log ('cancel: the moving row''s menu offered: ' + ($menu.Names -join ' / ') + ' - «إلغاء» present: ' + $hasCancel)
    $pressed = $false
    if ($hasCancel) {
        for ($i = 0; $i -lt $menu.Items.Count; $i++) {
            if ($menu.Items[$i].Current.Name -match '^\s*إلغاء\s*$') { $pressed = Invoke-Element $menu.Items[$i]; break }
        }
    }
    Start-Sleep -Seconds 3
    $afterCancel = Get-AppBytes $slowFile
    [void](Save-Frame $window (Join-Path $shotDir 'net-03-after-cancel.png'))
    Log ('cancel: pressed=' + $pressed + '; bytes ' + $beforeCancel + ' -> ' + $afterCancel + '; row says: ' + (Get-RowWord $window $slowIndex))
    if ($pressed) {
        [void](Press-RowAction $window $slowIndex 'resume the cancelled row')
        Start-Sleep -Seconds 5
        Log ('resume after the cancel: ' + (Get-AppBytes $slowFile) + ' bytes; row says: ' + (Get-RowWord $window $slowIndex))
    }

    [void]$results.Add([pscustomobject]@{
        BytesAtCut = $atCut; BytesAfterCut = $afterCut
        BytesBeforeWake = $bytesBeforeWake; SecondsUntilItMoved = $movedAfter
        RefusedRowStartedMoving = $refusedMoved
        CancelInMenu = $hasCancel; CancelPressed = $pressed
        BytesBeforeCancel = $beforeCancel; BytesAfterCancel = $afterCancel
        BytesAfterResume = $(if ($pressed) { Get-AppBytes $slowFile } else { -1 })
        SlowRowAtEnd = (Get-RowWord $window $slowIndex); RefusedRowAtEnd = (Get-RowWord $window $refusedIndex)
    })
} catch {
    Log ('the network probe threw: ' + $_)
} finally {
    Stop-Hard $app
    if ($null -ne $serverA) { Stop-Hard $serverA.Process }
    if ($null -ne $serverB) { Stop-Hard $serverB.Process }
    # Whatever happened, the adapters go back on: a run that leaves the machine offline cannot upload its own result.
    foreach ($name in $adapters) { try { Enable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop } catch { } }
    try { Copy-Item $appLog (Join-Path $OutDir 'network-app.log') -Force } catch { }
    Set-Content -Path (Join-Path $OutDir 'network-probe.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'network-probe.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'network-probe.json') -Raw | Write-Host
    exit 0
}
