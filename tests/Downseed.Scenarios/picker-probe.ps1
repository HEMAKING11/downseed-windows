# Paste a link, press scan, and record what the app does with two pages nobody can change under it.
#
# The picker could not be measured against the live site: the same address answered 500 once and came back as a
# series of eight episodes twenty minutes later, so a timing taken there is a reading of the site's mood. These are
# two pages saved from the site itself and served from a loopback address by the test server, so the only thing that
# varies between runs is the app:
#
#   film    the clayface film page: it must be read as a film, and the quality sheet must come
#   series  an episode page: it is a series, and what the app does while it walks the episodes is the measurement -
#           how many pages it asks for, how long it takes, and whether the person is told anything while it works
#
# Nothing here touches app code.
param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out',
    [string]$PagesDir = 'tests\Downseed.Site.Tests\Fixtures',
    [int]$WaitSeconds = 90
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$shotDir = Join-Path $OutDir 'shots'
New-Item -ItemType Directory -Force -Path $shotDir | Out-Null

$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appRoot = Join-Path $env:LOCALAPPDATA 'Downseed'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'
$appLog = Join-Path $OutDir 'downseed-shot.log'
$env:DOWNSEED_DIAG = $OutDir
$lines = New-Object System.Collections.ArrayList
$results = New-Object System.Collections.ArrayList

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

function Start-TestServer([string]$dir, [string]$pages) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    Remove-Item ($portFile + '.requests.txt') -Force -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList @('--serve', $portFile, $shaFile, 'Segmented', '1', '200000', '0', $pages) -PassThru -WindowStyle Hidden
    if (-not (Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300)) { throw 'the test server did not start' }
    return [pscustomobject]@{ Process = $proc; Url = 'http://127.0.0.1:' + (Get-Content $portFile -Raw).Trim(); Requests = ($portFile + '.requests.txt') }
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
    # The sheet is recognised by its title or by a quality it offers. A quality is a resolution or a size and nothing
    # else: the navigation tab «التحميلات» matched the word for download and reported a sheet at 207 ms that was not
    # one.
    $title = Find-ByName $window 'اختار الجودة' $CT::Text
    if ($null -eq $title) { $title = Find-ByName $window 'Choose the quality' $CT::Text }
    $quality = $null
    foreach ($type in @($CT::Button, $CT::ListItem)) {
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
        foreach ($b in $window.FindAll($TS::Descendants, $cond)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                if ($b.Current.Name -match 'التحميلات|Downloads') { continue }
                if ($b.Current.Name -match '\d{3,4}p|ميجا|جيجا|\d+(\.\d+)?\s*(MB|GB)') { $quality = $b; break }
            } catch { }
        }
        if ($null -ne $quality) { break }
    }
    # The app's own way of saying the page could not be read: a dialog with a retry. It is not a sheet and it is not
    # silence, so it gets its own answer.
    $errorSeen = $false
    foreach ($word in (Get-VisibleWords $window)) {
        if ($word -match 'معرفتش أقرأ الصفحة|مشكلة') { $errorSeen = $true; break }
    }
    return [pscustomobject]@{
        TitleSeen = ($null -ne $title)
        QualitySeen = ($null -ne $quality)
        QualityName = $(if ($null -ne $quality) { $quality.Current.Name } else { '' })
        ErrorSeen = $errorSeen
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
    $facts = [ordered]@{ PageRequests = 0; Series = ''; Quality = ''; Scan = ''; Press = '' }
    if (-not (Test-Path $logPath)) { return [pscustomobject]$facts }
    try {
        $text = Get-Content $logPath -Raw
        $facts.PageRequests = ([regex]::Matches($text, 'wire req=page')).Count
        foreach ($pair in @(@('series', 'series: [^\r\n]*'), @('quality', 'quality: [^\r\n]*'), @('scan', 'scan failed[^\r\n]*'), @('press', 'press: [^\r\n]*'))) {
            $m = [regex]::Matches($text, $pair[1])
            if ($m.Count -gt 0) { $facts[$pair[0]] = $m[$m.Count - 1].Value }
        }
    } catch { }
    return [pscustomobject]$facts
}

function Invoke-PickerCase($case, $server) {
    # One page, one launch: the app is started clean for each case so the second case cannot inherit the first one's
    # in-flight work.
    $pageUrl = $server.Url + '/page/' + $case.File
    Reset-AppState
    $app = Start-Process -FilePath $exe -PassThru
    try {
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { throw 'UI Automation could not attach to the app window' }
        Start-Sleep -Seconds 3
        $box = Find-LinkBox $window
        if ($null -eq $box) { throw 'the link box was not found, on any page' }
        if (-not (Set-Text $box $pageUrl)) { throw 'the link box refused the value' }
        Start-Sleep -Milliseconds 400
        $press = $null
        foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
            $press = Find-ByName $window $label $CT::Button
            if ($null -ne $press) { break }
        }
        if ($null -eq $press) { throw 'no scan button was found' }
        Log ($case.Name + ': page ' + $pageUrl + ', pressed ' + $press.Current.Name)

        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        [void](Invoke-Element $press)
        $sheetAt = -1
        $errorAt = -1
        $nextShot = 5
        while ($clock.Elapsed.TotalSeconds -lt $WaitSeconds) {
            $state = Get-SheetState $window
            $elapsed = [math]::Round($clock.Elapsed.TotalSeconds, 1)
            if ($state.TitleSeen -or $state.QualitySeen) { $sheetAt = [math]::Round($clock.Elapsed.TotalMilliseconds, 0); break }
            if ($errorAt -lt 0 -and $state.ErrorSeen) { $errorAt = [math]::Round($clock.Elapsed.TotalMilliseconds, 0) }
            if ($elapsed -ge $nextShot) {
                $facts = Get-LogFacts $appLog
                $words = @(Get-VisibleWords $window)
                $say = (($words | Where-Object { $_ -match 'جودة|جودات|ميجا|جيجا|MB|GB|\d{3,4}p|مشكلة|جرّب|استنى|انتظر' } | Select-Object -First 5) -join ' | ')
                Log ($case.Name + ' at ' + $elapsed + ' s: no sheet; ' + $facts.PageRequests + ' page requests; app says "' + $facts.Series + '"; on screen: ' + $say)
                [void](Save-Frame $window (Join-Path $shotDir ('picker-' + $case.Name + '-' + ('{0:000}' -f [int]$elapsed) + 's.png')))
                $nextShot = $elapsed + 5
            }
            Start-Sleep -Milliseconds 100
        }
        $clock.Stop()
        $final = Get-LogFacts $appLog
        $state = Get-SheetState $window
        if ($sheetAt -ge 0) {
            [void](Save-Frame $window (Join-Path $shotDir ('picker-' + $case.Name + '-sheet.png')))
            Log ($case.Name + ': the sheet came at ' + $sheetAt + ' ms and offers "' + $state.QualityName + '"; ' + $final.PageRequests + ' page requests; app says "' + $final.Series + '"')
        } else {
            [void](Save-Frame $window (Join-Path $shotDir ('picker-' + $case.Name + '-never.png')))
            Log ($case.Name + ': no sheet in ' + $WaitSeconds + ' s; ' + $final.PageRequests + ' page requests; app says "' + $final.Series + '"; last scan line: "' + $final.Scan + '"; error dialog ' + $(if ($errorAt -ge 0) { 'shown at ' + $errorAt + ' ms' } else { 'never shown' }))
        }
        [void]$results.Add([pscustomobject]@{
            Case = $case.Name; Page = $case.File; Url = $pageUrl
            SheetAtMs = $sheetAt; ErrorDialogAtMs = $errorAt
            PageRequests = $final.PageRequests; SeriesLine = $final.Series
            Quality = $state.QualityName; LastScan = $final.Scan
        })
        try { Copy-Item $appLog (Join-Path $OutDir ('picker-' + $case.Name + '.log')) -Force } catch { }
    } finally {
        Stop-Hard $app
    }
}

# ---- the run ----------------------------------------------------------------------------------

$server = $null
try {
    $pagesFull = (Resolve-Path $PagesDir).Path
    Log ('saved pages: ' + $pagesFull)
    $server = Start-TestServer $OutDir $pagesFull
    Log ('test server: ' + $server.Url)
    foreach ($case in @(
            @{ Name = 'film'; File = 'clayface.film-download.html' },
            @{ Name = 'series'; File = '6shohour-s-ep1.page.html' }
        )) {
        try { Invoke-PickerCase $case $server } catch { Log ($case.Name + ' threw: ' + $_) }
    }
} catch {
    Log ('the picker probe threw: ' + $_)
} finally {
    Stop-Hard $server
    Set-Content -Path (Join-Path $OutDir 'picker-probe.txt') -Value $lines -Encoding UTF8
    $doc = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; results = @($results) }
    $doc | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir 'picker-probe.json') -Encoding UTF8
    Get-Content (Join-Path $OutDir 'picker-probe.json') -Raw | Write-Host
    exit 0
}
