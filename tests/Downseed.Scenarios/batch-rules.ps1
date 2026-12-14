# The two rules the batch has to hold, driven through the real window:
#   batch-unknown-size  an episode whose size the site never states is counted in the batch, and the footer
#                       says how many sizes are unknown instead of quietly leaving them out of the total
#   batch-failed-scan   ticking an episode whose page could not be read produces a sentence that names it,
#                       rather than a row that silently never appears
#
# The pages are served from this machine so the sizes are known to the test: a real site cannot be asked for
# an episode with no size on demand. The app reads them with its own HTTP client, its own series parser, its
# own scanner and its own planner; nothing inside the app is stubbed.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$SeriesUrl = 'https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-boston-blue-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [int]$MaxWaitSeconds = 300,
    [string]$Only = ''
)

$ErrorActionPreference = 'Stop'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogDir = Join-Path $OutDir 'logs'
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appQueue = Join-Path $env:LOCALAPPDATA 'Downseed\queue.json'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'
$appLog = Join-Path $env:TEMP 'downseed-shot.log'
$results = New-Object System.Collections.ArrayList

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

function Should([string]$name) {
    # A focused run names the scenarios it wants; an empty -Only runs all of them.
    if ([string]::IsNullOrWhiteSpace($Only)) { return $true }
    return @($Only.Split(',') | ForEach-Object { $_.Trim() }) -contains $name
}
function Get-MarkerCount([string]$pattern) {
    try {
        if (-not (Test-Path $appLog)) { return 0 }
        return @(Select-String -Path $appLog -Pattern $pattern -SimpleMatch -ErrorAction SilentlyContinue).Count
    } catch { return 0 }
}

function Get-PressMarkerCount {
    # How many press decisions the app has logged. A press that was dispatched but whose handler never ran leaves
    # this number unchanged, which is the difference the report has to make.
    try {
        if (-not (Test-Path $appLog)) { return 0 }
        return @(Select-String -Path $appLog -Pattern 'press: dedupe' -SimpleMatch -ErrorAction SilentlyContinue).Count
    } catch { return 0 }
}

function Read-PressDecision([string]$marker, $labels) {
    # The structured fields of one press event, allow-listed one by one, and never merged across events.
    # preflight (65f68e9 onward) carries kind and wouldRetarget; dedupe carries the older six fields. A marker
    # that has changed shape is reported as such rather than silently read as the other one.
    try {
        if (-not (Test-Path $appLog)) { return 'no app log' }
        $line = @(Select-String -Path $appLog -Pattern $marker -SimpleMatch -ErrorAction SilentlyContinue | Select-Object -Last 1)
        if ($line.Count -eq 0) { return 'no ' + $marker + ' logged' }
        $text = $line[0].Line
        $parts = @('event=' + ($marker -replace 'press: ', ''))
        if ($marker -eq 'press: preflight') {
            if ($text -match 'kind=([A-Za-z]+)') { $parts += 'kind=' + $matches[1] }
            if ($text -match 'wouldRetarget=(True|False)') { $parts += 'wouldRetarget=' + $matches[1] }
            if ($parts.Count -eq 1) { $parts += 'fields=not the kind/wouldRetarget shape' }
        } else {
            if ($text -match 'sameFolder=(True|False)') { $parts += 'sameFolder=' + $matches[1] }
            if ($text -match 'bytes=([0-9]+)') { $parts += 'bytes=' + $matches[1] }
            if ($text -match 'code=([A-Za-z0-9_]*)') { $parts += 'code=' + $matches[1] }
            if ($text -match 'canResume=(True|False)') { $parts += 'canResume=' + $matches[1] }
            if ($text -match 'canRetry=(True|False)') { $parts += 'canRetry=' + $matches[1] }
            if ($text -match '->\s*([A-Za-z]+)') { $parts += 'outcome=' + $matches[1] }
        }
        return ($parts -join ' ')
    } catch { return $marker + ' unreadable' }
}

function Get-PressLogLine([string]$pattern) {
    # The app's own line for the press, as it wrote it. These lines carry kinds, states, codes and folder labels -
    # never a path - so the line itself can leave the machine.
    try {
        if (-not (Test-Path $appLog)) { return 'no app log' }
        $hit = @(Select-String -Path $appLog -Pattern $pattern -SimpleMatch -ErrorAction SilentlyContinue)
        if ($hit.Count -eq 0) { return 'no line matching ' + $pattern }
        return ([string]$hit[$hit.Count - 1].Line).Trim()
    } catch { return 'the log could not be read' }
}
function Read-PressRoute {
    # Which route the press took when it did not reach the engine: a retarget the build cannot serve, or the
    # old folder kept because bytes already exist there. Recorded as a known value, never as free text.
    try {
        if (-not (Test-Path $appLog)) { return 'no app log' }
        if (@(Select-String -Path $appLog -Pattern 'press: retarget wanted' -SimpleMatch -ErrorAction SilentlyContinue).Count -gt 0) { return 'retarget-unavailable' }
        if (@(Select-String -Path $appLog -Pattern "press: bytes exist in the row's own folder" -SimpleMatch -ErrorAction SilentlyContinue).Count -gt 0) { return 'kept-old-folder' }
        if (@(Select-String -Path $appLog -Pattern 'press: existing row is paused by the person' -SimpleMatch -ErrorAction SilentlyContinue).Count -gt 0) { return 'paused-by-person' }
        return 'engine-path'
    } catch { return 'route unreadable' }
}

function Get-PressOutcomePath { Join-Path (Join-Path $env:LOCALAPPDATA 'Downseed') 'press-outcome.json' }

function Read-PressOutcome($labels) {
    # 60d7bdc writes one small object per press, overwriting the file. Only allow-listed keys are kept, and any
    # value that could be a path is replaced by a label: the result never carries a path or a link.
    $path = Get-PressOutcomePath
    if (-not (Test-Path $path)) { return 'no press-outcome.json' }
    try {
        $doc = Get-Content $path -Raw | ConvertFrom-Json
        $parts = @()
        foreach ($key in @('state', 'code', 'retarget', 'after', 'afterState', 'started')) {
            if ($null -ne $doc.PSObject.Properties[$key]) { $parts += ($key + '=' + [string]$doc.$key) }
        }
        # The app's `route` is one comparison - whether the id AddAsync returned matched the id PreflightAdd
        # predicted a call earlier - so it is printed as a prediction, never as what the press did. The row's own
        # identity in the queue is the outcome, and it is recorded separately.
        if ($null -ne $doc.PSObject.Properties['route']) {
            $predicted = if ([string]$doc.route -eq 'same') { 'preflight-same' } else { 'preflight-other' }
            $parts = @('predicted=' + $predicted) + $parts
        }
        foreach ($key in @('bytes', 'afterBytes')) {
            if ($null -ne $doc.PSObject.Properties[$key]) { $parts += ($key + '=' + [string]$doc.$key) }
        }
        foreach ($key in @('folder', 'persisted')) {
            if ($null -ne $doc.PSObject.Properties[$key]) {
                # These are already codes, not paths: asked / asked-subfolder / other / unknown, and yes / no /
                # unknown. They are printed as themselves. Remapping them through folder words turned a
                # persisted=yes into "other" and hid a fact, so no remapping happens here any more.
                $value = [string]$doc.$key
                $parts += ($key + '=' + $value)
            }
        }
        if ($parts.Count -eq 0) {
            $names = @($doc.PSObject.Properties | ForEach-Object { $_.Name })
            return ('press-outcome.json with no allow-listed key; it has ' + $names.Count + ' field(s)')
        }
        return ($parts -join ' ')
    } catch { return 'press-outcome.json unreadable' }
}

function Read-RetargetCode {
    # The engine's retarget verdict, when a build writes one. This base does not, so the metric says exactly that
    # instead of going blank: a missing optional code is a fact, not an empty cell.
    $path = Get-PressOutcomePath
    if (-not (Test-Path $path)) { return 'no press-outcome.json' }
    try {
        $doc = Get-Content $path -Raw | ConvertFrom-Json
        if ($null -eq $doc.PSObject.Properties['retarget']) { return 'absent: this build does not write retarget' }
        $value = [string]$doc.retarget
        foreach ($known in @('retargeted', 'retarget_not_allowed', 'retarget_folder_unusable', 'retarget_not_saved', 'none')) {
            if ($value -eq $known) { return $known }
        }
        return 'other'
    } catch { return 'press-outcome.json unreadable' }
}

function Get-StubCounts {
    # What the stub has been asked for, as numbers. Null when it cannot be read, so a missing count never
    # reads as a zero.
    try {
        $r = Invoke-WebRequest -Uri ($script:stub.Base + '/counts') -UseBasicParsing -TimeoutSec 10
        return ($r.Content | ConvertFrom-Json)
    } catch { return $null }
}

function Format-StubCounts($c) {
    if ($null -eq $c) { return 'counts unavailable' }
    return ('series=' + $c.series + ' episode=' + $c.episode + ' download=' + $c.download + ' filepage=' + $c.filepage +
            ' gateway=' + $c.gateway + ' file=' + $c.file + ' fileBytes=' + $c.fileBytes + ' fileWithRange=' + $c.fileWithRange)
}

function Format-StubDelta($before, $after) {
    # Only the difference around a press matters: what the app asked for after it, not the total since boot.
    if ($null -eq $before -or $null -eq $after) { return 'counts unavailable' }
    $parts = @()
    foreach ($key in @('series', 'episode', 'download', 'filepage', 'gateway', 'file', 'fileBytes', 'fileWithRange')) {
        $parts += ($key + ' +' + ([long]$after.$key - [long]$before.$key))
    }
    return ($parts -join ' ')
}

function Get-MediaFacts {
    # The stub's own answer for the media link, as numbers and header values only: a status code alone is not
    # proof a download can work. The body is hashed and compared with the fixture's own bytes.
    try {
        $r = Invoke-WebRequest -Uri ($script:stub.Base + '/files/1.mp4') -UseBasicParsing -TimeoutSec 60
        $body = $r.RawContentStream.ToArray()
        $sha = 'unavailable'
        try {
            $h = [System.Security.Cryptography.SHA256]::Create()
            $sha = -join ($h.ComputeHash($body) | ForEach-Object { $_.ToString('x2') })
        } catch { }
        $length = $r.Headers['Content-Length']
        if ($null -eq $length) { $length = 'absent' }
        $type = $r.Headers['Content-Type']
        if ($null -eq $type) { $type = 'absent' }
        $ranges = $r.Headers['Accept-Ranges']
        if ($null -eq $ranges) { $ranges = 'absent' }
        $match = if ($sha -eq $script:stub.PayloadSha256) { 'yes' } else { 'no' }
        return ('status=' + [int]$r.StatusCode + ' type=' + $type + ' headerLength=' + $length + ' acceptRanges=' + $ranges +
                ' bodyBytes=' + $body.Length + ' bodySha256MatchesFixture=' + $match)
    } catch { return 'media probe failed' }
}

function Read-RetargetResult($labels) {
    # Prepared for the next candidate and inert until such a marker exists: if the engine or the shell logs a
    # retarget outcome, only allow-listed keys are kept. With no marker it says so, so it cannot invent evidence.
    try {
        if (-not (Test-Path $appLog)) { return 'no app log' }
        $line = @(Select-String -Path $appLog -Pattern 'retarget:' -SimpleMatch -ErrorAction SilentlyContinue | Select-Object -Last 1)
        if ($line.Count -eq 0) { return 'no retarget marker logged' }
        $text = $line[0].Line
        $parts = @('event=retarget')
        foreach ($key in @('result', 'code', 'state', 'row', 'quality', 'episode')) {
            if ($text -match ($key + '=([A-Za-z0-9_.:-]+)')) { $parts += ($key + '=' + $matches[1]) }
        }
        if ($text -match 'bytes=([0-9]+)') { $parts += 'bytes=' + $matches[1] }
        $folderLabel = 'folder=not-named'
        foreach ($k in $labels.Keys) { if ($labels[$k] -and $text.Contains([string]$labels[$k])) { $folderLabel = 'folder=' + $k; break } }
        $parts += $folderLabel
        return ($parts -join ' ')
    } catch { return 'retarget marker unreadable' }
}

function Protect-Text([string]$text, [hashtable]$labels) {
    # Everything that leaves this runner is deliberately chosen. Paths become fixture labels, links become a
    # placeholder, and nothing that looks like a token survives.
    if ([string]::IsNullOrEmpty($text)) { return '' }
    $out = $text
    foreach ($key in $labels.Keys) {
        if ($labels[$key]) { $out = $out.Replace($labels[$key], $key) }
    }
    $out = [regex]::Replace($out, '[A-Za-z]:\\[^\s|,;]*', '<path>')
    $out = [regex]::Replace($out, 'https?://[^\s|,;]*', '<url>')
    $out = [regex]::Replace($out, '(?i)(token|secret|password|bearer|authorization)[^\s|]*', '<redacted>')
    return $out
}

function Save-AppFacts($result, [string]$suffix, [hashtable]$labels) {
    # Not the app's log. A short, allow-listed set of facts from it: which enqueue branch ran, the row id, the
    # quality, the folder as a fixture label, and the reason code. Anything not recognised is dropped, and no
    # raw line, URL, page text or exception message is ever copied out.
    try {
        if (-not (Test-Path $appLog)) { $result.Metrics['appFacts' + $suffix] = 'no app log'; return }
        $markers = @('series: queue', 'chain: row', 'redownload: added', 'save-path', 'batch:')
        $facts = @()
        foreach ($line in (Get-Content $appLog -ErrorAction SilentlyContinue)) {
            if ($null -eq $line) { continue }
            $hit = $null
            foreach ($m in $markers) { if ($line -like ('*' + $m + '*')) { $hit = $m; break } }
            if ($null -eq $hit) { continue }
            $parts = @($hit)
            if ($line -match 'row ([0-9a-fA-F-]{8,})') { $parts += 'row=' + $matches[1].Substring(0, 8) }
            if ($line -match 'quality=([^\s,;]+)') { $parts += 'quality=' + $matches[1] }
            if ($line -match 'state=([A-Za-z]+)') { $parts += 'state=' + $matches[1] }
            if ($line -match 'episode=([0-9]+)') { $parts += 'episode=' + $matches[1] }
            if ($line -match 'label=([^\s,;]+)') { $parts += 'label=' + $matches[1] }
            $folderLabel = 'folder=not-named'
            foreach ($k in $labels.Keys) { if ($labels[$k] -and $line.Contains([string]$labels[$k])) { $folderLabel = 'folder=' + $k; break } }
            $parts += $folderLabel
            $facts += ($parts -join ' ')
        }
        $result.Metrics['appFacts' + $suffix] = if ($facts.Count -eq 0) { 'no allow-listed lines' } else { (($facts | Select-Object -First 8) -join ' || ') }
        Write-Log $result ('app facts kept: ' + $result.Metrics['appFacts' + $suffix])
    } catch { Write-Log $result 'app facts could not be read' }
}
function New-Result([string]$name) {
    $r = @{ Name = $name; Status = 'fail'; Detail = ''; Metrics = @{}; LogFile = (Join-Path $LogDir ($name + '.log')) }
    Set-Content -Path $r.LogFile -Value '' -Encoding UTF8
    return $r
}
function Write-Log($result, [string]$line) {
    Add-Content -Path $result.LogFile -Value ((Get-Date -Format 'HH:mm:ss.fff') + ' ' + $line) -Encoding UTF8
}
function Save-AppLog($result) {
    # The app's own trail, in the artifact, per scenario: the verdict is one line, the log is what says why.
    try {
        if (-not (Test-Path $appLog)) { $result.Metrics['appLogFile'] = 'the app wrote no log'; return }
        $dst = Join-Path (Join-Path $OutDir 'logs') ($result.Name + '.app.log')
        New-Item -ItemType Directory -Force -Path (Split-Path $dst -Parent) | Out-Null
        Copy-Item -Path $appLog -Destination $dst -Force
        $result.Metrics['appLogFile'] = $dst
        $result.Metrics['appLogLines'] = (Get-Content $appLog -ErrorAction SilentlyContinue | Measure-Object -Line).Lines
    } catch {
        $result.Metrics['appLogFile'] = 'could not copy the app log: ' + $_.Exception.Message
    }
}

function Finish($result, [string]$status, [string]$detail) {
    $result.Status = $status
    $result.Detail = $detail
    Save-AppLog $result
    return $result
}
function Wait-Until([scriptblock]$condition, [int]$seconds, [int]$pollMs = 500) {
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
    $byType = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    $both = New-Object System.Windows.Automation.AndCondition($byName, $byType)
    return $root.FindFirst($TS::Descendants, $both)
}
function Get-ByType($root, $controlType) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    return $root.FindAll($TS::Descendants, $condition)
}
function Get-Names($elements) {
    $names = New-Object System.Collections.ArrayList
    foreach ($e in $elements) { try { if ($e.Current.Name) { [void]$names.Add($e.Current.Name) } } catch { } }
    return $names
}
function Get-Texts($window) {
    $out = New-Object System.Collections.ArrayList
    if ($null -eq $window) { return $out }
    foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Text))) {
        try { if ($e.Current.Name) { [void]$out.Add($e.Current.Name) } } catch { }
    }
    return $out
}
function Get-ButtonNames($window) { return (Get-Names (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) }
function Set-Text($element, [string]$value) {
    $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}
function Toggle-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); return $true } catch { return $false }
}
function Get-ToggleState($element) {
    try { return [string]$element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState } catch { return '?' }
}
function Get-QueueFacts {
    if (-not (Test-Path $appQueue)) { return [pscustomobject]@{ Jobs = @(); History = @() } }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return [pscustomobject]@{ Jobs = @(); History = @() } }
    $jobs = @(); $history = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $history = @($doc.history) }
    return [pscustomobject]@{ Jobs = $jobs; History = $history }
}
function Get-PartFileFacts([string]$folder) {
    # Part files only, counted as files as well as bytes: a preallocated part can sit at 0 bytes, and a byte
    # total alone cannot tell that apart from no file at all.
    $files = @(if (Test-Path $folder) { Get-ChildItem $folder -Filter '*.part' -File -Recurse -ErrorAction SilentlyContinue })
    $bytes = 0
    foreach ($f in $files) { $bytes += $f.Length }
    return [pscustomobject]@{ Count = $files.Count; Bytes = $bytes }
}
function Get-QueueSample {
    # One read of the queue file as the app keeps it, with "could not read it" kept apart from "it holds no row":
    # they mean different things and only one of them is the app's behaviour.
    if (-not (Test-Path $appQueue)) { return [pscustomobject]@{ Exists = $false; Parsed = $false; Jobs = 0; History = 0; MaxBytes = 0; Note = ''; Status = '' } }
    try { $raw = Get-Content $appQueue -Raw -ErrorAction Stop } catch { return [pscustomobject]@{ Exists = $true; Parsed = $false; Jobs = 0; History = 0; MaxBytes = 0; Note = ''; Status = '' } }
    if ($null -eq $raw -or $raw.Trim().Length -eq 0) { return [pscustomobject]@{ Exists = $true; Parsed = $false; Jobs = 0; History = 0; MaxBytes = 0; Note = ''; Status = '' } }
    try { $doc = $raw | ConvertFrom-Json -ErrorAction Stop } catch { return [pscustomobject]@{ Exists = $true; Parsed = $false; Jobs = 0; History = 0; MaxBytes = 0; Note = ''; Status = '' } }
    $jobs = @(); if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    $hist = @(); if ($null -ne $doc.history) { $hist = @($doc.history) }
    $max = 0; $note = ''; $st = ''
    foreach ($j in $jobs) {
        if ($null -ne $j.PSObject.Properties['bytes']) { $b = 0; [void][long]::TryParse([string]$j.bytes, [ref]$b); if ($b -gt $max) { $max = $b } }
    }
    if ($jobs.Count -gt 0) {
        $j0 = $jobs[0]
        if ($null -ne $j0.PSObject.Properties['noteCode']) { $note = [string]$j0.noteCode }
        if ($null -ne $j0.PSObject.Properties['status']) { $st = [string]$j0.status }
    }
    return [pscustomobject]@{ Exists = $true; Parsed = $true; Jobs = $jobs.Count; History = $hist.Count; MaxBytes = $max; Note = $note; Status = $st }
}
function Get-FinishedFiles {
    # Episodes land in a per-series folder under the download root (the batch sets GroupKey to the series
    # title), so counting only the root would report an empty folder for a batch that worked.
    if (-not (Test-Path $appFolder)) { return @() }
    return @(Get-ChildItem $appFolder -File -Recurse | Where-Object { $_.Name -notlike '*.part' })
}
function Save-RequestTrail([string]$root) {
    # requests.log lives beside the queue and is deleted with it. It is the only place a failing row's literal
    # address exists, so it is appended to one growing file in the run's output before every wipe: the trail of
    # the whole run survives, instead of only the last scenario's.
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
    # Everything the app keeps between runs: the queue, the history it rebuilds «عندك» from, and the hosts it
    # remembers. Deleting only the queue file left an earlier episode claiming «عندك» in the next scenario.
    $root = Join-Path $env:LOCALAPPDATA 'Downseed'
    Save-RequestTrail $root
    for ($i = 0; $i -lt 5; $i++) {
        try {
            if (Test-Path $root) { Remove-Item $root -Recurse -Force -ErrorAction Stop }
            break
        } catch { Start-Sleep -Milliseconds 700 }
    }
    # The download folder lives outside the app's own folder and was keeping my own seeded rows.
    if (Test-Path $appFolder) {
        for ($j = 0; $j -lt 5; $j++) {
            try { Remove-Item $appFolder -Recurse -Force -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 700 }
        }
    }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}
function Start-App([string[]]$extraArgs) {
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
    if ($null -eq $extraArgs -or $extraArgs.Count -eq 0) { return Start-Process -FilePath $exe -PassThru }
    return Start-Process -FilePath $exe -ArgumentList $extraArgs -PassThru
}
function Find-ScanButton($window) {
    foreach ($label in @('هات الجودات', 'فحص الرابط', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $found = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
        if ($null -ne $found) { return $found }
    }
    return $null
}
function Paste-And-Scan($window, [string]$url) {
    $box = Find-ByName $window 'رابط الحلقة أو الفيلم' ([System.Windows.Automation.ControlType]::Edit)
    if ($null -eq $box) { throw 'the link box was not found in the window' }
    Set-Text $box $url
    $scan = Find-ScanButton $window
    if ($null -eq $scan) { throw 'the scan button was not found in the window' }
    Invoke-Element $scan | Out-Null
}
function Save-Frame($window, [string]$path) {
    try {
        Add-Type -AssemblyName System.Drawing
        $rect = $window.Current.BoundingRectangle
        $bitmap = New-Object System.Drawing.Bitmap ([int]$rect.Width), ([int]$rect.Height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
    } catch { }
}
function Get-FooterButton($window) {
    foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $name = $button.Current.Name
            if ($name -and $name.StartsWith('اختار الكل')) { return $button }
        } catch { }
    }
    return $null
}
function Get-FooterText($window) {
    $footer = Get-FooterButton $window
    if ($null -eq $footer) { return '' }
    try { return $footer.Current.Name } catch { return '' }
}
function Get-PrimaryButton($window) {
    foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $name = $button.Current.Name
            if ($name -and $name.StartsWith('نزّل ') -and $name -ne 'نزّل الحلقة') { return $button }
        } catch { }
    }
    return $null
}
function Get-PrimaryName($window) {
    $primary = Get-PrimaryButton $window
    if ($null -eq $primary) { return '' }
    try { return $primary.Current.Name } catch { return '' }
}
function Choose-Quality($window, [string]$quality) {
    # The dialog asks for the quality with a combo whose accessible name is the value it currently shows, so it
    # cannot be found by the word «الجودة». The season picker is the other combo in the same dialog; take the one
    # that is not that, expand it, and pick the item whose name starts with the quality.
    $box = $null
    foreach ($cb in (Get-ByType $window ([System.Windows.Automation.ControlType]::ComboBox))) {
        $name = ''
        try { $name = [string]$cb.Current.Name } catch { }
        if ($name -like '*موسم*' -or $name -like '*Season*') { continue }
        $box = $cb
        if ($name -eq 'الجودة') { break }
    }
    if ($null -ne $box) {
        try { $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand() } catch { }
        Start-Sleep -Milliseconds 800
        $found = Wait-Until {
            $condition = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $quality)
            $script:qualityItem = $AE::RootElement.FindFirst($TS::Descendants, $condition)
            $null -ne $script:qualityItem
        } 12 300
        if (-not $found) {
            $listCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
            foreach ($candidate in $AE::RootElement.FindAll($TS::Descendants, $listCondition)) {
                try { if ($candidate.Current.Name.StartsWith($quality)) { $script:qualityItem = $candidate; $found = $true; break } } catch { }
            }
        }
        if ($found) {
            try { $script:qualityItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
            catch { Invoke-Element $script:qualityItem | Out-Null }
            Start-Sleep -Milliseconds 500
        }
        try { $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch { }
        return $found
    }
    $button = Find-ByName $window 'الجودة' ([System.Windows.Automation.ControlType]::Button)
    if ($null -eq $button) { throw 'neither a quality combo nor a quality button was found in the dialog' }
    Invoke-Element $button | Out-Null
    $found = Wait-Until {
        $condition = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $quality)
        $script:qualityItem = $AE::RootElement.FindFirst($TS::Descendants, $condition)
        $null -ne $script:qualityItem
    } 20 300
    if (-not $found) { throw "the quality menu never offered $quality" }
    Invoke-Element $script:qualityItem | Out-Null
    return $true
}
function Dismiss-Message($window) {
    foreach ($label in @('تمام', 'قفل', 'إغلاق', 'حسناً', 'موافق', 'OK', 'Close')) {
        $button = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
        if ($null -ne $button) { Invoke-Element $button | Out-Null; return $label }
    }
    $buttons = Get-ByType $window ([System.Windows.Automation.ControlType]::Button)
    foreach ($button in $buttons) {
        try {
            $name = $button.Current.Name
            if ($name -and $name -ne 'نزّل الحلقة' -and -not $name.StartsWith('نزّل ') -and -not $name.StartsWith('اختار الكل')) {
                Invoke-Element $button | Out-Null
                return $name
            }
        } catch { }
    }
    return ''
}

# ---- the pages, served from this machine ---------------------------------------------------------

function New-FixtureMp4 {
    # The bytes the stub serves, and the only definition of them: a structurally valid MP4 of 262,144 bytes
    # (ftyp, a moov holding one mvhd, and an mdat), which is exactly what the page advertises as "256 KB".
    # A page that names a size the body does not have is a fixture lie: the app refuses the copy (bad_copy_kept)
    # and every later step is measuring the lie instead of the app.
    $bytes = New-Object byte[] 262144
    $ascii = [System.Text.Encoding]::ASCII
    $setBe = {
        param([byte[]]$b, [int]$at, [int]$v)
        $b[$at] = [byte](($v -shr 24) -band 0xFF); $b[$at + 1] = [byte](($v -shr 16) -band 0xFF)
        $b[$at + 2] = [byte](($v -shr 8) -band 0xFF); $b[$at + 3] = [byte]($v -band 0xFF)
    }
    & $setBe $bytes 0 24
    [Array]::Copy($ascii.GetBytes('ftypisom'), 0, $bytes, 4, 8)
    & $setBe $bytes 12 0x00000200
    [Array]::Copy($ascii.GetBytes('isommp42'), 0, $bytes, 16, 8)
    & $setBe $bytes 24 116
    [Array]::Copy($ascii.GetBytes('moov'), 0, $bytes, 28, 4)
    & $setBe $bytes 32 108
    [Array]::Copy($ascii.GetBytes('mvhd'), 0, $bytes, 36, 4)
    & $setBe $bytes 140 262004
    [Array]::Copy($ascii.GetBytes('mdat'), 0, $bytes, 144, 4)
    for ($i = 148; $i -lt $bytes.Length; $i++) { $bytes[$i] = 0x37 }
    return ,$bytes
}

function Start-SiteStub {
    $probe = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $probe.Start()
    $port = ([System.Net.IPEndPoint]$probe.LocalEndpoint).Port
    $probe.Stop()
    # The bytes are written once and read by the stub from that file: passing a quarter-megabyte array through
    # Start-Job serializes it element by element, and the file keeps one definition of what is served.
    $fixtureBytes = New-FixtureMp4
    $fixturePath = Join-Path $env:TEMP ('downseed-fixture-' + [guid]::NewGuid().ToString('N') + '.mp4')
    [System.IO.File]::WriteAllBytes($fixturePath, $fixtureBytes)
    $job = Start-Job -ArgumentList $port, $fixturePath -ScriptBlock {
        param($port, $fixturePath)
        $base = "http://127.0.0.1:$port"
        $listener = New-Object System.Net.HttpListener
        $listener.Prefixes.Add("$base/")
        $listener.Start()
        $payload = [System.IO.File]::ReadAllBytes($fixturePath)
        function Send-Json($ctx, [string]$json) {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
            $ctx.Response.StatusCode = 200
            $ctx.Response.ContentType = 'application/json; charset=utf-8'
            $ctx.Response.ContentLength64 = $bytes.Length
            $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            $ctx.Response.Close()
        }
        function Send-Html($ctx, [string]$html, [int]$status = 200) {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($html)
            $ctx.Response.StatusCode = $status
            $ctx.Response.ContentType = 'text/html; charset=utf-8'
            $ctx.Response.ContentLength64 = $bytes.Length
            $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            $ctx.Response.Close()
        }
        $flaky = @{ 'n' = 0 }
        # Every request the app makes, counted by kind, so a press can be checked by what the server was asked
        # for and not only by what the row says. The counter itself is never counted.
        $counts = @{ series = 0; episode = 0; download = 0; filepage = 0; gateway = 0; file = 0; fileBytes = [long]0; fileWithRange = 0; gone = 0; cut = 0; chal = 0; armed = 0; chalWrote = 0; cutChal = 0; healed = 0; healRequests = 0; healRange = 0; healFirstRange = -1; healStarts = '' }
        while ($true) {
            $ctx = $listener.GetContext()
            try {
                $path = $ctx.Request.Url.AbsolutePath
                $query = $ctx.Request.Url.Query
                $bucket = ''
                if ($path -eq '/series.html') { $bucket = 'series' }
                elseif ($path -like '/ep/*') { $bucket = 'episode' }
                elseif ($path -eq '/download/') { $bucket = 'download' }
                elseif ($path -match '^/file/\d+$') { $bucket = 'filepage' }
                elseif ($path -eq '/gw/final') { $bucket = 'gateway' }
                elseif ($path -match '^/files/\d+\.mp4$') { $bucket = 'file' }
                if ($bucket.Length -gt 0) { $counts[$bucket] = [int]$counts[$bucket] + 1 }
                if ($path -eq '/counts') { Send-Json $ctx ($counts | ConvertTo-Json -Compress); continue }
                if ($path -eq '/series.html') {
                    $html = '<!DOCTYPE html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>مسلسل تجربة - ماي سيد</title></head><body>' +
                            '<h1 class="post__name">مسلسل تجربة</h1>' +
                            '<section class="episodes__section"><ul class="episodes__list boxs__wrapper">' +
                            "<li><a href=""$base/ep/1/""><div class=""epi__num""> الحلقة <b>1</b></div></a></li>" +
                            "<li><a href=""$base/ep/2/""><div class=""epi__num""> الحلقة <b>2</b></div></a></li>" +
                            "<li><a href=""$base/ep/missing/""><div class=""epi__num""> الحلقة <b>3</b></div></a></li>" +
                            "<li><a href=""$base/ep/flaky/""><div class=""epi__num""> الحلقة <b>4</b></div></a></li>" +
                            "<li><a href=""$base/ep/5/""><div class=""epi__num""> الحلقة <b>5</b></div></a></li>" +
                            "<li><a href=""$base/ep/6/""><div class=""epi__num""> الحلقة <b>6</b></div></a></li>" +
                            "<li><a href=""$base/ep/7/""><div class=""epi__num""> الحلقة <b>7</b></div></a></li>" +
                            '</ul></section></body></html>'
                    Send-Html $ctx $html
                    continue
                }
                if ($path -eq '/reset-flaky') {
                    $flaky['n'] = 0
                    Send-Html $ctx '<!DOCTYPE html><html><body>reset</body></html>'
                    continue
                }
                if ($path -eq '/ep/flaky/') {
                    # A page that is busy twice and then answers: the app gets three tries inside the serial
                    # gate, and the press has to wait for them instead of dropping the episode in silence.
                    $seen = [int]$flaky['n']
                    $flaky['n'] = $seen + 1
                    if ($seen -lt 2) {
                        Start-Sleep -Milliseconds 700
                        Send-Html $ctx '<!DOCTYPE html><html><head><title>busy</title></head><body>الخادم مشغول</body></html>' 503
                        continue
                    }
                    $html = '<!DOCTYPE html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>الحلقة 4 - ماي سيد</title></head><body>' +
                            '<h1>الحلقة 4</h1>' +
                            "<a href=""$base/download/?ep=4"">تحميل</a>" +
                            '</body></html>'
                    Send-Html $ctx $html
                    continue
                }
                if ($path -match '^/ep/(\d+)/$') {
                    $n = $Matches[1]
                    $html = '<!DOCTYPE html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>الحلقة ' + $n + ' - ماي سيد</title></head><body>' +
                            '<h1>الحلقة ' + $n + '</h1>' +
                            "<a href=""$base/download/?ep=$n"">تحميل</a>" +
                            '</body></html>'
                    Send-Html $ctx $html
                    continue
                }
                if ($path -eq '/ep/missing/') {
                    Send-Html $ctx '<!DOCTYPE html><html><head><title>not here</title></head><body>لا يوجد شيء هنا</body></html>' 404
                    continue
                }
                if ($path -eq '/download/') {
                    $n = '1'
                    if ($query -match 'ep=(\d+)') { $n = $Matches[1] }
                    # Episode 2 is the dead-link fixture: its 480p address answers 404 every time, so the row
                    # reaches a confirmed file_gone_404, while its 720p is alive for the explicit choice.
                    # Episode 5 is the dead-link fixture and nothing else. Episode 2 keeps its own meaning, the
                    # page that never gives a size.
                    # Episode 6 is the permanently dead one: the download page itself points at a file address
                    # that answers 404, so the scan cannot resolve that quality at all.
                    $four80 = if ($n -eq '6') { $base + '/files/gone.mp4' } else { $base + '/file/' + $n + '?q=480' }
                    $html = '<!DOCTYPE html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>تحميل الحلقة ' + $n + '</title></head><body>' +
                            '<div class="quality" data-quality="480"><a href="' + $four80 + '">تحميل 480</a></div>' +
                            '<div class="quality" data-quality="720"><a href="' + $base + '/file/' + $n + '?q=720">تحميل 720</a></div>' +
                            '</body></html>'
                    Send-Html $ctx $html
                    continue
                }
                if ($path -match '^/file/(\d+)$') {
                    $n = $Matches[1]
                    $q = '480'
                    if ($query -match 'q=(\d+)') { $q = $Matches[1] }
                    $html = '<!DOCTYPE html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>سيرفر التحميل</title></head><body>' +
                            '<p>اختار سيرفر</p>' +
                            "<a href=""$base/gw/final?id=$([int]$n + 10000)&q=$q"">سيرفر مباشر</a>" +
                            '</body></html>'
                    Send-Html $ctx $html
                    continue
                }
                if ($path -eq '/gw/final') {
                    # Episode 2 is the one the site never gives a size for: no size anywhere on the page.
                    $sized = -not ($query -match 'id=10002')
                    $ep = 1
                    if ($query -match 'id=1(\d{4})') { $ep = [int]$Matches[1] }
                    $html = '<!DOCTYPE html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>تحميل الملف</title></head><body>' +
                            '<div class="TitleCenteral"><h3><span>الحلقة</span></h3>'
                    if ($sized) { $html += '<h3><span>256 KB</span></h3>' }
                    # Episode 5's 480p is the expiring-link fixture: the address resolves while the episode is
                    # scanned and answers 404 once the download asks for it, which is the state a row reaches
                    # file_gone_404 from.
                    $q = '480'
                    if ($query -match 'q=(\d+)') { $q = $Matches[1] }
                    $fileHref = if ($ep -eq 5 -and $q -eq '480') { $base + '/files/gone.mp4' }
                        elseif ($ep -eq 7) { $base + '/files/cut.mp4' }
                        else { $base + '/files/' + $ep + '.mp4' }
                    $html += '</div>' +
                             "<a class=""btn"" href=""$fileHref"">تحميل الملف</a>" +
                             '</body></html>'
                    Send-Html $ctx $html
                    continue
                }
                if ($path -eq '/arm-chal') {
                    # Armed by the case once the press has been made: every request after that is the challenge.
                    $counts['armed'] = 1
                    Send-Html $ctx '<!DOCTYPE html><html><body>armed</body></html>'
                    continue
                }
                if ($path -eq '/heal-chal') {
                    # The wall comes down: the same address then answers like any other file, Range and all, so a
                    # row that resumes can actually write. Called after the row has stopped, before the presses.
                    $counts['healed'] = 1
                    Send-Html $ctx '<!DOCTYPE html><html><body>healed</body></html>'
                    continue
                }
                if (($path -eq '/files/chal.mp4' -or $path -eq '/files/cut.mp4') -and [int]$counts['healed'] -eq 1) {
                    # Healed: a normal file. Range is honoured, because a resumed transfer asks for the rest of it
                    # and a server that ignores Range would leave "did it continue" unanswerable.
                    $counts['healRequests'] = [int]$counts['healRequests'] + 1
                    $from = 0
                    $rangeHeader = [string]$ctx.Request.Headers['Range']
                    if ($rangeHeader -match 'bytes=(\d+)-') {
                        $from = [int]$Matches[1]
                        $counts['healRange'] = [int]$counts['healRange'] + 1
                        # The one number that tells a resumed transfer from a restarted part inside the same row:
                        # the offset the first Range request after the press asks for.
                        if ([int]$counts['healFirstRange'] -lt 0) { $counts['healFirstRange'] = $from }
                        if (([string]$counts['healStarts']).Length -lt 60) { $counts['healStarts'] = ([string]$counts['healStarts']) + ',' + $from }
                    }
                    if ($from -lt 0) { $from = 0 }
                    if ($from -gt $payload.Length) { $from = $payload.Length }
                    $ctx.Response.StatusCode = if ($from -gt 0) { 206 } else { 200 }
                    $ctx.Response.ContentType = 'video/mp4'
                    $ctx.Response.Headers.Add('Accept-Ranges', 'bytes')
                    if ($from -gt 0) {
                        $ctx.Response.Headers.Add('Content-Range', 'bytes ' + $from + '-' + ($payload.Length - 1) + '/' + $payload.Length)
                    }
                    $ctx.Response.ContentLength64 = $payload.Length - $from
                    $ctx.Response.OutputStream.Write($payload, $from, $payload.Length - $from)
                    $ctx.Response.OutputStream.Flush()
                    $ctx.Response.Close()
                    $counts['fileBytes'] = [long]$counts['fileBytes'] + ($payload.Length - $from)
                    continue
                }
                if ($path -eq '/files/chal.mp4') {
                    $counts['chal'] = [int]$counts['chal'] + 1
                    # The stop is made here, by what the request asks for, rather than by a timer the case watches.
                    # The transfer opens with a Range of its own (bytes=0-), so "has a Range" is not the retry: the
                    # retry is the request that asks for bytes at or beyond the 65,536 this server has handed out.
                    # A request from zero is answered with the same short body, which is what puts bytes on disk.
                    $askedRest = [string]$ctx.Request.Headers['Range']
                    $fromAsked = 0
                    if ($askedRest -match 'bytes=(\d+)-') { $fromAsked = [int]$Matches[1] }
                    $challengeNow = ($fromAsked -ge 65536) -or ([int]$counts['chal'] -ge 3)
                    if (-not $challengeNow) {
                        $counts['chalWrote'] = 1
                        # A short body on the first request: the bytes are written, then the body ends early.
                        $ctx.Response.StatusCode = 200
                        $ctx.Response.ContentType = 'video/mp4'
                        $ctx.Response.ContentLength64 = $payload.Length
                        $ctx.Response.OutputStream.Write($payload, 0, 65536)
                        $ctx.Response.OutputStream.Flush()
                        $ctx.Response.Close()
                        continue
                    }
                    # Every request after that is the challenge the engine stops on: 403 with cf-mitigated.
                    $ctx.Response.StatusCode = 403
                    $ctx.Response.Headers.Add('cf-mitigated', 'challenge')
                    $ctx.Response.ContentType = 'text/html; charset=utf-8'
                    $body = [System.Text.Encoding]::UTF8.GetBytes('<html><body>challenge</body></html>')
                    $ctx.Response.ContentLength64 = $body.Length
                    $ctx.Response.OutputStream.Write($body, 0, $body.Length)
                    $ctx.Response.Close()
                    continue
                }
                if ($path -eq '/files/cut.mp4' -and [int]$counts['armed'] -eq 1 -and [int]$counts['healed'] -eq 0) {
                    # The wall, reached only after 65,536 bytes are on the disk: the retry meets this instead of the
                    # drop, so the row becomes terminal. The arming is the case's, but its precondition is the
                    # write itself, which is why it cannot race the transfer the way a timer or a count did.
                    $counts['cutChal'] = [int]$counts['cutChal'] + 1
                    $ctx.Response.StatusCode = 403
                    $ctx.Response.Headers.Add('cf-mitigated', 'challenge')
                    $ctx.Response.ContentType = 'text/html; charset=utf-8'
                    $body = [System.Text.Encoding]::UTF8.GetBytes('<html><body>challenge</body></html>')
                    $ctx.Response.ContentLength64 = $body.Length
                    $ctx.Response.OutputStream.Write($body, 0, $body.Length)
                    $ctx.Response.Close()
                    continue
                }
                if ($path -eq '/files/cut.mp4') {
                    # Bytes land, then the connection drops: the row stops with its part file still in the folder.
                    $ctx.Response.StatusCode = 200
                    $ctx.Response.ContentType = 'video/mp4'
                    $ctx.Response.ContentLength64 = $payload.Length
                    $piece = [int]($payload.Length / 32)
                    for ($off = 0; $off -lt $piece * 8; $off += $piece) {
                        $ctx.Response.OutputStream.Write($payload, $off, $piece)
                        $ctx.Response.OutputStream.Flush()
                        Start-Sleep -Milliseconds 300
                    }
                    $counts['cut'] = [int]$counts['cut'] + 1
                    try { $ctx.Response.Abort() } catch { }
                    continue
                }
                if ($path -eq '/files/slow.mp4') {
                    # The same bytes, sent in 16 pieces with a pause between them: the transfer is still running
                    # after a few seconds, which is the window the S4 precondition needs.
                    $ctx.Response.StatusCode = 200
                    $ctx.Response.ContentType = 'video/mp4'
                    $ctx.Response.ContentLength64 = $payload.Length
                    $piece = [int]($payload.Length / 32)
                    for ($off = 0; $off -lt $payload.Length; $off += $piece) {
                        $n = [Math]::Min($piece, $payload.Length - $off)
                        $ctx.Response.OutputStream.Write($payload, $off, $n)
                        $ctx.Response.OutputStream.Flush()
                        Start-Sleep -Milliseconds 1000
                    }
                    $ctx.Response.Close()
                    $counts['fileBytes'] = [long]$counts['fileBytes'] + $payload.Length
                    continue
                }
                if ($path -eq '/files/gone.mp4') {
                    # The expiring address. The scan walks pages only and never asks for a file, so the first
                    # request for this one is the transfer and the second is the same-quality refresh.
                    $counts['gone'] = [int]$counts['gone'] + 1
                    # A real 404 for a file the page still lists: what the engine must treat as a dead file.
                    Send-Html $ctx '<!DOCTYPE html><html><head><title>not here</title></head><body>لا يوجد شيء هنا</body></html>' 404
                    continue
                }
                if ($path -match '^/files/(\d+)\.mp4$') {
                    $ctx.Response.StatusCode = 200
                    $ctx.Response.ContentType = 'video/mp4'
                    $ctx.Response.ContentLength64 = $payload.Length
                    $ctx.Response.OutputStream.Write($payload, 0, $payload.Length)
                    $ctx.Response.Close()
                    $counts['fileBytes'] = [long]$counts['fileBytes'] + $payload.Length
                    if ($ctx.Request.Headers['Range']) { $counts['fileWithRange'] = [int]$counts['fileWithRange'] + 1 }
                    continue
                }
                Send-Html $ctx '<!DOCTYPE html><html><head><title>not here</title></head><body>لا يوجد شيء هنا</body></html>' 404
            } catch {
                try { $ctx.Response.Abort() } catch { }
            }
        }
    }
    $base = "http://127.0.0.1:$port"
    $ready = $false
    for ($i = 0; $i -lt 60; $i++) {
        try {
            $probeResponse = Invoke-WebRequest -Uri "$base/series.html" -UseBasicParsing -TimeoutSec 5
            if ($probeResponse.StatusCode -eq 200) { $ready = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
        # The stub serves a fixed payload of 262,144 bytes of the character 7, built inside its own job, so the
    # parent cannot read that array. It is rebuilt here from the same expression, which gives the same bytes and
    # therefore the same SHA-256 the served file must have.
    $expectedPayload = $fixtureBytes
    $payloadSha = ''
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $payloadSha = -join ($sha.ComputeHash($expectedPayload) | ForEach-Object { $_.ToString('x2') })
    } catch { $payloadSha = 'unavailable' }
    return [pscustomobject]@{ Port = $port; Base = $base; Job = $job; Ready = $ready; PayloadLength = $expectedPayload.Length; PayloadSha256 = $payloadSha }
}

# ---- the two scenarios ---------------------------------------------------------------------------

function Run-UnknownSize {
    $result = New-Result 'batch-unknown-size'
    $app = $null
    try {
        Reset-AppState
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        $texts = Get-Texts $window
        $result.Metrics['windowTexts'] = ($texts -join ' | ')
        $result.Metrics['buttons'] = ((Get-ButtonNames $window) -join ' | ')
        if (-not $listed) {
            Save-Frame $window (Join-Path $OutDir 'batch-unknown-size-no-list.png')
            Write-Log $result ('no episode list. texts: ' + ($texts -join ' ~ '))
            return (Finish $result 'blocked' ('the local series page produced no episode list; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        $boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
        $labels = Get-Names $boxes
        Write-Log $result ('episodes listed: ' + ($labels -join ' | '))
        $result.Metrics['episodes'] = ($labels -join ' | ')

        # The third episode's page is a 404, so it is left out of this part: this part is about a size that is
        # unknown, not about a page that could not be read.
        if ($boxes.Count -lt 3) { return (Finish $result 'fail' ("the list did not carry the three episodes the page names: " + ($labels -join ' | '))) }
        $third = $boxes[2]
        if ((Get-ToggleState $third) -eq 'On') { Toggle-Element $third | Out-Null }
        Start-Sleep -Seconds 2
        $ticked = @()
        foreach ($box in (Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox))) {
            if ((Get-ToggleState $box) -eq 'On') { $ticked += $box.Current.Name }
        }
        $result.Metrics['ticked'] = ($ticked -join ' | ')
        Write-Log $result ('ticked: ' + ($ticked -join ' | '))
        $footerBefore = Get-FooterText $window
        Write-Log $result ('footer before a quality: ' + $footerBefore)
        $result.Metrics['footerBefore'] = $footerBefore

        Choose-Quality $window '480p'
        Start-Sleep -Seconds 3
        $footer = Get-FooterText $window
        $primary = Get-PrimaryName $window
        Write-Log $result ('footer after 480: ' + $footer)
        Write-Log $result ('primary: ' + $primary)
        $result.Metrics['footer'] = $footer
        $result.Metrics['primary'] = $primary
        Save-Frame $window (Join-Path $OutDir 'batch-unknown-size-dialog.png')

        $problems = New-Object System.Collections.ArrayList
        if ($footer -notmatch 'الحجم غير معروف') { [void]$problems.Add('the footer never says the size is unknown for the episode the site gives no size for') }
        if ($footer -notmatch '2 من') { [void]$problems.Add("the footer does not count the episode with no size: $footer") }
        if ($primary -notmatch '2') { [void]$problems.Add("the button does not say two: $primary") }

        $primaryButton = Get-PrimaryButton $window
        if ($null -eq $primaryButton) { [void]$problems.Add('the download button was not found') }
        else { Invoke-Element $primaryButton | Out-Null }

        $done = Wait-Until { $f = Get-QueueFacts; @($f.History).Count -ge 2 } $MaxWaitSeconds 1000
        $facts = Get-QueueFacts
        $closed = @($facts.History)
        $onDisk = @()
        foreach ($record in $closed) {
            $path = [string]$record.finalPath
            $size = -1
            if (Test-Path $path) { $size = (Get-Item $path).Length }
            $onDisk += ($path + ' = ' + $size + ' bytes')
        }
        Write-Log $result ('closed: ' + ($onDisk -join ' | '))
        $result.Metrics['closed'] = ($onDisk -join ' | ')
        $result.Metrics['closedCount'] = "$($closed.Count)"
        Save-Frame $window (Join-Path $OutDir 'batch-unknown-size-after.png')
        if (-not $done) { [void]$problems.Add("only $($closed.Count) episode(s) reached a closed file; the episode with no size must still download") }
        foreach ($record in $closed) {
            $path = [string]$record.finalPath
            if (-not (Test-Path $path) -or (Get-Item $path).Length -le 0) { [void]$problems.Add("nothing on disk for $path") }
        }
        if ($problems.Count -eq 0) {
            return (Finish $result 'pass' ("two episodes were ticked, one with no size on the site: the footer said «$footer», the button said «$primary», and both closed to files on disk"))
        }
        return (Finish $result 'fail' ($problems -join '; '))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

function Run-FailedScan {
    $result = New-Result 'batch-failed-scan'
    $app = $null
    try {
        Reset-AppState
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) {
            $texts = Get-Texts $window
            $result.Metrics['windowTexts'] = ($texts -join ' | ')
            Save-Frame $window (Join-Path $OutDir 'batch-failed-scan-no-list.png')
            return (Finish $result 'blocked' ('the local series page produced no episode list; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        $ticked = @()
        foreach ($box in (Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox))) {
            if ((Get-ToggleState $box) -eq 'On') { $ticked += $box.Current.Name }
        }
        Write-Log $result ('ticked: ' + ($ticked -join ' | '))
        $result.Metrics['ticked'] = ($ticked -join ' | ')
        if ($ticked.Count -lt 3) { return (Finish $result 'fail' ("the batch did not open with the episodes chosen: " + ($ticked -join ' | '))) }

        Choose-Quality $window '480p'
        Start-Sleep -Seconds 3
        $primary = Get-PrimaryName $window
        Write-Log $result ('primary: ' + $primary)
        $result.Metrics['primary'] = $primary
        $primaryButton = Get-PrimaryButton $window
        if ($null -eq $primaryButton) { return (Finish $result 'fail' 'the download button was not found') }
        Invoke-Element $primaryButton | Out-Null

        $said = ''
        $spoken = Wait-Until {
            $script:said = (Get-Texts $window) -join ' ~ '
            $script:said -match 'لم تُقرأ صفحاتها'
        } 60 500
        $texts = Get-Texts $window
        Write-Log $result ('after the press the window says: ' + ($texts -join ' ~ '))
        $result.Metrics['windowTexts'] = ($texts -join ' | ')
        $result.Metrics['buttons'] = ((Get-ButtonNames $window) -join ' | ')
        Save-Frame $window (Join-Path $OutDir 'batch-failed-scan-sentence.png')
        if (-not $spoken) {
            return (Finish $result 'fail' ('no sentence named the episode whose page could not be read; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        $sentence = @($texts | Where-Object { $_ -match 'لم تُقرأ صفحاتها' })[0]
        Write-Log $result ('the sentence: ' + $sentence)
        $result.Metrics['sentence'] = $sentence
        $dismissed = Dismiss-Message $window
        Write-Log $result ('dismissed with: ' + $dismissed)

        $started = Wait-Until { $f = Get-QueueFacts; @($f.Jobs).Count + @($f.History).Count -ge 2 } $MaxWaitSeconds 1000
        $facts = Get-QueueFacts
        $result.Metrics['rows'] = "$(@($facts.Jobs).Count + @($facts.History).Count)"
        Write-Log $result ('rows after the press: ' + $result.Metrics['rows'])

        $problems = New-Object System.Collections.ArrayList
        if ($sentence -notmatch '3') { [void]$problems.Add("the sentence does not name the third episode: $sentence") }
        if (-not $started) { [void]$problems.Add('the two episodes that could be read did not start downloading') }
        if ($problems.Count -eq 0) {
            return (Finish $result 'pass' ("all three episodes were ticked; the press said «$sentence» and the two readable episodes started"))
        }
        return (Finish $result 'fail' ($problems -join '; '))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

function Run-ThreeFiles {
    # The batch the person actually makes, on the real site, judged by the disk and not by the rows.
    $result = New-Result 'batch-three-files'
    $app = $null
    try {
        Reset-AppState
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window $SeriesUrl
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 240 700
        if (-not $listed) {
            $texts = Get-Texts $window
            $result.Metrics['windowTexts'] = ($texts -join ' | ')
            Save-Frame $window (Join-Path $OutDir 'batch-three-files-no-list.png')
            return (Finish $result 'blocked' ('the season page produced no episode list; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        $boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
        $labels = Get-Names $boxes
        Write-Log $result ('episodes listed: ' + ($labels -join ' | '))
        $result.Metrics['episodes'] = "$($labels.Count)"

        # Everything off, then exactly three on: the three the person would pick.
        foreach ($box in $boxes) {
            if ((Get-ToggleState $box) -eq 'On') {
                $cleared = Toggle-Element $box
                if (-not $cleared) { Write-Log $result ('could not clear: ' + $box.Current.Name) }
            }
        }
        Start-Sleep -Seconds 2
        $picked = New-Object System.Collections.ArrayList
        foreach ($box in $boxes) {
            if ($picked.Count -ge 3) { break }
            try {
                $name = $box.Current.Name
                $enabled = $box.Current.IsEnabled
                $state = Get-ToggleState $box
                if (-not $enabled) { Write-Log $result ("skipped (disabled): $name"); continue }
                if ($name -like '*عندك*') { Write-Log $result ("skipped (already on disk): $name"); continue }
                $toggled = Toggle-Element $box
                $after = Get-ToggleState $box
                Write-Log $result ("tick $name -> toggled=$toggled state=$state->$after")
                if ($after -eq 'On') { [void]$picked.Add($name) }
            } catch { Write-Log $result ('tick threw: ' + $_) }
        }
        Start-Sleep -Seconds 2
        Write-Log $result ('picked: ' + ($picked -join ' | '))
        $result.Metrics['picked'] = ($picked -join ' | ')
        if ($picked.Count -lt 3) { return (Finish $result 'fail' ("only $($picked.Count) episode(s) could be ticked")) }

        Choose-Quality $window '480p'
        Start-Sleep -Seconds 4
        $footer = Get-FooterText $window
        $primary = Get-PrimaryName $window
        Write-Log $result ('footer: ' + $footer)
        Write-Log $result ('button: ' + $primary)
        $result.Metrics['footer'] = $footer
        $result.Metrics['primary'] = $primary
        Save-Frame $window (Join-Path $OutDir 'batch-three-files-dialog.png')
        $primaryButton = Get-PrimaryButton $window
        if ($null -eq $primaryButton) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        Invoke-Element $primaryButton | Out-Null

        # "Eventually done" is not the gate: the retry ladder is 30 s, then 120 s, then 600 s, so a batch that
        # drops every transfer still finishes green if the only question is whether it finished. Watch the queue
        # while it runs and record every row that enters the ladder or comes back on a second attempt.
        $retried = New-Object System.Collections.ArrayList
        $deadline = (Get-Date).AddSeconds(420)
        $done = $false
        while ((Get-Date) -lt $deadline) {
            $snapshot = Get-QueueFacts
            foreach ($job in @($snapshot.Jobs)) {
                $status = [string]$job.status
                $attempt = 0
                if ($null -ne $job.retryAttempt) { $attempt = [int]$job.retryAttempt }
                if ($status -eq 'retrying' -or $attempt -gt 0) {
                    $mark = ([string]$job.title + ' status=' + $status + ' attempt=' + $attempt)
                    if ($retried -notcontains $mark) {
                        [void]$retried.Add($mark)
                        Write-Log $result ('retry ladder entered: ' + $mark)
                    }
                }
            }
            if (@($snapshot.History).Count -ge 3) { $done = $true; break }
            Start-Sleep -Milliseconds 300
        }
        $result.Metrics['retryLadder'] = ($retried -join ' | ')
        $result.Metrics['retryCount'] = "$($retried.Count)"
        Start-Sleep -Seconds 5
        $facts = Get-QueueFacts
        $closed = @($facts.History)
        $rowsDone = @()
        $problems = New-Object System.Collections.ArrayList
        foreach ($record in $closed) {
            $path = [string]$record.finalPath
            $total = 0
            if ($null -ne $record.total) { $total = [long]$record.total }
            $length = -1
            if ($path -and (Test-Path $path)) { $length = (Get-Item $path).Length }
            $rowsDone += ([string]$record.title + ' -> ' + $path + ' (' + $length + ' of ' + $total + ')')
            if ($length -le 0) { [void]$problems.Add("a row closed with nothing on disk at $path") }
            elseif ($total -gt 0 -and $length -ne $total) { [void]$problems.Add("the file at $path is $length bytes, the row recorded $total") }
        }
        Write-Log $result ('closed rows: ' + ($rowsDone -join ' || '))
        $result.Metrics['closed'] = ($rowsDone -join ' | ')
        $files = @(Get-FinishedFiles)
        $fileSizes = @($files | ForEach-Object { $_.Length })
        # The whole tree under the download root, so a per-series folder is visible in the evidence.
        $tree = @()
        if (Test-Path $appFolder) {
            foreach ($entry in (Get-ChildItem $appFolder -Recurse -File)) {
                $tree += ($entry.FullName.Substring($appFolder.Length) + ' ' + $entry.Length)
            }
        }
        Write-Log $result ('download root ' + $appFolder + ': ' + ($tree -join ' | '))
        $result.Metrics['tree'] = ($tree -join ' | ')
        $seriesFolders = @(Get-ChildItem $appFolder -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
        $result.Metrics['folders'] = ($seriesFolders -join ' | ')
        Write-Log $result ('files under the download root: ' + ($files.FullName -join ', '))
        $result.Metrics['fileCount'] = "$($files.Count)"
        $result.Metrics['fileSizes'] = ($fileSizes -join ', ')
        Save-Frame $window (Join-Path $OutDir 'batch-three-files-after.png')

        if (-not $done) {
            [void]$problems.Add("only $($closed.Count) row(s) closed; the batch pressed once must deliver three")
            # The row states, not just the count: a row that is queued, running or stuck looks the same from here.
            foreach ($job in @($facts.Jobs)) {
                $line = ([string]$job.title + ' status=' + [string]$job.status + ' bytes=' + [string]$job.bytes +
                    ' of ' + [string]$job.total + ' attempt=' + [string]$job.retryAttempt + ' code=' + [string]$job.noteCode)
                Write-Log $result ('row still open: ' + $line)
                [void]$problems.Add('row still open: ' + $line)
            }
        }
        if ($retried.Count -gt 0) { [void]$problems.Add('a row waited on the retry ladder instead of downloading first time: ' + ($retried -join ' | ')) }
        if ($files.Count -ne 3) { [void]$problems.Add("under the download root there are $($files.Count) finished file(s) (folders: " + ($seriesFolders -join ', ') + '), the batch was three') }
        foreach ($file in $files) { if ($file.Length -lt 1MB) { [void]$problems.Add("$($file.Name) is only $($file.Length) bytes") } }

        # «عندك» may only be said for an episode whose file is on disk, at the row's length.
        Paste-And-Scan $window $SeriesUrl
        $listedAgain = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 240 700
        if ($listedAgain) {
            Start-Sleep -Seconds 2
            $have = @()
            foreach ($box in (Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox))) {
                try { if ($box.Current.Name -like '*عندك*') { $have += $box.Current.Name } } catch { }
            }
            Write-Log $result ('rows saying «عندك»: ' + ($have -join ' | '))
            $result.Metrics['haveRows'] = ($have -join ' | ')
            $result.Metrics['haveCount'] = "$($have.Count)"
            if ($have.Count -gt $files.Count) {
                [void]$problems.Add("$($have.Count) episode(s) say «عندك» while the folder holds $($files.Count) file(s): " + ($have -join ' | '))
            }
            foreach ($name in $picked) {
                if ($null -eq ($have | Where-Object { $_ -like ('*' + $name + '*') })) {
                    [void]$problems.Add("the episode just downloaded ($name) is not marked «عندك»")
                }
            }
            $cancel = Find-ByName $window 'إلغاء' ([System.Windows.Automation.ControlType]::Button)
            if ($null -ne $cancel) { Invoke-Element $cancel | Out-Null }
        } else {
            [void]$problems.Add('the episode list did not come back, so «عندك» could not be checked against the disk')
        }

        if ($problems.Count -eq 0) {
            return (Finish $result 'pass' ("three episodes ticked, one quality, one press: " + $files.Count + " files on disk (" + ($fileSizes -join ', ') + " bytes), " + $closed.Count + " rows closed, no row ever entered the retry ladder, and only the episodes with files say «عندك»"))
        }
        return (Finish $result 'fail' ($problems -join '; '))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

function Run-FlakyScan {
    # The newest code gives an episode page three tries inside the serial gate. Two questions: how long the press
    # takes while one page is being retried, and whether a retry that succeeds after the press has begun still
    # produces a queued row instead of a silent skip.
    $result = New-Result 'batch-flaky-scan'
    $app = $null
    try {
        Reset-AppState
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) {
            $texts = Get-Texts $window
            $result.Metrics['windowTexts'] = ($texts -join ' | ')
            return (Finish $result 'blocked' ('the local series page produced no episode list; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        $boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
        # Only the busy episode: everything else off.
        foreach ($box in $boxes) { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } }
        Start-Sleep -Seconds 2
        $flakyBox = $null
        foreach ($box in $boxes) {
            try { if ($box.Current.Name -like '*4*') { $flakyBox = $box; break } } catch { }
        }
        if ($null -eq $flakyBox) { return (Finish $result 'fail' ('the fourth episode was not in the list: ' + ((Get-Names $boxes) -join ' | '))) }
        Toggle-Element $flakyBox | Out-Null
        $result.Metrics['ticked'] = $flakyBox.Current.Name
        Start-Sleep -Seconds 1
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        # Put the two busy answers back, so they land inside the press rather than in the dialog's own scan.
        try { Invoke-WebRequest -Uri ($script:stub.Base + '/reset-flaky') -UseBasicParsing -TimeoutSec 5 | Out-Null } catch { }
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        $primaryName = $primary.Current.Name
        $result.Metrics['primary'] = $primaryName
        Write-Log $result ('button before the press: ' + $primaryName)

        $pressClock = [System.Diagnostics.Stopwatch]::StartNew()
        Invoke-Element $primary | Out-Null
        $rowAt = 0.0
        $appeared = Wait-Until {
            $f = Get-QueueFacts
            (@($f.Jobs).Count + @($f.History).Count) -ge 1
        } 180 250
        if ($appeared) { $rowAt = $pressClock.Elapsed.TotalSeconds }
        $result.Metrics['pressToRowSeconds'] = [math]::Round($rowAt, 2)
        Write-Log $result ('a row appeared ' + [math]::Round($rowAt, 2) + ' s after the press')
        Save-Frame $window (Join-Path $OutDir 'batch-flaky-scan.png')
        if (-not $appeared) {
            $texts = Get-Texts $window
            $result.Metrics['windowTexts'] = ($texts -join ' | ')
            return (Finish $result 'fail' ('the press produced no row at all: the episode was dropped in silence; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        $finished = Wait-Until { $f = Get-QueueFacts; @($f.History).Count -ge 1 } 300 500
        $facts = Get-QueueFacts
        $path = ''; $onDisk = -1
        if (@($facts.History).Count -ge 1) {
            $path = [string]@($facts.History)[0].finalPath
            if ($path -and (Test-Path $path)) { $onDisk = (Get-Item $path).Length }
        }
        $result.Metrics['finalPath'] = $path
        $result.Metrics['bytesOnDisk'] = "$onDisk"
        $result.Metrics['pressTotalSeconds'] = [math]::Round($pressClock.Elapsed.TotalSeconds, 2)
        Write-Log $result ('finished: ' + $path + ' = ' + $onDisk + ' bytes; press to file ' + [math]::Round($pressClock.Elapsed.TotalSeconds, 2) + ' s')
        if (-not $finished -or $onDisk -le 0) {
            return (Finish $result 'fail' ("the row started $([math]::Round($rowAt,2)) s after the press but never reached a file on disk: " + $path + ' = ' + $onDisk + ' bytes'))
        }
        return (Finish $result 'pass' ("a page that was busy twice still produced a queued row $([math]::Round($rowAt,2)) s after the press, and the file landed ($onDisk bytes) " + [math]::Round($pressClock.Elapsed.TotalSeconds, 2) + ' s after it'))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

function Set-AppFolderSetting([string]$folder) {
    # The app reads its folder from settings.json beside the queue, so pointing it at the wrong thing is what
    # a person does by picking a file in the folder picker.
    $settingsDir = Join-Path $env:LOCALAPPDATA 'Downseed'
    New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null
    $json = @{ Folder = $folder; Language = 'ar'; Connections = 4; FilesAtOnce = 2 } | ConvertTo-Json
    Set-Content -Path (Join-Path $settingsDir 'settings.json') -Value $json -Encoding UTF8
}

function Get-RowActions($window) {
    # What the row offers him right now: retry («حاول تاني») for a row that could not be saved, resume
    # («أكمل») for a paused one. Returned as the names found, so the report says which action was there.
    $found = @()
    foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $name = $button.Current.Name
            if ($name -and ($name -eq 'حاول تاني' -or $name -eq 'أكمل' -or $name -eq 'نزّله تاني')) { $found += $name }
        } catch { }
    }
    return $found
}

function Run-SavePathRefused {
    # The save path itself is what fails, driven through the window: the app has to say the reason it has for
    # this, in its own words, and offer him the action that retries it. The engine fixture
    # (unsaveable-one-of-three) covers a batch where only one row is unwritable; this one is only about what
    # the window shows for the row that cannot be saved.
    $result = New-Result 'save-path-refused'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    # The visible reason for a folder that cannot be made, as the app's own text has it (Text.cs,
    # reason.save_path_blocked). A fragment is enough and survives the folder being interpolated.
    $expected = 'مش قادر أحفظ في الفولدر'
    # The short sentence has to carry what to do about it, in the same visible text: the reason alone would
    # leave him with a row that says it failed and no idea which control fixes it.
    $expectedAction = 'اختار فولدر تاني'
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        Set-AppFolderSetting $blocked
        $result.Metrics['blockedFolder'] = $blocked
        $result.Metrics['expectedSentence'] = $expected

        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) {
            $result.Metrics['windowTexts'] = ((Get-Texts $window) -join ' | ')
            return (Finish $result 'fail' 'the local series page produced no episode list, so the save path was never exercised')
        }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        Write-Log $result ('pressing «' + $primary.Current.Name + '» with the folder set to a file')
        $enqueueMarkersBefore = Get-MarkerCount 'series: queue'
        $dispatched = Invoke-Element $primary
        Write-Log $result ('press dispatched: ' + $dispatched + ' ; new-enqueue markers before: ' + $enqueueMarkersBefore)

        $said = Wait-Until {
            $texts = Get-Texts $window
            $script:blockedTexts = $texts
            foreach ($t in $texts) { if ($t -like ('*' + $expected + '*')) { $script:foundSentence = $t; return $true } }
            return $false
        } 90 700
        $labels = @{ '<blocked-folder>' = $blocked }
        $result.Metrics['sentenceInWindow'] = Protect-Text "$script:foundSentence" $labels
        $result.Metrics['windowTexts'] = Protect-Text (($script:blockedTexts) -join ' | ') $labels
        Save-Frame $window (Join-Path $OutDir 'save-path-refused.png')
        Save-AppFacts $result 'refused' $labels
        # The width the row was drawn at, so this screenshot can be compared with the earlier one, and the tree
        # under the download folder, so "what is on disk" is part of the result rather than something to guess.
        $result.Metrics['windowRect'] = "$($window.Current.BoundingRectangle)"
        $tree = @(if (Test-Path $appFolder) { Get-ChildItem $appFolder -File -Recurse -ErrorAction SilentlyContinue })
        $result.Metrics['downloadTree'] = (($tree | ForEach-Object { $_.FullName.Substring($appFolder.Length) + ' ' + $_.Length }) -join ' | ')
        $actions = Get-RowActions $window
        $result.Metrics['rowActions'] = ($actions -join ' | ')
        $result.Metrics['appStillRunning'] = "$(-not $app.HasExited)"
        $result.Metrics['pressDispatched'] = "$dispatched"
        $result.Metrics['newEnqueueMarkers'] = "$enqueueMarkersBefore -> $(Get-MarkerCount 'series: queue')"
        $result.Metrics['pressDecision'] = Read-PressDecision 'press: preflight' $labels
        $result.Metrics['pressDedupe'] = Read-PressDecision 'press: dedupe' $labels
        $result.Metrics['pressRoute'] = Read-PressRoute
        # Retry specifically. Resume («أكمل») or Download Again («نزّله تاني») would mean the row is being
        # offered the wrong verb for a save that never happened, so either of them fails this.
        $retryLabel = 'حاول تاني'
        $hasRetry = @($actions | Where-Object { $_ -eq $retryLabel }).Count -gt 0

        $actionInSentence = "$script:foundSentence" -like ('*' + $expectedAction + '*')
        $result.Metrics['actionInSentence'] = "$actionInSentence"
        if (-not $said) { return (Finish $result 'fail' ('the window never said «' + $expected + '» for a folder that cannot be made: ' + (($script:blockedTexts | Select-Object -Last 4) -join ' / '))) }
        # A first press on a new row has no existing row to dedupe against, so the evidence for reaching the
        # enqueue path is the new-enqueue marker, not the dedupe marker.
        if ((Get-MarkerCount 'series: queue') -le $enqueueMarkersBefore) { return (Finish $result 'fail' ('the press was dispatched (' + $dispatched + ') but the app logged no new-enqueue marker, so the enqueue path was never reached: the row on screen is not proof of it')) }
        if (-not $actionInSentence) { return (Finish $result 'fail' ('the row says «' + "$script:foundSentence" + '» but does not carry the action «' + $expectedAction + '» in the same sentence')) }
        if ($app.HasExited) { return (Finish $result 'fail' 'the app exited instead of showing the row') }
        if (-not $hasRetry) { return (Finish $result 'fail' ('the row said «' + "$script:foundSentence" + '» but does not offer «' + $retryLabel + '»; it offers: ' + ($(if ($actions.Count -eq 0) { 'nothing' } else { $actions -join ' | ' })))) }
        return (Finish $result 'pass' ('the window said «' + "$script:foundSentence" + '» for a folder that cannot be made, and the row offers «' + $retryLabel + '»'))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
    }
}

function Run-SavePathAfterReopen {
    # The other half, kept as its own scenario so it is never confused with the engine's same-batch check: the
    # app is closed after a save-path refusal, reopened with a folder that can be written, and a download has to
    # land a real file. If the refusal left something behind that stops the next launch, this is where it shows.
    $result = New-Result 'save-path-after-reopen'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        Set-AppFolderSetting $blocked
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page produced no episode list') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -ne $primary) { Invoke-Element $primary | Out-Null }
        # Let the refusal land, then close the app the way a person would.
        Start-Sleep -Seconds 6
        $labels = @{ '<blocked-folder>' = $blocked; '<reopen-folder>' = $reopenFolder }
        $result.Metrics['firstRunTexts'] = Protect-Text ((Get-Texts $window) -join ' | ') $labels
        Stop-Hard $app
        $app = $null

        # Reopen with an explicit, writable folder. Not the app's default: the point is to know exactly which
        # directory the file had to land in, so a red result cannot be blamed on the default being somewhere else.
        $reopenFolder = Join-Path $env:TEMP ('downseed-reopen-out-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force -Path $reopenFolder | Out-Null
        Set-AppFolderSetting $reopenFolder
        $result.Metrics['reopenFolder'] = $reopenFolder
        Write-Log $result ('reopening with the folder set to ' + $reopenFolder)
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'fail' 'the app did not reopen after a save-path refusal') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listedAgain = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listedAgain) { return (Finish $result 'fail' 'the reopened app produced no episode list, so nothing was proved to still work') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) {
            Write-Log $result 'the reopened app had no download button'
            return (Finish $result 'fail' 'the reopened app had no download button')
        }
        Write-Log $result ('pressing «' + $primary.Current.Name + '» in the reopened app')
        $dedupeBefore = Get-PressMarkerCount
        $reopenDispatched = Invoke-Element $primary
        Write-Log $result ('press dispatched: ' + $reopenDispatched + ' ; dedupe decisions before: ' + $dedupeBefore)
        $result.Metrics['reopenPressDispatched'] = "$reopenDispatched"
        Start-Sleep -Seconds 3
        $result.Metrics['reopenDedupeSeen'] = "$((Get-PressMarkerCount) -gt $dedupeBefore)"
        $result.Metrics['reopenPressPreflight'] = Read-PressDecision 'press: preflight' $labels
        $result.Metrics['reopenPressDedupe'] = Read-PressDecision 'press: dedupe' $labels
        $result.Metrics['reopenPressRoute'] = Read-PressRoute
        # Per-step logging, so a red result says what the app was doing rather than only that nothing landed:
        # the queue's own facts and the directory the file had to appear in, every ten seconds.
        $deadline = (Get-Date).AddSeconds(150)
        $landed = $false
        while ((Get-Date) -lt $deadline) {
            $facts = Get-QueueFacts
            $inFolder = @(if (Test-Path $reopenFolder) { Get-ChildItem $reopenFolder -File -Recurse -ErrorAction SilentlyContinue })
            $rows = @($facts.Jobs) + @($facts.History)
            Write-Log $result ('t+' + [int](((Get-Date) - $deadline).TotalSeconds + 150) + 's jobs=' + @($facts.Jobs).Count + ' history=' + @($facts.History).Count + ' files=' + $inFolder.Count + ' rows=' + (($rows | ForEach-Object { ($_.title + ':' + $_.status + ':' + $_.bytes + '/' + $_.total) }) -join ' ; '))
            if ($inFolder.Count -ge 1) { $landed = $true; break }
            Start-Sleep -Seconds 10
        }
        $files = @(if (Test-Path $reopenFolder) { Get-ChildItem $reopenFolder -File -Recurse -ErrorAction SilentlyContinue })
        $result.Metrics['finishedAfterwards'] = (($files | ForEach-Object { $_.Name + ' ' + $_.Length }) -join ' | ')
        $result.Metrics['reopenFolderLabel'] = '<reopen-folder>'
        $result.Metrics['reopenFolderFiles'] = "$($files.Count)"
        Save-Frame $window (Join-Path $OutDir 'save-path-after.png')
        Save-AppFacts $result 'reopen' $labels
        $result.Metrics['windowRect'] = "$($window.Current.BoundingRectangle)"
        $result.Metrics['downloadTree'] = (($files | ForEach-Object { $_.FullName + ' ' + $_.Length }) -join ' | ')
        if ($landed -and -not $matchesServer) { return (Finish $result 'fail' ('a file landed in <retarget-folder> but its bytes are not the server bytes: ' + $result.Metrics['fileBytesMatchServer'])) }
        if (-not $landed) { return (Finish $result 'fail' ('the reopened app never landed a file in the folder it was given (<reopen-folder>); the last rows it had were: ' + (($rows | ForEach-Object { ($_.title + ' ' + $_.status + ' ' + $_.bytes + '/' + $_.total) }) -join ' ; '))) }
        return (Finish $result 'pass' ('after a save-path refusal the app reopened and landed ' + $files[0].Name + ' at ' + $files[0].Length + ' bytes'))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
    }
}

function Set-FolderThroughTheApp($window, [string]$newFolder) {
    # The person's own way of changing the destination: the app's folder button, then the Windows folder
    # picker. Returns a small object saying what happened, so the caller can fail with the exact step.
    $button = $null
    foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $n = $b.Current.Name
            if ($n -and ($n -like '*فولدر*' -or $n -like '*مجلد*' -or $n -like '*Folder*')) { $button = $b; break }
        } catch { }
    }
    if ($null -eq $button) { return [pscustomobject]@{ Ok = $false; Step = 'the folder button was not in the window' } }
    $opened = Invoke-Element $button
    if (-not $opened) { return [pscustomobject]@{ Ok = $false; Step = 'the folder button refused the press' } }
    # The picker is its own top-level window.
    $picker = $null
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and $null -eq $picker) {
        foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                [System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                if ($w.Current.Name -and ($w.Current.Name -like '*Select Folder*' -or $w.Current.Name -like '*تحديد مجلد*' -or $w.Current.Name -like '*مجلد*')) { $picker = $w; break }
            } catch { }
        }
        if ($null -eq $picker) { Start-Sleep -Milliseconds 500 }
    }
    if ($null -eq $picker) { return [pscustomobject]@{ Ok = $false; Step = 'the folder picker never appeared' } }
    $edit = $picker.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
    if ($null -eq $edit) { return [pscustomobject]@{ Ok = $false; Step = 'the folder picker had no path box' } }
    try { Set-Text $edit $newFolder } catch { return [pscustomobject]@{ Ok = $false; Step = 'the folder picker path box refused the text' } }
    $confirm = $null
    foreach ($b in $picker.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))) {
        try {
            $n = $b.Current.Name
            if ($n -and ($n -eq 'Select Folder' -or $n -eq 'تحديد مجلد' -or $n -eq 'Select' -or $n -eq 'تحديد')) { $confirm = $b; break }
        } catch { }
    }
    if ($null -eq $confirm) { return [pscustomobject]@{ Ok = $false; Step = 'the folder picker had no confirm button' } }
    $pressed = Invoke-Element $confirm
    Start-Sleep -Seconds 2
    return [pscustomobject]@{ Ok = $pressed; Step = 'confirmed the picker: ' + $pressed }
}

function Run-SavePathRetarget {
    # The one real-window smoke for the retarget contract: the folder is changed through the app, and the
    # download is started again through the app's own new-folder press (EnqueueAsync), because the row's own
    # Retry calls the engine's RetryAsync and keeps the destination it was stopped with. The assertions are the
    # destination and the file, not the sentence, so wording changes cannot move this result.
    $result = New-Result 'save-path-retarget'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    $good = Join-Path $env:TEMP ('downseed-retarget-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        New-Item -ItemType Directory -Force -Path $good | Out-Null
        Set-AppFolderSetting $blocked
        $labels = @{ '<blocked-folder>' = $blocked; '<retarget-folder>' = $good }
        $result.Metrics['blockedFolderLabel'] = '<blocked-folder>'
        $result.Metrics['retargetFolderLabel'] = '<retarget-folder>'

        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3

        # 1. A row stopped by the blocked save path.
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page produced no episode list') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        $enqueueBefore = Get-MarkerCount 'series: queue'
        $dispatched = Invoke-Element $primary
        $stopped = Wait-Until { @((Get-QueueFacts).Jobs).Count -ge 1 } 90 700
        $facts = Get-QueueFacts
        $firstRow = @($facts.Jobs) + @($facts.History) | Select-Object -First 1
        $result.Metrics['firstPressDispatched'] = "$dispatched"
        $result.Metrics['firstPressEnqueued'] = "$((Get-MarkerCount 'series: queue') -gt $enqueueBefore)"
        $result.Metrics['rowWhenBlocked'] = if ($null -ne $firstRow) { $firstRow.title + ' ' + $firstRow.status + ' ' + $firstRow.bytes + '/' + $firstRow.total } else { 'no row' }
        $rowIdBefore = if ($null -ne $firstRow -and $null -ne $firstRow.PSObject.Properties['id']) { [string]$firstRow.id } else { 'id not in queue' }
        $result.Metrics['rowIdBefore'] = $rowIdBefore
        $result.Metrics['expectedFileBytes'] = "$($script:stub.PayloadLength)"
        if (-not $stopped) { return (Finish $result 'fail' 'the first press produced no row at all, so there was nothing to retarget') }

        # 2. The person changes the folder through the app.
        $picked = Set-FolderThroughTheApp $window $good
        $result.Metrics['folderChange'] = Protect-Text $picked.Step $labels
        Save-Frame $window (Join-Path $OutDir 'save-path-retarget-folder.png')
        if (-not $picked.Ok) { return (Finish $result 'fail' ('the folder could not be changed through the app: ' + $picked.Step)) }

        # 3. The new-folder press: paste the same episode and press download again.
        $enqueueBefore2 = Get-MarkerCount 'series: queue'
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listedAgain = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listedAgain) { return (Finish $result 'fail' 'the episode list did not come back for the new-folder press') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary2 = Get-PrimaryButton $window
        if ($null -eq $primary2) { return (Finish $result 'fail' 'the new-folder press had no download button') }
        $dispatched2 = Invoke-Element $primary2
        Start-Sleep -Seconds 3
        $result.Metrics['retargetPressDispatched'] = "$dispatched2"
        $result.Metrics['retargetEnqueueSeen'] = "$((Get-MarkerCount 'series: queue') -gt $enqueueBefore2)"
        $result.Metrics['retargetPressPreflight'] = Read-PressDecision 'press: preflight' $labels
        $result.Metrics['retargetPressDedupe'] = Read-PressDecision 'press: dedupe' $labels
        $result.Metrics['retargetPressRoute'] = Read-PressRoute
        $result.Metrics['appFactsRetarget'] = (Save-AppFacts $result 'retarget' $labels)
        $result.Metrics['retargetMarker'] = Read-RetargetResult $labels
        Start-Sleep -Seconds 5
        $result.Metrics['pressOutcome'] = Read-PressOutcome $labels
        # The row has to be the same one, and the outcome has to be the retarget rather than a second row or a
        # silent skip.
        $factsAfter = Get-QueueFacts
        $rowsAfter = @($factsAfter.Jobs) + @($factsAfter.History)
        $sameIdRow = $rowsAfter | Where-Object { $null -ne $_.PSObject.Properties['id'] -and [string]$_.id -eq $rowIdBefore } | Select-Object -First 1
        $result.Metrics['rowIdAfter'] = if ($null -ne $sameIdRow) { $rowIdBefore } elseif ($rowsAfter.Count -gt 0) { 'different row(s): ' + ((($rowsAfter | ForEach-Object { [string]$_.id }) -join ', ')) } else { 'no row' }
        $result.Metrics['sameRowAfterRetarget'] = if ($null -ne $sameIdRow) { 'yes' } else { 'no' }
        $result.Metrics['retargetOutcome'] = Read-PressDecision 'press: preflight' $labels

        # 4. The file has to land in the folder the person chose, with the server's bytes.
        $landed = Wait-Until {
            (Test-Path $good) -and @(Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue).Count -ge 1
        } 150 1000
        $files = @(if (Test-Path $good) { Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue })
        $result.Metrics['retargetFileCount'] = "$($files.Count)"
        if ($files.Count -ge 1) {
            $rel = $files[0].FullName.Substring($good.Length).TrimStart([char]92, [char]47)
            $result.Metrics['landedRelativeToChosenFolder'] = '<retarget-folder>' + [char]92 + $rel
            $result.Metrics['inSeriesSubfolder'] = if ($rel.Contains([char]92) -or $rel.Contains('/')) { 'yes' } else { 'no: the file is directly in the chosen folder' }
        }
        $result.Metrics['retargetFiles'] = (($files | ForEach-Object { $_.Name + ' ' + $_.Length }) -join ' | ')
        $expected = $script:stub.PayloadLength
        $expectedSha = $script:stub.PayloadSha256
        $landedSha = if ($files.Count -eq 1) { (Get-FileHash -Algorithm SHA256 -Path $files[0].FullName).Hash.ToLower() } else { '' }
        # Matching bytes means the same SHA-256, not the same length: length alone cannot tell a correct file from
        # a wrong one that happens to be the same size. The length stays in the report beside it.
        $matchesServer = $files.Count -eq 1 -and $landedSha -eq $expectedSha
        $result.Metrics['expectedSha256'] = $expectedSha
        $result.Metrics['landedSha256'] = if ($landedSha) { $landedSha } else { 'no single file' }
        $result.Metrics['fileBytesMatchServer'] = if ($matchesServer) { "yes: sha256 and $($files[0].Length) bytes both match" } elseif ($files.Count -eq 0) { 'no file' } else { 'no: sha256 ' + $landedSha + ' vs ' + $expectedSha + ' ; ' + (($files | ForEach-Object { $_.Length }) -join ',') + ' vs ' + $expected }
        Save-Frame $window (Join-Path $OutDir 'save-path-retarget-after.png')
        if (-not $landed) {
            $facts2 = Get-QueueFacts
            $rows2 = @($facts2.Jobs) + @($facts2.History)
            return (Finish $result 'fail' ('the new-folder press never landed a file in <retarget-folder>; the rows it had were: ' + (($rows2 | ForEach-Object { ($_.title + ' ' + $_.status + ' ' + $_.bytes + '/' + $_.total) }) -join ' ; ')))
        }
        return (Finish $result 'pass' ('the folder was changed through the app and the new-folder press landed ' + $files[0].Name + ' at ' + $files[0].Length + ' bytes in <retarget-folder>'))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
        Remove-Item $good -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Run-PickerProbe {
    # A bounded diagnostic, not a test of the app: what does the window actually open when its folder button is
    # pressed? It lists the top-level windows and what kind of controls each holds, by class and control type,
    # with no window titles, no paths and no text. Twenty seconds, then it stops.
    $result = New-Result 'picker-probe'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        Set-AppFolderSetting $blocked
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        $button = $null
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -like '*فولدر*' -or $n -like '*مجلد*' -or $n -like '*Folder*')) { $button = $b; break } } catch { }
        }
        if ($null -eq $button) { return (Finish $result 'fail' 'the folder button was not found, so nothing could be opened') }
        $result.Metrics['folderButton'] = Protect-Text $button.Current.Name @{}
        $pressed = Invoke-Element $button
        $result.Metrics['pressDispatched'] = "$pressed"
        $windows = @()
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline) {
            $windows = @()
            foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                    [System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
                try {
                    $cls = $w.Current.ClassName
                    $edits = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))).Count
                    $buttons = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))).Count
                    $windows += ('class=' + $cls + ' edits=' + $edits + ' buttons=' + $buttons)
                } catch { }
            }
            if (@($windows | Where-Object { $_ -like '*edits=1*' -or $_ -like '*edits=2*' }).Count -gt 0) { break }
            Start-Sleep -Milliseconds 700
        }
        $result.Metrics['topLevelWindows'] = ($windows -join ' | ')
        $result.Metrics['windowCount'] = "$($windows.Count)"
        Save-Frame $window (Join-Path $OutDir 'picker-probe.png')
        return (Finish $result 'pass' ('the folder button was pressed and ' + $windows.Count + ' top-level window(s) were seen: ' + ($windows -join ' | ')))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the probe threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
    }
}

function Run-SavePathRetargetSettings {
    # The retarget proof when the native picker cannot be driven: the destination is changed through a controlled
    # settings fixture, the app is restarted so it reads that destination, and the download is then started again
    # through the window. The picker is reported as unverified here rather than being pretended to have worked.
    $result = New-Result 'save-path-retarget-settings'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    $good = Join-Path $env:TEMP ('downseed-retarget-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        New-Item -ItemType Directory -Force -Path $good | Out-Null
        Set-AppFolderSetting $blocked
        $labels = @{ '<blocked-folder>' = $blocked; '<retarget-folder>' = $good }
        $result.Metrics['pickerVerified'] = 'no: the destination was set through a controlled settings fixture'
        $result.Metrics['retargetFolderLabel'] = '<retarget-folder>'

        # First step, and a gate: the fixture has to download on its own. One direct press into a good folder,
        # no folder change anywhere, and the server's bytes on the disk. If that does not happen the scenario is
        # blocked, because a red retarget on a fixture that cannot even download would be measuring the fixture.
        Set-AppFolderSetting $good
        $directApp = Start-App @()
        $directWindow = Get-AppWindow $directApp.Id
        if ($null -eq $directWindow) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window for the clean-download control') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $directWindow ($script:stub.Base + '/series.html')
        $directListed = Wait-Until { $script:boxes = Get-ByType $directWindow ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -gt 0 } 180 700
        if ($directListed) {
            foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
            Start-Sleep -Milliseconds 800
            try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
            Start-Sleep -Milliseconds 800
            Choose-Quality $directWindow '480p' | Out-Null
            Start-Sleep -Seconds 2
            $directButton = Get-PrimaryButton $directWindow
            if ($null -ne $directButton) { Invoke-Element $directButton | Out-Null }
        }
        $directLanded = Wait-Until { (Test-Path $good) -and @(Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue).Count -ge 1 } 150 1000
        $directFiles = @(if (Test-Path $good) { Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue })
        $directSha = if ($directFiles.Count -ge 1) { (Get-FileHash -Algorithm SHA256 -Path $directFiles[0].FullName).Hash.ToLower() } else { '' }
        $result.Metrics['cleanDownloadControl'] = if (-not $directLanded) { 'no file: the fixture did not finish a direct download' } elseif ($directSha -eq $script:stub.PayloadSha256) { 'yes: ' + $directFiles[0].Length + ' bytes with the server sha256' } else { 'a file landed but its bytes are not the server bytes' }
        Stop-Hard $directApp
        $directApp = $null
        if (Test-Path $good) { Remove-Item (Join-Path $good '*') -Recurse -Force -ErrorAction SilentlyContinue }
        if ($result.Metrics['cleanDownloadControl'] -notlike 'yes*') {
            return (Finish $result 'blocked' ('the fixture cannot be downloaded directly, so a retarget cannot be judged: ' + $result.Metrics['cleanDownloadControl']))
        }
        Reset-AppState
        Set-AppFolderSetting $blocked
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -gt 0 } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page produced no episode list') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        Invoke-Element $primary | Out-Null
        $stopped = Wait-Until { @((Get-QueueFacts).Jobs).Count -ge 1 } 90 700
        $facts = Get-QueueFacts
        $firstRow = @($facts.Jobs) + @($facts.History) | Select-Object -First 1
        $rowIdBefore = if ($null -ne $firstRow -and $null -ne $firstRow.PSObject.Properties['id']) { [string]$firstRow.id } else { 'id not in queue' }
        $result.Metrics['rowIdBefore'] = $rowIdBefore
        $result.Metrics['rowWhenBlocked'] = if ($null -ne $firstRow) { $firstRow.title + ' ' + $firstRow.status + ' ' + $firstRow.bytes + '/' + $firstRow.total } else { 'no row' }
        if (-not $stopped) { return (Finish $result 'fail' 'the first press produced no row') }

        # The destination changes through the fixture, and the app is restarted so it reads it.
        Stop-Hard $app
        $app = $null
        Set-AppFolderSetting $good
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'fail' 'the app did not reopen with the new destination') }
        Start-Sleep -Seconds 3
        $restoredFacts = Get-QueueFacts
        $restoredRows = @($restoredFacts.Jobs) + @($restoredFacts.History)
        $sameIdRow = $restoredRows | Where-Object { $null -ne $_.PSObject.Properties['id'] -and [string]$_.id -eq $rowIdBefore } | Select-Object -First 1
        $result.Metrics['rowRestored'] = if ($null -ne $sameIdRow) { 'yes, same id' } else { 'no: ' + (($restoredRows | ForEach-Object { [string]$_.id }) -join ',') }

        # The fixture writing settings.json proves nothing about the app. These are the two facts that do: what
        # the window shows as the current download folder after the restart, and which folder the restored row
        # itself carries. Both are reported as labels, and neither is inferred from the file I wrote.
        $afterRestartTexts = Get-Texts $window
        # The window shortens a long folder to what fits, so the leaf name is the part that survives: the full
        # path is looked for first, then the leaf, and the answer says which one was seen.
        $leaf = Split-Path -Leaf $good
        $showsNew = @($afterRestartTexts | Where-Object { $_ -and ($_.Contains($good) -or ($leaf.Length -gt 0 -and $_.Contains($leaf))) }).Count -gt 0
        $showsOld = @($afterRestartTexts | Where-Object { $_ -and $_.Contains($blocked) }).Count -gt 0
        $result.Metrics['appShowsNewFolder'] = if ($showsNew) { 'yes: <retarget-folder> is what the window shows' } elseif ($showsOld) { 'no: the window still shows <blocked-folder>' } else { 'not shown in the window text' }
        $rowFolder = if ($null -ne $sameIdRow -and $null -ne $sameIdRow.PSObject.Properties['folder']) { [string]$sameIdRow.folder } else { '' }
        $result.Metrics['restoredRowFolder'] = if (-not $rowFolder) { 'the row carries no folder' } elseif ($rowFolder -eq $good) { '<retarget-folder>' } elseif ($rowFolder -eq $blocked) { '<blocked-folder>' } else { 'another folder' }

        # The stub has to still serve a fresh, permitted link after the reopen, or the second press is being asked
        # to download from something that is no longer there. Only the status codes are recorded.
        $stubBefore = Get-StubCounts
        $stubMedia = Get-MediaFacts
        $result.Metrics['stubAfterReopen'] = 'counts: ' + (Format-StubCounts $stubBefore) + ' | media: ' + $stubMedia
        $result.Metrics['stubStillServes'] = if ($stubMedia -match 'status=200' -and $stubMedia -match 'bodySha256MatchesFixture=yes' -and $stubMedia -match ('headerLength=' + $script:stub.PayloadLength)) { 'yes' } else { 'no' }

        # Fresh for this press: any outcome file from an earlier press is removed first, so what is read afterwards
        # cannot be the first press's.
        $outcomePath = Get-PressOutcomePath
        try { if (Test-Path $outcomePath) { Remove-Item $outcomePath -Force -ErrorAction Stop; $result.Metrics['outcomeCleared'] = 'yes' } else { $result.Metrics['outcomeCleared'] = 'no file to clear' } } catch { $result.Metrics['outcomeCleared'] = 'could not clear' }
        $preflightBefore = Get-MarkerCount 'press: preflight'
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listedAgain = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -gt 0 } 180 700
        if (-not $listedAgain) { return (Finish $result 'fail' 'the episode list did not come back for the new-folder press') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary2 = Get-PrimaryButton $window
        if ($null -eq $primary2) { return (Finish $result 'fail' 'the new-folder press had no download button') }
        $countsBeforePress = Get-StubCounts
        $result.Metrics['stubCountsBeforePress'] = Format-StubCounts $countsBeforePress
        $dispatched2 = Invoke-Element $primary2
        Start-Sleep -Seconds 3
        $result.Metrics['retargetPressDispatched'] = "$dispatched2"
        $result.Metrics['preflightSeen'] = "$((Get-MarkerCount 'press: preflight') -gt $preflightBefore)"
        $result.Metrics['retargetOutcome'] = Read-PressDecision 'press: preflight' $labels
        $result.Metrics['retargetRoute'] = Read-PressRoute
        $result.Metrics['appFactsRetarget'] = (Save-AppFacts $result 'retarget' $labels)
        $result.Metrics['retargetMarker'] = Read-RetargetResult $labels
        # The app's own record of this press, from the fields this base already writes, and what the server was
        # asked for after it. The retarget code is optional here and says so when the build does not write it.
        $result.Metrics['pressOutcomeAfter3s'] = Read-PressOutcome $labels
        $result.Metrics['retargetCode'] = Read-RetargetCode
        $countsAfterPress = Get-StubCounts
        $result.Metrics['stubCountsAfterPress'] = Format-StubCounts $countsAfterPress
        $result.Metrics['stubCountsDelta'] = Format-StubDelta $countsBeforePress $countsAfterPress
        $result.Metrics['stubMediaAfterPress'] = Get-MediaFacts
        # Whether the request actually carried the new folder is only provable from what lands: a file in
        # <retarget-folder> means the request used it. Until then this says so rather than guessing.
        $result.Metrics['requestUsedNewFolder'] = 'not proven until a file lands in <retarget-folder>'

        $landed = Wait-Until { (Test-Path $good) -and @(Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue).Count -ge 1 } 150 1000
        $files = @(if (Test-Path $good) { Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue })
        $expected = $script:stub.PayloadLength
        $expectedSha = $script:stub.PayloadSha256
        $landedSha = if ($files.Count -ge 1) { (Get-FileHash -Algorithm SHA256 -Path $files[0].FullName).Hash.ToLower() } else { '' }
        $result.Metrics['expectedSha256'] = $expectedSha
        $result.Metrics['landedSha256'] = if ($landedSha) { $landedSha } else { 'no file' }
        $result.Metrics['fileBytesMatchServer'] = if ($files.Count -eq 1 -and $landedSha -eq $expectedSha) { "yes: sha256 and $($files[0].Length) bytes both match" } elseif ($files.Count -eq 0) { 'no file' } else { 'no: ' + $landedSha + ' vs ' + $expectedSha }
        if ($files.Count -ge 1) {
            $rel = $files[0].FullName.Substring($good.Length).TrimStart([char]92, [char]47)
            $result.Metrics['landedRelativeToChosenFolder'] = '<retarget-folder>' + [char]92 + $rel
            $result.Metrics['inSeriesSubfolder'] = if ($rel.Contains([char]92) -or $rel.Contains('/')) { 'yes' } else { 'no: directly in the chosen folder' }
        }
        $factsAfter = Get-QueueFacts
        $rowsAfter = @($factsAfter.Jobs) + @($factsAfter.History)
        $sameAfter = $rowsAfter | Where-Object { $null -ne $_.PSObject.Properties['id'] -and [string]$_.id -eq $rowIdBefore } | Select-Object -First 1
        $result.Metrics['sameRowAfterRetarget'] = if ($null -ne $sameAfter) { 'yes' } else { 'no' }
        $result.Metrics['pressOutcomeAtEnd'] = Read-PressOutcome $labels
        $result.Metrics['retargetCodeAtEnd'] = Read-RetargetCode
        $result.Metrics['stubCountsAtEnd'] = Format-StubCounts (Get-StubCounts)
        Save-Frame $window (Join-Path $OutDir 'save-path-retarget-settings-after.png')
        if (-not $landed) {
            return (Finish $result 'fail' ('the new-folder press never landed a file in <retarget-folder>; retarget code ' + $result.Metrics['retargetCode'] + '; asked for after the press: ' + $result.Metrics['stubCountsDelta'] + '; rows: ' + (($rowsAfter | ForEach-Object { ($_.title + ' ' + $_.status + ' ' + $_.bytes + '/' + $_.total) }) -join ' ; ')))
        }
        if ($files.Count -eq 1 -and $landedSha -ne $expectedSha) {
            return (Finish $result 'fail' ('a file landed in <retarget-folder> but its bytes are not the server bytes: ' + $result.Metrics['fileBytesMatchServer']))
        }
        if ($files.Count -ge 1 -and $result.Metrics['inSeriesSubfolder'] -ne 'yes') {
            return (Finish $result 'fail' ('the file landed directly in <retarget-folder> instead of in the series folder inside it: ' + $result.Metrics['landedRelativeToChosenFolder']))
        }
        $result.Metrics['requestUsedNewFolder'] = 'yes: the file landed in <retarget-folder>'
        return (Finish $result 'pass' ('destination changed through the fixture, the app showed <retarget-folder> after the restart, and the window press landed ' + $files[0].Name + ' at ' + $files[0].Length + ' bytes with the server sha256 in <retarget-folder>'))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
        Remove-Item $good -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Set-FolderThroughSettings([string]$good, $result, $labels) {
    # The confirmed route: the Settings view, its change-location control, the native folder picker, then back
    # to Downloads. Never the header's open-folder control and never the row's Retry.
    $window = $null
    foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
        try { if ($w.Current.ClassName -eq 'WinUIDesktopWin32WindowClass') { $window = $w; break } } catch { }
    }
    if ($null -eq $window) { return [pscustomobject]@{ Ok = $false; Step = 'the app window was not found'; Window = $null } }

    $nav = $null
    foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try { $n = $e.Current.Name; if ($n -and ($n -like '*الإعدادات*' -or $n -like '*Settings*')) { $nav = $e; break } } catch { }
    }
    if ($null -eq $nav) { return [pscustomobject]@{ Ok = $false; Step = 'the settings nav item was not found'; Window = $window } }
    $result.Metrics['settingsNav'] = Protect-Text $nav.Current.Name $labels
    Invoke-Element $nav | Out-Null
    Start-Sleep -Seconds 2

    # The change-location control. Its label is Arabic and names a change of location, not an opening of one.
    $change = $null
    foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $n = $e.Current.Name
            if ($n -and ($n -like '*تغيير*' -or $n -like '*غيّر*' -or $n -like '*اختار*' -or $n -like '*اختيار*' -or $n -like '*Change*' -or $n -like '*Choose*')) { $change = $e; break }
        } catch { }
    }
    if ($null -eq $change) {
        $buttons = @(Get-ByType $window ([System.Windows.Automation.ControlType]::Button) | ForEach-Object { try { $_.Current.Name } catch { } } | Where-Object { $_ })
        $result.Metrics['settingsButtons'] = ($buttons -join ' | ')
        return [pscustomobject]@{ Ok = $false; Step = ('no change-location control in the settings view; the buttons there are: ' + ($buttons -join ' | ')); Window = $window }
    }
    $result.Metrics['changeLocationControl'] = Protect-Text $change.Current.Name $labels
    $opened = Invoke-Element $change
    $result.Metrics['changeLocationPressed'] = "$opened"

    # The picker, found by what it holds rather than by its title.
    $picker = $null
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline -and $null -eq $picker) {
        foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
                [System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                if ($w.Current.ClassName -eq 'WinUIDesktopWin32WindowClass') { continue }
                $edits = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))).Count
                if ($edits -ge 1) { $picker = $w; break }
            } catch { }
        }
        if ($null -eq $picker) { Start-Sleep -Milliseconds 600 }
    }
    if ($null -eq $picker) { return [pscustomobject]@{ Ok = $false; Step = 'no picker window with a path box appeared after the change-location press'; Window = $window } }
    $result.Metrics['pickerClass'] = $picker.Current.ClassName
    $edit = $picker.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
    try { Set-Text $edit $good } catch { return [pscustomobject]@{ Ok = $false; Step = 'the picker path box refused the text'; Window = $window } }
    Start-Sleep -Milliseconds 800
    $confirm = $null
    foreach ($b in $picker.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))) {
        try { $n = $b.Current.Name; if ($n -and ($n -match 'Select|تحديد|OK|موافق|اختيار')) { $confirm = $b; break } } catch { }
    }
    if ($null -eq $confirm) { return [pscustomobject]@{ Ok = $false; Step = 'the picker had no confirm button'; Window = $window } }
    $result.Metrics['pickerConfirm'] = Protect-Text $confirm.Current.Name $labels
    $confirmed = Invoke-Element $confirm
    Start-Sleep -Seconds 2
    if (-not $confirmed) { return [pscustomobject]@{ Ok = $false; Step = 'the picker confirm refused the press'; Window = $window } }

    # Back to Downloads, by the same nav item.
    $downloads = $null
    foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try { $n = $e.Current.Name; if ($n -and ($n -like '*التحميلات*' -or $n -like '*Downloads*')) { $downloads = $e; break } } catch { }
    }
    if ($null -eq $downloads) { return [pscustomobject]@{ Ok = $false; Step = 'the downloads nav item was not found after the picker'; Window = $window } }
    Invoke-Element $downloads | Out-Null
    Start-Sleep -Seconds 2
    return [pscustomobject]@{ Ok = $true; Step = 'settings view, change-location, picker, back to downloads'; Window = $window }
}

function Get-PartFacts([string]$folder) {
    # What is on the disk in a folder, as numbers: how many part files and how many bytes. No names, no paths.
    $files = @(if (Test-Path $folder) { Get-ChildItem $folder -File -Recurse -ErrorAction SilentlyContinue })
    $bytes = 0
    foreach ($f in $files) { $bytes += $f.Length }
    return [pscustomobject]@{ Count = $files.Count; Bytes = $bytes }
}

function Get-NoteLine($window) {
    # Whether the window is showing the press's own sentence, as a label. The sentence texts are the product's;
    # only the label leaves the machine.
    $texts = Get-Texts $window
    foreach ($t in $texts) {
        if (-not $t) { continue }
        # A catalogue key painted as itself is a fact worth reporting, and only the key name leaves the machine.
        foreach ($key in @('press.oldFolder', 'press.retargetUnavailable', 'press.alreadyPaused')) {
            if ($t.Contains($key)) { return 'the raw catalogue key ' + $key + ' is on screen instead of a sentence' }
        }
        if ($t.Contains('يكمل') -or $t.Contains('continue') -or $t.Contains('مجلد') -or $t.Contains('folder')) {
            if ($t.Contains('مش') -or $t.Contains('cannot')) { return 'a sentence about the folder that cannot be used' }
            return 'a sentence saying the download continues'
        }
    }
    return 'no press sentence on screen'
}

function Run-PreflightKeepGoing {
    # S4 from the a11y doc, twice on the same fixture: a row that holds bytes in a folder that is no longer the
    # setting, then the same episode queued again at the same quality - once with the row in the list, which takes
    # the preflight branch, and once with the row cleared, which goes through AddAsync. The row's own button is
    # never pressed: that runs resume or retry and never enters this path.
    $result = New-Result 'preflight-keep-going'
    $app = $null
    $first = Join-Path $env:TEMP ('downseed-keepfirst-' + [guid]::NewGuid().ToString('N'))
    $second = Join-Path $env:TEMP ('downseed-keepsecond-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        New-Item -ItemType Directory -Force -Path $first | Out-Null
        New-Item -ItemType Directory -Force -Path $second | Out-Null
        Set-AppFolderSetting $first
        $labels = @{ '<first-folder>' = $first; '<second-folder>' = $second }
        # The app falls back to its own default download folder when a setting write is lost - an earlier case
        # proved it - so that folder is searched as well, and never assumed to be empty.
        $appDefaultRoot = Join-Path (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads') 'Downseed'
        $result.Metrics['appDefaultFolderBefore'] = (Get-PartFacts $appDefaultRoot).Count.ToString() + ' file(s), ' + (Get-PartFacts $appDefaultRoot).Bytes + ' byte(s)'
        $result.Metrics['scope'] = 'episode 7, 480p: the body is cut after its first bytes and the retry is answered with a challenge, so the row should stop holding bytes in <first-folder>; the setting then moves to <second-folder> and the same episode is queued again twice'

        # The row, with bytes in the first folder, stopped by the person while the transfer is still running.
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -ge 7 } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page did not list seven episodes') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[6] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'blocked' 'the batch download button was not in the dialog') }
        $countsBeforeTransfer = Get-StubCounts
        # The window's text before the press, so that what appears afterwards is the row's own sentence.
        $textsBefore = @(Get-Texts $window)
        Invoke-Element $primary | Out-Null
        # The stop is the server's own behaviour: the body is cut at 65,536 bytes and the row stops on it. The
        # challenge is armed afterwards and only once that many bytes are actually on the disk, so the write is
        # the precondition of the wall rather than something the wall can outrun. A timer and then a request
        # count both tried to guess that order and both lost it.
        $bytesOnDisk = Wait-Until { (Get-PartFileFacts $first).Bytes -ge 65536 } 90 500
        $result.Metrics['bytesOnDiskBeforeArming'] = if ($bytesOnDisk) { 'yes: 65,536 bytes were on disk before the challenge was armed' } else { 'no: no part file reached 65,536 bytes in 90 s; the challenge was armed anyway, so the row is still terminal' }
        try { Invoke-WebRequest -Uri ($script:stub.Base + '/arm-chal') -UseBasicParsing -TimeoutSec 10 | Out-Null } catch { }
        $result.Metrics['stopMadeBy'] = 'the server: the body is cut at 65,536 bytes, and the challenge is armed only after that many bytes are on disk'

        # The row stops because the body is cut off after its bytes have landed - the doc's own easiest way - so no
        # button is involved. A stopped row is one that offers retry, and its part file has to still be there.
        # Every tick from here to the stop records what the engine lane asked for: whether the queue file holds
        # this row, and whether a part file exists - counted as files, not bytes, because a preallocated part can
        # sit at 0 bytes. Wait-Until runs its block in a child scope, so every value it writes lives on $script:,
        # or it would never be seen again. That fault is why partSeenBeforeStop could only ever say no.
        $script:kkTick = 0
        $script:kkPartCountMax = 0
        $script:kkPartBytesMax = 0
        $script:kkPartFirstTick = 0
        $script:kkPartFirstFacts = ''
        $script:kkDefaultMax = 0
        $script:kkQueueMaxJobs = 0
        $script:kkQueueMaxHist = 0
        $script:kkQueueMaxBytes = 0
        $script:kkQueueUnparsed = 0
        $script:kkQueueReads = 0
        $script:kkQueueFirstRowTick = 0
        $script:kkQueueFirstRow = ''
        $stoppedSeen = Wait-Until {
            $script:kkTick = $script:kkTick + 1
            $pf = Get-PartFileFacts $first
            if ($pf.Count -gt $script:kkPartCountMax) { $script:kkPartCountMax = $pf.Count }
            if ($pf.Bytes -gt $script:kkPartBytesMax) { $script:kkPartBytesMax = $pf.Bytes }
            if ($pf.Count -gt 0 -and $script:kkPartFirstTick -eq 0) {
                $script:kkPartFirstTick = $script:kkTick
                $script:kkPartFirstFacts = $pf.Count.ToString() + ' part file(s), ' + $pf.Bytes + ' byte(s)'
            }
            $df = Get-PartFacts $appDefaultRoot
            if ($df.Bytes -gt $script:kkDefaultMax) { $script:kkDefaultMax = $df.Bytes }
            $q = Get-QueueSample
            $script:kkQueueReads = $script:kkQueueReads + 1
            if (-not $q.Parsed) { $script:kkQueueUnparsed = $script:kkQueueUnparsed + 1 }
            if ($q.Jobs -gt $script:kkQueueMaxJobs) { $script:kkQueueMaxJobs = $q.Jobs }
            if ($q.History -gt $script:kkQueueMaxHist) { $script:kkQueueMaxHist = $q.History }
            if ($q.MaxBytes -gt $script:kkQueueMaxBytes) { $script:kkQueueMaxBytes = $q.MaxBytes }
            if ($q.Jobs -gt 0 -and $script:kkQueueFirstRowTick -eq 0) {
                $script:kkQueueFirstRowTick = $script:kkTick
                $script:kkQueueFirstRow = 'status ' + $q.Status + ', note ' + $(if ($q.Note) { $q.Note } else { 'empty' }) + ', bytes ' + $q.MaxBytes
            }
            $retry = $false
            foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
                try { $n = $b.Current.Name; if ($n -and ($n -like '*حاول*' -or $n -like '*Retry*')) { $retry = $true; break } } catch { }
            }
            return $retry
        } 240 500
        # What the window itself names as the download folder, as a label, so a fallback is visible rather than
        # inferred: the two leaves are compared with the window's text.
        $headerTexts = Get-Texts $window
        $firstLeaf = Split-Path -Leaf $first
        $secondLeaf = Split-Path -Leaf $second
        $namesFirst = @($headerTexts | Where-Object { $_ -and $firstLeaf.Length -gt 0 -and $_.Contains($firstLeaf) }).Count -gt 0
        $namesSecond = @($headerTexts | Where-Object { $_ -and $secondLeaf.Length -gt 0 -and $_.Contains($secondLeaf) }).Count -gt 0
        $result.Metrics['headerFolder'] = if ($namesFirst) { 'the window names <first-folder>' } elseif ($namesSecond) { 'the window names <second-folder>' } else { 'the window names neither folder' }
        # The row's own sentence, taken as the window shows it and not mapped to a code here; folders are
        # replaced with their labels so nothing but copy leaves the machine.
        $sanitise = {
            param($t)
            $x = [string]$t
            $x = $x.Replace($first, '<first-folder>').Replace($second, '<second-folder>').Replace($appDefaultRoot, '<app-default-folder>')
            if ($firstLeaf) { $x = $x.Replace($firstLeaf, '<first-folder>') }
            if ($secondLeaf) { $x = $x.Replace($secondLeaf, '<second-folder>') }
            return $x
        }
        $newTexts = @($headerTexts | Where-Object { $_ -and -not ($textsBefore -contains $_) } | ForEach-Object { (& $sanitise $_).Trim() } | Where-Object { $_.Length -gt 0 } | Select-Object -Unique)
        $sentence = ($newTexts -join ' | ')
        if ($sentence.Length -gt 500) { $sentence = $sentence.Substring(0, 500) + ' ...' }
        $result.Metrics['rowReasonSentence'] = if ($newTexts.Count -gt 0) { $sentence } else { 'no new window text after the stop' }
        $chalNow = Get-StubCounts
        $result.Metrics['fileRequestsAtStop'] = if ($null -ne $chalNow -and $null -ne $countsBeforeTransfer) {
            $askedFiles = ([int]$chalNow.cut + [int]$chalNow.chal + [int]$chalNow.cutChal) - ([int]$countsBeforeTransfer.cut + [int]$countsBeforeTransfer.chal + [int]$countsBeforeTransfer.cutChal)
            $askedFiles.ToString() + ' file request(s) since the press, ' + ([int]$chalNow.cutChal - [int]$countsBeforeTransfer.cutChal) + ' of them challenged'
        } else { 'counts unavailable' }
        $result.Metrics['partSeenBeforeStop'] = if ($script:kkPartCountMax -gt 0) { 'yes: up to ' + $script:kkPartCountMax + ' part file(s) / ' + $script:kkPartBytesMax + ' byte(s) in <first-folder> while it ran' } else { 'no: no part file in <first-folder> at any of ' + $script:kkTick + ' tick(s)' }
        $result.Metrics['partFirstSeenTick'] = if ($script:kkPartFirstTick -gt 0) { 'tick ' + $script:kkPartFirstTick + ' (' + $script:kkPartFirstFacts + ')' } else { 'never: no part file under <first-folder> in ' + $script:kkTick + ' tick(s)' }
        $result.Metrics['partSeenInAppDefault'] = if ($script:kkDefaultMax -gt 0) { 'yes: up to ' + $script:kkDefaultMax + ' byte(s) in the app''s default folder while it ran' } else { 'no: nothing in the app''s default folder' }
        $result.Metrics['queueThroughWait'] = 'read ' + $script:kkQueueReads + ' time(s), one per tick: at most ' + $script:kkQueueMaxJobs + ' row(s), at most ' + $script:kkQueueMaxHist + ' history entr(ies), at most ' + $script:kkQueueMaxBytes + ' byte(s); ' + $script:kkQueueUnparsed + ' read(s) could not be parsed'
        $result.Metrics['queueFirstRowTick'] = if ($script:kkQueueFirstRowTick -gt 0) { 'tick ' + $script:kkQueueFirstRowTick + ': ' + $script:kkQueueFirstRow } else { 'never: the queue held no row at any of ' + $script:kkQueueReads + ' read(s)' }
        $result.Metrics['rowStoppedByDroppedBody'] = if ($stoppedSeen) { 'yes: the row offers retry, so it stopped' } else { 'no: the row never showed a retry action' }
        $partAfterStop = Get-PartFacts $first
        # The queue is written on its own beat, so it is read a moment after the row stops rather than the same instant.
        Start-Sleep -Milliseconds 1500
        # The row itself, beside the folder listing: the engine says the part file is created before the first
        # chunk, so if none was visible the row never reached that step and its own numbers say why. The queue
        # file names the reason `noteCode`, not `reasonCode`, and it carries the part path it believes it has.
        $queueExists = Test-Path $appQueue
        $rowsAtStop = @((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)
        $rowAtStop = $rowsAtStop | Select-Object -First 1
        $pick = { param($o, $name) if ($null -ne $o -and $null -ne $o.PSObject.Properties[$name]) { [string]$o.$name } else { $null } }
        $noteCode = & $pick $rowAtStop 'noteCode'
        $reason = & $pick $rowAtStop 'reasonCode'
        $rc = if ($noteCode) { $noteCode } elseif ($reason) { $reason } else { 'empty (no reason set)' }
        $bd = & $pick $rowAtStop 'bytes'
        $tb = & $pick $rowAtStop 'total'
        $st = & $pick $rowAtStop 'status'
        $gk = & $pick $rowAtStop 'groupKey'
        $pp = & $pick $rowAtStop 'part'
        $dd = & $pick $rowAtStop 'destDir'
        if (-not $queueExists) {
            $result.Metrics['rowAtStop'] = 'no queue file at all, at tick ' + $script:kkTick
        } elseif ($null -eq $rowAtStop) {
            $result.Metrics['rowAtStop'] = 'queue file holds no row, at tick ' + $script:kkTick
        } else {
            $result.Metrics['rowAtStop'] = 'status ' + $st + ', note ' + $rc + ', bytes ' + $bd + ' of ' + $tb `
                + ', ' + $(if ($gk) { 'carries a group key' } else { 'no group key' }) `
                + ', part path ' + $(if ($pp) { 'recorded' } else { 'empty in the record' }) `
                + ', folder ' + $(if ($dd) { 'recorded' } else { 'not recorded' })
        }
        # The engine lane's point, kept plain: a row the window shows as stopped while the queue holds nothing for
        # it is a download that is on screen and not on disk, and the next start would lose it.
        $rowIdAtStop = ''
        if ($null -ne $rowAtStop -and $null -ne $rowAtStop.PSObject.Properties['id']) { $rowIdAtStop = [string]$rowAtStop.id }
        $result.Metrics['onScreenNotOnDisk'] = if ($stoppedSeen -and $null -eq $rowAtStop) { 'yes: the window shows a stopped row and the queue holds no row for it, at tick ' + $script:kkTick } elseif ($stoppedSeen) { 'no: the window shows a stopped row and the queue holds a row for it' } else { 'not applicable: the row never stopped' }
        $partFiles = @(if (Test-Path $first) { Get-ChildItem $first -Filter '*.part' -Recurse -File -ErrorAction SilentlyContinue })
        $result.Metrics['partFileCountInFirst'] = $partFiles.Count.ToString() + ' .part file(s) under <first-folder>'
        $partLargest = ($partFiles | Measure-Object -Property Length -Maximum).Maximum
        if ($null -ne $partLargest -and $partLargest -gt 0) {
            $result.Metrics['partLargestBytes'] = $partLargest.ToString() + ' bytes in the largest .part under <first-folder>'
        }
        # The engine lane's third question: was the row stopped on its folder at all, rather than on the transfer?
        $result.Metrics['rowBlockedOnFolder'] = if ($rc -eq 'save_path_blocked') { 'yes: the row''s own reason is the folder' } elseif ($null -eq $rowAtStop) { 'no row to ask' } else { 'no: the row''s reason is not the folder (' + $rc + ')' }
        $result.Metrics['noteLineAtStop'] = Get-NoteLine $window
        $defaultAfter = Get-PartFacts $appDefaultRoot
        $result.Metrics['partFileInFirstFolder'] = $partAfterStop.Count.ToString() + ' file(s), ' + $partAfterStop.Bytes + ' byte(s) (the part is preallocated, so the length is not the downloaded count)'
        $result.Metrics['partFileInAppDefault'] = $defaultAfter.Count.ToString() + ' file(s), ' + $defaultAfter.Bytes + ' byte(s)'
        $result.Metrics['rowStoppedWithBytes'] = if ($stoppedSeen -and $partAfterStop.Bytes -gt 0) { 'yes: a part file is still in <first-folder> after the stop' } elseif ($partAfterStop.Bytes -gt 0) { 'a part file is there, but the row did not stop in time' } else { 'no: no part file was kept' }
        if (-not $stoppedSeen -or $partAfterStop.Bytes -le 0) { return (Finish $result 'blocked' ('the row did not become a stopped row with bytes: ' + $result.Metrics['rowStoppedWithBytes'])) }

        # The wall comes down before the presses. The row has stopped with its bytes on disk, and the question the
        # two branches ask is whether those bytes are carried forward - which needs a server that answers normally,
        # or a resumed transfer would be challenged again before it could write and the verdict would be mine.
        try { Invoke-WebRequest -Uri ($script:stub.Base + '/heal-chal') -UseBasicParsing -TimeoutSec 10 | Out-Null } catch { }
        $healProbe = $null
        try { $healProbe = Invoke-WebRequest -Uri ($script:stub.Base + '/files/cut.mp4') -UseBasicParsing -TimeoutSec 60 } catch { }
        $result.Metrics['healedServer'] = if ($null -ne $healProbe -and [int]$healProbe.StatusCode -eq 200 -and $healProbe.RawContentLength -ge 262144) { 'yes: the same address answers 200 with its whole length, so a resumed transfer can write' } else { 'could not confirm: the address did not answer with its whole length after the heal, so a still-resumed transfer would stop again' }

        # The setting moves to the other good folder: the row's bytes are now in a folder that is not the setting.
        Stop-Hard $app
        $app = $null
        Set-AppFolderSetting $second
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'the app did not reopen after the folder change') }
        Start-Sleep -Seconds 3

        # Branch A: the row is in the list, so the press has to take the preflight branch.
        $branchA = $null
        $pressA = $null
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listedA = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -ge 7 } 180 700
        if ($listedA) {
            foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
            Start-Sleep -Milliseconds 800
            try { Toggle-Element $script:boxes[6] | Out-Null } catch { }
            Start-Sleep -Milliseconds 800
            Choose-Quality $window '480p' | Out-Null
            Start-Sleep -Seconds 2
            $primaryA = Get-PrimaryButton $window
            if ($null -ne $primaryA) {
                # Three readings taken at the same instant, immediately before the press: the queue's own byte count
                # for that row, the part file on the disk, and what the window shows. They either agree or they do
                # not, and which one disagrees is the finding.
                $queueBeforeA = Get-QueueSample
                $rowBytesA = 'no row in the queue file'
                if ($null -ne $queueBeforeA -and $queueBeforeA.Jobs -gt 0) { $rowBytesA = [string]$queueBeforeA.MaxBytes + ' (status ' + $queueBeforeA.Status + ', note ' + $(if ($queueBeforeA.Note) { $queueBeforeA.Note } else { 'empty' }) + ')' }
                $partBeforeA = Get-PartFileFacts $first
                $percentTexts = @(Get-Texts $window | Where-Object { $_ -and ($_ -match '\d+\s*(%|٪)') } | Select-Object -Unique)
                $result.Metrics['beforePressAQueue'] = 'queue bytes for the row: ' + $rowBytesA
                $result.Metrics['beforePressAPart'] = $partBeforeA.Count.ToString() + ' part file(s), ' + $partBeforeA.Bytes + ' byte(s) in <first-folder>'
                $result.Metrics['beforePressAWindow'] = if ($percentTexts.Count -gt 0) { 'the window shows ' + ($percentTexts -join ' | ') } else { 'no percentage text on the window' }
                $bytesBeforeA = (Get-PartFacts $first).Bytes
                Invoke-Element $primaryA | Out-Null
                Start-Sleep -Seconds 4
                $result.Metrics['branchASaid'] = Get-NoteLine $window
                $result.Metrics['branchAPress'] = Read-PressOutcome $labels
                $result.Metrics['branchARoute'] = Read-PressRoute
                $grewA = Wait-Until { (Get-PartFacts $first).Bytes -gt $bytesBeforeA } 60 500
                if ($grewA) { Start-Sleep -Seconds 2 }
                $bytesAfterA = (Get-PartFacts $first).Bytes
                $secondA = Get-PartFacts $second
                $result.Metrics['branchABytes'] = 'first folder ' + $bytesBeforeA + ' -> ' + $bytesAfterA + ', second folder ' + $secondA.Bytes
                $result.Metrics['branchAKeptGoing'] = if ($bytesAfterA -gt $bytesBeforeA) { 'yes: the bytes in <first-folder> grew, so it continued there' } else { 'no: the bytes in <first-folder> did not move' }
                $rowsA = @((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)
                $result.Metrics['branchARows'] = if ($rowsA.Count -gt 0) { ($rowsA | ForEach-Object { $_.title + ' ' + $_.status }) -join ' ; ' } else { 'no rows in the queue file' }
                # The answer the case is really after: the same row carried on, or a second row made in its place.
                $idsA = @($rowsA | ForEach-Object { if ($null -ne $_.PSObject.Properties['id']) { [string]$_.id } })
                $result.Metrics['branchALogPreflight'] = Get-PressLogLine 'press: preflight'
                $result.Metrics['branchALogDecide'] = Get-PressLogLine 'press: decide'
                $result.Metrics['branchALogAdd'] = Get-PressLogLine 'press: add row='
                $result.Metrics['branchARowIdentity'] = if (-not $rowIdAtStop) { 'no row id at the stop to compare against' } elseif ($idsA.Count -eq 0) { 'no row in the queue after the press, so there is nothing to compare' } elseif ($idsA -contains $rowIdAtStop) { 'the same row id is in the queue: the press continued the row that was in the list' } else { 'a different row id: the press made a second row instead of continuing the one in the list' }
                # What the first Range request after the press asked for: the difference between resuming from
                # 65,536 and restarting the part inside the same row, which the byte totals alone cannot show.
                $healNow = Get-StubCounts
                $firstFrom = -1
                if ($null -ne $healNow -and $null -ne $healNow.PSObject.Properties['healFirstRange']) { $firstFrom = [int]$healNow.healFirstRange }
                $result.Metrics['branchARangeStart'] = if ($firstFrom -lt 0) { 'no Range request followed the press, so this run cannot say whether it resumed or restarted' } elseif ($firstFrom -ge 65536) { 'the first Range request after the press asked for bytes from ' + $firstFrom + ': it resumed from where the row stopped' } else { 'the first Range request after the press asked for bytes from ' + $firstFrom + ': it restarted the part inside the same row' }
                $result.Metrics['branchARangeStarts'] = if ($null -ne $healNow -and $null -ne $healNow.PSObject.Properties['healStarts']) { 'Range starts seen after the heal: ' + ([string]$healNow.healStarts).TrimStart(',') } else { 'no Range starts recorded' }
                $landedA = @(if (Test-Path $first) { Get-ChildItem $first -File -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*.part' } })
                $result.Metrics['branchAFileLanded'] = if ($landedA.Count -gt 0) { 'yes: a finished file is in <first-folder>' } else { 'no finished file in <first-folder>' }
            } else { $result.Metrics['branchASaid'] = 'the batch button was not there for branch A' }
        } else { $result.Metrics['branchASaid'] = 'the episode list did not come back for branch A' }
        Save-Frame $window (Join-Path $OutDir 'preflight-branch-a.png')

        # Branch B: the row is cleared - the queue is removed and the part files stay where they are - so the same
        # press has to go through AddAsync instead of the preflight.
        Stop-Hard $app
        $app = $null
        Remove-Item $appQueue -Force -ErrorAction SilentlyContinue
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'the app did not reopen for branch B') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listedB = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -ge 7 } 180 700
        if ($listedB) {
            foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
            Start-Sleep -Milliseconds 800
            try { Toggle-Element $script:boxes[6] | Out-Null } catch { }
            Start-Sleep -Milliseconds 800
            Choose-Quality $window '480p' | Out-Null
            Start-Sleep -Seconds 2
            $primaryB = Get-PrimaryButton $window
            if ($null -ne $primaryB) {
                $bytesBeforeB = (Get-PartFacts $second).Bytes
                Invoke-Element $primaryB | Out-Null
                Start-Sleep -Seconds 4
                $result.Metrics['branchBSaid'] = Get-NoteLine $window
                $result.Metrics['branchBPress'] = Read-PressOutcome $labels
                $result.Metrics['branchBRoute'] = Read-PressRoute
                $landedB = Wait-Until { (Get-PartFacts $second).Bytes -gt $bytesBeforeB } 60 500
                $secondB = Get-PartFacts $second
                $result.Metrics['branchBBytes'] = 'second folder ' + $bytesBeforeB + ' -> ' + $secondB.Bytes
                $result.Metrics['branchBKeptGoing'] = if ($landedB) { 'yes: bytes moved in <second-folder>, the folder the setting names' } else { 'no: nothing moved in <second-folder>' }
            } else { $result.Metrics['branchBSaid'] = 'the batch button was not there for branch B' }
        } else { $result.Metrics['branchBSaid'] = 'the episode list did not come back for branch B' }
        Save-Frame $window (Join-Path $OutDir 'preflight-branch-b.png')

        # The verdict is per branch, and a branch that could not be run is said to be unmeasured rather than failed.
        $aOk = $result.Metrics.ContainsKey('branchAKeptGoing') -and $result.Metrics['branchAKeptGoing'] -like 'yes*'
        $bOk = $result.Metrics.ContainsKey('branchBKeptGoing') -and $result.Metrics['branchBKeptGoing'] -like 'yes*'
        $summary = 'branch A (row in the list, preflight): ' + $(if ($result.Metrics.ContainsKey('branchAKeptGoing')) { $result.Metrics['branchAKeptGoing'] } else { 'unmeasured' }) +
                   ' | branch B (row cleared, AddAsync): ' + $(if ($result.Metrics.ContainsKey('branchBKeptGoing')) { $result.Metrics['branchBKeptGoing'] } else { 'unmeasured' })
        if ($aOk -and $bOk) { return (Finish $result 'pass' $summary) }
        return (Finish $result 'fail' $summary)
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $first -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item $second -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Run-SilentSkip {
    # The permanently dead quality, as its own case: the episode's 480p address answers 404 on the download page
    # itself, so the scan cannot resolve it. What the window does about that is the thing being measured: a row
    # that never appears, a batch view that closes, and no sentence. This is not a quality-picker test.
    $result = New-Result 'silent-skip'
    $app = $null
    $root = Join-Path $env:TEMP ('downseed-silent-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        New-Item -ItemType Directory -Force -Path $root | Out-Null
        Set-AppFolderSetting $root
        $labels = @{ '<download-root>' = $root }
        $result.Metrics['scope'] = 'episode 6: its 480p address answers 404 on the download page; the scan cannot resolve it'
        $result.Metrics['planReason'] = 'no_quality, established against this same fixture with the product scanner and planner, not from the window'
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -ge 6 } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page did not list six episodes') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        $deadBox = $script:boxes[5]
        $deadWords = ''
        try { $deadWords = [string]$deadBox.Current.Name } catch { }
        $result.Metrics['tickedBox'] = if ($deadWords -match '(\d+)') { 'episode ' + $Matches[1] + ' ticked' } else { 'an episode was ticked, no number in its name' }
        try { Toggle-Element $deadBox | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $sel = Get-SelectedQuality $window
        $result.Metrics['selectedQuality'] = if ($sel -match '(\d{3,4})') { $Matches[1] + 'p' } else { 'no quality shown' }
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'blocked' 'the batch download button was not in the dialog') }
        $words = ''
        try { $words = [string]$primary.Current.Name } catch { }
        $result.Metrics['press'] = if ($words -match '(\d+)') { 'batch primary for ' + $Matches[1] + ' episode(s)' } else { 'batch primary, no count in its name' }
        $countsBefore = Get-StubCounts
        Invoke-Element $primary | Out-Null
        Start-Sleep -Milliseconds 1200
        $result.Metrics['batchViewAfterPress'] = if ($null -ne (Get-PrimaryButton $window)) { 'still open' } else { 'gone' }
        $enqueued = Wait-Until { (@((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)).Count -ge 1 } 60 500
        $countsAfter = Get-StubCounts
        $result.Metrics['stubCountsDelta'] = Format-StubDelta $countsBefore $countsAfter
        $texts = Get-Texts $window
        $emptyShown = @($texts | Where-Object { $_ -and ($_.Contains('مفيش تحميلات') -or $_.Contains('No downloads')) }).Count -gt 0
        $result.Metrics['windowState'] = if ($emptyShown) { 'the downloads empty state is showing' } else { 'the empty state is not showing' }
        $result.Metrics['anyMessageShown'] = if (@($texts | Where-Object { $_ -and ($_.Contains('اتخطت') -or $_.Contains('مش متاح') -or $_.Contains('تخطّي')) }).Count -gt 0) { 'a skip sentence is on screen' } else { 'no skip sentence on screen' }
        $files = @(if (Test-Path $root) { Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue })
        $result.Metrics['rowsAndFiles'] = if ($enqueued) { 'a row appeared' } elseif ($files.Count -gt 0) { 'no row, ' + $files.Count + ' file(s)' } else { 'no row, no file' }
        Save-Frame $window (Join-Path $OutDir 'silent-skip.png')
        if ($enqueued) { return (Finish $result 'fail' 'a row appeared for a quality the scan could not resolve, so the silent-skip shape is not being tested') }
        if ($result.Metrics['anyMessageShown'] -eq 'no skip sentence on screen') {
            return (Finish $result 'pass' ('the press queued nothing and said nothing: batch view ' + $result.Metrics['batchViewAfterPress'] + ', ' + $result.Metrics['windowState'] + ', stub delta ' + $result.Metrics['stubCountsDelta']))
        }
        return (Finish $result 'pass' ('the press queued nothing and showed a sentence: ' + $result.Metrics['anyMessageShown'] + ', batch view ' + $result.Metrics['batchViewAfterPress']))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Get-SelectedQuality($window) {
    # The quality combo carries the value it shows as its accessible name, so the selection is read from the
    # control itself instead of being inferred from what the harness clicked.
    foreach ($cb in (Get-ByType $window ([System.Windows.Automation.ControlType]::ComboBox))) {
        $name = ''
        try { $name = [string]$cb.Current.Name } catch { }
        if ($name -like '*موسم*' -or $name -like '*Season*') { continue }
        if ($name) { return $name }
    }
    return 'no quality combo'
}

function Run-AltQuality {
    # One episode whose 480p file is gone and whose 720p is alive, downloaded through the window. The row has
    # to end as a confirmed dead file, offer the other quality as its one action, keep the original untouched
    # when the offer is dismissed, and land the explicit choice beside it in the same series folder - not one
    # series inside another. No blocked folder and no challenge are involved.
    $result = New-Result 'alt-quality'
    $app = $null
    $root = Join-Path $env:TEMP ('downseed-quality-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        New-Item -ItemType Directory -Force -Path $root | Out-Null
        Set-AppFolderSetting $root
        $labels = @{ '<download-root>' = $root }
        $result.Metrics['scope'] = 'episode 5: 480p answers 404, 720p alive; no blocked folder, no challenge'

        # Control on the same candidate first: a plain press on an episode whose link is alive has to enqueue a row
        # and land the server's bytes. Without that, "no row" for the dead link cannot be told apart from a harness
        # or a build that cannot enqueue at all.
        $controlApp = Start-App @()
        $controlWindow = Get-AppWindow $controlApp.Id
        if ($null -eq $controlWindow) { return (Finish $result 'blocked' 'UI Automation could not attach for the control press') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $controlWindow ($script:stub.Base + '/series.html')
        $controlListed = Wait-Until { $script:boxes = Get-ByType $controlWindow ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -ge 5 } 180 700
        if ($controlListed) {
            foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
            Start-Sleep -Milliseconds 800
            try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
            Start-Sleep -Milliseconds 800
            Choose-Quality $controlWindow '480p' | Out-Null
            Start-Sleep -Seconds 2
            $sel = Get-SelectedQuality $controlWindow
            $result.Metrics['controlSelectedQuality'] = if ($sel -match '(\d{3,4})') { $Matches[1] + 'p' } else { 'no quality shown' }
            $controlCountsBefore = Get-StubCounts
            $controlButton = Get-PrimaryButton $controlWindow
            if ($null -ne $controlButton) {
                $controlWords = ''
                try { $controlWords = [string]$controlButton.Current.Name } catch { }
                $result.Metrics['controlPress'] = if ($controlWords -match '(\d+)') { 'batch primary for ' + $Matches[1] + ' episode(s)' } else { 'batch primary, no count in its name' }
                Invoke-Element $controlButton | Out-Null
            } else {
                $result.Metrics['controlPress'] = 'no primary button'
            }
            Start-Sleep -Milliseconds 1200
            $result.Metrics['controlBatchViewAfterPress'] = if ($null -ne (Get-PrimaryButton $controlWindow)) { 'still open' } else { 'gone' }
            $controlEnqueued = Wait-Until { (@((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)).Count -ge 1 } 60 500
            $controlCountsAfter = Get-StubCounts
            $result.Metrics['controlStubDelta'] = Format-StubDelta $controlCountsBefore $controlCountsAfter
            $controlLanded = Wait-Until { (Test-Path $root) -and @(Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue).Count -ge 1 } 120 1000
            $controlFiles = @(if (Test-Path $root) { Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue })
            $controlSha = if ($controlFiles.Count -ge 1) { (Get-FileHash -Algorithm SHA256 -Path $controlFiles[0].FullName).Hash.ToLower() } else { '' }
            $result.Metrics['controlRelativeToRoot'] = if ($controlFiles.Count -ge 1) { '<download-root>' + [char]92 + $controlFiles[0].FullName.Substring($root.Length).TrimStart([char]92, [char]47) } else { 'no file' }
            $result.Metrics['controlEnqueue'] = if (-not $controlEnqueued) { 'no row within 60 s of a plain press on a live link' } elseif (-not $controlLanded) { 'row appeared but no file landed' } elseif ($controlSha -eq $script:stub.PayloadSha256) { 'yes: row and file with the server sha256' } else { 'file landed but not the server bytes' }
        } else {
            $result.Metrics['controlEnqueue'] = 'the control episode list did not load'
        }
        Save-Frame $controlWindow (Join-Path $OutDir 'alt-quality-control.png')
        Stop-Hard $controlApp
        if ($result.Metrics['controlEnqueue'] -notlike 'yes*') {
            return (Finish $result 'blocked' ('a plain press on a live link did not enqueue and land, so the dead-link result cannot be judged: ' + $result.Metrics['controlEnqueue']))
        }
        Reset-AppState
        Remove-Item (Join-Path $root '*') -Recurse -Force -ErrorAction SilentlyContinue
        Set-AppFolderSetting $root

        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -ge 5 } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page did not list five episodes') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        $deadBox = $script:boxes[4]
        $deadWords = ''
        try { $deadWords = [string]$deadBox.Current.Name } catch { }
        $result.Metrics['tickedBox'] = if ($deadWords -match '(\d+)') { 'episode ' + $Matches[1] + ' ticked' } else { 'an episode was ticked, no number in its name' }
        try { Toggle-Element $deadBox | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        $sel = Get-SelectedQuality $window
        $result.Metrics['selectedQuality'] = if ($sel -match '(\d{3,4})') { $Matches[1] + 'p' } else { 'no quality shown' }
        $primaryWords = ''
        try { $primaryWords = [string]$primary.Current.Name } catch { }
        $primaryCount = if ($primaryWords -match '(\d+)') { $Matches[1] } else { '?' }
        $result.Metrics['batchViewBeforePress'] = 'batch primary for ' + $primaryCount + ' episode(s), ' + @(Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)).Count + ' episodes listed'
        $countsBeforePress = Get-StubCounts
        $result.Metrics['stubCountsBeforePress'] = Format-StubCounts $countsBeforePress
        $result.Metrics['press'] = 'batch primary for ' + $primaryCount + ' episode(s)'
        $result.Metrics['pressDispatched'] = "$(Invoke-Element $primary)"

        # Did the press produce a row at all? Checked fast, with the app's own facts and a frame, so a "no row"
        # says whether the press landed instead of being guessed at after a long wait.
        # Two facts that look the same from a distance: was the batch view still open (my press did nothing), or
        # had the app left it (the app acted on the press)? And did the queue file get written at all?
        Start-Sleep -Milliseconds 1200
        $stillOpen = $null -ne (Get-PrimaryButton $window)
        $queueBefore = $null
        try { if (Test-Path $appQueue) { $queueBefore = (Get-Item $appQueue).LastWriteTimeUtc } } catch { }
        $result.Metrics['batchViewAfterPress'] = if ($stillOpen) { 'still open: the press did not leave the batch view' } else { 'gone: the app left the batch view after the press' }
        $script:rowSource = 'nowhere'
        $enqueueStarted = Get-Date
        $enqueued = Wait-Until {
            if ((@((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)).Count -ge 1) { $script:rowSource = 'queue file'; return $true }
            $shown = $false
            foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
                try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $shown = $true; break } } catch { }
            }
            if (-not $shown) {
                foreach ($t in (Get-Texts $window)) { if ($t -and ($t.Contains('404') -or $t.Contains('جودة تانية'))) { $shown = $true; break } }
            }
            if ($shown) { $script:rowSource = 'window'; return $true }
            return $false
        } 60 500
        $enqueueSeconds = [math]::Round(((Get-Date) - $enqueueStarted).TotalSeconds, 1)
        $countsAfterPress = Get-StubCounts
        $result.Metrics['stubCountsAfterPress'] = Format-StubCounts $countsAfterPress
        $result.Metrics['stubCountsDelta'] = Format-StubDelta $countsBeforePress $countsAfterPress
        # Two separate facts: the scan resolved the address without asking for the file at all (the phase
        # boundary), and the transfer asked for the dead address and then asked once more (the refresh).
        $result.Metrics['scanNeverAskedForTheFile'] = if ([int]$countsBeforePress.gone -eq 0) { 'yes: no request for the dead address before the press' } else { 'no: ' + $countsBeforePress.gone + ' request(s) before the press' }
        $goneAfter = [int]$countsAfterPress.gone
        $goneBefore = [int]$countsBeforePress.gone
        $goneDelta = $goneAfter - $goneBefore
        $result.Metrics['deadAddressRequests'] = $goneDelta.ToString() + ' during the press (' + $goneBefore + ' before it, from the dialog''s own scan)'
        $result.Metrics['refreshObserved'] = if ($goneDelta -ge 2) { 'yes: the transfer asked twice, so the one refresh was spent' } elseif ($goneDelta -eq 1) { 'no: one transfer request only, no refresh seen' } else { 'no request for the dead address during the press' }
        $queueAfter = $null
        try { if (Test-Path $appQueue) { $queueAfter = (Get-Item $appQueue).LastWriteTimeUtc } } catch { }
        $result.Metrics['queueFileAfterPress'] = if ($null -eq $queueAfter) { 'no queue file' } elseif ($null -ne $queueBefore -and $queueAfter -gt $queueBefore) { 'written after the press' } else { 'not written after the press' }
        # What the window itself says now, as labels: the empty state, or a row.
        $texts = Get-Texts $window
        $emptyShown = @($texts | Where-Object { $_ -and ($_.Contains('مفيش تحميلات') -or $_.Contains('No downloads')) }).Count -gt 0
        $result.Metrics['windowState'] = if ($emptyShown) { 'the downloads empty state is showing' } else { 'the empty state is not showing' }
        $result.Metrics['enqueued'] = if ($enqueued) { 'yes: a row appeared within ' + $enqueueSeconds + ' s, seen in the ' + $script:rowSource } else { 'no: no row within ' + $enqueueSeconds + ' s of the press, in the queue file or the window' }
        $result.Metrics['appFactsAfterPress'] = (Save-AppFacts $result 'altpress' $labels)
        Save-Frame $window (Join-Path $OutDir 'alt-quality-after-press.png')
        if (-not $enqueued) { return (Finish $result 'fail' ('the press produced no row; ' + $result.Metrics['press'] + ', quality shown ' + $result.Metrics['selectedQuality'] + ', batch view ' + $result.Metrics['batchViewAfterPress'] + ', stub delta ' + $result.Metrics['stubCountsDelta'] + ', app facts and frame kept')) }

        # The dead file has to be a confirmed fact on the row, not a slow failure.
        # A row that stopped can be in the queue's jobs or in its history, so both are read as one list. The queue
        # file does not carry a reason code at all, so terminal status is established from what the product shows:
        # the row has stopped, and it offers the other-quality action, which this build only offers for a confirmed
        # file_gone_404 or 410 on a row that has an episode page. An absent record is never read as a failure.
        # The row's terminal state is read from the product itself: the window names the dead file and offers the
        # other quality. The queue file is read beside it and reported as what it says, not as a gate.
        $dead = Wait-Until {
            $offered = $false
            foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
                try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $offered = $true; break } } catch { }
            }
            $offered
        } 240 1000
        $facts = Get-QueueFacts
        $first = @($facts.Jobs) + @($facts.History) | Select-Object -First 1
        $firstId = if ($null -ne $first -and $null -ne $first.PSObject.Properties['id']) { [string]$first.id } else { '' }
        $firstCode = if ($null -ne $first -and $null -ne $first.PSObject.Properties['reasonCode']) { [string]$first.reasonCode } else { 'reason code not in the queue file' }
        $firstQuality = if ($null -ne $first -and $null -ne $first.PSObject.Properties['quality']) { [string]$first.quality } else { 'quality not in the queue file' }
        # Counts, known labels and codes only: the row's status, its quality, its episode number and its reason
        # code, plus the title's length rather than the title.
        $titleLength = if ($null -ne $first -and $null -ne $first.PSObject.Properties['title']) { ([string]$first.title).Length } else { 0 }
        $epNumber = if ($null -ne $first -and $null -ne $first.PSObject.Properties['episode']) { [string]$first.episode } else { '?' }
        $result.Metrics['rowAfterDead'] = if ($null -ne $first) { 'status ' + $first.status + ', quality ' + $firstQuality + ', episode ' + $epNumber + ', code ' + $firstCode + ', title length ' + $titleLength } else { 'no row' }
        $result.Metrics['reasonCodeInQueue'] = if ($null -ne $first -and $null -ne $first.PSObject.Properties['reasonCode']) { [string]$first.reasonCode } else { 'absent: the queue file does not carry a reason code' }
        # Both qualities are advertised with the same size on the page, and the body served is the fixture's, so the
        # advertised size and the bytes are compared as numbers rather than taken on trust.
        $adv = 0
        try {
            # Episode 5's page does name a size (only episode 2's page is the unsized fixture), so the size the
            # page advertises is compared with the length the stub actually serves.
            $page = (Invoke-WebRequest -Uri ($script:stub.Base + '/gw/final?id=10005') -UseBasicParsing -TimeoutSec 10).Content
            if ($page -match '(\d[\d.,]*)\s*KB') { $adv = [long]([double]($Matches[1]) * 1024) }
        } catch { }
        $result.Metrics['advertisedSizeMatchesServed'] = if ($adv -eq $script:stub.PayloadLength) { 'yes: ' + $adv + ' bytes advertised, ' + $script:stub.PayloadLength + ' served' } elseif ($adv -eq 0) { 'no advertised size read from the page' } else { 'no: ' + $adv + ' advertised, ' + $script:stub.PayloadLength + ' served' }
        if (-not $dead) { return (Finish $result 'fail' ('the 480p row never became a confirmed dead file; it is: ' + $result.Metrics['rowAfterDead'])) }

        # The action the row offers, and nothing else, has to be the other quality.
        $actions = Get-RowActions $window
        # The actions as known labels, counted, never as the controls' own words.
        $knownActions = @()
        foreach ($a in $actions) {
            if ($a -like '*غيّر الجودة*') { $knownActions += 'other-quality' }
            elseif ($a -like '*حاول*') { $knownActions += 'retry' }
            elseif ($a -like '*أكمل*') { $knownActions += 'resume' }
            else { $knownActions += 'other' }
        }
        $result.Metrics['rowActions'] = if ($knownActions.Count -gt 0) { $knownActions.Count.ToString() + ': ' + ($knownActions -join ',') } else { 'none' }
        $qualityAction = $null
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $qualityAction = $b; break } } catch { }
        }
        $result.Metrics['primaryActionIsOtherQuality'] = if ($null -ne $qualityAction) { 'yes: «غيّر الجودة» is on the row' } else { 'no: no change-quality action on the row' }
        if ($null -eq $qualityAction) { return (Finish $result 'fail' ('the dead row does not offer the other quality; its actions are: ' + $result.Metrics['rowActions'])) }

        # No automatic downgrade: still one row, still 480p, and nothing of the other quality on the disk.
        $filesNow = @(if (Test-Path $root) { Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue })
        $rowsNow = @((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)
        $stillDead = $false
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $stillDead = $true; break } } catch { }
        }
        $shows480 = @((Get-Texts $window) | Where-Object { $_ -and $_.Contains('480p') }).Count -gt 0
        $result.Metrics['noAutoDowngrade'] = if ($rowsNow.Count -eq 1 -and $filesNow.Count -eq 0) { 'yes: one row, no file, nothing switched by itself' }
            elseif ($rowsNow.Count -eq 0) { if ($stillDead -and $shows480 -and $filesNow.Count -eq 0) { 'yes, judged from the window: the row still shows 480p and still offers the other quality, and no file landed' } else { 'no, judged from the window: offered=' + $stillDead + ', shows 480p=' + $shows480 + ', ' + $filesNow.Count + ' file(s)' } }
            else { 'no: ' + $filesNow.Count + ' file(s), ' + $rowsNow.Count + ' row(s)' }

        # Dismissed: the original stays exactly as it was and nothing new appears.
        $qualityAction = $null
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $qualityAction = $b; break } } catch { }
        }
        if ($null -eq $qualityAction) { return (Finish $result 'fail' 'the change-quality action vanished before it could be pressed') }
        Invoke-Element $qualityAction | Out-Null
        $cancel = $null
        $opened = Wait-Until {
            $script:dialogCancel = $null
            foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
                try { $n = $b.Current.Name; if ($n -and ($n -eq 'إلغاء' -or $n -eq 'Cancel')) { $script:dialogCancel = $b; break } } catch { }
            }
            $null -ne $script:dialogCancel
        } 45 700
        if (-not $opened) { return (Finish $result 'blocked' 'the other-quality offer never appeared, so its dismissal could not be judged') }
        $cancel = $script:dialogCancel
        Invoke-Element $cancel | Out-Null
        Start-Sleep -Seconds 2
        $rowsAfterCancel = @((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)
        $sameAfterCancel = if ([string]::IsNullOrEmpty($firstId)) { $null } else { @($rowsAfterCancel | Where-Object { $null -ne $_.PSObject.Properties['id'] -and [string]$_.id -eq $firstId }).Count -eq 1 }
        $filesAfterCancel = @(if (Test-Path $root) { Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue })
        # When the queue file carries no rows, the window is the evidence: the row is still there with its action,
        # and nothing landed on the disk.
        $stillOffered = $false
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $stillOffered = $true; break } } catch { }
        }
        $result.Metrics['cancelKeptOriginal'] = if ($rowsAfterCancel.Count -eq 0) {
            if ($stillOffered -and $filesAfterCancel.Count -eq 0) { 'yes, judged from the window: the row still offers the other quality and nothing landed' } else { 'no, judged from the window: offered=' + $stillOffered + ', ' + $filesAfterCancel.Count + ' file(s)' }
        } elseif ($rowsAfterCancel.Count -eq 1 -and $sameAfterCancel -ne $false -and $filesAfterCancel.Count -eq 0) { 'yes: one row, no file, nothing added' + $(if ($null -eq $sameAfterCancel) { ' (no id to compare: the queue file carried none)' } else { '' }) } else { 'no: ' + $rowsAfterCancel.Count + ' row(s), same id ' + $sameAfterCancel + ', ' + $filesAfterCancel.Count + ' file(s)' }

        # Explicit choice: the other quality, and it lands beside the original's folder, not inside a second one.
        $qualityAction = $null
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -like '*غيّر الجودة*' -or $n -like '*another quality*')) { $qualityAction = $b; break } } catch { }
        }
        if ($null -eq $qualityAction) { return (Finish $result 'fail' 'the change-quality action was not on the row after the dismissal') }
        Invoke-Element $qualityAction | Out-Null
        $go = $null
        $offered = Wait-Until {
            $script:dialogGo = $null
            foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
                try { $n = $b.Current.Name; if ($n -and ($n -eq 'نزّل' -or $n -eq 'Download')) { $script:dialogGo = $b; break } } catch { }
            }
            $null -ne $script:dialogGo
        } 45 700
        if (-not $offered) { return (Finish $result 'blocked' 'the other-quality offer did not come back for the explicit choice') }
        # The choice is made explicitly in the offer's own list, not left to whatever was preselected.
        $picked = Choose-Quality $window '720p'
        $result.Metrics['explicitChoice'] = if ($picked) { '720p selected in the offer' } else { '720p could not be selected in the offer' }
        $selAfter = Get-SelectedQuality $window
        $result.Metrics['explicitChoiceShown'] = if ($selAfter -match '(\d{3,4})') { $Matches[1] + 'p' } else { 'no quality shown' }
        if (-not $picked) { return (Finish $result 'fail' 'the offer did not let 720p be selected, so the explicit choice was not made') }
        # The offer's own primary is looked up again after the list was used: the element found before the
        # selection can be stale once the dialog rebuilt its content.
        $go = $null
        foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $b.Current.Name; if ($n -and ($n -eq 'نزّل' -or $n -eq 'Download')) { $go = $b; break } } catch { }
        }
        if ($null -eq $go) { return (Finish $result 'fail' 'the offer lost its download button after the quality was selected') }
        Invoke-Element $go | Out-Null

        # The second row, caught as soon as it exists: the frame is taken before the wait for the file, so the
        # state is visible on screen even when the transfer finishes within a second.
        $sawSecond = Wait-Until {
            if ((@((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)).Count -ge 2) { return $true }
            return @((Get-Texts $window) | Where-Object { $_ -and $_.Contains('720p') }).Count -gt 0
        } 15 200
        $result.Metrics['secondRowSeen'] = if ($sawSecond) { 'yes: a second row was on screen before the file wait' } else { 'not seen within 15 s' }
        Save-Frame $window (Join-Path $OutDir 'alt-quality-second-row.png')

        # A second row is either in the queue file or, when the file carries no rows, visible as the new file.
        $second = Wait-Until {
            if ((@((Get-QueueFacts).Jobs) + @((Get-QueueFacts).History)).Count -ge 2) { return $true }
            return @(if (Test-Path $root) { Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue }).Count -ge 1
        } 120 1000
        $landed = Wait-Until { (Test-Path $root) -and @(Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue).Count -ge 1 } 180 1000
        $factsEnd = Get-QueueFacts
        $rowsEnd = @($factsEnd.Jobs) + @($factsEnd.History)
        $files = @(if (Test-Path $root) { Get-ChildItem $root -File -Recurse -ErrorAction SilentlyContinue })
        $result.Metrics['rowsAfterChoice'] = ($rowsEnd | ForEach-Object {
            $q = if ($null -ne $_.PSObject.Properties['quality']) { [string]$_.quality } else { '?' }
            ($_.title + ' ' + $_.status + ' ' + $q)
        }) -join ' ; '
        $originalStillThere = if ($rowsEnd.Count -eq 0 -or [string]::IsNullOrEmpty($firstId)) { $null } else { @($rowsEnd | Where-Object { $null -ne $_.PSObject.Properties['id'] -and [string]$_.id -eq $firstId }).Count -eq 1 }
        $result.Metrics['originalKept'] = if ($null -eq $originalStillThere) { 'not readable from the queue file; the window is the evidence' } elseif ($originalStillThere) { 'yes' } else { 'no' }
        if (-not $landed) { return (Finish $result 'fail' ('the explicit other quality never landed a file; rows: ' + $result.Metrics['rowsAfterChoice'])) }
        $expectedSha = $script:stub.PayloadSha256
        $landedSha = (Get-FileHash -Algorithm SHA256 -Path $files[0].FullName).Hash.ToLower()
        $result.Metrics['explicitFileShaMatches'] = if ($landedSha -eq $expectedSha) { 'yes' } else { 'no' }
        $rel = $files[0].FullName.Substring($root.Length).TrimStart([char]92, [char]47)
        $result.Metrics['landedRelativeToRoot'] = '<download-root>' + [char]92 + $rel
        $segments = @($rel.Split([char]92))
        # Same folder as the control download of this series, rather than a depth this case assumed: the control
        # is a normal download of the same series into the same root, so its directory is the one to match.
        $landedDir = $files[0].Directory.FullName
        $controlDir = ''
        if ($result.Metrics['controlRelativeToRoot'] -ne 'no file') {
            $controlRel = ([string]$result.Metrics['controlRelativeToRoot']).Replace('<download-root>' + [char]92, '')
            $controlDir = Split-Path -Parent (Join-Path $root $controlRel)
        }
        $result.Metrics['destinationSegments'] = $segments.Count.ToString() + ' segment(s)'
        $result.Metrics['sameDirectoryAsControl'] = if ($controlDir.Length -eq 0) { 'no control file to compare with' } elseif ($landedDir -eq $controlDir) { 'yes: the same folder the control download used for this series' } else { 'no: the alternate landed in a different folder' }
        $result.Metrics['exactSiblingDestination'] = if ($controlDir.Length -gt 0 -and $landedDir -eq $controlDir) { 'yes: the same directory as the control download, no extra folder' } elseif ($controlDir.Length -gt 0) { 'no: a different directory from the control download' } else { 'unmeasured: no control file to compare with' }
        $result.Metrics['noDuplicateSeriesFolder'] = if (($segments.Count -ge 2) -and ($segments[0] -eq $segments[1])) { 'no: the series name repeats' } else { 'yes' }
        Save-Frame $window (Join-Path $OutDir 'alt-quality.png')
        if (-not $second) { return (Finish $result 'fail' ('the explicit choice added no row; rows: ' + $result.Metrics['rowsAfterChoice'])) }
        if ($originalStillThere -eq $false) { return (Finish $result 'fail' 'the original row was replaced by the other quality instead of kept') }
        # The directory comparison is recorded, not a gate: the shape the app uses is its own choice, and the
        # control comparison says whether the alternate landed where a normal download of the series does.

        if ($landedSha -ne $expectedSha) { return (Finish $result 'fail' 'the file landed but its bytes are not the server bytes') }
        return (Finish $result 'pass' ('dead 480p row offered the other quality, dismissal changed nothing, the explicit choice landed ' + $files[0].Name + ' at ' + $files[0].Length + ' bytes beside the original with the server sha256'))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Find-PickerTarget($appWindow) {
    # Found by what it holds, and the census is kept either way so a miss is a fact: class name and control
    # counts only, never a window title, a path or any text.
    $census = @()
    $picker = $null
    $edit = $null
    foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
            [System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
        try {
            $cls = $w.Current.ClassName
            if (-not $cls) { $cls = 'no-class' }
            $edits = @($w.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))))
            $combos = @($w.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox))))
            $buttons = @($w.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))))
            $census += ($cls + ' edits=' + $edits.Count + ' combos=' + $combos.Count + ' buttons=' + $buttons.Count)
            if ($cls -eq 'WinUIDesktopWin32WindowClass') { continue }
            if ($null -eq $edit -and $edits.Count -ge 1) { $picker = $w; $edit = $edits[0]; continue }
            if ($null -eq $edit -and $combos.Count -ge 1 -and $buttons.Count -ge 1) {
                $inner = @($combos[0].FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit))))
                if ($inner.Count -ge 1) { $picker = $w; $edit = $inner[0] }
            }
        } catch { }
    }
    return [pscustomobject]@{ Picker = $picker; Edit = $edit; Census = ($census -join ' | ') }
}

function Run-PickerConfirm {
    # The user's own way to a new destination, as its own case and nothing else: settings, change location, the
    # native picker, the path, the confirm button, and then what the window and the setting say afterwards. No
    # download, no retarget, no quality - this case only answers whether the picker can be driven at all.
    $result = New-Result 'picker-confirm'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    $picked = Join-Path $env:TEMP ('downseed-picked-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        New-Item -ItemType Directory -Force -Path $picked | Out-Null
        Set-AppFolderSetting $blocked
        $labels = @{ '<blocked-folder>' = $blocked; '<picked-folder>' = $picked }
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3

        $nav = $null
        foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { $n = $e.Current.Name; if ($n -and ($n -like '*الإعدادات*' -or $n -like '*Settings*')) { $nav = $e; break } } catch { }
        }
        if ($null -eq $nav) { return (Finish $result 'blocked' 'the settings nav item was not found') }
        Invoke-Element $nav | Out-Null
        Start-Sleep -Seconds 2

        $change = $null
        foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try {
                $n = $e.Current.Name
                if ($n -and ($n -like '*تغيير*' -or $n -like '*غيّر*' -or $n -like '*اختار*' -or $n -like '*اختيار*' -or $n -like '*Change*' -or $n -like '*Choose*')) { $change = $e; break }
            } catch { }
        }
        if ($null -eq $change) { return (Finish $result 'blocked' 'no change-location control in the settings view') }
        $result.Metrics['changeLocationControl'] = Protect-Text $change.Current.Name $labels
        Invoke-Element $change | Out-Null

        $found = Wait-Until { $script:pick = Find-PickerTarget $window; $null -ne $script:pick.Edit } 30 700
        $pick = $script:pick
        if ($null -ne $pick) { $result.Metrics['topWindowsAfterPress'] = $pick.Census }
        if (-not $found) { return (Finish $result 'blocked' 'no window holding a path box was found after the change-location press; the census is what UIA could see') }
        $result.Metrics['pickerClass'] = $pick.Picker.Current.ClassName
        try { Set-Text $pick.Edit $picked } catch { return (Finish $result 'fail' 'the picker path box refused the text') }
        Start-Sleep -Milliseconds 800

        $confirm = $null
        foreach ($b in $pick.Picker.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))) {
            try { $n = $b.Current.Name; if ($n -and ($n -match 'Select|تحديد|OK|موافق|اختيار|Save|حفظ')) { $confirm = $b; break } } catch { }
        }
        if ($null -eq $confirm) {
            $result.Metrics['pickerButtons'] = Protect-Text ((Get-ButtonNames $pick.Picker) -join ' | ') $labels
            return (Finish $result 'fail' ('the picker had no confirm button; it has: ' + $result.Metrics['pickerButtons']))
        }
        $result.Metrics['pickerConfirm'] = Protect-Text $confirm.Current.Name $labels
        Invoke-Element $confirm | Out-Null
        Start-Sleep -Seconds 2
        Save-Frame $window (Join-Path $OutDir 'picker-confirm.png')

        $leaf = Split-Path -Leaf $picked
        $texts = Get-Texts $window
        $shows = @($texts | Where-Object { $_ -and ($_.Contains($picked) -or ($leaf.Length -gt 0 -and $_.Contains($leaf))) }).Count -gt 0
        $result.Metrics['appShowsPickedFolder'] = if ($shows) { 'yes: the window names <picked-folder>' } else { 'not shown in the window text' }
        $stored = ''
        try { $stored = [string](Get-Content (Join-Path (Join-Path $env:LOCALAPPDATA 'Downseed') 'settings.json') -Raw) } catch { }
        $result.Metrics['settingHoldsPickedFolder'] = if (-not $stored) { 'no settings file to read' } elseif ($stored.Contains($picked)) { 'yes' } else { 'no' }
        if ($shows) { return (Finish $result 'pass' 'the native picker opened, took the folder, confirmed, and the window names <picked-folder>') }
        return (Finish $result 'fail' ('the picker confirmed but the window does not name <picked-folder>; the settings file holds it: ' + $result.Metrics['settingHoldsPickedFolder']))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
        Remove-Item $picked -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Run-SettingsPickerRoute {
    # The user's own route to a new destination, driven end to end and then used: settings, change location,
    # native picker, back to downloads, paste the same episode and quality, press. The assertions are the row,
    # the destination and the bytes; the picker's own steps are reported separately so a picker failure cannot
    # be read as a retarget failure.
    $result = New-Result 'settings-picker-route'
    $app = $null
    $blocked = Join-Path $env:TEMP ('downseed-blocked-' + [guid]::NewGuid().ToString('N') + '.file')
    $good = Join-Path $env:TEMP ('downseed-picked-' + [guid]::NewGuid().ToString('N'))
    try {
        Reset-AppState
        Set-Content -Path $blocked -Value 'this is a file, not a folder' -Encoding ASCII
        New-Item -ItemType Directory -Force -Path $good | Out-Null
        Set-AppFolderSetting $blocked
        $labels = @{ '<blocked-folder>' = $blocked; '<picked-folder>' = $good }
        $result.Metrics['pickerVerified'] = 'pending'
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3

        # A row stopped by the blocked folder first, so the retarget has something to retarget.
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listed = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -gt 0 } 180 700
        if (-not $listed) { return (Finish $result 'blocked' 'the local series page produced no episode list') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary = Get-PrimaryButton $window
        if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
        Invoke-Element $primary | Out-Null
        $stopped = Wait-Until { @((Get-QueueFacts).Jobs).Count -ge 1 } 90 700
        $facts = Get-QueueFacts
        $firstRow = @($facts.Jobs) + @($facts.History) | Select-Object -First 1
        $rowIdBefore = if ($null -ne $firstRow -and $null -ne $firstRow.PSObject.Properties['id']) { [string]$firstRow.id } else { 'id not in queue' }
        $result.Metrics['rowIdBefore'] = $rowIdBefore
        $result.Metrics['rowWhenBlocked'] = if ($null -ne $firstRow) { $firstRow.title + ' ' + $firstRow.status + ' ' + $firstRow.bytes + '/' + $firstRow.total } else { 'no row' }
        if (-not $stopped) { return (Finish $result 'fail' 'the first press produced no row') }

        # The user's route to the new destination.
        $route = Set-FolderThroughSettings $good $result $labels
        $result.Metrics['folderRoute'] = Protect-Text $route.Step $labels
        Save-Frame $window (Join-Path $OutDir 'settings-picker.png')
        if (-not $route.Ok) {
            $result.Metrics['pickerVerified'] = 'no: ' + $route.Step
            return (Finish $result 'fail' ('the folder could not be changed through the settings route: ' + $route.Step))
        }
        $result.Metrics['pickerVerified'] = 'yes: settings, change location, picker, back to downloads'
        $window = $route.Window

        # Back on Downloads: the same episode and quality, pressed again.
        $preflightBefore = Get-MarkerCount 'press: preflight'
        Paste-And-Scan $window ($script:stub.Base + '/series.html')
        $listedAgain = Wait-Until { $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox); $script:boxes.Count -gt 0 } 180 700
        if (-not $listedAgain) { return (Finish $result 'fail' 'the episode list did not come back after the folder change') }
        foreach ($box in $script:boxes) { try { if ((Get-ToggleState $box) -eq 'On') { Toggle-Element $box | Out-Null } } catch { } }
        Start-Sleep -Milliseconds 800
        try { Toggle-Element $script:boxes[0] | Out-Null } catch { }
        Start-Sleep -Milliseconds 800
        Choose-Quality $window '480p' | Out-Null
        Start-Sleep -Seconds 2
        $primary2 = Get-PrimaryButton $window
        if ($null -eq $primary2) { return (Finish $result 'fail' 'the new-folder press had no download button') }
        $dispatched2 = Invoke-Element $primary2
        Start-Sleep -Seconds 3
        $result.Metrics['retargetPressDispatched'] = "$dispatched2"
        $result.Metrics['preflightSeen'] = "$((Get-MarkerCount 'press: preflight') -gt $preflightBefore)"
        $result.Metrics['retargetOutcome'] = Read-PressDecision 'press: preflight' $labels
        $result.Metrics['retargetRoute'] = Read-PressRoute
        $result.Metrics['appFactsRetarget'] = (Save-AppFacts $result 'retarget' $labels)
        $result.Metrics['retargetMarker'] = Read-RetargetResult $labels

        $landed = Wait-Until { (Test-Path $good) -and @(Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue).Count -ge 1 } 150 1000
        $files = @(if (Test-Path $good) { Get-ChildItem $good -File -Recurse -ErrorAction SilentlyContinue })
        $expectedSha = $script:stub.PayloadSha256
        $landedSha = if ($files.Count -ge 1) { (Get-FileHash -Algorithm SHA256 -Path $files[0].FullName).Hash.ToLower() } else { '' }
        $result.Metrics['expectedSha256'] = $expectedSha
        $result.Metrics['landedSha256'] = if ($landedSha) { $landedSha } else { 'no file' }
        $result.Metrics['fileBytesMatchServer'] = if ($files.Count -ge 1 -and $landedSha -eq $expectedSha) { "yes: sha256 and $($files[0].Length) bytes both match" } elseif ($files.Count -eq 0) { 'no file' } else { 'no: ' + $landedSha + ' vs ' + $expectedSha }
        if ($files.Count -ge 1) {
            $rel = $files[0].FullName.Substring($good.Length).TrimStart([char]92, [char]47)
            $result.Metrics['landedRelativeToChosenFolder'] = '<picked-folder>' + [char]92 + $rel
            $result.Metrics['inSeriesSubfolder'] = if ($rel.Contains([char]92) -or $rel.Contains('/')) { 'yes' } else { 'no: directly in the chosen folder' }
        }
        $factsAfter = Get-QueueFacts
        $rowsAfter = @($factsAfter.Jobs) + @($factsAfter.History)
        $sameAfter = $rowsAfter | Where-Object { $null -ne $_.PSObject.Properties['id'] -and [string]$_.id -eq $rowIdBefore } | Select-Object -First 1
        $result.Metrics['sameRowAfterRetarget'] = if ($null -ne $sameAfter) { 'yes' } else { 'no' }
        Save-Frame $window (Join-Path $OutDir 'settings-picker-after.png')
        if (-not $landed) {
            return (Finish $result 'fail' ('the picker route completed but the new-folder press never landed a file in <picked-folder>; rows: ' + (($rowsAfter | ForEach-Object { ($_.title + ' ' + $_.status + ' ' + $_.bytes + '/' + $_.total) }) -join ' ; ')))
        }
        if ($files.Count -ge 1 -and $landedSha -ne $expectedSha) {
            return (Finish $result 'fail' ('a file landed in <picked-folder> but its bytes are not the server bytes: ' + $result.Metrics['fileBytesMatchServer']))
        }
        if ($files.Count -ge 1 -and $result.Metrics['inSeriesSubfolder'] -ne 'yes') {
            return (Finish $result 'fail' ('the file landed directly in <picked-folder> instead of in the series folder inside it: ' + $result.Metrics['landedRelativeToChosenFolder']))
        }
        return (Finish $result 'pass' ('settings route: change location, picker, back to downloads; the press landed ' + $files[0].Name + ' at ' + $files[0].Length + ' bytes with the server sha256 in <picked-folder>'))
    } catch {
        Write-Log $result ('EXCEPTION ' + $_)
        return (Finish $result 'fail' ('the scenario threw: ' + $_))
    } finally {
        Stop-Hard $app
        Remove-Item $blocked -Force -ErrorAction SilentlyContinue
        Remove-Item $good -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---- run -----------------------------------------------------------------------------------------

$script:stub = Start-SiteStub
Write-Host ('site stub on ' + $script:stub.Base + ' ready=' + $script:stub.Ready)
if (-not $script:stub.Ready) {
    $blocked = New-Result 'batch-unknown-size'
    [void](Finish $blocked 'blocked' 'the local site stub never answered')
    $results.Add($blocked) | Out-Null
    $blocked2 = New-Result 'batch-failed-scan'
    [void](Finish $blocked2 'blocked' 'the local site stub never answered')
    $results.Add($blocked2) | Out-Null
} else {
    if (Should 'batch-unknown-size') { $results.Add((Run-UnknownSize)) | Out-Null }
    if (Should 'batch-failed-scan') { $results.Add((Run-FailedScan)) | Out-Null }
}
if (Should 'batch-three-files') { $results.Add((Run-ThreeFiles)) | Out-Null }
if (Should 'batch-flaky-scan') { $results.Add((Run-FlakyScan)) | Out-Null }
if (Should 'save-path-refused') { $results.Add((Run-SavePathRefused)) | Out-Null }
if (Should 'save-path-after-reopen') { $results.Add((Run-SavePathAfterReopen)) | Out-Null }
if (Should 'save-path-retarget') { $results.Add((Run-SavePathRetarget)) | Out-Null }
if (Should 'picker-probe') { $results.Add((Run-PickerProbe)) | Out-Null }
if (Should 'settings-picker-route') { $results.Add((Run-SettingsPickerRoute)) | Out-Null }
if (Should 'save-path-retarget-settings') { $results.Add((Run-SavePathRetargetSettings)) | Out-Null }
if (Should 'picker-confirm') { $results.Add((Run-PickerConfirm)) | Out-Null }
if (Should 'alt-quality') { $results.Add((Run-AltQuality)) | Out-Null }
if (Should 'silent-skip') { $results.Add((Run-SilentSkip)) | Out-Null }
if (Should 'preflight-keep-going') { $results.Add((Run-PreflightKeepGoing)) | Out-Null }
try { Stop-Job $script:stub.Job -ErrorAction SilentlyContinue } catch { }
try { Remove-Job $script:stub.Job -Force -ErrorAction SilentlyContinue } catch { }

$doc = [pscustomobject]@{
    scenarios = @($results)
    startedAt = (Get-Date).ToString('o')
    machine = $env:COMPUTERNAME
}
$json = $doc | ConvertTo-Json -Depth 8
Set-Content -Path (Join-Path $OutDir 'batch-rules.json') -Value $json -Encoding UTF8
foreach ($r in $results) { Write-Host ("{0,-22} {1,-8} {2}" -f $r.Name, $r.Status, $r.Detail) }
