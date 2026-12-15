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

function Start-TestServer([string]$dir, [int]$rate) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, 'Segmented', "$Megabytes", "$rate") -PassThru -WindowStyle Hidden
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
    [void](Press-RowAction $window 0 'pause before removing')
    Start-Sleep -Seconds 3
    $beforeRemove = Get-AppBytes 'file?i=0'
    Log ('paused before the removal: the app holds ' + $beforeRemove + ' bytes; rows say: ' + ((Get-RowWords $window) -join ' | '))

    # cancel, from the row's context menu if the row carries no cancel of its own. Wrapped: the keyboard route needs
    # SendKeys, and a missing type there must not end the run before the rest of it.
    $cancelled = $false
    try {
    foreach ($b in (Get-Rows $window)[0].FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)))) {
        try {
            if ($b.Current.IsOffscreen) { continue }
            if ($b.Current.Name -match 'إلغاء|مسح|احذف|حذف|شيل|Cancel|Remove|Delete') { if (Invoke-Element $b) { $cancelled = $true; Log ('cancel: pressed "' + $b.Current.Name + '" on the row'); break } }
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
            $menuNames = New-Object System.Collections.ArrayList
            foreach ($type in @($CT::MenuItem, $CT::Button)) {
                $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
                foreach ($item in $window.FindAll($TS::Descendants, $cond)) {
                    try { if (-not $item.Current.IsOffscreen -and $item.Current.Name.Length -gt 0) { [void]$menuNames.Add($item.Current.Name) } } catch { }
                    try {
                        if ($item.Current.IsOffscreen) { continue }
                        if ($item.Current.Name -match 'إلغاء|مسح|احذف|حذف|شيل|إزالة|Cancel|Remove|Delete') { if (Invoke-Element $item) { $cancelled = $true; Log ('cancel: pressed "' + $item.Current.Name + '" from the context menu'); break } }
                    } catch { }
                }
                if ($cancelled) { break }
            }
            Log ('cancel: what the row''s menu offered, after the keyboard route: ' + (($menuNames | Select-Object -Unique) -join ' / '))
            if (-not $cancelled) { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') }
        }
    }
    } catch { Log ('cancel threw: ' + $_) }
    Start-Sleep -Seconds 3
    $afterCancel = Get-AppBytes 'file?i=0'
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-06-after-cancel.png'))
    Start-Sleep -Seconds 3
    $afterCancel2 = Get-AppBytes 'file?i=0'
    Log ('cancel: found and pressed=' + $cancelled + '; the app holds ' + $afterCancel + ' bytes then ' + $afterCancel2 + ' three seconds later; rows now say: ' + ((Get-RowWords $window) -join ' | '))
    [void]$results.Add([pscustomobject]@{
        Step = 'cycle'; Seeded = $true; RunningBytes = $movingA
        PausedBytes = $pausedA; PausedBytesFourSecondsLater = $pausedB; PausedMoved = ($pausedB - $pausedA)
        ResumedBytes = $resumedA; CancelFound = $cancelled
        AfterCancelBytes = $afterCancel; AfterCancelBytesThreeSecondsLater = $afterCancel2
        RowsAtEnd = ((Get-RowWords $window) -join ' | ')
    })

    # the network cut: a second row, its server killed mid-transfer. Wrapped, because a harness failure here must
    # not take the rest of the run with it - that is how the cancel step was lost once already.
    try {
    Stop-Hard $app; $app = $null
    # A fresh row for the cut. The last run cut a transfer that had been running since the first resume, so by the
    # time the server died it held 38.3 MB of 40 and finished two seconds later - the cut proved nothing.
    Stop-Hard $server
    Reset-AppState
    $server = Start-TestServer $OutDir $BytesPerSecond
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
    # Two seconds, not six: the last run cut a transfer that had already finished (41,943,040 bytes, the whole file,
    # before the kill), so the cut proved nothing. At about a megabyte a second, two seconds cannot be the whole file.
    Start-Sleep -Seconds 2
    $beforeCut = Get-AppBytes 'file?i='
    $cutUrl = $server.Url
    Stop-Hard $server; $server = $null
    # The kill is proved, not assumed: the last run's byte count kept climbing after the kill and I could not say
    # whether the server had survived it or the count was not received bytes. So the port is asked directly.
    $dead = $false
    try {
        $probe = [System.Net.Sockets.TcpClient]::new()
        $connect = $probe.ConnectAsync([Uri]$cutUrl).Wait(3000)
        $dead = -not ($connect -and $probe.Connected)
        $probe.Dispose()
    } catch { $dead = $true }
    Log ('network cut: the server at ' + $cutUrl + ' is dead=' + $dead + ' after the kill; the app held ' + $beforeCut + ' bytes at the cut')
    Start-Sleep -Seconds 8
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-07-after-cut.png'))
    $afterCut = Get-AppBytes 'file?i='
    Log ('after the cut: the app holds ' + $afterCut + ' bytes; rows say: ' + ((Get-RowWords $window) -join ' | '))
    Start-Sleep -Seconds 10
    [void](Save-Frame $window (Join-Path $shotDir 'cycle-08-after-cut-settled.png'))
    $settledCut = Get-AppBytes 'file?i='
    Log ('ten seconds after the cut: the app holds ' + $settledCut + ' bytes; rows say: ' + ((Get-RowWords $window) -join ' | '))
    [void]$results.Add([pscustomobject]@{
        Step = 'network-cut'; BytesAtCut = $beforeCut; BytesEightSecondsAfter = $afterCut; BytesSettled = $settledCut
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
    Stop-Hard $server
    try { Copy-Item $appLog (Join-Path $OutDir 'cycle-app.log') -Force } catch { }
    Set-Content -Path (Join-Path $OutDir 'download-cycle.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'download-cycle.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'download-cycle.json') -Raw | Write-Host
    exit 0
}
