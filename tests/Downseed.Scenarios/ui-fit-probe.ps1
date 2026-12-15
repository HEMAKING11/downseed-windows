# Two numbers the shell asked for: the highest display mode the runner's screen actually accepts, and the
# narrowest window the app's layout survives without cutting anything off.
#
# Clipping is measured, not eyeballed: every element the automation tree exposes is compared with the window's
# own rectangle, and a layout counts as cut when an element reaches past that edge. A frame is saved at each
# width so the claim can be checked by eye too.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [string]$OutDir = 'scenario-out',
    [int[]]$Widths = @(1440, 1366, 1280, 1200, 1100, 1044, 1024, 960, 900, 840),
    [int]$Height = 768
)

$ErrorActionPreference = 'Continue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

Add-Type -Namespace Native -Name Fit -MemberDefinition @'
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
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
'@

$result = [ordered]@{ machine = $env:COMPUTERNAME; startedAt = (Get-Date).ToString('o'); modes = @(); widths = @(); smallestWidthWithoutClipping = '' }

function Get-CurrentMode {
    $dm = New-Object Native.Fit+DEVMODE
    $dm.dmSize = [System.Runtime.InteropServices.Marshal]::SizeOf($dm)
    if ([Native.Fit]::EnumDisplaySettings($null, -1, [ref]$dm)) { return "$($dm.dmPelsWidth)x$($dm.dmPelsHeight)" }
    return 'unknown'
}

# 1) the modes: try the usual candidates and report what the screen actually took, not what was asked for.
foreach ($mode in @(@(1920, 1080), @(1600, 900), @(1366, 768), @(1280, 720))) {
    $dm = New-Object Native.Fit+DEVMODE
    $dm.dmSize = [System.Runtime.InteropServices.Marshal]::SizeOf($dm)
    [void][Native.Fit]::EnumDisplaySettings($null, -1, [ref]$dm)
    $dm.dmPelsWidth = $mode[0]
    $dm.dmPelsHeight = $mode[1]
    $dm.dmFields = 0x80000 -bor 0x100000   # DM_PELSWIDTH | DM_PELSHEIGHT
    $code = [Native.Fit]::ChangeDisplaySettings([ref]$dm, 1)   # CDS_UPDATEREGISTRY
    Start-Sleep -Milliseconds 900
    $now = Get-CurrentMode
    $result.modes += @{ requested = "$($mode[0])x$($mode[1])"; code = $code; actual = $now }
    Write-Host ("mode: asked $($mode[0])x$($mode[1]), code $code, screen now $now")
    if ($code -eq 0) { break }
}

# 2) the window widths: find where the layout starts cutting itself off.
function Get-Window([int]$processId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 120; $i++) {
        $w = $AE::RootElement.FindFirst($TS::Children, $condition)
        if ($null -ne $w) { return $w }
        Start-Sleep -Milliseconds 500
    }
    return $null
}
function Measure-Clipping($window) {
    $wr = $window.Current.BoundingRectangle
    $cut = 0
    $examples = @()
    foreach ($e in $window.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            if ($e.Current.IsOffscreen) { continue }
            $r = $e.Current.BoundingRectangle
            if ($r.Width -le 0 -or $r.Height -le 0) { continue }
            if (($r.Right -gt ($wr.Right + 2)) -or ($r.Left -lt ($wr.Left - 2))) {
                $cut++
                if ($examples.Count -lt 3) {
                    $n = ''
                    try { $n = $e.Current.Name } catch { }
                    $t = ''
                    try { $t = $e.Current.ControlType.ProgrammaticName } catch { }
                    $examples += ($t + ' "' + $n + '"')
                }
            }
        } catch { }
    }
    return [pscustomobject]@{ Cut = $cut; Examples = $examples }
}

$app = $null
try {
    if (Test-Path $exe) {
        $app = Start-Process -FilePath $exe -PassThru
        $window = Get-Window $app.Id
        if ($null -ne $window) {
            Start-Sleep -Seconds 4
            foreach ($w in $Widths) {
                try {
                    $hwnd = $app.MainWindowHandle
                    [void][Native.Fit]::ShowWindow($hwnd, 9)
                    [void][Native.Fit]::SetForegroundWindow($hwnd)
                    [void][Native.Fit]::SetWindowPos($hwnd, [IntPtr]::Zero, 0, 0, $w, $Height, 0x0040)
                    Start-Sleep -Milliseconds 900
                } catch { }
                $wr = $window.Current.BoundingRectangle
                $m = Measure-Clipping $window
                $entry = @{ requestedWidth = $w; actualWidth = [int]$wr.Width; actualHeight = [int]$wr.Height; cutElements = $m.Cut; examples = ($m.Examples -join ' ; ') }
                $result.widths += $entry
                Write-Host ("width: asked $w, window $([int]$wr.Width)x$([int]$wr.Height), elements past the edge: $($m.Cut) $(if ($m.Examples.Count) { '(' + ($m.Examples -join ' ; ') + ')' })")
                try {
                    $bmp = New-Object System.Drawing.Bitmap ([int]$wr.Width), ([int]$wr.Height)
                    $g = [System.Drawing.Graphics]::FromImage($bmp)
                    $g.CopyFromScreen([int]$wr.X, [int]$wr.Y, 0, 0, $bmp.Size)
                    $bmp.Save((Join-Path $OutDir ("fit-width-$w.png")), [System.Drawing.Imaging.ImageFormat]::Png)
                    $g.Dispose(); $bmp.Dispose()
                } catch { }
            }
            $clean = @($result.widths | Where-Object { $_.cutElements -eq 0 } | Sort-Object requestedWidth)
            if ($clean.Count -gt 0) { $result.smallestWidthWithoutClipping = [string]$clean[0].requestedWidth }
        }
    }
} finally {
    if ($null -ne $app) { try { & taskkill.exe /PID $app.Id /T /F 2>&1 | Out-Null } catch { } }
    $result | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'ui-fit.json') -Encoding UTF8
}
exit 0
