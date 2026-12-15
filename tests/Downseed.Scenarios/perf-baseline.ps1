# The cost of the window, measured from outside it.
#
# A premium visual layer is about to land: Mica, Acrylic, layered shadows, Composition animations. None of that may
# cost function, and "it feels fine" is not a number. This script takes the four numbers that can be compared before
# and after, on this runner, without touching the app:
#
#   1. launch: process start -> the window exists -> the first frame that is not a blank surface
#   2. scroll: 84 rows in the list, scrolled, and while it scrolls: how often the pixels actually changed, the
#      longest stretch with no change, how long the window took to answer, and the CPU seconds it burned
#   3. memory: working set and private bytes at rest and after the scroll
#   4. an active download: CPU seconds and percent of one core while the app is writing a file
#
# What this is NOT: a frame counter. The app has none, and adding one is app code. What is measured is what a
# person would notice (pixels that do not move while the list is scrolling, a window that does not answer) plus
# the CPU the process spends doing it. The same script after the visual layer gives a delta, not an opinion.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [int]$Rows = 84,
    [int]$ScrollSteps = 24,
    [int]$DownloadMegabytes = 200,
    [int]$DownloadBytesPerSecond = 4000000,
    # A real page for the picker timings: the quality sheet only exists when the site hands qualities, and the
    # stub server cannot fake that markup without becoming a second copy of the site.
    [string]$PageUrl = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [int]$KeyboardSteps = 12,
    # Empty: the window the app opens by itself, which this runner clamps to its 1024-pixel desktop, so the compact
    # layout. '1366x768': the window is resized to the design width after it opens, the same call the capture script
    # in this repository already uses. Both are real layouts and both are worth a baseline.
    [string]$WindowSize = '',
    # --scroll-perf is compiled into the app only when ShotsHarness=true, so the frame counter lives in a second
    # publish. Empty means the plain build, which does not have it, and the reason is written down.
    [string]$ScrollPerfPublishDir = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
$LogDir = Join-Path $OutDir 'logs'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null

$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appRoot = Join-Path $env:LOCALAPPDATA 'Downseed'
$appQueue = Join-Path $appRoot 'queue.json'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'
$appLog = Join-Path $OutDir 'downseed-shot.log'
$shotDir = Join-Path $OutDir 'shots'
# The app writes its trail where this points; the child process inherits it, so the log lands in the artifact
# instead of the machine's temp folder.
$env:DOWNSEED_DIAG = $OutDir
$metrics = @{}
$lines = New-Object System.Collections.ArrayList

function Log([string]$line) {
    $stamp = (Get-Date -Format 'HH:mm:ss.fff')
    Write-Host ('PERF ' + $stamp + ' ' + $line)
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

function Get-QueueFacts {
    if (-not (Test-Path $appQueue)) { return $null }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $null }
    $jobs = @(); $history = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $history = @($doc.history) }
    return [pscustomobject]@{ Jobs = $jobs.Count; History = $history.Count }
}

function Save-RequestTrail([string]$root) {
    try {
        $src = Join-Path $root 'requests.log'
        if (-not (Test-Path $src)) { return }
        $dir = Join-Path $OutDir 'app'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Add-Content -Path (Join-Path $dir 'requests-all.log') -Value ('--- ' + (Get-Date).ToString('HH:mm:ss') + ' ' + $root) -Encoding utf8
        Get-Content -Path $src -ErrorAction SilentlyContinue | Add-Content -Path (Join-Path $dir 'requests-all.log') -Encoding utf8
    } catch { }
}

function Reset-AppState {
    Save-RequestTrail $appRoot
    for ($i = 0; $i -lt 5; $i++) {
        try { if (Test-Path $appRoot) { Remove-Item $appRoot -Recurse -Force -ErrorAction Stop }; break } catch { Start-Sleep -Milliseconds 600 }
    }
    if (Test-Path $appFolder) { Remove-Item $appFolder -Recurse -Force -ErrorAction SilentlyContinue }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}

function Stop-Hard($proc) {
    if ($null -eq $proc) { return }
    try { if (-not $proc.HasExited) { & taskkill.exe /PID $proc.Id /T /F 2>&1 | Out-Null } } catch { }
    try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
    try { $proc.WaitForExit(10000) | Out-Null } catch { }
}

function Start-TestServer([string]$dir, [string]$behavior, [int]$megabytes, [int]$bytesPerSecond) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, $behavior, "$megabytes", "$bytesPerSecond") -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw 'the test server did not start' }
    $port = (Get-Content $portFile -Raw).Trim()
    return [pscustomobject]@{ Process = $proc; Url = "http://127.0.0.1:$port"; Sha = (Get-Content $shaFile -Raw).Trim() }
}

function Start-SeedMany([string]$url, [int]$count) {
    return Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-multi', $appQueue, $appFolder, $url, "$count") -PassThru -WindowStyle Hidden
}

# ---- UI Automation ----------------------------------------------------------------------------

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PerfDisplay {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Ansi)] public struct DEVMODE {
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string dmDeviceName;
      public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra;
      public int dmFields; public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation;
      public int dmDisplayFixedOutput; public short dmColor; public short dmDuplex; public short dmYResolution;
      public short dmTTOption; public short dmCollate;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string dmFormName;
      public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight;
      public int dmDisplayFlags; public int dmDisplayFrequency; public int dmICMMethod; public int dmICMIntent;
      public int dmMediaType; public int dmDitherType; public int dmReserved1; public int dmReserved2;
      public int dmPanningWidth; public int dmPanningHeight;
    }
    [DllImport("user32.dll")] public static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);
    [DllImport("user32.dll")] public static extern int ChangeDisplaySettings(ref DEVMODE dm, int flags);
}
public static class PerfWindow {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    public const uint RenderFullContent = 2;
    public const uint ShowWindowFlag = 0x0040;
}
public static class PerfInput {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);
    public const uint Wheel = 0x0800;
    public static void ScrollDown(int notches) { mouse_event(Wheel, 0, 0, -120 * notches, UIntPtr.Zero); }
    public static void ScrollUp(int notches) { mouse_event(Wheel, 0, 0, 120 * notches, UIntPtr.Zero); }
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
        $both = New-Object System.Windows.Automation.AndCondition($byName, $byType)
        return $root.FindFirst($TS::Descendants, $both)
    } catch { return $null }
}

function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}

function Set-Text($element, [string]$value) {
    try { $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value); return $true } catch { return $false }
}

function Get-RowList($window) {
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::List)
    $lists = $window.FindAll($TS::Descendants, $condition)
    foreach ($list in $lists) { try { if (-not $list.Current.IsOffscreen) { return $list } } catch { } }
    return $null
}

function Get-RowItems($window) {
    $items = New-Object System.Collections.ArrayList
    $list = Get-RowList $window
    if ($null -eq $list) { return $items }
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::ListItem)
    # Descendants, not Children: once the list is grouped, every row sits inside a Group element and a search of the
    # list's own children comes back empty - which read as "no rows on screen" while 84 rows were on screen.
    $found = $list.FindAll($TS::Descendants, $condition)
    foreach ($element in $found) {
        try { if (-not $element.Current.IsOffscreen) { [void]$items.Add($element) } } catch { }
    }
    return $items
}

function Find-LinkBox($window) {
    $box = Find-ByName $window 'رابط الحلقة أو الفيلم' $CT::Edit
    if ($null -ne $box) { return $box }
    foreach ($label in @('التحميلات', 'Downloads')) {
        $nav = Find-ByName $window $label $CT::Button
        if ($null -eq $nav) { continue }
        [void](Invoke-Element $nav)
        for ($i = 0; $i -lt 20; $i++) {
            Start-Sleep -Milliseconds 400
            $box = Find-ByName $window 'رابط الحلقة أو الفيلم' $CT::Edit
            if ($null -ne $box) { return $box }
        }
    }
    return $null
}

# ---- the measurements -------------------------------------------------------------------------

function Get-DisplayMode {
    $dm = New-Object PerfDisplay+DEVMODE
    $dm.dmSize = [System.Runtime.InteropServices.Marshal]::SizeOf($dm)
    if ([PerfDisplay]::EnumDisplaySettings($null, -1, [ref]$dm)) { return @($dm.dmPelsWidth, $dm.dmPelsHeight) }
    return @(0, 0)
}

function Set-DisplayMode([int]$w, [int]$h) {
    # This runner's desktop is 1024 wide, and the app clamps its window to the desktop. So the display is asked for
    # the design size first, and what it actually accepted is what gets written down - not what was requested.
    try {
        $dm = New-Object PerfDisplay+DEVMODE
        $dm.dmSize = [System.Runtime.InteropServices.Marshal]::SizeOf($dm)
        [void][PerfDisplay]::EnumDisplaySettings($null, -1, [ref]$dm)
        $dm.dmPelsWidth = $w
        $dm.dmPelsHeight = $h
        $code = [PerfDisplay]::ChangeDisplaySettings([ref]$dm, 1)
        Start-Sleep -Milliseconds 800
        $now = Get-DisplayMode
        return [pscustomobject]@{ Asked = "$w" + 'x' + "$h"; Accepted = ($now[0].ToString() + 'x' + $now[1].ToString()); Code = $code }
    } catch {
        return [pscustomobject]@{ Asked = "$w" + 'x' + "$h"; Accepted = 'unknown'; Code = -1 }
    }
}

function Get-TreeMemory {
    # The window is one process. The site's pages and the shell's own compositor live in msedgewebview2 children, so a
    # memory number that names only the parent is a number nobody can act on. Both are read by name, every time, and
    # the count goes with them: five children and twelve children are not the same app.
    $tree = [ordered]@{}
    foreach ($name in @('Downseed', 'msedgewebview2')) {
        $found = @(Get-Process -Name $name -ErrorAction SilentlyContinue)
        $ws = 0.0; $priv = 0.0
        foreach ($p in $found) {
            try { $ws += $p.WorkingSet64; $priv += $p.PrivateMemorySize64 } catch { }
        }
        $tree[$name] = [pscustomobject]@{
            Count = $found.Count
            WorkingSetMB = [math]::Round($ws / 1MB, 1)
            PrivateMB = [math]::Round($priv / 1MB, 1)
        }
    }
    return $tree
}

function Format-Tree($sample) {
    $tree = $sample.Tree
    return ('Downseed ' + $tree['Downseed'].WorkingSetMB + ' MB working set (' + $tree['Downseed'].PrivateMB + ' MB private), msedgewebview2 x' + $tree['msedgewebview2'].Count + ' ' + $tree['msedgewebview2'].WorkingSetMB + ' MB working set (' + $tree['msedgewebview2'].PrivateMB + ' MB private)')
}

function Get-Sample($proc) {
    $proc.Refresh()
    return [pscustomobject]@{
        CpuSeconds = $proc.TotalProcessorTime.TotalSeconds
        WorkingSetMB = [math]::Round($proc.WorkingSet64 / 1MB, 1)
        PrivateMB = [math]::Round($proc.PrivateMemorySize64 / 1MB, 1)
        Tree = (Get-TreeMemory)
        At = (Get-Date)
    }
}

function Set-DesignWindow($proc, [string]$size) {
    # The call this repository's own capture script already uses on this runner: restore, foreground, SetWindowPos
    # with SWP_SHOWWINDOW. A window wider than the desktop is allowed and PrintWindow still renders it whole, which
    # is how the design-width frames get taken on a 1024 screen.
    $parts = $size.Split('x')
    if ($parts.Length -ne 2) { return $null }
    $w = 0; $h = 0
    if (-not [int]::TryParse($parts[0], [ref]$w) -or -not [int]::TryParse($parts[1], [ref]$h)) { return $null }
    try {
        $hwnd = [IntPtr]$proc.MainWindowHandle
        [void][PerfWindow]::ShowWindow($hwnd, 9)
        [void][PerfWindow]::SetForegroundWindow($hwnd)
        [void][PerfWindow]::SetWindowPos($hwnd, [IntPtr]::Zero, 0, 0, $w, $h, [PerfWindow]::ShowWindowFlag)
        Start-Sleep -Milliseconds 900
        return $true
    } catch { return $false }
}

function Get-FrameHash($window) {
    # One hash per captured frame. A frame that did not change has the same hash, which is what "the list did not
    # move while it was scrolling" looks like from outside the process.
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return '' }
        $w = [int][Math]::Min($r.Width, 1600)
        $h = [int][Math]::Min($r.Height, 1200)
        $hwnd = [IntPtr]$window.Current.NativeWindowHandle
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        # PrintWindow, not the screen: the window renders its own content, so a window wider than this runner's
        # 1024-pixel desktop still captures whole. CopyFromScreen only ever sees the compact layout.
        $hdc = $g.GetHdc()
        $ok = [PerfWindow]::PrintWindow($hwnd, $hdc, [PerfWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc)
        if (-not $ok) { $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size($w, $h))) }
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Bmp)
        $g.Dispose(); $bmp.Dispose()
        $bytes = $ms.ToArray(); $ms.Dispose()
        $sha = [System.Security.Cryptography.SHA256]::Create().ComputeHash($bytes)
        return (($sha[0..7] | ForEach-Object { $_.ToString('x2') }) -join '')
    } catch { return '' }
}

function Save-Frame($window, [string]$path) {
    # PrintWindow with PW_RENDERFULLCONTENT, the same way the frame hash is taken: the window renders its own
    # content, so a window wider than this runner's desktop still captures whole, and a window on top of this one
    # does not appear in the picture.
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $w = [int]$r.Width; $h = [int]$r.Height
        $hwnd = [IntPtr]$window.Current.NativeWindowHandle
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [PerfWindow]::PrintWindow($hwnd, $hdc, [PerfWindow]::RenderFullContent)
        $g.ReleaseHdc($hdc); $g.Dispose()
        if ($ok) { New-Item -ItemType Directory -Force -Path (Split-Path $path -Parent) | Out-Null; $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
        $bmp.Dispose()
        return [bool]$ok
    } catch { return $false }
}

function Get-TopRowName($window) {
    # The row at the top of the visible list. When the list answers no scroll position at all, this is the only
    # honest way to say whether it moved: a different row at the top means the list moved, the same row means the
    # frames that changed were something else.
    $items = Get-RowItems $window
    if ($items.Count -eq 0) { return '' }
    try { return (($items[0].Current.Name -replace '\s+', ' ').Trim()) } catch { return '' }
}

function Get-ScrollElement($window) {
    # The list is a virtualized ListView: the scroll position lives on the ScrollViewer above it, not on the list,
    # which is why asking the list itself answered "not vertically scrollable" and a list that had moved looked
    # like one that never moved. This finds the element that really scrolls and covers the list.
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)
    $found = $window.FindAll($TS::Descendants, $condition)
    $list = Get-RowList $window
    $lr = $null
    if ($null -ne $list) { try { $lr = $list.Current.BoundingRectangle } catch { } }
    foreach ($element in $found) {
        try {
            if ($element.Current.IsOffscreen) { continue }
            $pattern = $element.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
            if (-not $pattern.Current.VerticallyScrollable) { continue }
            if ($null -ne $lr -and $lr.Height -gt 0) {
                $er = $element.Current.BoundingRectangle
                $overlapTop = [Math]::Max($er.Y, $lr.Y)
                $overlapBottom = [Math]::Min($er.Y + $er.Height, $lr.Y + $lr.Height)
                if (($overlapBottom - $overlapTop) -lt ($lr.Height * 0.5)) { continue }
            }
            return $element
        } catch { }
    }
    return $null
}

function Get-VisibleWords($window) {
    # Every word the window is showing, from the automation tree: what the header says, what a sheet says, and the
    # only way to answer "is the group header on screen" without guessing at a label.
    $words = New-Object System.Collections.ArrayList
    foreach ($type in @($CT::Text, $CT::Button, $CT::ListItem)) {
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
        foreach ($element in $window.FindAll($TS::Descendants, $condition)) {
            try { if (-not $element.Current.IsOffscreen -and $element.Current.Name.Length -gt 1) { [void]$words.Add($element.Current.Name) } } catch { }
        }
    }
    return $words
}

function Open-DownloadsPage($window) {
    # main opens on the home feed; the downloads list, its rows and its link box are behind this press.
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

function Measure-Launch([string]$exePath) {
    # Process start -> the window exists -> the first frame that is not one flat colour. The third is the one a
    # person waits for; the second can be true while the surface is still blank.
    $t0 = Get-Date
    $shotDir = Join-Path $OutDir 'shots'
    New-Item -ItemType Directory -Force -Path $shotDir | Out-Null
    # Started with no arguments on purpose. A --shots run is what makes the app render at the design width on this
    # 1024-pixel desktop, but that same run seeds demo rows, walks every page and encodes about twenty PNGs inside
    # this process while these numbers are being taken: it landed in the launch time, in the memory and in the CPU,
    # and it put demo rows into a queue that was supposed to hold 84. So the app runs plain, its window is clamped
    # to the desktop, and every number here is the compact layout - the window size is recorded beside them.
    $app = Start-Process -FilePath $exePath -PassThru
    $window = Get-AppWindow $app.Id
    $windowMs = if ($null -ne $window) { [math]::Round(((Get-Date) - $t0).TotalMilliseconds, 0) } else { -1 }
    $firstFrameMs = -1
    $blankHashes = @{}
    $deadline = $t0.AddSeconds(30)
    $seen = @{}
    while ((Get-Date) -lt $deadline) {
        if ($null -eq $window) { $window = Get-AppWindow $app.Id; continue }
        $hash = Get-FrameHash $window
        if ($hash -ne '') {
            if (-not $seen.ContainsKey($hash)) { $seen[$hash] = $true }
            # A blank surface produces one hash only; the second distinct frame is the first real paint.
            if ($seen.Count -ge 2) { $firstFrameMs = [math]::Round(((Get-Date) - $t0).TotalMilliseconds, 0); break }
        }
        Start-Sleep -Milliseconds 60
    }
    return [pscustomobject]@{ Process = $app; Window = $window; WindowMs = $windowMs; FirstFrameMs = $firstFrameMs; DistinctDuringLaunch = $seen.Count }
}

function Measure-Scroll($window, $proc, [int]$steps) {
    $list = Get-RowList $window
    if ($null -eq $list) { [void](Open-DownloadsPage $window); $list = Get-RowList $window }
    if ($null -eq $list) { return $null }
    $r = $list.Current.BoundingRectangle
    [void][PerfInput]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds 300

    $before = Get-Sample $proc
    $topBefore = Get-TopRowName $window
    $frames = New-Object System.Collections.ArrayList
    $latencies = New-Object System.Collections.ArrayList
    $scrollClock = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $steps; $i++) {
        [PerfInput]::ScrollDown(3)
        $stepStart = Get-Date
        # The window's own answer, timed: this is what a keyboard or screen-reader user feels as lag.
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        try { $null = $window.Current.Name } catch { }
        $clock.Stop()
        [void]$latencies.Add([math]::Round($clock.Elapsed.TotalMilliseconds, 1))
        # Two frames per step: before and after the list settles, so a step that changes nothing is visible.
        [void]$frames.Add(@{ At = ((Get-Date) - $stepStart).TotalMilliseconds; Hash = (Get-FrameHash $window) })
        Start-Sleep -Milliseconds 40
        [void]$frames.Add(@{ At = ((Get-Date) - $stepStart).TotalMilliseconds; Hash = (Get-FrameHash $window) })
        Start-Sleep -Milliseconds 60
    }
    $scrollClock.Stop()
    $after = Get-Sample $proc
    $topAfter = Get-TopRowName $window

    $distinct = @{}
    foreach ($f in $frames) { if ($f.Hash -ne '') { $distinct[$f.Hash] = $true } }
    $sorted = $latencies | Sort-Object
    $p50 = if ($sorted.Count -gt 0) { $sorted[[int]([Math]::Floor($sorted.Count * 0.5))] } else { 0 }
    $p95 = if ($sorted.Count -gt 0) { $sorted[[Math]::Min($sorted.Count - 1, [int]([Math]::Floor($sorted.Count * 0.95)))] } else { 0 }
    $max = if ($sorted.Count -gt 0) { $sorted[$sorted.Count - 1] } else { 0 }
    $cpuSeconds = [math]::Round($after.CpuSeconds - $before.CpuSeconds, 2)
    $wall = $scrollClock.Elapsed.TotalSeconds
    return [pscustomobject]@{
        Steps = $steps
        WallSeconds = [math]::Round($wall, 2)
        Frames = $frames.Count
        DistinctFrames = $distinct.Count
        ChangePerSecond = if ($wall -gt 0) { [math]::Round($distinct.Count / $wall, 1) } else { 0 }
        LatencyP50 = $p50; LatencyP95 = $p95; LatencyMax = $max
        CpuSeconds = $cpuSeconds
        CpuPercentOfOneCore = if ($wall -gt 0) { [math]::Round(100 * $cpuSeconds / $wall, 1) } else { 0 }
        WorkingSetAfterMB = $after.WorkingSetMB
        PrivateAfterMB = $after.PrivateMB
        WebViewAfterCount = $after.Tree['msedgewebview2'].Count
        WebViewAfterWorkingSetMB = $after.Tree['msedgewebview2'].WorkingSetMB
        TreeAfter = (Format-Tree $after)
        TopBefore = $topBefore
        TopAfter = $topAfter
        Moved = ($topBefore -ne '' -and $topBefore -ne $topAfter)
    }
}

function Start-MemorySampler([string]$dir) {
    # The whole pass is sampled once a second by a small separate process, so a spike that happens between two
    # measurements is still in the record: the 1.9 GB figure nobody can reproduce needs a series, not a pair of
    # readings. Working set, private bytes and the WebView2 children are cheap to read every second; the managed heap
    # is not (each dotnet-counters call takes three seconds and starts a process), so the heap is taken at the
    # four-number moments and the series says so.
    $script = Join-Path $dir 'memory-sampler.ps1'
    $csv = Join-Path $dir 'memory-samples.csv'
    $phaseFile = Join-Path $dir 'memory-phase.txt'
    $stopFile = Join-Path $dir 'memory-samples.stop'
    Remove-Item $csv, $phaseFile, $stopFile -Force -ErrorAction SilentlyContinue
    Set-Content -Path $script -Encoding UTF8 -Value @'
param([string]$csv, [string]$phaseFile, [string]$stopFile)
"at,phase,downseedWsMB,downseedPrivateMB,webviewCount,webviewWsMB" | Set-Content -Path $csv -Encoding UTF8
while (-not (Test-Path $stopFile)) {
    $phase = "unknown"
    try { if (Test-Path $phaseFile) { $phase = (Get-Content $phaseFile -Raw).Trim() } } catch { }
    $ws = 0.0; $priv = 0.0
    foreach ($p in @(Get-Process -Name "Downseed" -ErrorAction SilentlyContinue)) { try { $ws += $p.WorkingSet64; $priv += $p.PrivateMemorySize64 } catch { } }
    $wv = @(Get-Process -Name "msedgewebview2" -ErrorAction SilentlyContinue)
    $wvWs = 0.0
    foreach ($p in $wv) { try { $wvWs += $p.WorkingSet64 } catch { } }
    $line = ((Get-Date).ToString("HH:mm:ss.fff") + "," + $phase + "," + [math]::Round($ws / 1MB, 1) + "," + [math]::Round($priv / 1MB, 1) + "," + $wv.Count + "," + [math]::Round($wvWs / 1MB, 1))
    Add-Content -Path $csv -Value $line -Encoding UTF8
    Start-Sleep -Milliseconds 1000
}
'@
    Set-Content -Path $phaseFile -Value 'starting' -Encoding UTF8
    $proc = Start-Process -FilePath 'pwsh' -ArgumentList @('-NoProfile', '-File', $script, $csv, $phaseFile, $stopFile) -PassThru -WindowStyle Hidden
    return [pscustomobject]@{ Process = $proc; Csv = $csv; PhaseFile = $phaseFile; StopFile = $stopFile }
}

function Set-Phase($sampler, [string]$phase) {
    if ($null -eq $sampler) { return }
    try { Set-Content -Path $sampler.PhaseFile -Value $phase -Encoding UTF8 } catch { }
}

function Stop-MemorySampler($sampler) {
    if ($null -eq $sampler) { return $null }
    try { Set-Content -Path $sampler.StopFile -Value 'stop' -Encoding UTF8 } catch { }
    try { $sampler.Process.WaitForExit(10000) | Out-Null } catch { }
    Stop-Hard $sampler.Process
    if (-not (Test-Path $sampler.Csv)) { return $null }
    $rows = @()
    try { $rows = @(Import-Csv -Path $sampler.Csv) } catch { return $null }
    if ($rows.Count -eq 0) { return $null }
    $peak = $rows | Sort-Object { [double]$_.downseedWsMB } -Descending | Select-Object -First 1
    $byPhase = @{}
    foreach ($row in $rows) {
        $key = $row.phase
        if (-not $byPhase.ContainsKey($key) -or [double]$row.downseedWsMB -gt [double]$byPhase[$key].downseedWsMB) { $byPhase[$key] = $row }
    }
    return [pscustomobject]@{ Rows = $rows; Count = $rows.Count; Peak = $peak; ByPhase = $byPhase }
}

function Get-DiskBytes([string]$folder) {
    if (-not (Test-Path $folder)) { return [long]0 }
    return [long]((Get-ChildItem $folder -File -Recurse -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum)
}

function Get-AppRowFacts([string]$needle) {
    # The needle is the whole address of the transfer, not its host: all 84 seeded rows point at 127.0.0.1 too, and a
    # host match picked the first of those and reported a five-byte queued row as the download.
    # What the app itself holds for that row: the expected total it will accept as complete, and the bytes it says
    # it has. Read from its own queue file, so it is the app's number and not one worked out from the outside.
    try {
        if (-not (Test-Path $appQueue)) { return $null }
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        # A row moves from jobs to history when it finishes, so both are searched: looking only in jobs reported the
        # row as absent for the whole of a completed transfer.
        foreach ($job in (@($doc.jobs) + @($doc.history))) {
            if ($null -eq $job) { continue }
            $address = ('' + $job.PageUrl + ' ' + $job.Url + ' ' + $job.FinalPath)
            if ($address -like ('*' + $needle + '*')) {
                return [pscustomobject]@{
                    Title = $job.Title; ExpectedSize = [long]$job.ExpectedSize; Bytes = [long]$job.Bytes
                    SizeKnown = $job.SizeKnown; TotalEstimated = $job.TotalEstimated; State = $job.State
                }
            }
        }
    } catch { }
    return $null
}

function Get-ManagedHeapMB([int]$processId) {
    # The managed heap, from outside the process. Two routes: the Windows .NET CLR Memory counter, which this runtime
    # may or may not have registered, and dotnet-counters, which reads the same number over EventPipe and is
    # installed once if it is missing. If neither answers, that is said plainly rather than guessed at.
    try {
        $sample = Get-Counter -Counter '\.NET CLR Memory(Downseed)\# Bytes in all Heaps' -MaxSamples 1 -ErrorAction Stop
        return [pscustomobject]@{ Ok = $true; MB = [math]::Round($sample.CounterSamples[0].CookedValue / 1MB, 1); How = 'the .NET CLR Memory counter' }
    } catch { }
    $tool = 'dotnet-counters'
    $have = $null
    try { $have = Get-Command $tool -ErrorAction SilentlyContinue } catch { }
    if ($null -eq $have) {
        try {
            $install = & dotnet tool install --global dotnet-counters 2>&1
            if ($LASTEXITCODE -ne 0) { return [pscustomobject]@{ Ok = $false; MB = -1; Why = ('dotnet-counters could not be installed: ' + (($install | Select-Object -Last 2) -join ' ')) } }
            $env:PATH = $env:PATH + ';' + (Join-Path $env:USERPROFILE '.dotnet\tools')
        } catch { return [pscustomobject]@{ Ok = $false; MB = -1; Why = ('dotnet-counters could not be installed: ' + $_.Exception.Message) } }
    }
    try {
        $csv = Join-Path $OutDir ('heap-' + $processId + '.csv')
        Remove-Item $csv -Force -ErrorAction SilentlyContinue
        & dotnet-counters collect --process-id $processId --counters 'System.Runtime[gc-heap-size]' --duration 00:00:03 --format csv -o $csv 2>&1 | Out-Null
        if (Test-Path $csv) {
            # dotnet-counters writes the counter's display name, not its event name, and the value is already MB:
            # looking for 'gc-heap-size' found nothing and reported the heap as unavailable while the file held it.
            $rows = @(Get-Content $csv | Where-Object { $_ -match 'GC Heap Size' })
            if ($rows.Count -gt 0) {
                $last = $rows[-1]
                $value = ($last -split ',')[-1]
                $number = 0.0
                if ([double]::TryParse($value, [ref]$number)) { return [pscustomobject]@{ Ok = $true; MB = [math]::Round($number, 1); How = 'dotnet-counters GC Heap Size' } }
                return [pscustomobject]@{ Ok = $false; MB = -1; Why = ('the gc-heap-size row did not parse: ' + $last) }
            }
        }
        return [pscustomobject]@{ Ok = $false; MB = -1; Why = 'dotnet-counters wrote no gc-heap-size row' }
    } catch { return [pscustomobject]@{ Ok = $false; MB = -1; Why = ('dotnet-counters failed: ' + $_.Exception.Message) } }
}

function Get-FourNumbers($proc, [string]$needle, [string]$folder) {
    # Four numbers at the same moment: bytes on disk, the expected total the app holds for that row, the managed
    # heap, and the process working set. They are taken together on purpose - a working set far above the heap says
    # the memory is not the C# heap, and the pair only means something side by side.
    $proc.Refresh()
    $row = Get-AppRowFacts $needle
    $heap = Get-ManagedHeapMB $proc.Id
    return [pscustomobject]@{
        OnDiskBytes = (Get-DiskBytes $folder)
        ExpectedBytes = $(if ($null -ne $row) { $row.ExpectedSize } else { -1 })
        AppBytes = $(if ($null -ne $row) { $row.Bytes } else { -1 })
        AppState = $(if ($null -ne $row) { $row.State } else { '' })
        SizeKnown = $(if ($null -ne $row) { $row.SizeKnown } else { $false })
        ManagedHeapMB = $heap.MB
        ManagedHeapHow = $(if ($heap.Ok) { $heap.How } else { 'not available: ' + $heap.Why })
        WorkingSetMB = [math]::Round($proc.WorkingSet64 / 1MB, 1)
        PrivateMB = [math]::Round($proc.PrivateMemorySize64 / 1MB, 1)
    }
}

function Measure-Download($window, $proc, [string]$url, [int]$expectMb) {
    # A download the app itself runs, from a loopback server that serves at a fixed rate: the CPU here is the app's
    # and not the network's.
    $box = Find-LinkBox $window
    if ($null -eq $box) { return [pscustomobject]@{ Ran = $false; Why = 'the link box was not found, on any page' } }
    if (-not (Set-Text $box $url)) { return [pscustomobject]@{ Ran = $false; Why = 'the link box refused the value' } }
    Start-Sleep -Milliseconds 500
    # What is already there before the press, so what appears after it can be told from the 84 rows and the zero
    # bytes that were there already: the queue is not empty at this point, and asking "is anything in it" answers yes.
    $namesBefore = @{}
    foreach ($item in (Get-RowItems $window)) { try { $namesBefore[$item.Current.Name] = $true } catch { } }
    $queueFactsBefore = Get-QueueFacts
    $queueBase = if ($null -ne $queueFactsBefore) { $queueFactsBefore.Jobs + $queueFactsBefore.History } else { 0 }
    $bytesBase = [long]0
    if (Test-Path $appFolder) { $bytesBase = [long]((Get-ChildItem $appFolder -File -Recurse -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum) }
    $pressed = $false
    foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $scan = Find-ByName $window $label $CT::Button
        if ($null -ne $scan) { $pressed = Invoke-Element $scan; if ($pressed) { Log ("download: pressed '" + $label + "'"); break } }
    }
    if (-not $pressed) {
        # The button beside the box, whatever it is called now.
        $boxRect = $box.Current.BoundingRectangle
        $best = $null; $bestDistance = [double]::MaxValue
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
        foreach ($b in $window.FindAll($TS::Descendants, $cond)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                $br = $b.Current.BoundingRectangle
                $d = [Math]::Abs(($br.Y + $br.Height / 2) - ($boxRect.Y + $boxRect.Height / 2)) + [Math]::Abs($br.X - ($boxRect.X + $boxRect.Width))
                if ($d -lt $bestDistance) { $bestDistance = $d; $best = $b }
            } catch { }
        }
        if ($null -ne $best) { $pressed = Invoke-Element $best }
    }
    if (-not $pressed) { return [pscustomobject]@{ Ran = $false; Why = 'no press started the download' } }

    # The scan does not start a transfer: it stages one and draws the button that starts it («نزّل MP4 · 200 MB» for a
    # direct file). A run that pressed only the scan sat for three minutes measuring a download nobody had started,
    # and reported the zero bytes as a slow transfer. So the staged button is pressed too, and a quality first when
    # the sheet offers one, until a row appears or bytes land.
    $pressNames = @()
    $startedBy = ''
    $startClock = [System.Diagnostics.Stopwatch]::StartNew()
    $condStart = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
    while ($startClock.Elapsed.TotalSeconds -lt 70) {
        $f = Get-QueueFacts
        if ($null -ne $f -and ($f.Jobs + $f.History) -gt $queueBase) { $startedBy = 'a row appeared by itself'; break }
        if ((Test-Path $appFolder)) {
            $seen = (Get-ChildItem $appFolder -File -Recurse -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
            if ($seen -gt $bytesBase) { $startedBy = 'bytes without a press'; break }
        }
        $candidate = $null
        $bestRank = 99
        foreach ($b in $window.FindAll($TS::Descendants, $condStart)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                $name = $b.Current.Name
                if ($pressNames -contains $name) { continue }
                # Not the sidebar's «التحميلات», not a row's «افتح فولدر التحميل»: a run that pressed those first
                # navigated and opened a folder before it ever pressed the button that starts the transfer.
                if ($name -match 'التحميلات|فولدر|المكان|افتح الملف|مسح|إعدادات') { continue }
                $rank = 99
                if ($name -match 'نزّل|نزل|MP4|Download') { $rank = 0 }
                elseif ($name -match '\d{3,4}p|جيجا|ميجا') { $rank = 1 }
                elseif ($name -match 'تحميل') { $rank = 2 }
                if ($rank -lt $bestRank) { $bestRank = $rank; $candidate = $b }
            } catch { }
        }
        if ($null -ne $candidate) {
            $label = ''
            try { $label = $candidate.Current.Name } catch { }
            if (Invoke-Element $candidate) {
                $pressNames += $label
                $startedBy = "pressed '" + $label + "'"
                Log ("download: pressed '" + $label + "' to start the transfer")
                Start-Sleep -Milliseconds 600
                continue
            }
        }
        Start-Sleep -Milliseconds 200
    }
    $startClock.Stop()
    if ($startedBy -eq '') { return [pscustomobject]@{ Ran = $false; Why = 'nothing pressable started the transfer after the scan'; Presses = ($pressNames -join ' / ') } }

    # From the press to the row on screen, and then from the row to its bar moving: the two moments a person is
    # waiting on, timed separately because they are two different waits.
    $pressClock = [System.Diagnostics.Stopwatch]::StartNew()
    $rowAppeared = -1
    while ($pressClock.Elapsed.TotalSeconds -lt 90) {
        $fresh = $false
        foreach ($item in (Get-RowItems $window)) {
            try { if (-not $namesBefore.ContainsKey($item.Current.Name)) { $fresh = $true; break } } catch { }
        }
        if ($fresh) { $rowAppeared = [math]::Round($pressClock.Elapsed.TotalMilliseconds, 0); break }
        Start-Sleep -Milliseconds 40
    }
    $barMoving = -1
    $lastHash = ''
    if ($rowAppeared -ge 0) {
        while ($pressClock.Elapsed.TotalSeconds -lt 90) {
            $h = Get-FrameHash $window
            if ($lastHash -ne '' -and $h -ne '' -and $h -ne $lastHash) { $barMoving = [math]::Round($pressClock.Elapsed.TotalMilliseconds, 0); break }
            $lastHash = $h
            Start-Sleep -Milliseconds 40
        }
    }
    $pressClock.Stop()

    $started = Wait-Until { $f = Get-QueueFacts; $null -ne $f -and ($f.Jobs + $f.History) -ge 1 } 60 300
    if (-not $started) { return [pscustomobject]@{ Ran = $false; Why = 'no row appeared after the press'; RowAppearedMs = $rowAppeared; RowMovingMs = $barMoving } }

    # Nothing outside the app can say how far the transfer has got: the file is preallocated at its full size, so
    # bytes on disk are complete within a second, and the row's own byte count lives in a queue file the app writes
    # on its own schedule. So the transfer is sampled instead: once a second, until the app's log stops showing file
    # requests, and the peak working set with the heap at that moment is what gets reported as "during".
    $preallocated = ((Get-DiskBytes $appFolder) -ge ($expectMb * 1MB * 0.98))
    $before = Get-Sample $proc
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $samples = New-Object System.Collections.ArrayList
    $quiet = 0
    while ($clock.Elapsed.TotalSeconds -lt 120) {
        $fileRequests = 0
        try {
            if (Test-Path $appLog) { $fileRequests = ([regex]::Matches((Get-Content $appLog -Raw), 'wire req=file')).Count }
        } catch { }
        $sample = Get-FourNumbers $proc $url $appFolder
        [void]$samples.Add([pscustomobject]@{ At = [math]::Round($clock.Elapsed.TotalSeconds, 1); FileRequests = $fileRequests; WorkingSetMB = $sample.WorkingSetMB; ManagedHeapMB = $sample.ManagedHeapMB; ManagedHeapHow = $sample.ManagedHeapHow; AppBytes = $sample.AppBytes; ExpectedBytes = $sample.ExpectedBytes })
        # Settled: a finished row, or no new file request for three seconds after some had been seen.
        $row = Get-AppRowFacts $url
        if ($null -ne $row -and $row.State -notmatch 'Running|Queued|Retrying|Verifying') { break }
        # Settled means the app's own byte count stopped moving, not that the log went quiet: three quiet seconds
        # of log while four connections were still pulling is what ended a sample 8% into a transfer.
        $previous = if ($samples.Count -ge 2) { $samples[$samples.Count - 2] } else { $null }
        if ($null -ne $previous -and $sample.AppBytes -ge 0 -and $previous.AppBytes -ge 0) {
            if ($sample.AppBytes -eq $previous.AppBytes -and $sample.AppBytes -gt 0) { $quiet++ } else { $quiet = 0 }
        } else {
            $last = if ($samples.Count -ge 2) { $samples[$samples.Count - 2].FileRequests } else { -1 }
            if ($fileRequests -gt 0 -and $fileRequests -eq $last) { $quiet++ } else { $quiet = 0 }
        }
        if ($quiet -ge 4) { break }
        Start-Sleep -Milliseconds 1000
    }
    $clock.Stop()
    $grew = $samples.Count -gt 0
    $after = Get-Sample $proc
    $onDisk = Get-DiskBytes $appFolder
    $wall = $clock.Elapsed.TotalSeconds

    # The four numbers the attribution needs, at the same moment: bytes on disk, the total the app holds for the row,
    # the managed heap, and the working set. Once while the transfer is still running, once after the row settles.
    $peak = $null
    foreach ($one in $samples) { if ($null -eq $peak -or $one.WorkingSetMB -gt $peak.WorkingSetMB) { $peak = $one } }
    $during = Get-FourNumbers $proc $url $appFolder
    if ($null -ne $peak) {
        $during.WorkingSetMB = $peak.WorkingSetMB
        $during.ManagedHeapMB = $peak.ManagedHeapMB
        $during.ManagedHeapHow = $peak.ManagedHeapHow + ', at the peak working set ' + $peak.At + ' s into the transfer'
        $during.AppBytes = $peak.AppBytes
        $during.ExpectedBytes = $peak.ExpectedBytes
    }
    Log ('four numbers while transferring (peak of ' + $samples.Count + ' samples over ' + [math]::Round($wall, 1) + ' s): ' + $during.OnDiskBytes + ' bytes on disk, app holds expected ' + $during.ExpectedBytes + ' and bytes ' + $during.AppBytes + ', managed heap ' + $during.ManagedHeapMB + ' MB [' + $during.ManagedHeapHow + '], working set ' + $during.WorkingSetMB + ' MB, private ' + $during.PrivateMB + ' MB')
    $trace = (($samples | ForEach-Object { $_.At.ToString() + 's:' + $_.WorkingSetMB + '/' + $_.ManagedHeapMB + 'MB' }) -join ' ')
    Log ('the samples: ' + $trace)
    $settleClock = [System.Diagnostics.Stopwatch]::StartNew()
    $settled = $false
    while ($settleClock.Elapsed.TotalSeconds -lt 150) {
        $rowNow = Get-AppRowFacts $url
        if ($null -ne $rowNow -and $rowNow.State -notmatch 'Running|Queued|Retrying|Verifying') { $settled = $true; break }
        $b1 = Get-DiskBytes $appFolder
        Start-Sleep -Milliseconds 1200
        $b2 = Get-DiskBytes $appFolder
        if ($b1 -eq $b2 -and $b2 -gt 0) { $settled = $true; break }
    }
    $settleClock.Stop()
    $afterSettle = Get-FourNumbers $proc $url $appFolder
    Log ('four numbers after it settled (' + $settled + '): ' + $afterSettle.OnDiskBytes + ' bytes on disk, app holds expected ' + $afterSettle.ExpectedBytes + ' and bytes ' + $afterSettle.AppBytes + ' (state ' + $afterSettle.AppState + '), managed heap ' + $afterSettle.ManagedHeapMB + ' MB [' + $afterSettle.ManagedHeapHow + '], working set ' + $afterSettle.WorkingSetMB + ' MB, private ' + $afterSettle.PrivateMB + ' MB')

    # The connection count the app itself planned with, so a rate above the server's per-response throttle has its
    # reason in the app's own words instead of in an arithmetic argument.
    $conns = 0
    try {
        if (Test-Path $appLog) {
            $found = [regex]::Matches((Get-Content $appLog -Raw), 'target (\d+), ceiling')
            if ($found.Count -gt 0) { $conns = [int]$found[$found.Count - 1].Groups[1].Value }
        }
    } catch { }
    $cpu = [math]::Round($after.CpuSeconds - $before.CpuSeconds, 2)
    if ($onDisk -le 0) {
        return [pscustomobject]@{ Ran = $false; Why = ('the press produced no bytes on disk in ' + [math]::Round($wall, 1) + ' s, so there is no transfer to measure'); Presses = ($pressNames -join ' / ') }
    }
    return [pscustomobject]@{
        Ran = $true
        Why = ''
        StartedBy = $startedBy
        Preallocated = $preallocated
        SeededBytes = [long]($expectMb * 1MB)
        Connections = $conns
        Settled = $settled
        During = $during
        AfterSettle = $afterSettle
        Seconds = [math]::Round($wall, 1)
        BytesOnDisk = $onDisk
        HalfwayReached = $grew
        CpuSeconds = $cpu
        CpuPercentOfOneCore = if ($wall -gt 0) { [math]::Round(100 * $cpu / $wall, 1) } else { 0 }
        WorkingSetMB = $after.WorkingSetMB
        PrivateMB = $after.PrivateMB
        WebViewCount = $after.Tree['msedgewebview2'].Count
        WebViewWorkingSetMB = $after.Tree['msedgewebview2'].WorkingSetMB
        Tree = (Format-Tree $after)
        RowAppearedMs = $rowAppeared
        RowMovingMs = $barMoving
    }
}

function Measure-KeyboardScroll($window, $proc, [int]$steps) {
    # The same list, moved by the keyboard instead of the wheel: a different input path, and the one a keyboard
    # user has. Same three things measured, so the two rows are comparable.
    $list = Get-RowList $window
    if ($null -eq $list) { [void](Wait-Until { $null -ne (Get-RowList $window) } 10 300); $list = Get-RowList $window }
    if ($null -eq $list) { return $null }
    # A list that never had the keyboard answers PgDn with nothing at all: the first attempt reported twelve pages
    # and three frames, which is a still list, not a fast one. So a row is selected first - selection is what gives
    # a ListView the keyboard - and the focused element is recorded, so a run that still does not move says why.
    try { $list.SetFocus() } catch { }
    Start-Sleep -Milliseconds 300
    $items = Get-RowItems $window
    if ($items.Count -gt 0) {
        try { $items[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } catch { }
    }
    Start-Sleep -Milliseconds 400
    $focus = ''
    try { $focus = [System.Windows.Automation.AutomationElement]::FocusedElement.Current.Name } catch { }
    $topBefore = Get-TopRowName $window
    $before = Get-Sample $proc
    $frames = New-Object System.Collections.ArrayList
    $latencies = New-Object System.Collections.ArrayList
    $clockAll = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt $steps; $i++) {
        [System.Windows.Forms.SendKeys]::SendWait('{PGDN}')
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        try { $null = $window.Current.Name } catch { }
        $clock.Stop()
        [void]$latencies.Add([math]::Round($clock.Elapsed.TotalMilliseconds, 1))
        [void]$frames.Add(@{ Hash = (Get-FrameHash $window) })
        Start-Sleep -Milliseconds 80
        [void]$frames.Add(@{ Hash = (Get-FrameHash $window) })
        Start-Sleep -Milliseconds 60
    }
    $clockAll.Stop()
    $after = Get-Sample $proc
    $topAfter = Get-TopRowName $window
    $distinct = @{}
    foreach ($f in $frames) { if ($f.Hash -ne '') { $distinct[$f.Hash] = $true } }
    $sorted = $latencies | Sort-Object
    $wall = $clockAll.Elapsed.TotalSeconds
    $cpu = [math]::Round($after.CpuSeconds - $before.CpuSeconds, 2)
    return [pscustomobject]@{
        Steps = $steps; WallSeconds = [math]::Round($wall, 2)
        DistinctFrames = $distinct.Count
        ChangePerSecond = if ($wall -gt 0) { [math]::Round($distinct.Count / $wall, 1) } else { 0 }
        LatencyP50 = if ($sorted.Count) { $sorted[[int]([Math]::Floor($sorted.Count * 0.5))] } else { 0 }
        LatencyP95 = if ($sorted.Count) { $sorted[[Math]::Min($sorted.Count - 1, [int]([Math]::Floor($sorted.Count * 0.95)))] } else { 0 }
        LatencyMax = if ($sorted.Count) { $sorted[$sorted.Count - 1] } else { 0 }
        CpuSeconds = $cpu
        CpuPercentOfOneCore = if ($wall -gt 0) { [math]::Round(100 * $cpu / $wall, 1) } else { 0 }
        Focused = $focus
        TopBefore = $topBefore
        TopAfter = $topAfter
        Moved = ($topBefore -ne '' -and $topBefore -ne $topAfter)
    }
}

function Measure-ScrollPerf([string]$exePath, [string]$dir) {
    # The app has its own frame counter and this is the only honest frame number available: --scroll-perf hooks
    # CompositionTarget.Rendering, sets the page to the design width (1366x768, rendered rather than windowed, which
    # is how it fits on this 1024 desktop), seeds 60 rows, and scrolls 90 steps of ChangeView 33 ms apart. It writes
    # its numbers and exits. Everything else in this script is a proxy for this; this one is the frames themselves.
    # Its 60 rows are its own, not the 84 this script seeds, so the row count is written down beside the numbers.
    if (-not (Test-Path $exePath)) { return [pscustomobject]@{ Ran = $false; Why = ('the shot build was not found at ' + $exePath + ', and --scroll-perf exists only in that build') } }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $report = Join-Path $dir 'scroll-perf.txt'
    Remove-Item $report -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $exePath -ArgumentList @('--scroll-perf', $dir) -PassThru
    # The mode reports frames and nothing about what those frames cost. The process's own CPU seconds are sampled
    # here, so the same run gives both: the frame cadence the shell reads and the CPU it is bought with. Two
    # instruments on one run is the only way to say whether they agree.
    $cpuClock = [System.Diagnostics.Stopwatch]::StartNew()
    $done = Wait-Until { (Test-Path $report) -and ((Get-Content $report -Raw) -match 'frames over') } 150 400
    try { if (-not $proc.HasExited) { $proc.WaitForExit(15000) | Out-Null } } catch { }
    $cpuClock.Stop()
    $cpuSeconds = -1
    try { $proc.Refresh(); $cpuSeconds = [math]::Round($proc.TotalProcessorTime.TotalSeconds, 2) } catch { }
    Stop-Hard $proc
    if (-not (Test-Path $report)) { return [pscustomobject]@{ Ran = $false; Why = 'the app wrote no scroll-perf.txt' } }
    $text = Get-Content $report -Raw
    $rows = 0; $frames = 0; $over = 0; $avg = 0.0; $fps = 0.0; $median = 0.0; $p95 = 0.0; $worst = 0.0; $over16 = 0; $over33 = 0
    if ($text -match 'rows=(\d+)') { $rows = [int]$Matches[1] }
    if ($text -match 'frames=(\d+) over=(\d+)ms avgFrameMs=([\d.]+) fps=([\d.]+)') { $frames = [int]$Matches[1]; $over = [int]$Matches[2]; $avg = [double]$Matches[3]; $fps = [double]$Matches[4] }
    if ($text -match 'median=([\d.]+)ms p95=([\d.]+)ms worst=([\d.]+)ms') { $median = [double]$Matches[1]; $p95 = [double]$Matches[2]; $worst = [double]$Matches[3] }
    if ($text -match 'over 16\.7ms=(\d+) over 33ms=(\d+)') { $over16 = [int]$Matches[1]; $over33 = [int]$Matches[2] }
    if (-not $done -or $frames -le 0) {
        return [pscustomobject]@{ Ran = $false; Why = ('the app wrote no frame numbers; scroll-perf.txt says: ' + ($text -replace '\s+', ' ')) }
    }
    return [pscustomobject]@{
        Ran = $true; Why = ''
        Rows = $rows; Frames = $frames; OverMs = $over; AvgFrameMs = $avg; Fps = $fps
        CpuSeconds = $cpuSeconds; WallSeconds = [math]::Round($cpuClock.Elapsed.TotalSeconds, 2)
        MedianMs = $median; P95Ms = $p95; WorstMs = $worst; Over16 = $over16; Over33 = $over33
        Page = '1366x768'
    }
}

function Measure-GroupToggle($window, $proc) {
    # A group header with an active row inside it, closed and opened again. The fold is a button on the header whose
    # name says what it does; after the press the name changes with the state, so the button is found again for each
    # pass instead of holding a handle that has gone stale. What the press did is counted in the header's own members:
    # a collapse that hides nothing is not a collapse.
    $findFold = {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
        foreach ($b in $window.FindAll($TS::Descendants, $cond)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                if ($b.Current.Name -match 'طوي|الحلقات|collapse|chevron|expand') { return $b }
            } catch { }
        }
        return $null
    }
    $header = & $findFold
    if ($null -eq $header) {
        return [pscustomobject]@{ Ran = $false; Why = 'the group header draws no fold control: there is no chevron and no collapse in this build, so there is nothing to toggle' }
    }
    $results = @()
    $lastName = $header.Current.Name
    foreach ($pass in @('collapse', 'expand')) {
        $before = Get-Sample $proc
        $membersBefore = @(Get-VisibleWords $window | Where-Object { $_ -match 'S01E0' }).Count
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $button = & $findFold
        $pressed = $false
        if ($null -ne $button) { $pressed = Invoke-Element $button; $lastName = $button.Current.Name }
        # Settled = the same frame hash twice in a row.
        $last = ''; $stable = 0
        while ($clock.Elapsed.TotalSeconds -lt 5) {
            $h = Get-FrameHash $window
            if ($h -ne '' -and $h -eq $last) { $stable++ } else { $stable = 0 }
            $last = $h
            if ($stable -ge 3) { break }
            Start-Sleep -Milliseconds 40
        }
        $clock.Stop()
        $after = Get-Sample $proc
        $membersAfter = @(Get-VisibleWords $window | Where-Object { $_ -match 'S01E0' }).Count
        $results += [pscustomobject]@{
            pass = $pass
            Pressed = $pressed
            ButtonName = $lastName
            MembersBefore = $membersBefore
            MembersAfter = $membersAfter
            SettledMs = [math]::Round($clock.Elapsed.TotalMilliseconds, 0)
            CpuSeconds = [math]::Round($after.CpuSeconds - $before.CpuSeconds, 2)
        }
    }
    return [pscustomobject]@{ Ran = $true; Why = ''; Passes = $results }
}

function Get-ScrollState($window) {
    $element = Get-ScrollElement $window
    if ($null -eq $element) { return $null }
    try {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        $selected = 0
        $selCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::IsSelectionItemPatternAvailableProperty, $true)
        $list = Get-RowList $window
        if ($null -ne $list) {
            foreach ($item in $list.FindAll($TS::Descendants, $selCond)) {
                try { if ($item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { $selected++ } } catch { }
            }
        }
        return [pscustomobject]@{
            Percent = [math]::Round($pattern.Current.VerticalScrollPercent, 1)
            Scrollable = $pattern.Current.VerticallyScrollable
            Selected = $selected
            TopRow = Get-TopRowName $window
        }
    } catch { return $null }
}

function Scroll-ToBottom($window) {
    # Two ways down, because the scroll position is not where it looks like it should be: it is set on the
    # ScrollViewer that answers, and otherwise the list is driven to its end with the keyboard. Either way the state
    # that comes back is read after the move, so a list that refused to move is reported as that and not as a list
    # that never had anything to scroll.
    $element = Get-ScrollElement $window
    if ($null -ne $element) {
        try {
            $pattern = $element.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
            $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
            Start-Sleep -Milliseconds 800
        } catch { }
    }
    $state = Get-ScrollState $window
    if ($null -ne $state -and $state.Percent -ge 95) { return $state }

    $list = Get-RowList $window
    if ($null -eq $list) { return $state }
    try { $list.SetFocus() } catch { }
    Start-Sleep -Milliseconds 200
    $items = Get-RowItems $window
    if ($items.Count -gt 0) { try { $items[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } catch { } }
    Start-Sleep -Milliseconds 200
    for ($i = 0; $i -lt 6; $i++) { [System.Windows.Forms.SendKeys]::SendWait('{END}'); Start-Sleep -Milliseconds 250 }
    Start-Sleep -Milliseconds 500
    return (Get-ScrollState $window)
}

function Measure-ScrollResetOnRemove($window, $proc) {
    # The hunt says every add and remove throws the list back to the top and drops the selection. One frame before
    # and one after, plus the offset, so the claim is measured rather than repeated.
    $atBottom = Scroll-ToBottom $window
    if ($null -eq $atBottom) { return [pscustomobject]@{ Ran = $false; Why = 'the list answers no scroll position at all, so a reset cannot be observed' } }
    if ($atBottom.Percent -le 0.5) { return [pscustomobject]@{ Ran = $false; Why = 'the list would not move to its end, so a reset cannot be observed' } }
    $before = Get-ScrollState $window
    $frameBefore = Get-FrameHash $window
    if ($null -eq $before) { return [pscustomobject]@{ Ran = $false; Why = 'the list did not answer the scroll pattern' } }
    $rowsBefore = @(Get-RowItems $window).Count
    $jobsFactsBefore = Get-QueueFacts
    $jobsBeforeCount = if ($null -ne $jobsFactsBefore) { $jobsFactsBefore.Jobs } else { 0 }

    # A row action that removes the row, by name. Pressing whichever button happens to be first pressed «افتح
    # الفولدر» in one run and reported a scroll offset that had not been given a chance to change.
    $pressed = $false
    $pressedName = ''
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
    foreach ($item in (Get-RowItems $window)) {
        foreach ($b in $item.FindAll($TS::Descendants, $cond)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                if ($b.Current.Name -notmatch 'إلغاء|احذف|حذف|مسح|شيل|Cancel|Remove|Delete') { continue }
                if (Invoke-Element $b) { $pressed = $true; $pressedName = $b.Current.Name; break }
            } catch { }
        }
        if ($pressed) { break }
    }
    if (-not $pressed) {
        # A row has no remove button: the remove is in its context menu. So the menu is opened on the first row that
        # is on screen (Shift+F10, the keyboard route a person without a mouse uses) and the remove is pressed there.
        $firstRow = @(Get-RowItems $window)
        if ($firstRow.Count -gt 0) {
            try {
                $firstRow[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                $firstRow[0].SetFocus()
            } catch { }
            Start-Sleep -Milliseconds 300
            [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
            Start-Sleep -Milliseconds 900
            $menuRemove = $null
            foreach ($type in @($CT::MenuItem, $CT::Button)) {
                $menuCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
                foreach ($item in $window.FindAll($TS::Descendants, $menuCond)) {
                    try {
                        if ($item.Current.IsOffscreen) { continue }
                        if ($item.Current.Name -match 'مسح|احذف|حذف|شيل|إزالة|Remove|Delete') { $menuRemove = $item; break }
                    } catch { }
                }
                if ($null -ne $menuRemove) { break }
            }
            if ($null -ne $menuRemove) {
                $pressedName = $menuRemove.Current.Name
                if (Invoke-Element $menuRemove) { $pressed = $true; Start-Sleep -Milliseconds 1200 }
            }
            if (-not $pressed) { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') }
        }
    }
    if (-not $pressed) {
        # Nothing in the row's menu either: the list's own clear control is the removal that is left.
        $clear = $null
        $condClear = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT::Button)
        foreach ($b in $window.FindAll($TS::Descendants, $condClear)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                if ($b.Current.Name -match 'مسح المنتهية|مسح الكل|Clear') { $clear = $b; break }
            } catch { }
        }
        if ($null -ne $clear) {
            $pressedName = $clear.Current.Name
            if (Invoke-Element $clear) { $pressed = $true; Start-Sleep -Milliseconds 900 }
        }
    }
    if (-not $pressed) {
        $rowNames = @()
        foreach ($item in (Get-RowItems $window)) {
            foreach ($b in $item.FindAll($TS::Descendants, $cond)) { try { if (-not $b.Current.IsOffscreen) { $rowNames += $b.Current.Name } } catch { } }
            if ($rowNames.Count -ge 6) { break }
        }
        return [pscustomobject]@{ Ran = $false; Why = ('no remove could be found, in a row, in its context menu, or in the list; the buttons a row carries are: ' + (($rowNames | Select-Object -Unique | Select-Object -First 6) -join ' / ')) }
    }
    Start-Sleep -Milliseconds 1200
    $after = Get-ScrollState $window
    $frameAfter = Get-FrameHash $window
    if ($null -eq $after) { return [pscustomobject]@{ Ran = $false; Why = 'the list stopped answering the scroll pattern after the row was removed' } }
    $jobsAfter = Get-QueueFacts
    return [pscustomobject]@{
        Ran = $true; Why = ''
        Pressed = $pressedName
        HistoryBefore = $(if ($null -ne $jobsFactsBefore) { $jobsFactsBefore.History } else { 0 })
        HistoryAfter = $(if ($null -ne $jobsAfter) { $jobsAfter.History } else { -1 })
        RowsBefore = $rowsBefore
        RowsAfter = @(Get-RowItems $window).Count
        JobsBefore = $jobsBeforeCount
        JobsAfter = $(if ($null -ne $jobsAfter) { $jobsAfter.Jobs } else { -1 })
        OffsetBefore = $before.Percent
        OffsetAfter = $after.Percent
        ResetToTop = ($after.Percent -le 0.5)
        SelectionBefore = $before.Selected
        SelectionAfter = $after.Selected
        SelectionDropped = ($before.Selected -gt 0 -and $after.Selected -eq 0)
        TopBefore = $before.TopRow
        TopAfter = $after.TopRow
        FrameChanged = ($frameBefore -ne $frameAfter)
    }
}

function Measure-ScrollResetOnAdd($window, $proc, [string]$url) {
    $atBottom = Scroll-ToBottom $window
    if ($null -eq $atBottom) { return [pscustomobject]@{ Ran = $false; Why = 'the list answers no scroll position at all, so a reset cannot be observed' } }
    if ($atBottom.Percent -le 0.5) { return [pscustomobject]@{ Ran = $false; Why = 'the list would not move to its end, so a reset cannot be observed' } }
    $before = Get-ScrollState $window
    $rowsBeforeAdd = @(Get-RowItems $window).Count
    $jobsFactsBeforeAdd = Get-QueueFacts
    $jobsBeforeAdd = if ($null -ne $jobsFactsBeforeAdd) { $jobsFactsBeforeAdd.Jobs } else { 0 }
    $box = Find-LinkBox $window
    if ($null -eq $box) { return [pscustomobject]@{ Ran = $false; Why = 'the link box was not found, on any page' } }
    [void](Set-Text $box $url)
    Start-Sleep -Milliseconds 300
    $press = $null
    foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $press = Find-ByName $window $label $CT::Button
        if ($null -ne $press) { break }
    }
    if ($null -eq $press) { return [pscustomobject]@{ Ran = $false; Why = 'no scan button was found' } }
    [void](Invoke-Element $press)
    $appeared = Wait-Until { (Get-RowItems $window).Count -gt 0 } 60 300
    Start-Sleep -Milliseconds 1500
    $after = Get-ScrollState $window
    if ($null -eq $before -or $null -eq $after) { return [pscustomobject]@{ Ran = $false; Why = 'the list did not answer the scroll pattern' } }
    $jobsFactsAfterAdd = Get-QueueFacts
    return [pscustomobject]@{
        Ran = $true; Why = ''
        RowsBefore = $rowsBeforeAdd
        RowsAfter = @(Get-RowItems $window).Count
        JobsBefore = $jobsBeforeAdd
        JobsAfter = $(if ($null -ne $jobsFactsAfterAdd) { $jobsFactsAfterAdd.Jobs } else { -1 })
        OffsetBefore = $before.Percent
        OffsetAfter = $after.Percent
        ResetToTop = ($after.Percent -le 0.5)
        SelectionBefore = $before.Selected
        SelectionAfter = $after.Selected
        SelectionDropped = ($before.Selected -gt 0 -and $after.Selected -eq 0)
        TopBefore = $before.TopRow
        TopAfter = $after.TopRow
        RowAppeared = $appeared
    }
}

function Measure-PickerAndRow($window, $proc, [string]$pageUrl) {
    # Press the card, and time two separate things: the sheet appearing (which includes asking the site) and the
    # sheet finishing its paint (which does not). Then press a quality and time the row appearing, and its bar
    # starting to move.
    $box = Find-LinkBox $window
    if ($null -eq $box) { return [pscustomobject]@{ Ran = $false; Why = 'the link box was not found, on any page' } }
    if (-not (Set-Text $box $pageUrl)) { return [pscustomobject]@{ Ran = $false; Why = 'the link box refused the value' } }
    Start-Sleep -Milliseconds 400
    $press = $null
    foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $press = Find-ByName $window $label $CT::Button
        if ($null -ne $press) { break }
    }
    if ($null -eq $press) { return [pscustomobject]@{ Ran = $false; Why = 'no scan button was found' } }

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    [void](Invoke-Element $press)
    $visible = -1
    while ($clock.Elapsed.TotalSeconds -lt 60) {
        $title = Find-ByName $window 'اختار الجودة' $CT::Text
        if ($null -eq $title) { $title = Find-ByName $window 'Choose the quality' $CT::Text }
        if ($null -ne $title) { $visible = [math]::Round($clock.Elapsed.TotalMilliseconds, 0); break }
        Start-Sleep -Milliseconds 40
    }
    if ($visible -lt 0) { return [pscustomobject]@{ Ran = $false; Why = 'no quality sheet appeared within 60 s' } }

    # Painted: every quality button the sheet is going to have, and a frame that stops changing.
    $painted = -1
    $last = ''; $stable = 0
    while ($clock.Elapsed.TotalSeconds -lt 75) {
        $h = Get-FrameHash $window
        if ($h -ne '' -and $h -eq $last) { $stable++ } else { $stable = 0 }
        $last = $h
        if ($stable -ge 3) { $painted = [math]::Round($clock.Elapsed.TotalMilliseconds, 0); break }
        Start-Sleep -Milliseconds 40
    }
    # What the sheet is actually showing, so a sheet with nothing pressable is reported as what it said rather than
    # as a matcher that missed.
    $sheetWords = @(Get-VisibleWords $window)
    $sheetSay = (($sheetWords | Where-Object { $_ -match 'جودة|جودات|ميجا|جيجا|MB|GB|مباشر|\d{3,4}p' } | Select-Object -First 6) -join ' | ')
    $quality = $null
    foreach ($type in @($CT::Button, $CT::ListItem)) {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
        foreach ($b in $window.FindAll($TS::Descendants, $cond)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                if ($b.Current.Name -match '\d{3,4}p|ميجا|جيجا|MB|GB|تحميل') { $quality = $b; break }
            } catch { }
        }
        if ($null -ne $quality) { break }
    }
    if ($null -eq $quality) { return [pscustomobject]@{ Ran = $false; Why = ('the sheet appeared but offered nothing to press; it said: ' + $sheetSay); VisibleMs = $visible; PaintedMs = $painted; SheetSaid = $sheetSay } }

    # A row appearing means the count went up: the list already holds 84 rows, so "there is a row" was true before
    # the press and answered 178 ms for a row that had been there all along.
    $rowCountBefore = @(Get-RowItems $window).Count
    $jobsBefore = (Get-QueueFacts)
    $jobsBeforeCount = if ($null -ne $jobsBefore) { $jobsBefore.Jobs } else { 0 }
    $rowClock = [System.Diagnostics.Stopwatch]::StartNew()
    [void](Invoke-Element $quality)
    $rowAppeared = -1; $barMoving = -1; $lastHash = ''
    while ($rowClock.Elapsed.TotalSeconds -lt 90) {
        $list = Get-RowList $window
        if ($null -ne $list) {
            $items = Get-RowItems $window
            $facts = Get-QueueFacts
            $more = ($items.Count -gt $rowCountBefore) -or ($null -ne $facts -and $facts.Jobs -gt $jobsBeforeCount)
            if ($more -and $rowAppeared -lt 0) { $rowAppeared = [math]::Round($rowClock.Elapsed.TotalMilliseconds, 0) }
            if ($rowAppeared -ge 0) {
                $h = Get-FrameHash $window
                if ($lastHash -ne '' -and $h -ne $lastHash) { $barMoving = [math]::Round($rowClock.Elapsed.TotalMilliseconds, 0); break }
                $lastHash = $h
            }
        }
        Start-Sleep -Milliseconds 40
    }
    $rowClock.Stop()
    $qualityName = ''
    try { $qualityName = $quality.Current.Name } catch { }
    return [pscustomobject]@{
        Ran = $true; Why = ''
        VisibleMs = $visible; PaintedMs = $painted
        PickerPaintOnlyMs = if ($painted -gt 0 -and $visible -gt 0) { $painted - $visible } else { -1 }
        RowAppearedMs = $rowAppeared
        RowMovingMs = $barMoving
        QualityName = $qualityName
        SheetSaid = $sheetSay
    }
}

# ---- the run ----------------------------------------------------------------------------------

$app = $null; $server = $null; $seeder = $null
try {
    if (-not (Test-Path $exe)) { throw "the published app was not found at $exe" }
    Log ("app: " + $exe)
    Log ("rows to seed: " + $Rows)

    $originalMode = Get-DisplayMode
    $mode = Set-DisplayMode 1366 768
    Log ('display: asked ' + $mode.Asked + ', accepted ' + $mode.Accepted)
    $metrics['base_displayAccepted'] = $mode.Accepted
    $metrics['base_displayOriginal'] = ($originalMode[0].ToString() + 'x' + $originalMode[1].ToString())

    Reset-AppState
    $server = Start-TestServer $OutDir 'Segmented' 1 200000
    Log ("test server: " + $server.Url)

    # «مسح المنتهية» clears what finished, and 84 paused rows give it nothing to clear: in run 49522025139 the press
    # removed nothing and proved nothing. So one row is downloaded to the end first and left in the queue's history
    # before the paused rows are seeded on top of it.
    # The finished row's own file goes outside the app's download folder: the download measurement adds up that
    # folder, and a megabyte sitting in it before the download starts would be read as a megabyte of transfer.
    $finishedFolder = Join-Path $env:TEMP 'downseed-finished'
    Remove-Item $finishedFolder -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $finishedFolder | Out-Null
    $finisher = Start-Process -FilePath $ScenariosExe -ArgumentList @('--child-done', $appQueue, $finishedFolder, $server.Url, '1', '1') -PassThru -WindowStyle Hidden
    $finished = Wait-Until { $f = Get-QueueFacts; $null -ne $f -and $f.History -ge 1 } 120 500
    Start-Sleep -Milliseconds 600
    $historySeeded = if ($finished) { (Get-QueueFacts).History } else { 0 }
    Log ('one row finished before the app starts: ' + $finished + ', history holds ' + $historySeeded + ' record(s)')
    $metrics['base_seededFinishedRows'] = $historySeeded
    Stop-Hard $finisher; $finisher = $null

    $seeder = Start-SeedMany $server.Url $Rows
    $ready = Wait-Until { $f = Get-QueueFacts; $null -ne $f -and $f.Jobs -ge $Rows } 180 400
    Log ("queue holds " + $Rows + " rows: " + $ready)
    if (-not $ready) { $f = Get-QueueFacts; throw ("the queue held " + $(if ($f) { $f.Jobs } else { 0 }) + " rows instead of " + $Rows) }
    Start-Sleep -Milliseconds 800
    Stop-Hard $seeder; $seeder = $null

    # A group of one draws no header, and --child-multi gives every row its own title. Three rows of one series
    # is what makes a header exist at all, so those three are given the same group key before the app starts.
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        $jobs = @($doc.jobs)
        $series = 'the same series, three episodes'
        for ($i = 0; $i -lt [Math]::Min(3, $jobs.Count); $i++) {
            $jobs[$i].title = 'S01E0' + ($i + 1)
            $jobs[$i].groupKey = 'perf-series'
        }
        $doc.jobs = $jobs
        $doc | ConvertTo-Json -Depth 12 | Set-Content -Path $appQueue -Encoding UTF8
        Log ('seeded a group: three rows share groupKey=perf-series (' + $series + ')')
    } catch {
        Log ('could not group three rows: ' + $_.Exception.Message)
    }

    $sampler = Start-MemorySampler $OutDir
    Set-Phase $sampler 'launch'
    $launch = Measure-Launch $exe
    $app = $launch.Process
    $metrics['base_launchWindowMs'] = $launch.WindowMs
    $metrics['base_launchFirstFrameMs'] = $launch.FirstFrameMs
    $metrics['base_distinctFramesDuringLaunch'] = $launch.DistinctDuringLaunch
    Log ("launch: window at " + $launch.WindowMs + " ms, first real frame at " + $launch.FirstFrameMs + " ms")
    if ($null -eq $launch.Window) { throw 'UI Automation could not attach to the app window' }
    $window = $launch.Window
    if ($WindowSize -ne '') {
        $sized = Set-DesignWindow $app $WindowSize
        $metrics['base_windowAsked'] = $WindowSize
        Log ('window: asked ' + $WindowSize + ', resized ' + $sized)
    } else {
        $metrics['base_windowAsked'] = 'the size the app opens with'
    }
    $wr = $window.Current.BoundingRectangle
    $metrics['base_windowWidth'] = [int]$wr.Width
    $metrics['base_windowHeight'] = [int]$wr.Height
    Log ('window: ' + [int]$wr.Width + 'x' + [int]$wr.Height + ' (' + $(if ($WindowSize -ne '') { 'resized to the design width after it opened' } else { 'the size the app opens with, clamped to this desktop: compact layout' }) + ')')
    if (-not (Open-DownloadsPage $window)) { throw 'the downloads page could not be opened, so the list was never on screen' }
    Log 'downloads page open'
    # The home feed keeps loading after the press and can take the page back, which is how the list was found once
    # and then gone. So the list is confirmed again, right before it is used, and the page is reopened if needed.
    Start-Sleep -Milliseconds 800
    if ($null -eq (Get-RowList $window)) {
        [void](Open-DownloadsPage $window)
        Log 'the downloads page had to be opened a second time before the list was there'
    }

    # The app's own account of when it was ready, for the record beside the measured number.
    if (Wait-Until { (Test-Path $appLog) -and ((Get-Content $appLog -Raw) -match 'engine started, rows=(\d+)') } 60 300) {
        $logText = Get-Content $appLog -Raw
        $m = [regex]::Match($logText, 'engine started, rows=(\d+)')
        if ($m.Success) { $metrics['base_rowsRestored'] = [int]$m.Groups[1].Value }
        $ready = [regex]::Match($logText, 'main window ready')
        if ($ready.Success) { $metrics['base_appLogSaysWindowReady'] = 'yes' }
    }
    Start-Sleep -Seconds 3

    Set-Phase $sampler 'idle'
    $idle = Get-Sample $app
    $metrics['base_workingSetIdleMB'] = $idle.WorkingSetMB
    $metrics['base_privateIdleMB'] = $idle.PrivateMB
    $metrics['base_webviewIdleCount'] = $idle.Tree['msedgewebview2'].Count
    $metrics['base_webviewIdleWorkingSetMB'] = $idle.Tree['msedgewebview2'].WorkingSetMB
    Log ("memory at rest with " + $Rows + " rows: " + (Format-Tree $idle))

    # Is there a header at all, and is there a fold? Two separate facts, and only the second one is missing.
    # Asked here, at the top of the list, because a header that has scrolled away is not a header that is absent:
    # the first version of this asked after the scroll and answered "no header" about a header that had just gone
    # off the top of the screen. The words are matched as substrings over everything the window is showing, since
    # a header's automation name carries its numbers and not only its title.
    Set-Phase $sampler 'group'
    $words = @(Get-VisibleWords $window)
    $headerWords = @($words | Where-Object { $_ -match 'perf-series' })
    $episodeWords = @($words | Where-Object { $_ -match 'S01E0' })
    $headerSeen = $headerWords.Count -gt 0
    $foldWords = @($words | Where-Object { $_ -match 'طوي|collapse|chevron' })
    $foldSeen = $foldWords.Count -gt 0
    $metrics['base_groupHeaderSeen'] = $headerSeen
    $metrics['base_groupEpisodesOnScreen'] = $episodeWords.Count
    $metrics['base_groupFoldSeen'] = $foldSeen
    $metrics['base_groupFoldWord'] = ($foldWords -join ' / ')
    Log ('groups: header present=' + $headerSeen + ' (words: ' + (($headerWords | Select-Object -First 2) -join ' / ') + '), episodes named S01E0 on screen=' + $episodeWords.Count + ', fold present=' + $foldSeen + $(if (-not $foldSeen) { ' (this build has no chevron and no collapse)' } else { ' (word: ' + ($foldWords -join ' / ') + ')' }))
    [void](Save-Frame $window (Join-Path $shotDir 'perf-01-downloads-top.png'))
    # Pressed here, with the header on screen. It used to run after the scroll and the keyboard pages, by which time
    # the header had gone off the top and the fold was reported missing on a build that has one.
    $group = Measure-GroupToggle $window $app

    # What the app itself holds for that group, after it loaded the queue: three rows were given the same group key
    # before the launch, and one member was drawn under the header. This says whether the other two are still in the
    # queue with that key (so the list is not drawing them) or whether the key never reached them.
    try {
        if (Test-Path $appQueue) {
            Copy-Item $appQueue (Join-Path $OutDir 'app-queue.json') -Force
            $q = Get-Content $appQueue -Raw | ConvertFrom-Json
            $members = @(@($q.jobs) | Where-Object { $_.groupKey -eq 'perf-series' })
                    # What the list actually drew, in order: the header's words are separate, so these are the rows.
            $drawn = @(Get-RowItems $window)
            $metrics['base_rowsDrawnCount'] = $drawn.Count
            $metrics['base_rowsDrawnFirst'] = ((@($drawn | Select-Object -First 6) | ForEach-Object { try { $_.Current.Name } catch { '' } }) -join ' | ')
            Log ('rows drawn: ' + $drawn.Count + ' on screen; first six: ' + $metrics['base_rowsDrawnFirst'])
            $metrics['base_groupMembersInQueue'] = $members.Count
            $metrics['base_groupMemberTitles'] = (($members | ForEach-Object { $_.title }) -join ' / ')
            $metrics['base_queueJobs'] = @($q.jobs).Count
            Log ('group in the queue after load: ' + $members.Count + ' rows share groupKey=perf-series (' + (($members | ForEach-Object { $_.title }) -join ' / ') + '), queue holds ' + @($q.jobs).Count + ' jobs')
        } else {
            Log 'group in the queue: the app queue file was not found'
        }
    } catch {
        Log ('group in the queue: could not be read - ' + $_.Exception.Message)
    }

    Set-Phase $sampler 'scroll'
    $scroll = Measure-Scroll $window $app $ScrollSteps
    if ($null -eq $scroll) { throw 'the row list was not found, so nothing could be scrolled' }
    $metrics['base_scrollSteps'] = $scroll.Steps
    $metrics['base_scrollWallSeconds'] = $scroll.WallSeconds
    $metrics['base_scrollFramesCaptured'] = $scroll.Frames
    $metrics['base_scrollDistinctFrames'] = $scroll.DistinctFrames
    $metrics['base_scrollChangesPerSecond'] = $scroll.ChangePerSecond
    $metrics['base_scrollLatencyP50Ms'] = $scroll.LatencyP50
    $metrics['base_scrollLatencyP95Ms'] = $scroll.LatencyP95
    $metrics['base_scrollLatencyMaxMs'] = $scroll.LatencyMax
    $metrics['base_scrollCpuSeconds'] = $scroll.CpuSeconds
    $metrics['base_scrollCpuPercentOfOneCore'] = $scroll.CpuPercentOfOneCore
    $metrics['base_workingSetAfterScrollMB'] = $scroll.WorkingSetAfterMB
    $metrics['base_privateAfterScrollMB'] = $scroll.PrivateAfterMB
    $metrics['base_webviewAfterScrollCount'] = $scroll.WebViewAfterCount
    $metrics['base_webviewAfterScrollWorkingSetMB'] = $scroll.WebViewAfterWorkingSetMB
    $metrics['base_scrollTopBefore'] = $scroll.TopBefore
    $metrics['base_scrollTopAfter'] = $scroll.TopAfter
    $metrics['base_scrollMoved'] = $scroll.Moved
    Log ("scroll: " + $scroll.Steps + " steps in " + $scroll.WallSeconds + " s, " + $scroll.DistinctFrames + " distinct frames (" + $scroll.ChangePerSecond + "/s), latency p50 " + $scroll.LatencyP50 + " ms p95 " + $scroll.LatencyP95 + " ms max " + $scroll.LatencyMax + " ms, cpu " + $scroll.CpuSeconds + " s (" + $scroll.CpuPercentOfOneCore + "% of one core); top row '" + $scroll.TopBefore + "' -> '" + $scroll.TopAfter + "' (moved: " + $scroll.Moved + ")")
    Log ("memory after scroll: " + $scroll.TreeAfter)
    [void](Save-Frame $window (Join-Path $shotDir 'perf-02-after-wheel.png'))

    Set-Phase $sampler 'keyboard'
    $kb = Measure-KeyboardScroll $window $app $KeyboardSteps
    if ($null -ne $kb) {
        $metrics['base_keyboardSteps'] = $kb.Steps
        $metrics['base_keyboardDistinctFrames'] = $kb.DistinctFrames
        $metrics['base_keyboardChangesPerSecond'] = $kb.ChangePerSecond
        $metrics['base_keyboardLatencyP95Ms'] = $kb.LatencyP95
        $metrics['base_keyboardLatencyMaxMs'] = $kb.LatencyMax
        $metrics['base_keyboardCpuSeconds'] = $kb.CpuSeconds
        $metrics['base_keyboardCpuPercentOfOneCore'] = $kb.CpuPercentOfOneCore
        $metrics['base_keyboardFocused'] = $kb.Focused
        $metrics['base_keyboardTopBefore'] = $kb.TopBefore
        $metrics['base_keyboardTopAfter'] = $kb.TopAfter
        $metrics['base_keyboardMoved'] = $kb.Moved
        Log ("keyboard scroll: " + $kb.Steps + " pages in " + $kb.WallSeconds + " s, " + $kb.DistinctFrames + " distinct frames, p95 " + $kb.LatencyP95 + " ms, cpu " + $kb.CpuSeconds + " s; focus was '" + $kb.Focused + "', top row '" + $kb.TopBefore + "' -> '" + $kb.TopAfter + "' (moved: " + $kb.Moved + ")")
        [void](Save-Frame $window (Join-Path $shotDir 'perf-03-after-keyboard.png'))
    } else {
        $metrics['base_keyboardRan'] = 'no: the row list was not found'
    }

    if ($null -eq $group) { $group = Measure-GroupToggle $window $app }
    $metrics['base_groupToggleRan'] = $group.Ran
    $metrics['base_groupToggleWhy'] = $group.Why
    if ($group.Ran) {
        foreach ($p in $group.Passes) {
            $metrics['base_group_' + $p.pass + '_ms'] = $p.SettledMs
            $metrics['base_group_' + $p.pass + '_cpuSeconds'] = $p.CpuSeconds
            $metrics['base_group_' + $p.pass + '_membersBefore'] = $p.MembersBefore
            $metrics['base_group_' + $p.pass + '_membersAfter'] = $p.MembersAfter
            $metrics['base_group_' + $p.pass + '_button'] = $p.ButtonName
        }
        Log ("group toggle: " + (($group.Passes | ForEach-Object { $_.pass + ' pressed "' + $_.ButtonName + '": members on screen ' + $_.MembersBefore + ' -> ' + $_.MembersAfter + ', settled in ' + $_.SettledMs + ' ms (' + $_.CpuSeconds + ' s cpu)' }) -join '; '))
    } else {
        Log ('group toggle: not measured - ' + $group.Why)
    }

    Stop-Hard $server; $server = $null
    $dlServer = Start-TestServer $OutDir 'Segmented' $DownloadMegabytes $DownloadBytesPerSecond
    Log ("download server: " + $dlServer.Url + " at " + $DownloadBytesPerSecond + " B/s")
    Set-Phase $sampler 'download'
    $dl = Measure-Download $window $app ($dlServer.Url + '/file.mp4') $DownloadMegabytes
    $metrics['base_downloadRan'] = $dl.Ran
    $metrics['base_downloadWhy'] = $dl.Why
    if ($dl.Ran) {
        $metrics['base_downloadSeconds'] = $dl.Seconds
        $metrics['base_downloadBytesOnDisk'] = $dl.BytesOnDisk
        $metrics['base_downloadCpuSeconds'] = $dl.CpuSeconds
        $metrics['base_downloadCpuPercentOfOneCore'] = $dl.CpuPercentOfOneCore
        $metrics['base_workingSetDuringDownloadMB'] = $dl.WorkingSetMB
        $metrics['base_privateDuringDownloadMB'] = $dl.PrivateMB
        $metrics['base_rowAppearedMs'] = $dl.RowAppearedMs
        $metrics['base_rowMovingMs'] = $dl.RowMovingMs
        $metrics['base_webviewDuringDownloadCount'] = $dl.WebViewCount
        $metrics['base_webviewDuringDownloadWorkingSetMB'] = $dl.WebViewWorkingSetMB
        $metrics['base_downloadSeededBytes'] = $dl.SeededBytes
        $metrics['base_downloadConnections'] = $dl.Connections
        $metrics['base_downloadStartedBy'] = $dl.StartedBy
        $metrics['base_downloadPreallocated'] = $dl.Preallocated
        $metrics['base_downloadSettled'] = $dl.Settled
        foreach ($pair in @(@('during', $dl.During), @('settled', $dl.AfterSettle))) {
            $tag = $pair[0]; $four = $pair[1]
            $metrics['base_' + $tag + '_onDiskBytes'] = $four.OnDiskBytes
            $metrics['base_' + $tag + '_appExpectedBytes'] = $four.ExpectedBytes
            $metrics['base_' + $tag + '_appBytes'] = $four.AppBytes
            $metrics['base_' + $tag + '_appState'] = $four.AppState
            $metrics['base_' + $tag + '_managedHeapMB'] = $four.ManagedHeapMB
            $metrics['base_' + $tag + '_managedHeapHow'] = $four.ManagedHeapHow
            $metrics['base_' + $tag + '_workingSetMB'] = $four.WorkingSetMB
            $metrics['base_' + $tag + '_privateMB'] = $four.PrivateMB
        }
        Log ("download: " + $dl.Seconds + " s, " + $dl.BytesOnDisk + " bytes on disk, cpu " + $dl.CpuSeconds + " s (" + $dl.CpuPercentOfOneCore + "% of one core); row on screen at " + $dl.RowAppearedMs + " ms, bar moving at " + $dl.RowMovingMs + " ms after the press")
        Log ("memory during the download: " + $dl.Tree)
        [void](Save-Frame $window (Join-Path $shotDir 'perf-04-downloading.png'))
    } else {
        Log ("download: not measured - " + $dl.Why)
    }

    Set-Phase $sampler 'remove'
    $resetRemove = Measure-ScrollResetOnRemove $window $app
    $metrics['base_scrollResetOnRemoveRan'] = $resetRemove.Ran
    if ($resetRemove.Ran) {
        $metrics['base_removeOffsetBefore'] = $resetRemove.OffsetBefore
        $metrics['base_removeOffsetAfter'] = $resetRemove.OffsetAfter
        $metrics['base_removeResetToTop'] = $resetRemove.ResetToTop
        $metrics['base_removeSelectionBefore'] = $resetRemove.SelectionBefore
        $metrics['base_removeSelectionAfter'] = $resetRemove.SelectionAfter
        $metrics['base_removeSelectionDropped'] = $resetRemove.SelectionDropped
        $metrics['base_removePressed'] = $resetRemove.Pressed
        $metrics['base_removeRowsBefore'] = $resetRemove.RowsBefore
        $metrics['base_removeRowsAfter'] = $resetRemove.RowsAfter
        $metrics['base_removeJobsBefore'] = $resetRemove.JobsBefore
        $metrics['base_removeHistoryBefore'] = $resetRemove.HistoryBefore
        $metrics['base_removeHistoryAfter'] = $resetRemove.HistoryAfter
        $metrics['base_removeJobsAfter'] = $resetRemove.JobsAfter
        $metrics['base_removeTopBefore'] = $resetRemove.TopBefore
        $metrics['base_removeTopAfter'] = $resetRemove.TopAfter
        Log ('scroll offset on remove: pressed ' + "'" + $resetRemove.Pressed + "'" + ', rows on screen ' + $resetRemove.RowsBefore + ' -> ' + $resetRemove.RowsAfter + ', queue jobs ' + $resetRemove.JobsBefore + ' -> ' + $resetRemove.JobsAfter + ', finished rows in history ' + $resetRemove.HistoryBefore + ' -> ' + $resetRemove.HistoryAfter + ', offset ' + $resetRemove.OffsetBefore + '% -> ' + $resetRemove.OffsetAfter + '% (reset to top: ' + $resetRemove.ResetToTop + '), selection ' + $resetRemove.SelectionBefore + ' -> ' + $resetRemove.SelectionAfter)
        [void](Save-Frame $window (Join-Path $shotDir 'perf-05-after-remove.png'))
    } else {
        $metrics['base_scrollResetOnRemoveWhy'] = $resetRemove.Why
        Log ('scroll offset on remove: not measured - ' + $resetRemove.Why)
    }

    if ($null -ne $dlServer) {
        Set-Phase $sampler 'add'
        $resetAdd = Measure-ScrollResetOnAdd $window $app ($dlServer.Url + '/file.mp4')
        $metrics['base_scrollResetOnAddRan'] = $resetAdd.Ran
        if ($resetAdd.Ran) {
            $metrics['base_addOffsetBefore'] = $resetAdd.OffsetBefore
            $metrics['base_addOffsetAfter'] = $resetAdd.OffsetAfter
            $metrics['base_addResetToTop'] = $resetAdd.ResetToTop
            $metrics['base_addRowAppeared'] = $resetAdd.RowAppeared
            $metrics['base_addTopBefore'] = $resetAdd.TopBefore
            $metrics['base_addTopAfter'] = $resetAdd.TopAfter
            $metrics['base_addRowsBefore'] = $resetAdd.RowsBefore
            $metrics['base_addRowsAfter'] = $resetAdd.RowsAfter
            $metrics['base_addJobsBefore'] = $resetAdd.JobsBefore
            $metrics['base_addJobsAfter'] = $resetAdd.JobsAfter
            Log ('scroll offset on add: rows on screen ' + $resetAdd.RowsBefore + ' -> ' + $resetAdd.RowsAfter + ', queue jobs ' + $resetAdd.JobsBefore + ' -> ' + $resetAdd.JobsAfter + ', offset ' + $resetAdd.OffsetBefore + '% -> ' + $resetAdd.OffsetAfter + '% (reset to top: ' + $resetAdd.ResetToTop + '), top row ' + "'" + $resetAdd.TopBefore + "' -> '" + $resetAdd.TopAfter + "'")
            [void](Save-Frame $window (Join-Path $shotDir 'perf-06-after-add.png'))
        } else {
            $metrics['base_scrollResetOnAddWhy'] = $resetAdd.Why
            Log ('scroll offset on add: not measured - ' + $resetAdd.Why)
        }
    }

    Set-Phase $sampler 'picker'
    $pk = Measure-PickerAndRow $window $app $PageUrl
    $metrics['base_pickerRan'] = $pk.Ran
    $metrics['base_pickerWhy'] = $pk.Why
    if ($pk.Ran) {
        $metrics['base_pickerVisibleMs'] = $pk.VisibleMs
        $metrics['base_pickerPaintOnlyMs'] = $pk.PickerPaintOnlyMs
        $metrics['base_rowAppearedMs'] = $pk.RowAppearedMs
        $metrics['base_rowMovingMs'] = $pk.RowMovingMs
        $metrics['base_pickerQuality'] = $pk.QualityName
        Log ("picker: visible at " + $pk.VisibleMs + " ms, painted at " + $pk.PaintedMs + " ms (" + $pk.PickerPaintOnlyMs + " ms of paint); pressed '" + $pk.QualityName + "'; row appeared at " + $pk.RowAppearedMs + " ms, bar moving at " + $pk.RowMovingMs + " ms")
        [void](Save-Frame $window (Join-Path $shotDir 'perf-07-picker.png'))
    } else {
        Log ('picker: not measured - ' + $pk.Why)
    }

    # The app's own frame counter, at the design width, with the first app out of the way: a second launch while a
    # window is open is redirected to that window instead of starting.
    Stop-Hard $app; $app = $null
    Set-Phase $sampler 'scroll-frames'
    $spExe = $exe
    if ($ScrollPerfPublishDir -ne '') { $spExe = Join-Path (Resolve-Path $ScrollPerfPublishDir).Path 'Downseed.exe' }
    $sp = Measure-ScrollPerf $spExe (Join-Path $OutDir 'scroll')
    $metrics['base_scrollPerfRan'] = $sp.Ran
    if ($sp.Ran) {
        $metrics['base_scrollPerfPage'] = $sp.Page
        $metrics['base_scrollPerfRows'] = $sp.Rows
        $metrics['base_scrollPerfFrames'] = $sp.Frames
        $metrics['base_scrollPerfOverMs'] = $sp.OverMs
        $metrics['base_scrollPerfAvgFrameMs'] = $sp.AvgFrameMs
        $metrics['base_scrollPerfFps'] = $sp.Fps
        $metrics['base_scrollPerfMedianMs'] = $sp.MedianMs
        $metrics['base_scrollPerfP95Ms'] = $sp.P95Ms
        $metrics['base_scrollPerfWorstMs'] = $sp.WorstMs
        $metrics['base_scrollPerfFramesOver16Ms'] = $sp.Over16
        $metrics['base_scrollPerfFramesOver33Ms'] = $sp.Over33
        $metrics['base_scrollPerfCpuSeconds'] = $sp.CpuSeconds
        $metrics['base_scrollPerfWallSeconds'] = $sp.WallSeconds
        Log ("scroll frames, the app's own counter at " + $sp.Page + " with " + $sp.Rows + " rows: " + $sp.Frames + " frames in " + $sp.OverMs + " ms, avg " + $sp.AvgFrameMs + " ms (" + $sp.Fps + " fps), median " + $sp.MedianMs + " ms p95 " + $sp.P95Ms + " ms worst " + $sp.WorstMs + " ms, over 16.7 ms: " + $sp.Over16 + ", over 33 ms: " + $sp.Over33 + "; the whole run cost " + $sp.CpuSeconds + " s of CPU over " + $sp.WallSeconds + " s")
    } else {
        $metrics['base_scrollPerfWhy'] = $sp.Why
        Log ('scroll frames: not measured - ' + $sp.Why)
    }

    # The whole pass's memory, once a second, and its peak with the phase it happened in: the 1.9 GB figure nobody
    # could reproduce is either in this series or it is not, and the series says which.
    $series = Stop-MemorySampler $sampler
    $metrics['base_memSeriesRan'] = ($null -ne $series)
    if ($null -ne $series) {
        $metrics['base_memSeriesSamples'] = $series.Count
        $metrics['base_memSeriesPeakWorkingSetMB'] = [double]$series.Peak.downseedWsMB
        $metrics['base_memSeriesPeakPhase'] = $series.Peak.phase
        $metrics['base_memSeriesPeakAt'] = $series.Peak.at
        foreach ($key in @('idle', 'scroll', 'keyboard', 'download', 'picker')) {
            if ($series.ByPhase.ContainsKey($key)) { $metrics['base_memSeriesPeak_' + $key + 'MB'] = [double]$series.ByPhase[$key].downseedWsMB }
        }
        Log ('memory series: ' + $series.Count + ' samples once a second; peak ' + $series.Peak.downseedWsMB + ' MB working set in phase ' + $series.Peak.phase + ' at ' + $series.Peak.at + $(if ([double]$series.Peak.downseedWsMB -ge 1200) { ' - THIS IS THE 1.9 GB CASE' } else { ' (never near 1.8 GB)' }))
        $perPhase = @()
        foreach ($key in ($series.ByPhase.Keys | Sort-Object)) { $perPhase += ($key + ' ' + $series.ByPhase[$key].downseedWsMB + ' MB') }
        Log ('memory peak per phase: ' + ($perPhase -join '; '))
    } else {
        Log 'memory series: not measured - the sampler wrote no samples'
    }

    # The app's own log, beside the numbers.
    if (Test-Path $appLog) { Copy-Item $appLog (Join-Path $LogDir 'perf-baseline.app.log') -Force }
    Stop-Hard $dlServer
    $dlServer = $null

    $report = [pscustomobject]@{
        Name = 'perf-baseline'
        Status = if ($metrics['base_launchFirstFrameMs'] -gt 0 -and $metrics['base_scrollDistinctFrames'] -gt 0) { 'pass' } else { 'fail' }
        Detail = ('launch first frame ' + $metrics['base_launchFirstFrameMs'] + ' ms; ' + $Rows + ' rows scrolled in ' + $metrics['base_scrollWallSeconds'] + ' s with ' + $metrics['base_scrollDistinctFrames'] + ' distinct frames and p95 latency ' + $metrics['base_scrollLatencyP95Ms'] + ' ms; cpu ' + $metrics['base_scrollCpuSeconds'] + ' s scrolling and ' + $(if ($dl.Ran) { $metrics['base_downloadCpuSeconds'] } else { 'not measured' }) + ' s downloading')
        Metrics = $metrics
        LogFile = (Join-Path $LogDir 'perf-baseline.log')
    }
} catch {
    Log ('the baseline threw: ' + $_)
    $report = [pscustomobject]@{
        Name = 'perf-baseline'
        Status = 'fail'
        Detail = ('the baseline threw: ' + $_)
        Metrics = $metrics
        LogFile = (Join-Path $LogDir 'perf-baseline.log')
    }
} finally {
    Stop-Hard $app
    # A sampler left running would outlive the step and keep writing into the artifact.
    try { if ($null -ne $sampler) { [void](Stop-MemorySampler $sampler) } } catch { }
    try { [void](Set-DisplayMode ([int]($originalMode[0])) ([int]($originalMode[1]))) } catch { }
    Stop-Hard $seeder
    Stop-Hard $server
    if ($null -ne $dlServer) { Stop-Hard $dlServer }
    Set-Content -Path (Join-Path $LogDir 'perf-baseline.log') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; scenarios = @($report) }
    $doc | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'perf-baseline.json') -Encoding UTF8
    $summary = @()
    $summary += 'PERF BASELINE, ' + $env:COMPUTERNAME + ' at ' + (Get-Date -Format 'o')
    $summary += ''
    foreach ($k in ($metrics.Keys | Sort-Object)) { $summary += ($k + ' = ' + $metrics[$k]) }
    Set-Content -Path (Join-Path $OutDir 'perf-summary.txt') -Value $summary -Encoding UTF8
    Get-Content (Join-Path $OutDir 'perf-baseline.json') -Raw | Write-Host
    # The step's exit code follows the report, not the last native command: taskkill exits non-zero for a process
    # that is already gone, and that turned a run whose numbers were all taken into a red step.
    if ($report.Status -eq 'pass') { exit 0 } else { exit 1 }
}
