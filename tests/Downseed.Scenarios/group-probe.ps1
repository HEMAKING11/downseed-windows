# How many members a group actually draws.
#
# The list is fed by groups: a series is one card with one control and its members keep their own rows under it
# (ShellView's GroupStyle says exactly that). A run with three rows sharing one group key drew the header and ONE
# member. This asks the next question, which decides what the bug is: seed three, five and twelve rows with the same
# key, and count what is drawn each time. Always one means the group shows its first member; a varying number means
# something with an index or a height.
#
# It also copies the app's own queue out after each launch, so "the other rows are still there and still queued" is
# a fact from the app's file rather than from the picture.
#
# Nothing here touches app code: it writes a queue, starts the app, reads the automation tree, and takes a frame.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int[]]$MemberCounts = @(3, 5, 12),
    [int]$SeedRows = 12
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
    Write-Host ('GROUP ' + $stamp + ' ' + $line)
    [void]$lines.Add($stamp + ' ' + $line)
}

function Wait-Until([scriptblock]$condition, [int]$seconds, [int]$pollMs = 250) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $condition) { return $true }
        Start-Sleep -Milliseconds $pollMs
    }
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

# ---- UI Automation ---------------------------------------------------------------------------

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
# SendKeys lives in System.Windows.Forms and is only loaded when asked for: without this line the scroll-to-the-end
# step threw "Unable to find type" and the twelve-member case never ran.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class GroupWindow {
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

function Get-RowTitles($window) {
    # The row's own accessible name is the class name in this build, so the title is read from the text inside it.
    $titles = New-Object System.Collections.ArrayList
    $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Text)
    foreach ($item in (Get-RowItems $window)) {
        $title = ''
        try {
            foreach ($text in $item.FindAll($TS::Descendants, $textCondition)) {
                $name = $text.Current.Name
                if ($name -match '^P\d{2}$' -or $name -match '^row \d{2}$') { $title = $name; break }
            }
        } catch { }
        [void]$titles.Add($title)
    }
    return $titles
}

function Save-Frame($window, [string]$path) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [GroupWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [GroupWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc); $g.Dispose()
        if ($ok) { $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
        $bmp.Dispose()
        return [bool]$ok
    } catch { return $false }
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

function Set-GroupInQueue([int]$members) {
    # The first N jobs get one group key and a title this script can read back; the rest stay singles, so a group of
    # one is still drawn the way it always is and the difference measured is the group's.
    $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
    $jobs = @($doc.jobs)
    for ($i = 0; $i -lt $jobs.Count; $i++) {
        if ($i -lt $members) {
            $jobs[$i].title = 'P' + ($i + 1).ToString('00')
            $jobs[$i].groupKey = 'probe-series'
        } else {
            $jobs[$i].title = 'row ' + $i.ToString('00')
            $jobs[$i].groupKey = ''
        }
    }
    $doc.jobs = $jobs
    $doc | ConvertTo-Json -Depth 12 | Set-Content -Path $appQueue -Encoding UTF8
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
    Log ('queue seeded with ' + $SeedRows + ' rows: ' + $seeded)
    Start-Sleep -Milliseconds 800
    Stop-Hard $seeder
    if (-not $seeded) { throw 'the queue was not seeded' }
    # Kept beside the run: every iteration wipes the app's state, and this is the queue that is written back.
    Copy-Item $appQueue (Join-Path $OutDir 'seeded-queue.json') -Force

    foreach ($members in $MemberCounts) {
        Stop-Hard $app; $app = $null
        Reset-AppState
        # The queue was wiped with the app state - the whole folder went with it - so the folder is made again and the
        # seeded queue is written back into it. Copy-Item does not create a missing folder, which is why the first
        # attempt reported the seeded copy as missing while the copy was sitting in the artifact.
        New-Item -ItemType Directory -Force -Path $appRoot | Out-Null
        Copy-Item (Join-Path $OutDir 'seeded-queue.json') $appQueue -Force -ErrorAction SilentlyContinue
        if (-not (Test-Path $appQueue)) { throw ('the seeded queue could not be written back to ' + $appQueue) }
        $jobsBack = @((Get-Content $appQueue -Raw | ConvertFrom-Json).jobs).Count
        if ($jobsBack -lt $SeedRows) { throw ('the queue written back holds ' + $jobsBack + ' rows, not ' + $SeedRows) }
        Set-GroupInQueue $members

        $app = Start-Process -FilePath $exe -PassThru
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
        if (-not (Open-DownloadsPage $window)) { throw 'the downloads page could not be opened' }
        Start-Sleep -Seconds 3
        [void](Wait-Until { (Get-RowItems $window).Count -gt 0 } 20 300)
        Start-Sleep -Milliseconds 800

        $titles = @(Get-RowTitles $window)
        $words = @()
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Text)
        foreach ($t in $window.FindAll($TS::Descendants, $textCondition)) {
            try { if (-not $t.Current.IsOffscreen) { $words += $t.Current.Name } } catch { }
        }
        $header = @($words | Where-Object { $_ -match 'probe-series' }).Count -gt 0
        $drawn = @($titles | Where-Object { $_ -match '^P\d{2}$' })
        $frame = Join-Path $shotDir ('group-' + $members + '.png')
        [void](Save-Frame $window $frame)

        # A window holds only so many rows, so "eight drawn of twelve" can be the viewport and not a lost member.
        # The list is scrolled to its end and counted again, and the titles from both ends are put together: that is
        # the only way to say every member is drawn without arguing about what fits on a screen.
        $afterScroll = @($drawn)
        if ($drawn.Count -lt $members) {
            $list = Get-RowList $window
            if ($null -ne $list) {
                try { $list.SetFocus() } catch { }
                Start-Sleep -Milliseconds 250
                $firstItem = @(Get-RowItems $window)
                if ($firstItem.Count -gt 0) {
                    try { $firstItem[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } catch { }
                }
                for ($i = 0; $i -lt 8; $i++) { [System.Windows.Forms.SendKeys]::SendWait('{END}'); Start-Sleep -Milliseconds 250 }
                Start-Sleep -Milliseconds 700
                $bottomTitles = @(Get-RowTitles $window)
                $afterScroll = @(@($drawn) + @($bottomTitles | Where-Object { $_ -match '^P\d{2}$' }) | Select-Object -Unique)
                [void](Save-Frame $window (Join-Path $shotDir ('group-' + $members + '-bottom.png')))
            }
        }

        # The app's own file, after it loaded: are the invisible rows still in it?
        $queueAfter = Join-Path $OutDir ('queue-after-' + $members + '.json')
        if (Test-Path $appQueue) { Copy-Item $appQueue $queueAfter -Force }
        $inQueue = 0
        try {
            $doc = Get-Content $queueAfter -Raw | ConvertFrom-Json
            $inQueue = @(@($doc.jobs) | Where-Object { $_.groupKey -eq 'probe-series' }).Count
        } catch { }

        $entry = [pscustomobject]@{
            Members = $members
            InQueueAfterLoad = $inQueue
            HeaderDrawn = $header
            MembersDrawn = $drawn.Count
            DrawnTitles = ($drawn -join ' / ')
            RowsOnScreen = $titles.Count
            MembersSeenAfterScroll = $afterScroll.Count
            TitlesAfterScroll = ($afterScroll -join ' / ')
            Frame = $frame
        }
        [void]$results.Add($entry)
        Log ('group of ' + $members + ': in the queue after load ' + $inQueue + ', header drawn ' + $header + ', members drawn on the first screen ' + $drawn.Count + ' (' + (($drawn | Select-Object -First 14) -join ' / ') + '), rows on screen ' + $titles.Count + ', members seen after scrolling to the end ' + $afterScroll.Count + ' (' + (($afterScroll | Select-Object -First 14) -join ' / ') + ')')
        Stop-Hard $app; $app = $null
    }
} catch {
    Log ('the probe threw: ' + $_)
} finally {
    Stop-Hard $app
    Stop-Hard $server
    Set-Content -Path (Join-Path $OutDir 'group-probe.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'group-probe.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'group-probe.json') -Raw | Write-Host
    # The step's exit code follows what was measured, not the last native command: taskkill exits non-zero for a
    # process that is already gone.
    if ($results.Count -eq $MemberCounts.Count) { exit 0 } else { exit 1 }
}
