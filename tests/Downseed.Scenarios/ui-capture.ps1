# Recording the app's own window on the runner: size it, set the backdrop, turn animations on or off, and take
# frames at a fixed rate with the mouse cursor drawn into each one (a screen grab does not include the cursor).
#
# This is the camera, not the script. The shot script (what happens at 0:00, 0:04, ...) is passed in as a block
# of steps with their times, so the same camera records the moving version and the reduced-motion version.

param(
    [string]$PublishDir = 'publish',
    [string]$OutDir = 'scenario-out',
    [string]$FramesDir = '',
    [int]$Seconds = 25,
    [int]$Fps = 20,
    [int]$Width = 1366,
    [int]$Height = 768,
    [string]$Wallpaper = 'colour',      # colour | white | none
    [string]$Animations = 'on'          # on | off
)

$ErrorActionPreference = 'Stop'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
if ($FramesDir -eq '') { $FramesDir = Join-Path $OutDir 'frames' }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path $FramesDir | Out-Null

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

Add-Type -Namespace Native -Name Ui -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
[DllImport("user32.dll")] public static extern bool GetCursorPos(out System.Drawing.Point p);
[DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, System.IntPtr pvParam, uint winIni);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
'@

$SPI_SETDESKWALLPAPER = 0x0014
$SPI_SETCLIENTAREAANIMATION = 0x1042
$SPI_GETCLIENTAREAANIMATION = 0x1042

function Set-DesktopWallpaper([string]$path) {
    # A solid colour, not a black desktop: Mica and the glass have nothing to sample on black.
    if ($path -eq '') { return $false }
    try {
        [void][Native.Ui]::SystemParametersInfo($SPI_SETDESKWALLPAPER, 0, [System.Runtime.InteropServices.Marshal]::StringToHGlobalUni($path), 3)
        Start-Sleep -Milliseconds 800
        return $true
    } catch { return $false }
}

function New-WallpaperImage([string]$path, [string]$kind) {
    $bmp = New-Object System.Drawing.Bitmap 1920, 1080
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    if ($kind -eq 'white') {
        $g.Clear([System.Drawing.Color]::White)
    } else {
        # A soft two-tone wash with a few shapes, so a translucent surface has something to show through.
        $rect = New-Object System.Drawing.Rectangle 0, 0, 1920, 1080
        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 32, 78, 121)), ([System.Drawing.Color]::FromArgb(255, 178, 122, 62)), 35.0
        $g.FillRectangle($brush, $rect)
        $brush2 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(90, 240, 240, 255))
        $g.FillEllipse($brush2, 240, 120, 620, 620)
        $brush3 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(80, 255, 220, 180))
        $g.FillEllipse($brush3, 1180, 520, 520, 520)
        $brush.Dispose(); $brush2.Dispose(); $brush3.Dispose()
    }
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return $path
}

function Set-Animations([string]$mode) {
    # The Windows "show animations" switch, which is what a reduced-motion recording is: the same app, its
    # animations gone because the system says so.
    $on = ($mode -ne 'off')
    $ptr = [System.Runtime.InteropServices.Marshal]::AllocHGlobal(4)
    try {
        [System.Runtime.InteropServices.Marshal]::WriteInt32($ptr, $(if ($on) { 1 } else { 0 }))
        [void][Native.Ui]::SystemParametersInfo($SPI_SETCLIENTAREAANIMATION, 0, $ptr, 3)
    } finally {
        [System.Runtime.InteropServices.Marshal]::FreeHGlobal($ptr)
    }
    Start-Sleep -Milliseconds 400
    return $on
}

function Get-Window([int]$processId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 120; $i++) {
        $w = $AE::RootElement.FindFirst($TS::Children, $condition)
        if ($null -ne $w) { return $w }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Set-WindowSize($proc, [int]$w, [int]$h) {
    try {
        $hwnd = $proc.MainWindowHandle
        [void][Native.Ui]::ShowWindow($hwnd, 9)          # SW_RESTORE
        [void][Native.Ui]::SetForegroundWindow($hwnd)
        [void][Native.Ui]::SetWindowPos($hwnd, [IntPtr]::Zero, 0, 0, $w, $h, 0x0040)   # SWP_SHOWWINDOW
        Start-Sleep -Milliseconds 700
        return $true
    } catch { return $false }
}

function Draw-Cursor($graphics, [System.Drawing.Point]$p, [System.Drawing.Point]$origin) {
    # The grab does not include the pointer, and the script asks for it visible, so it is drawn where it is.
    $x = $p.X - $origin.X
    $y = $p.Y - $origin.Y
    $pts = @(
        (New-Object System.Drawing.Point $x, $y),
        (New-Object System.Drawing.Point ($x + 12), ($y + 12)),
        (New-Object System.Drawing.Point ($x + 5), ($y + 12)),
        (New-Object System.Drawing.Point ($x + 8), ($y + 19)),
        (New-Object System.Drawing.Point ($x + 5), ($y + 20)),
        (New-Object System.Drawing.Point ($x + 2), ($y + 13)),
        (New-Object System.Drawing.Point $x, ($y + 18))
    )
    $shadow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(120, 0, 0, 0))
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $black = New-Object System.Drawing.Pen ([System.Drawing.Color]::Black), 1
    $shifted = $pts | ForEach-Object { New-Object System.Drawing.Point ($_.X + 1), ($_.Y + 1) }
    $graphics.FillPolygon($shadow, [System.Drawing.Point[]]$shifted)
    $graphics.FillPolygon($white, [System.Drawing.Point[]]$pts)
    $graphics.DrawPolygon($black, [System.Drawing.Point[]]$pts)
    $shadow.Dispose(); $white.Dispose(); $black.Dispose()
}

function Capture-Frames($window, [string]$folder, [int]$seconds, [int]$fps) {
    # Frames are JPEG at the window's own size; the count and the real rate are reported, because a screenshot
    # loop cannot honestly promise 60 fps and the video should say what it really is.
    $rect = $window.Current.BoundingRectangle
    $w = [int]$rect.Width; $h = [int]$rect.Height
    if ($w -le 0 -or $h -le 0) { return [pscustomobject]@{ Frames = 0; Fps = 0; Width = 0; Height = 0 } }
    $bitmap = New-Object System.Drawing.Bitmap $w, $h
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $origin = New-Object System.Drawing.Point ([int]$rect.X), ([int]$rect.Y)
    $interval = [int](1000 / [Math]::Max(1, $fps))
    $deadline = (Get-Date).AddSeconds($seconds)
    $n = 0
    $started = Get-Date
    while ((Get-Date) -lt $deadline) {
        $tick = Get-Date
        try {
            $graphics.CopyFromScreen($origin.X, $origin.Y, 0, 0, $bitmap.Size)
            $p = New-Object System.Drawing.Point 0, 0
            if ([Native.Ui]::GetCursorPos([ref]$p)) { Draw-Cursor $graphics $p $origin }
            $n++
            $name = 'frame-{0:d4}.jpg' -f $n
            $enc = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
            $params = New-Object System.Drawing.Imaging.EncoderParameters 1
            $params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 82
            $bitmap.Save((Join-Path $folder $name), $enc, $params)
        } catch { }
        $spent = ((Get-Date) - $tick).TotalMilliseconds
        $wait = $interval - $spent
        if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]$wait) }
    }
    $elapsed = ((Get-Date) - $started).TotalSeconds
    $graphics.Dispose(); $bitmap.Dispose()
    return [pscustomobject]@{ Frames = $n; Fps = [math]::Round($n / [Math]::Max(0.001, $elapsed), 1); Width = $w; Height = $h }
}

# ---- the camera on its own: size, backdrop, animations, then record ---------------------------------
$info = [ordered]@{
    startedAt = (Get-Date).ToString('o')
    machine = $env:COMPUTERNAME
    seconds = $Seconds
    requestedFps = $Fps
    size = "$Width x $Height"
    wallpaper = $Wallpaper
    animations = $Animations
}

$wp = ''
if ($Wallpaper -ne 'none') {
    $wp = New-WallpaperImage (Join-Path $OutDir ('wallpaper-' + $Wallpaper + '.png')) $Wallpaper
    $info['wallpaperSet'] = Set-DesktopWallpaper $wp
}
$info['animationsOn'] = Set-Animations $Animations

$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$proc = $null
if (Test-Path $exe) {
    $proc = Start-Process -FilePath $exe -PassThru
    $window = Get-Window $proc.Id
    if ($null -ne $window) {
        $info['windowSized'] = Set-WindowSize $proc $Width $Height
        Start-Sleep -Seconds 3
    }
}

# The steps are supplied by the caller: each is a time in seconds and a block. The camera runs them while it
# records, so what lands in the frames is the app moving, not a sequence of stills.
$steps = $script:ShotSteps
if ($null -eq $steps) { $steps = @() }

$frames = [pscustomobject]@{ Frames = 0; Fps = 0; Width = 0; Height = 0 }
if ($null -ne $proc -and $null -ne $window) {
    $captureJob = Start-Job -ScriptBlock {
        param($w, $h, $folder, $seconds, $fps, $originX, $originY)
        Add-Type -AssemblyName System.Drawing
        Add-Type -Namespace Native -Name Cur -MemberDefinition '[DllImport("user32.dll")] public static extern bool GetCursorPos(out System.Drawing.Point p);'
        $bitmap = New-Object System.Drawing.Bitmap $w, $h
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $enc = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
        $interval = [int](1000 / [Math]::Max(1, $fps))
        $deadline = (Get-Date).AddSeconds($seconds)
        $n = 0
        $started = Get-Date
        while ((Get-Date) -lt $deadline) {
            $tick = Get-Date
            try {
                $graphics.CopyFromScreen($originX, $originY, 0, 0, $bitmap.Size)
                $n++
                $params = New-Object System.Drawing.Imaging.EncoderParameters 1
                $params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 82
                $bitmap.Save((Join-Path $folder ('frame-{0:d4}.jpg' -f $n)), $enc, $params)
            } catch { }
            $spent = ((Get-Date) - $tick).TotalMilliseconds
            $wait = $interval - $spent
            if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]$wait) }
        }
        $elapsed = ((Get-Date) - $started).TotalSeconds
        $graphics.Dispose(); $bitmap.Dispose()
        return [pscustomobject]@{ Frames = $n; Fps = [math]::Round($n / [Math]::Max(0.001, $elapsed), 1); Width = $w; Height = $h }
    } -ArgumentList ([int]$window.Current.BoundingRectangle.Width), ([int]$window.Current.BoundingRectangle.Height), $FramesDir, $Seconds, $Fps, ([int]$window.Current.BoundingRectangle.X), ([int]$window.Current.BoundingRectangle.Y)

    foreach ($step in $steps) {
        $due = (Get-Date).AddSeconds([double]$step.At)
        while ((Get-Date) -lt $due) { Start-Sleep -Milliseconds 50 }
        try { & $step.Do $window } catch { }
    }
    $frames = Receive-Job -Job $captureJob -Wait -AutoRemoveJob
}

$info['frames'] = $frames.Frames
$info['actualFps'] = $frames.Fps
$info['frameSize'] = "$($frames.Width) x $($frames.Height)"
$info | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $OutDir 'capture.json') -Encoding UTF8
Write-Host ('capture: ' + $frames.Frames + ' frames at ' + $frames.Fps + ' fps, ' + $frames.Width + 'x' + $frames.Height)
if ($null -ne $proc) { try { & taskkill.exe /PID $proc.Id /T /F 2>&1 | Out-Null } catch { } }
exit 0
