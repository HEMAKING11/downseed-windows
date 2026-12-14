# The app's own window, on a real download, photographed at each step: open, paste, qualities, downloading,
# paused, resumed, finished. One run, one target, seven frames and the numbers beside them.
#
# Nothing here asserts about the product. Each step records what the window showed and what the queue said, and a
# step that could not be found records the control names that were there instead, so the next run can be fixed
# rather than guessed at.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [string]$OutDir = 'scenario-out',
    [string]$Url = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [int]$MaxWaitSeconds = 900
)

$ErrorActionPreference = 'Stop'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appQueue = Join-Path $env:LOCALAPPDATA 'Downseed\queue.json'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

$result = @{ Name = 'live-ui-tour'; Status = 'fail'; Detail = ''; Metrics = [ordered]@{}; Frames = @() }

function Save-Frame($window, [string]$name) {
    try {
        $rect = $window.Current.BoundingRectangle
        $width = [int]$rect.Width; $height = [int]$rect.Height
        if ($width -le 0 -or $height -le 0) { return '' }
        $path = Join-Path $OutDir ($name + '.png')
        $bitmap = New-Object System.Drawing.Bitmap $width, $height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
        return $path
    } catch { return '' }
}

function Snap($window, [string]$name) {
    $p = Save-Frame $window $name
    if ($p) { $script:result.Frames += $p }
    return $p
}

function Get-AppWindow([int]$processId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 120; $i++) {
        $window = $AE::RootElement.FindFirst($TS::Children, $condition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 500
    }
    return $null
}
function Find-ByName($root, [string]$name, $controlType) {
    $byName = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    if ($null -eq $controlType) { return $root.FindFirst($TS::Descendants, $byName) }
    $byType = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    $both = New-Object System.Windows.Automation.AndCondition($byName, $byType)
    return $root.FindFirst($TS::Descendants, $both)
}
function Get-ByType($root, $controlType) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    return $root.FindAll($TS::Descendants, $condition)
}
function Get-ButtonNames($window) {
    $names = @()
    foreach ($b in (Get-ByType $window $CT::Button)) {
        try { if ($b.Current.Name) { $names += ($b.Current.Name + $(if ($b.Current.IsOffscreen) { ' (offscreen)' } else { '' })) } } catch { }
    }
    return $names
}
function Get-ButtonReport($window) {
    # Every button, with what a person using a screen reader or the keyboard would actually get: the accessible
    # name, whether the control carries any visible text at all, and its identity. A control that is an icon with
    # no name is a real defect, and this is the line that shows it rather than my search failing quietly.
    $out = @()
    foreach ($b in (Get-ByType $window $CT::Button)) {
        try {
            $name = $b.Current.Name
            if (-not $name) { $name = '(empty)' }
            $id = ''
            try { $id = $b.Current.AutomationId } catch { }
            $cls = ''
            try { $cls = $b.Current.ClassName } catch { }
            $help = ''
            try { $help = $b.Current.HelpText } catch { }
            $texts = @()
            foreach ($t in $b.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Text)))) {
                try { if ($t.Current.Name) { $texts += $t.Current.Name } } catch { }
            }
            $r = $b.Current.BoundingRectangle
            $out += ("name='" + $name + "' id='" + $id + "' class='" + $cls + "' help='" + $help + "' enabled=" + $b.Current.IsEnabled + " offscreen=" + $b.Current.IsOffscreen + " visibleText='" + $(if ($texts.Count -gt 0) { $texts -join '|' } else { '(none)' }) + "' rect=" + [int]$r.Width + "x" + [int]$r.Height + "@" + [int]$r.X + "," + [int]$r.Y)
        } catch { }
    }
    return $out
}
function Get-RowControls($window, $band) {
    # Every element in the row's band, whatever its type: the list a keyboard or screen-reader user actually has
    # to work with, not just the ones the automation tree calls Button.
    $out = @()
    $cond = [System.Windows.Automation.Condition]::TrueCondition
    foreach ($e in $window.FindAll($TS::Descendants, $cond)) {
        try {
            if ($e.Current.IsOffscreen) { continue }
            $r = $e.Current.BoundingRectangle
            if ($r.Width -le 0 -or $r.Height -le 0) { continue }
            $mid = $r.Y + ($r.Height / 2)
            if ($mid -lt $band.Top -or $mid -gt $band.Bottom) { continue }
            $t = ''
            try { $t = $e.Current.ControlType.ProgrammaticName -replace 'ControlType\.', '' } catch { }
            $n = ''
            try { $n = $e.Current.Name } catch { }
            if (-not $n) { $n = '(empty)' }
            $out += ("type=" + $t + " name='" + $n + "' size=" + [int]$r.Width + "x" + [int]$r.Height + "@" + [int]$r.X + "," + [int]$r.Y)
        } catch { }
    }
    return $out
}
function Get-Texts($window) {
    $out = @()
    foreach ($e in (Get-ByType $window $CT::Text)) { try { if ($e.Current.Name) { $out += $e.Current.Name } } catch { } }
    return $out
}
function Set-Text($element, [string]$value) {
    $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}
function Select-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); return $true } catch { return $false }
}
function Wait-Until([scriptblock]$condition, [int]$seconds, [int]$pollMs = 500) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { if (& $condition) { return $true }; Start-Sleep -Milliseconds $pollMs }
    return $false
}
function Get-RowBytes {
    if (-not (Test-Path $appQueue)) { return -1 }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return -1 }
    $max = 0
    foreach ($j in @($doc.jobs)) { if ($null -ne $j.bytes) { $b = [long]$j.bytes; if ($b -gt $max) { $max = $b } } }
    return $max
}
function Get-RowState {
    if (-not (Test-Path $appQueue)) { return 'no queue' }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return 'unreadable' }
    $rows = @($doc.jobs)
    if ($rows.Count -eq 0) { return 'no row' }
    return ([string]$rows[0].status + '/' + [string]$rows[0].noteCode)
}
function Stop-Hard($proc) {
    if ($null -eq $proc) { return }
    try { if (-not $proc.HasExited) { & taskkill.exe /PID $proc.Id /T /F 2>&1 | Out-Null } } catch { }
    try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
}

$app = $null
try {
    if (-not (Test-Path $exe)) { $result.Status = 'blocked'; $result.Detail = 'the published app was not found'; $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutDir 'live-ui-tour.json') -Encoding UTF8; exit 0 }

    $root = Join-Path $env:LOCALAPPDATA 'Downseed'
    for ($i = 0; $i -lt 5; $i++) { try { if (Test-Path $root) { Remove-Item $root -Recurse -Force -ErrorAction Stop }; break } catch { Start-Sleep -Milliseconds 700 } }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null

    # Point the app's own trail at this run's output, so the log it writes is inside the artifact instead of
    # in the temp folder nobody collects. The queue and press outcome are copied below for the same reason:
    # the app's own account of a row is the evidence a failing row is read from.
    $env:DOWNSEED_DIAG = (Resolve-Path $OutDir).Path
    $app = Start-Process -FilePath $exe -PassThru
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { $result.Status = 'blocked'; $result.Detail = 'UI Automation could not attach to the app window'; $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutDir 'live-ui-tour.json') -Encoding UTF8; exit 0 }
    Start-Sleep -Seconds 4
    $result.Metrics['step01_open'] = 'the window is up: ' + (Snap $window '01-open') + ' ; texts: ' + ((Get-Texts $window | Select-Object -First 6) -join ' | ')

    # 02: the link in the box
    $box = Find-ByName $window 'رابط الحلقة أو الفيلم' $CT::Edit
    if ($null -eq $box) {
        $result.Status = 'fail'; $result.Detail = 'the link box was not found'; $result.Metrics['buttonsAtStart'] = (Get-ButtonNames $window) -join ' | '
        $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutDir 'live-ui-tour.json') -Encoding UTF8; exit 0
    }
    Set-Text $box $Url
    Start-Sleep -Milliseconds 700
    $result.Metrics['step02_pasted'] = 'the link is in the box: ' + (Snap $window '02-pasted')

    $scan = $null
    foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $scan = Find-ByName $window $label $CT::Button
        if ($null -ne $scan) { break }
    }
    if ($null -eq $scan) {
        $boxRect = $box.Current.BoundingRectangle
        $best = $null; $bestDistance = [double]::MaxValue
        foreach ($b in (Get-ByType $window $CT::Button)) {
            try {
                if ($b.Current.IsOffscreen) { continue }
                $r = $b.Current.BoundingRectangle
                $vertical = [math]::Abs(($r.Y + $r.Height / 2) - ($boxRect.Y + $boxRect.Height / 2))
                if ($vertical -gt 20) { continue }
                $distance = [math]::Abs($r.X - $boxRect.X)
                if ($distance -lt $bestDistance) { $bestDistance = $distance; $best = $b }
            } catch { }
        }
        $scan = $best
    }
    if ($null -eq $scan) { $result.Status = 'fail'; $result.Detail = 'the scan button was not found'; $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutDir 'live-ui-tour.json') -Encoding UTF8; exit 0 }
    Invoke-Element $scan | Out-Null

    # 03: the qualities
    $downloadButton = $null
    $appeared = Wait-Until { $script:downloadButton = Find-ByName $window 'تحميل' $CT::Button; $null -ne $script:downloadButton } 180 700
    $downloadButton = $script:downloadButton
    $radios = Get-ByType $window $CT::RadioButton
    $labels = @()
    foreach ($r in $radios) { try { $labels += $r.Current.Name } catch { } }
    $result.Metrics['qualities'] = ($labels -join ' | ')
    $result.Metrics['step03_qualities'] = 'the picker with ' + $radios.Count + ' quality(ies): ' + (Snap $window '03-qualities')

    if (-not $appeared -or $null -eq $downloadButton) {
        $result.Status = 'fail'; $result.Detail = 'no picker appeared for this link'; $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutDir 'live-ui-tour.json') -Encoding UTF8; exit 0
    }
    if ($radios.Count -gt 0) { Select-Element $radios[$radios.Count - 1] | Out-Null; $result.Metrics['picked'] = $labels[$labels.Count - 1] }

    $started = Get-Date
    Invoke-Element $downloadButton | Out-Null

    # 04: downloading, with bytes actually moving
    $moving = Wait-Until { (Get-RowBytes) -gt 0 } 120 400
    Start-Sleep -Seconds 2
    $bytesDownloading = Get-RowBytes
    $result.Metrics['step04_downloading'] = 'row ' + (Get-RowState) + ' at ' + $bytesDownloading + ' bytes: ' + (Snap $window '04-downloading')

    # 05: pause
    $pause = $null
    foreach ($label in @('إيقاف مؤقت', 'إيقاف', 'وقف مؤقت', 'وقف', 'Pause')) {
        $pause = Find-ByName $window $label $CT::Button
        if ($null -ne $pause) { $result.Metrics['pauseControl'] = $label; break }
    }
    if ($null -eq $pause) { $result.Metrics['buttonsAtPause'] = (Get-ButtonNames $window) -join ' | ' }
    $pauseId = ''
    $pauseRect = $null
    if ($null -ne $pause) {
        try { $pauseId = $pause.Current.AutomationId } catch { }
        try { $pauseRect = $pause.Current.BoundingRectangle } catch { }
    }
    if ($null -ne $pause) {
        Invoke-Element $pause | Out-Null
        Start-Sleep -Seconds 2
        $bytesPausedA = Get-RowBytes
        Start-Sleep -Seconds 3
        $bytesPausedB = Get-RowBytes
        $result.Metrics['step05_paused'] = 'pressed ' + $result.Metrics['pauseControl'] + '; row ' + (Get-RowState) + '; bytes ' + $bytesPausedA + ' then ' + $bytesPausedB + ' after 3 s (' + $(if ($bytesPausedB -eq $bytesPausedA) { 'frozen' } else { 'still moving' }) + '): ' + (Snap $window '05-paused')
        # What the window offers while the row is stopped, with the accessibility facts beside every button.
        $result.Metrics['buttonsAfterPause'] = (Get-ButtonReport $window) -join ' || '
        if ($null -ne $pauseRect) {
            $band = @{ Top = ($pauseRect.Y - 60); Bottom = ($pauseRect.Y + 60) }
            $result.Metrics['rowControlsAfterPause'] = (Get-RowControls $window $band) -join ' || '
        }
        # A stopped row must not move: two frames two seconds apart, compared byte for byte.
        $f1 = Join-Path $OutDir 'pause-still-a.png'
        $f2 = Join-Path $OutDir 'pause-still-b.png'
        [void](Save-Frame $window 'pause-still-a')
        Start-Sleep -Seconds 2
        [void](Save-Frame $window 'pause-still-b')
        $h1 = ''; $h2 = ''
        try { if (Test-Path $f1) { $h1 = (Get-FileHash -Algorithm SHA256 $f1).Hash } } catch { }
        try { if (Test-Path $f2) { $h2 = (Get-FileHash -Algorithm SHA256 $f2).Hash } } catch { }
        $result.Metrics['rowStillWhilePaused'] = if ($h1 -ne '' -and $h1 -eq $h2) { 'yes: two frames 2 s apart are identical' } else { 'no: the window changed while the row was stopped' }
    } else {
        $result.Metrics['step05_paused'] = 'no pause control was found; the buttons on the window were recorded instead: ' + (Snap $window '05-paused-missing')
    }

    # 06: resume
    $resume = $null
    foreach ($label in @('استئناف', 'استكمال', 'متابعة', 'تشغيل', 'Resume', 'Continue')) {
        $resume = Find-ByName $window $label $CT::Button
        if ($null -ne $resume) { $result.Metrics['resumeControl'] = $label; break }
    }
    if ($null -eq $resume -and $null -ne $pause) {
        # The same control that paused may simply change what it does, or keep an empty name. Its identity is the
        # only stable handle: same AutomationId, or the same element, pressed again.
        $same = $null
        if ($pauseId -ne '') {
            foreach ($b in (Get-ByType $window $CT::Button)) {
                try { if ($b.Current.AutomationId -eq $pauseId) { $same = $b; break } } catch { }
            }
        }
        if ($null -ne $same) { $resume = $same; $result.Metrics['resumeControl'] = 'the same control by AutomationId (' + $pauseId + '), name now "' + $same.Current.Name + '"' }
        elseif ($null -ne $pause) { $resume = $pause; $result.Metrics['resumeControl'] = 'the same element pressed again' }
    }
    if ($null -eq $resume) { $result.Metrics['buttonsAtResume'] = (Get-ButtonReport $window) -join ' || ' }
    if ($null -ne $resume) {
        $before = Get-RowBytes
        Invoke-Element $resume | Out-Null
        $advanced = Wait-Until { (Get-RowBytes) -gt $before } 90 500
        Start-Sleep -Seconds 2
        $result.Metrics['step06_resumed'] = 'pressed ' + $result.Metrics['resumeControl'] + '; row ' + (Get-RowState) + '; bytes ' + $before + ' -> ' + (Get-RowBytes) + ' (' + $(if ($advanced) { 'moving again' } else { 'did not advance in 90 s' }) + '): ' + (Snap $window '06-resumed')
    } else {
        $result.Metrics['step06_resumed'] = 'no resume control was found: ' + (Snap $window '06-resumed-missing')
    }

    # 07: finished
    $done = Wait-Until {
        if (-not (Test-Path $appQueue)) { return $false }
        try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $false }
        return (@($doc.history).Count -ge 1)
    } ([Math]::Min($MaxWaitSeconds, 300)) 1000
    $elapsed = ((Get-Date) - $started).TotalSeconds
    $path = ''; $size = -1
    try {
        $doc = Get-Content $appQueue -Raw | ConvertFrom-Json
        if (@($doc.history).Count -ge 1) {
            $path = [string]@($doc.history)[0].finalPath
            if ($path -and (Test-Path $path)) { $size = (Get-Item $path).Length }
        }
    } catch { }
    $result.Metrics['finished'] = "$done"
    $result.Metrics['elapsedSeconds'] = [math]::Round($elapsed, 1)
    $result.Metrics['fileOnDisk'] = "$size"
    $result.Metrics['step07_done'] = 'finished=' + $done + ', file ' + $size + ' bytes, in ' + [math]::Round($elapsed, 1) + ' s: ' + (Snap $window '07-done')

    $result.Status = if ($done -and $size -gt 0) { 'pass' } else { 'fail' }
    $result.Detail = 'open, paste, ' + $radios.Count + ' qualities, download, pause, resume, finish: file ' + $size + ' bytes in ' + [math]::Round($elapsed, 1) + ' s'
} catch {
    $result.Status = 'fail'
    $result.Detail = 'the tour threw: ' + $_
} finally {
    Stop-Hard $app
    # What the app wrote about this run, carried into the artifact: its log, its queue, its press outcome.
    try {
        $collect = Join-Path $OutDir 'app'
        New-Item -ItemType Directory -Force -Path $collect | Out-Null
        $root = Join-Path $env:LOCALAPPDATA 'Downseed'
        foreach ($f in @((Join-Path $root 'queue.json'), (Join-Path $root 'press-outcome.json'), (Join-Path $root 'settings.json'), (Join-Path $root 'requests.log'))) {
            if (Test-Path $f) { Copy-Item -Path $f -Destination (Join-Path $collect (Split-Path $f -Leaf)) -Force }
        }
        $tempLog = Join-Path $env:TEMP 'downseed-shot.log'
        if (Test-Path $tempLog) { Copy-Item -Path $tempLog -Destination (Join-Path $collect 'downseed-shot.log') -Force }
        $result.Metrics['appFiles'] = (@(Get-ChildItem $collect -File | ForEach-Object { $_.Name + '(' + $_.Length + ')' }) -join ', ')
    } catch {
        $result.Metrics['appFiles'] = 'could not collect the app''s own files: ' + $_.Exception.Message
    }
    $result | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $OutDir 'live-ui-tour.json') -Encoding UTF8
}
exit 0
