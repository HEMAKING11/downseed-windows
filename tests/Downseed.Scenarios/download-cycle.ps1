# One download, driven through every state a person can put it in, photographed at each step.
#
# The row is seeded against a deliberately slow server so there is time to press things while it moves. Then:
# resume, pause, resume again, cancel - and after that a second row whose server is killed in the middle, which is
# the network cut. Every step records the row's own words and a frame, because the counter and the state are what a
# person sees, and a claim about them has to come from the picture and the row, not from the engine's source.
#
# Disk full needs a small volume and a way to point the app at it; if the runner has no such volume this says so and
# reports that part blocked instead of inventing a result.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int]$Megabytes = 40,
    [int]$BytesPerSecond = 400000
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
    Write-Host ('CYCLE ' + $stamp + ' ' + $line)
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

function Start-TestServer([string]$dir, [int]$rate, [int]$port = 0) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    # The arguments are positional: pages directory is the seventh and the port the eighth, so the empty seventh has
    # to be there or the port is read as a folder name and the server takes a free port anyway.
    $arguments = @('--serve', $portFile, $shaFile, 'Segmented', "$Megabytes", "$rate", '')
    if ($port -gt 0) { $arguments += "$port" }
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw 'the test server did not start' }
    return [pscustomobject]@{ Process = $proc; Url = 'http://127.0.0.1:' + (Get-Content $portFile -Raw).Trim() }
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
# SendKeys lives here, and it has to be loaded before the first call or the whole run dies on the type.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CycleInput {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);
    public const uint RightDown = 0x0008;
    public const uint RightUp = 0x0010;
    public static void RightClick() { mouse_event(RightDown, 0, 0, 0, UIntPtr.Zero); mouse_event(RightUp, 0, 0, 0, UIntPtr.Zero); }
}
public static class CycleWindow {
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

function Get-RowWords($window) {
    return @((Get-Rows $window) | ForEach-Object { try { $_.Current.Name } catch { '' } } | Where-Object { $_ -ne '' })
}

function Save-Frame($window, [string]$path) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [CycleWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [CycleWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc)
        if (-not $ok) { $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size([int]$r.Width, [int]$r.Height))) }
        $g.Dispose()
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        return $true
    } catch { return $false }
}

function Get-AppBytes([string]$needle) {
    # The app's own byte count for the row, read from its queue file: the number the counter on the row is drawn from.
    if (-not (Test-Path $appQueue)) { return -1 }
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        foreach ($job in (@($doc.jobs) + @($doc.history))) {
            if ($null -eq $job) { continue }
            if (('' + $job.Url) -like ('*' + $needle + '*')) { return [long]$job.Bytes }
        }
    } catch { }
    return -1
}

function Get-DiskBytes([string]$folder) {
    $total = 0
    try { foreach ($f in (Get-ChildItem -Path $folder -File -ErrorAction SilentlyContinue)) { $total += $f.Length } } catch { }
    return $total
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

function Get-FromServer([string]$logPath) {
    # The engine's own account of what came from the network, as opposed to what the row draws.
    if (-not (Test-Path $logPath)) { return '' }
    try {
        $m = [regex]::Matches((Get-Content $logPath -Raw), 'fromServer=(\d+)')
        if ($m.Count -gt 0) { return $m[$m.Count - 1].Groups[1].Value }
    } catch { }
    return ''
}

function Get-RowReason($window) {
    # The state and the reason the row is showing, as the row words them, so "when did it say the connection stopped"
    # is a timestamp and not an impression.
    foreach ($word in (Get-RowWords $window)) {
        if ($word -match 'واقف|بيحاول|ملغي|اتلغى|استنى|خطأ|فشل') { return $word }
    }
    return ''
}

function Press-RowAction($window, [int]$index, [string]$what) {
    $rows = Get-Rows $window
    if ($rows.Count -le $index) { return $false }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
    foreach ($b in $rows[$index].FindAll($TS::Descendants, $cond)) {
        try {
            if ($b.Current.IsOffscreen) { continue }
            if (Invoke-Element $b) { Log ($what + ': pressed "' + $b.Current.Name + '"'); return $true }
        } catch { }
    }
    return $false
}

# ---- the run ----------------------------------------------------------------------------------

$server = $null
$app = $null
try {
    Log ('app: ' + $exe)
    Log ('server: ' + $Megabytes + ' MB at ' + $BytesPerSecond + ' bytes a second, so a transfer that lasts')
    Reset-AppState
    $server = Start-TestServer $OutDir $BytesPerSecond
    Log ('test server: ' + $server.Url)
    $seeder = Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, $server.Url, '1') -PassThru -WindowStyle Hidden
    [void](Wait-Until { if (-not (Test-Path $appQueue)) { return $false }; try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }; return (@($doc.jobs).Count -ge 1) } 120 400)
    Start-Sleep -Milliseconds 800
    Stop-Hard $seeder
    Log 'one paused row seeded against the slow server'

    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    $nav = Find-ByName $window 'التحميلات' $CT::Button
    if ($null -ne $nav) { [void](Invoke-Element $nav); Start-Sleep -Seconds 2 }
    [void](Wait-Until { (Get-Rows $window).Count -gt 0 } 30 300)
    Start-Sleep -Seconds 2
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-01-seeded.png'))
    Log ('seeded row: ' + ((Get-RowWords $window) -join ' | '))

    # resume
    [void](Press-RowAction $window 0 'resume')
    Start-Sleep -Seconds 6
    $movingA = Get-AppBytes 'file?i=0'
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-02-running.png'))
    Log ('running: the app holds ' + $movingA + ' bytes; row says: ' + ((Get-RowWords $window) -join ' | '))

    # pause
    [void](Press-RowAction $window 0 'pause')
    Start-Sleep -Seconds 4
    $pausedA = Get-AppBytes 'file?i=0'
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-03-paused.png'))
    Start-Sleep -Seconds 4
    $pausedB = Get-AppBytes 'file?i=0'
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-04-paused-again.png'))
    Log ('paused: ' + $pausedA + ' bytes at the press, ' + $pausedB + ' four seconds later (moved ' + ($pausedB - $pausedA) + '); row says: ' + ((Get-RowWords $window) -join ' | '))

    # resume again
    [void](Press-RowAction $window 0 'resume again')
    Start-Sleep -Seconds 6
    $resumedA = Get-AppBytes 'file?i=0'
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-05-resumed.png'))
    Log ('resumed: the app holds ' + $resumedA + ' bytes (it went from ' + $pausedB + ' to ' + $resumedA + '); row says: ' + ((Get-RowWords $window) -join ' | '))

    # «مسح» did nothing to a running row in the last run. Either it is not a cancel at all, or it is only live on a
    # row that is not moving. So the row is paused first and then removed: that tells the two apart.
    # No pause first. 48229a0 puts a real cancel on a running row, and the test is exactly that: press it while the
    # transfer is moving.
    $beforeRemove = Get-AppBytes 'file?i=0'
    $diskBeforeCancel = Get-DiskBytes $appFolder
    Log ('before the cancel: the app holds ' + $beforeRemove + ' bytes, ' + $diskBeforeCancel + ' bytes on disk; rows say: ' + ((Get-RowWords $window) -join ' | '))

    # cancel, from the row's context menu if the row carries no cancel of its own. Wrapped: the keyboard route needs
    # SendKeys, and a missing type there must not end the run before the rest of it.
    $cancelled = $false
    try {
    foreach ($b in (Get-Rows $window)[0].FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)))) {
        try {
            if ($b.Current.IsOffscreen) { continue }
            if ($b.Current.Name -match 'إلغاء|وقّف|ايقاف|مسح|احذف|حذف|شيل|Cancel|Remove|Delete') { if (Invoke-Element $b) { $cancelled = $true; Log ('cancel: pressed "' + $b.Current.Name + '" on the row'); break } }
        } catch { }
    }
    if (-not $cancelled) {
        $rows = Get-Rows $window
        if ($rows.Count -gt 0) {
            try { $rows[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); $rows[0].SetFocus() } catch { }
            Start-Sleep -Milliseconds 300
            # A right click on the row itself. Shift+F10 opened the window's own menu - System, Minimize, Maximize,
            # Close and the navigation - which is not the row's menu at all, so the first attempt searched the wrong
            # list and reported that there was nothing to press.
            try {
                $rr = $rows[0].Current.BoundingRectangle
                [CycleInput]::SetCursorPos([int]($rr.X + 40), [int]($rr.Y + $rr.Height / 2))
                Start-Sleep -Milliseconds 200
                [CycleInput]::RightClick()
            } catch { }
            Start-Sleep -Milliseconds 900
            Start-Sleep -Milliseconds 900
            Start-Sleep -Milliseconds 700
            $menuNames = New-Object System.Collections.ArrayList
            $cancelItem = $null
            $condMenu = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::MenuItem)
            foreach ($item in $window.FindAll($TS::Descendants, $condMenu)) {
                try {
                    if ($item.Current.IsOffscreen) { continue }
                    $name = $item.Current.Name
                    if ($name.Length -eq 0) { continue }
                    [void]$menuNames.Add($name)
                    # The cancel is the item the shell added for a moving row, and it is called «إلغاء». «وقّف» is a
                    # stop that continues later and «مسح» refuses on a moving row on purpose, so neither is it.
                    if ($null -eq $cancelItem -and $name -match '^\s*إلغاء\s*$') { $cancelItem = $item }
                } catch { }
            }
            if ($null -ne $cancelItem) {
                if (Invoke-Element $cancelItem) { $cancelled = $true; Log 'cancel: pressed the menu item «إلغاء»' }
            }
            $names = @($menuNames | Select-Object -Unique)
            $hasCancel = @($names | Where-Object { $_ -match 'إلغاء|ألغي|الغاء' }).Count -gt 0
            Log ('cancel: the row''s menu offered: ' + ($names -join ' / '))
            Log ('cancel: a real «إلغاء» in that menu: ' + $hasCancel + ' (وقّف is a stop that continues later and مسح refuses on a moving row on purpose, so neither of those counts)')
            if (-not $cancelled) { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') }
        }
    }
    } catch { Log ('cancel threw: ' + $_) }
    Start-Sleep -Seconds 3
    $afterCancel = Get-AppBytes 'file?i=0'
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-06-after-cancel.png'))
    Start-Sleep -Seconds 3
    $afterCancel2 = Get-AppBytes 'file?i=0'
    $diskAfterCancel = Get-DiskBytes $appFolder
    Log ('cancel: found and pressed=' + $cancelled + '; the app holds ' + $afterCancel + ' bytes then ' + $afterCancel2 + ' three seconds later; bytes on disk ' + $diskBeforeCancel + ' -> ' + $diskAfterCancel + '; rows now say: ' + ((Get-RowWords $window) -join ' | '))
    # Cancelled, then resumed: it has to carry on from the bytes that are still on the disk, not from zero.
    $resumedAfterCancel = -1
    if ((Get-Rows $window).Count -gt 0) {
        [void](Press-RowAction $window 0 'resume after the cancel')
        Start-Sleep -Seconds 6
        $resumedAfterCancel = Get-AppBytes 'file?i='
        [void](Save-Frame $window (Join-Path $shotDir 'cycle-06b-resumed-after-cancel.png'))
        Log ('resume after the cancel: the app holds ' + $resumedAfterCancel + ' bytes (it was ' + $afterCancel2 + ' when cancelled); rows say: ' + ((Get-RowWords $window) -join ' | '))
    }
    [void]$results.Add([pscustomobject]@{
        Step = 'cycle'; Seeded = $true; RunningBytes = $movingA
        PausedBytes = $pausedA; PausedBytesFourSecondsLater = $pausedB; PausedMoved = ($pausedB - $pausedA)
        ResumedBytes = $resumedA; CancelFound = $cancelled
        AfterCancelBytes = $afterCancel; AfterCancelBytesThreeSecondsLater = $afterCancel2
        DiskBytesBeforeCancel = $diskBeforeCancel; DiskBytesAfterCancel = $diskAfterCancel
        BytesAfterResumingACancelledRow = $resumedAfterCancel
        RowsAtEnd = ((Get-RowWords $window) -join ' | ')
    })

    # the network cut: a fresh row, the server killed three seconds in, and then the same address brought back so
    # the row can be asked whether it continues from the byte it stopped at. Wrapped, because a harness failure here
    # must not take the rest of the run with it.
    try {
    Stop-Hard $app; $app = $null
    if ($null -ne $server) { Stop-Hard $server.Process }
    Reset-AppState
    # One port, held: a cut is only a cut if the same address goes away and comes back.
    $cutPort = 45777
    $server = Start-TestServer $OutDir $BytesPerSecond $cutPort
    $seeder2 = Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, $server.Url, '1') -PassThru -WindowStyle Hidden
    [void](Wait-Until { if (-not (Test-Path $appQueue)) { return $false }; try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }; return (@($doc.jobs).Count -ge 1) } 120 400)
    Start-Sleep -Milliseconds 800
    Stop-Hard $seeder2
    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    $nav = Find-ByName $window 'التحميلات' $CT::Button
    if ($null -ne $nav) { [void](Invoke-Element $nav); Start-Sleep -Seconds 2 }
    [void](Wait-Until { (Get-Rows $window).Count -gt 0 } 30 300)
    Start-Sleep -Seconds 2
    [void](Press-RowAction $window 0 'resume for the network cut')
    Start-Sleep -Seconds 3
    $beforeCut = Get-AppBytes 'file?i='
    $fromServerAtCut = Get-FromServer $appLog
    $cutUrl = $server.Url
    $cutPid = $server.Process.Id
    if ($null -ne $server) { Stop-Hard $server.Process }; $server = $null
    # A real answer: connect to the host and port and see whether it answers. The last three runs asked with
    # ConnectAsync(Uri), which is for websocket addresses and threw on an http one - so the catch set dead=True
    # every time, on a server that was alive and still sending. Every "the counter kept climbing after the kill"
    # I reported came from that.
    $dead = -not (Test-PortOpen $cutUrl)
    $stillRunning = $false
    try { $stillRunning = $null -ne (Get-Process -Id $cutPid -ErrorAction SilentlyContinue) } catch { }
    Log ('network cut: process ' + $cutPid + ' still running=' + $stillRunning + ', port answering=' + (Test-PortOpen $cutUrl))
    Log ('network cut: ' + $cutUrl + ' dead=' + $dead + '; the app held ' + $beforeCut + ' bytes and the engine says fromServer=' + $fromServerAtCut)

    # Every second: the number, the engine's network number, and the row's own reason. The second the reason appears
    # is the answer to "when did it tell the person", and the second the number stops is the answer to "did the
    # counter stop".
    $stoppedAt = -1
    $reasonAt = -1
    $lastBytes = $beforeCut
    for ($i = 1; $i -le 20; $i++) {
        Start-Sleep -Seconds 1
        $now = Get-AppBytes 'file?i='
        $reason = Get-RowReason $window
        if ($stoppedAt -lt 0 -and $now -eq $lastBytes) { $stoppedAt = $i }
        if ($stoppedAt -ge 0 -and $now -ne $lastBytes) { $stoppedAt = -2 }
        if ($reasonAt -lt 0 -and $reason -ne '') { $reasonAt = $i }
        Log ('cut +' + $i + 's: bytes ' + $now + ', fromServer ' + (Get-FromServer $appLog) + ', row reason "' + $reason + '"')
        $lastBytes = $now
    }
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-07-after-cut.png'))
    $afterCut = Get-AppBytes 'file?i='
    $fromServerAfterCut = Get-FromServer $appLog
    Log ('cut settled: bytes ' + $afterCut + ', fromServer ' + $fromServerAfterCut + '; the number stopped at second ' + $stoppedAt + ', the row first said why at second ' + $reasonAt + '; rows say: ' + ((Get-RowWords $window) -join ' | '))

    # The network comes back on the same address.
    $server = Start-TestServer $OutDir $BytesPerSecond $cutPort
    Log ('network restored at ' + $server.Url)
    Start-Sleep -Seconds 2
    for ($i = 1; $i -le 15; $i++) {
        Start-Sleep -Seconds 1
        $now = Get-AppBytes 'file?i='
        Log ('restored +' + $i + 's: bytes ' + $now + ', fromServer ' + (Get-FromServer $appLog) + ', row reason "' + (Get-RowReason $window) + '"')
    }
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-08-after-cut-settled.png'))
    $settledCut = Get-AppBytes 'file?i='
    Log ('after the network came back: bytes ' + $settledCut + ', fromServer ' + (Get-FromServer $appLog) + '; rows say: ' + ((Get-RowWords $window) -join ' | '))
    [void]$results.Add([pscustomobject]@{
        Step = 'network-cut'; BytesAtCut = $beforeCut; FromServerAtCut = $fromServerAtCut
        BytesAfterTwentySeconds = $afterCut; FromServerAfterCut = $fromServerAfterCut
        NumberStoppedAtSecond = $stoppedAt; ReasonAppearedAtSecond = $reasonAt
        BytesAfterRestore = $settledCut; FromServerAfterRestore = (Get-FromServer $appLog)
        RowsAtEnd = ((Get-RowWords $window) -join ' | ')
    })
    } catch { Log ('the network cut threw: ' + $_) }
    # disk full
    $volume = $env:DOWNSEED_SMALL_VOLUME
    if ([string]::IsNullOrWhiteSpace($volume)) {
        Log 'disk full: not measured - this runner has no small volume, and pointing the app at one is a folder change through its own UI that this probe does not do'
        [void]$results.Add([pscustomobject]@{ Step = 'disk-full'; Blocked = $true; Why = 'no small volume on this runner' })
    } else {
        $free = -1
        try { $free = (Get-PSDrive -Name $volume.TrimEnd(':')).Free } catch { }
        Log ('disk full: volume ' + $volume + ' is present with ' + $free + ' bytes free; the scenario needs the app pointed at it, which is a folder change through the app''s own control, and that is not wired here')
        [void]$results.Add([pscustomobject]@{ Step = 'disk-full'; Blocked = $true; Why = ('the volume is there (' + $free + ' bytes free) but the app was not pointed at it'); Volume = $volume })
    }
} catch {
    Log ('the cycle run threw: ' + $_)
} finally {
    Stop-Hard $app
    if ($null -ne $server) { Stop-Hard $server.Process }
    try { Copy-Item $appLog (Join-Path $OutDir 'cycle-app.log') -Force } catch { }
    Set-Content -Path (Join-Path $OutDir 'download-cycle.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'download-cycle.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'download-cycle.json') -Raw | Write-Host
    exit 0
}
