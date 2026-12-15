# Paste a link, press scan, and photograph whatever is on screen when the quality sheet does not come.
#
# The perf pass reports the picker as "no quality sheet appeared within 60 s" and that is all it says. On this head
# the app's own log explains it: the same film page that used to resolve with no episodes resolved as a series of
# eight, and the app walked them - 68 page requests in a minute - without ever showing a sheet. Whether that is the
# app or the site is the question this probe answers, by doing the one thing and nothing else: it pastes the page,
# presses scan, and then records every five seconds what is on screen, what the app is saying, and when the sheet
# finally appears if it does at all.
#
# Nothing here touches app code.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [string]$OutDir = 'scenario-out',
    [string]$PageUrl = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [int]$WaitSeconds = 180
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

function Log([string]$line) {
    $stamp = (Get-Date -Format 'HH:mm:ss.fff')
    Write-Host ('PICKER ' + $stamp + ' ' + $line)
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

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PickerWindow {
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
    try {
        $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        return $true
    } catch { return $false }
}

function Set-Text($element, [string]$value) {
    try { $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value); return $true } catch { return $false }
}

function Get-VisibleWords($window) {
    $words = New-Object System.Collections.ArrayList
    foreach ($type in @($CT::Text, $CT::Button, $CT::ListItem)) {
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
        foreach ($element in $window.FindAll($TS::Descendants, $condition)) {
            try { if (-not $element.Current.IsOffscreen -and $element.Current.Name.Length -gt 1) { [void]$words.Add($element.Current.Name) } } catch { }
        }
    }
    return $words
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

function Get-SheetState($window) {
    # The sheet is recognised by its title or by a quality it offers, so a renamed title does not read as a sheet
    # that never came. What it says is recorded either way.
    $title = Find-ByName $window 'اختار الجودة' $CT::Text
    if ($null -eq $title) { $title = Find-ByName $window 'Choose the quality' $CT::Text }
    $quality = $null
    foreach ($type in @($CT::Button, $CT::ListItem)) {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
        foreach ($b in $window.FindAll($TS::Descendants, $cond)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                # Not the word «تحميل» on its own: the nav button «التحميلات» matched it and reported a sheet at
                # 207 ms that was the downloads tab. A quality is a resolution or a size, and nothing else.
                if ($b.Current.Name -match 'التحميلات|Downloads') { continue }
                if ($b.Current.Name -match '\d{3,4}p|ميجا|جيجا|\d+(\.\d+)?\s*(MB|GB)') { $quality = $b; break }
            } catch { }
        }
        if ($null -ne $quality) { break }
    }
    return [pscustomobject]@{
        TitleSeen = ($null -ne $title)
        QualitySeen = ($null -ne $quality)
        QualityName = $(if ($null -ne $quality) { $quality.Current.Name } else { '' })
    }
}

function Save-Frame($window, [string]$path) {
    try {
        $r = $window.Current.BoundingRectangle
        if ($r.Width -le 8 -or $r.Height -le 8) { return $false }
        $bmp = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        $ok = [PickerWindow]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $hdc, [PickerWindow]::RenderFullContent)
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

function Get-LogFacts([string]$logPath) {
    $facts = [ordered]@{ PageRequests = 0; Series = ''; Quality = ''; Sheet = ''; Press = '' }
    if (-not (Test-Path $logPath)) { return [pscustomobject]$facts }
    try {
        $text = Get-Content $logPath -Raw
        $facts.PageRequests = ([regex]::Matches($text, 'wire req=page')).Count
        $m = [regex]::Matches($text, 'series: [^\r\n]*')
        if ($m.Count -gt 0) { $facts.Series = $m[$m.Count - 1].Value }
        $m = [regex]::Matches($text, 'quality: [^\r\n]*')
        if ($m.Count -gt 0) { $facts.Quality = $m[$m.Count - 1].Value }
        $m = [regex]::Matches($text, 'sheet[^\r\n]*')
        if ($m.Count -gt 0) { $facts.Sheet = $m[$m.Count - 1].Value }
        $m = [regex]::Matches($text, 'press: [^\r\n]*')
        if ($m.Count -gt 0) { $facts.Press = $m[$m.Count - 1].Value }
    } catch { }
    return [pscustomobject]$facts
}

# ---- the run ----------------------------------------------------------------------------------

$app = $null
$timeline = New-Object System.Collections.ArrayList
try {
    Log ('app: ' + $exe)
    Log ('page: ' + $PageUrl)
    Reset-AppState
    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
    Start-Sleep -Seconds 3

    $box = Find-LinkBox $window
    if ($null -eq $box) { throw 'the link box was not found, on any page' }
    if (-not (Set-Text $box $PageUrl)) { throw 'the link box refused the value' }
    Start-Sleep -Milliseconds 400
    $press = $null
    foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $press = Find-ByName $window $label $CT::Button
        if ($null -ne $press) { break }
    }
    if ($null -eq $press) { throw 'no scan button was found' }
    Log ('pressed: ' + $press.Current.Name)

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    [void](Invoke-Element $press)
    $appearedAt = -1
    $nextShot = 5
    while ($clock.Elapsed.TotalSeconds -lt $WaitSeconds) {
        $sheet = Get-SheetState $window
        if ($sheet.TitleSeen -or $sheet.QualitySeen) { $appearedAt = [math]::Round($clock.Elapsed.TotalMilliseconds, 0); break }
        $elapsed = [math]::Round($clock.Elapsed.TotalSeconds, 1)
        if ($elapsed -ge $nextShot) {
            # A frame every five seconds: the sixty-second one is the one that matters, because that is where the
            # perf pass gave up and there was nothing to look at.
            $facts = Get-LogFacts $appLog
            $words = @(Get-VisibleWords $window)
            $say = (($words | Where-Object { $_ -match 'جودة|جودات|ميجا|جيجا|MB|GB|\d{3,4}p|خطأ|فشل|استنى|انتظر' } | Select-Object -First 5) -join ' | ')
            [void]$timeline.Add([pscustomobject]@{ At = $elapsed; PageRequests = $facts.PageRequests; Series = $facts.Series; Say = $say })
            Log ('at ' + $elapsed + ' s: no sheet yet; ' + $facts.PageRequests + ' page requests so far; the app says "' + $facts.Series + '"; on screen: ' + $say)
            [void](Save-Frame $window (Join-Path $shotDir ('picker-' + ('{0:000}' -f [int]$elapsed) + 's.png')))
            $nextShot = $elapsed + 5
        }
        Start-Sleep -Milliseconds 100
    }
    $clock.Stop()
    $final = Get-LogFacts $appLog
    if ($appearedAt -ge 0) {
        $sheet = Get-SheetState $window
        [void](Save-Frame $window (Join-Path $shotDir 'picker-sheet.png'))
        Log ('the sheet came at ' + $appearedAt + ' ms; it offers "' + $sheet.QualityName + '"; by then ' + $final.PageRequests + ' page requests had been made; the app says "' + $final.Series + '"')
    } else {
        [void](Save-Frame $window (Join-Path $shotDir 'picker-never.png'))
        Log ('no sheet in ' + $WaitSeconds + ' s; ' + $final.PageRequests + ' page requests; the app says "' + $final.Series + '"; last press line: "' + $final.Press + '"; last quality line: "' + $final.Quality + '"')
    }
} catch {
    Log ('the picker probe threw: ' + $_)
} finally {
    Stop-Hard $app
    try { Copy-Item $appLog (Join-Path $OutDir 'picker-app.log') -Force } catch { }
    Set-Content -Path (Join-Path $OutDir 'picker-probe.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; page = $PageUrl; timeline = @($timeline) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'picker-probe.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'picker-probe.json') -Raw | Write-Host
    exit 0
}
