# The flows that landed after the first matrix, driven through the real app on the real site:
#   season-episode   a season page gives an episode list, and one episode downloads to a closed file
#   already-have     the same episode asked for again says «عندك» and starts nothing
#   have-gone        the file deleted outside the app takes «عندك» with it
#   fast-flow-on     --fast-flow downloads without ever opening the quality dialog
#   fast-flow-off    without the switch the dialog still comes up
#
# Every failure reports the row's state, its reason code and what is on disk.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$FilmUrl = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [int]$MaxWaitSeconds = 900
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
$UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
# A real click, for a button that has no Invoke pattern or that the app rebuilt under the handle we hold.
Add-Type -Namespace Downseed -Name Click -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, System.UIntPtr dwExtraInfo);
public static void At(int x, int y) { SetCursorPos(x, y); mouse_event(0x0002, 0, 0, 0, System.UIntPtr.Zero); System.Threading.Thread.Sleep(40); mouse_event(0x0004, 0, 0, 0, System.UIntPtr.Zero); }
'@
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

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
function Set-Text($element, [string]$value) {
    $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Invoke-Element($element) {
    # The Invoke pattern first; a real click when the pattern is missing or the handle went stale. What the
    # press actually did is kept in $script:lastInvokeError, so a failure names the reason instead of "False".
    if ($null -eq $element) { $script:lastInvokeError = 'no element'; return $false }
    try {
        $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $script:lastInvokeError = ''
        return $true
    } catch {
        $script:lastInvokeError = $_.Exception.GetType().Name + ': ' + $_.Exception.Message
    }
    try {
        $point = $element.Current.ClickablePoint
        [Downseed.Click]::At([int]$point.X, [int]$point.Y)
        return $true
    } catch {
        $script:lastInvokeError = $script:lastInvokeError + ' | click failed: ' + $_.Exception.Message
        return $false
    }
}
function Press-Button($window, [string]$what) {
    # Re-find the button before every attempt: choosing an episode rebuilds the dialog and leaves the old
    # handle stale, and the footer's recount can leave the button briefly disabled. Pressed says only that a
    # press was dispatched - whether it landed is the caller's effect check (the dialog closed, a row appeared,
    # a file grew), never the button's disappearance on its own.
    $dispatched = $false
    $goneBeforeAttempt = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $button = Find-DownloadButton $window
        if ($null -eq $button) {
            $goneBeforeAttempt = $true
            Write-Host ("press attempt $attempt on the $what : the button is gone; the effect decides whether a press landed")
            break
        }
        $name = ''; $enabled = 'unknown'
        try { $name = $button.Current.Name; $enabled = "$($button.Current.IsEnabled)" } catch { }
        if ($enabled -eq 'False') {
            Write-Host ("press attempt $attempt : «$name» is there but not enabled yet; waiting")
            Start-Sleep -Milliseconds 800
            continue
        }
        $ok = Invoke-Element $button
        if ($ok) { $dispatched = $true }
        Write-Host ("press attempt $attempt on «$name» enabled=$enabled -> $ok ; last error: $script:lastInvokeError")
        Start-Sleep -Milliseconds 1200
        if ($null -eq (Find-DownloadButton $window)) { break }
    }
    return [pscustomobject]@{ Pressed = $dispatched; GoneBeforeAttempt = $goneBeforeAttempt; LastError = $script:lastInvokeError }
}
function Select-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); return $true } catch { return $false }
}
function Get-QueueFacts {
    if (-not (Test-Path $appQueue)) { return [pscustomobject]@{ Jobs = @(); History = @() } }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return [pscustomobject]@{ Jobs = @(); History = @() } }
    $jobs = @(); $history = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $history = @($doc.history) }
    return [pscustomobject]@{ Jobs = $jobs; History = $history }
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
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}
function Find-SeriesUrl {
    foreach ($listing in @('https://m.myseed.tv/main/', 'https://m.myseed.tv/recently/')) {
        try { $page = Invoke-WebRequest -Uri $listing -UseBasicParsing -TimeoutSec 30 -UserAgent $UA } catch { continue }
        foreach ($m in [regex]::Matches($page.Content, 'href="([^"]+)"')) {
            $raw = $m.Groups[1].Value
            if ($raw -notmatch 'myseed') { continue }
            $decoded = [uri]::UnescapeDataString($raw)
            if ($decoded -match '/selary/') {
                if ($raw -match '^https?://') { return $raw }
                return ('https://m.myseed.tv' + $raw)
            }
        }
    }
    return ''
}
function Find-ScanButton($window, $box) {
    foreach ($label in @('هات الجودات', 'فحص الرابط', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $found = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
        if ($null -ne $found) { return $found }
    }
    return $null
}
function Find-DownloadButton($window) {
    # With the one-press switch on, the scan button becomes the download: «نزّل 1.6 جيجا». It is the only
    # button in the window that starts with «نزّل» and is not the episode dialog's own button.
    foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $name = $button.Current.Name
            if ($name -and $name.StartsWith('نزّل') -and $name -ne 'نزّل الحلقة') { return $button }
        } catch { }
    }
    return $null
}
function Start-App([string[]]$extraArgs) {
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
    if ($null -eq $extraArgs -or $extraArgs.Count -eq 0) { return Start-Process -FilePath $exe -PassThru }
    return Start-Process -FilePath $exe -ArgumentList $extraArgs -PassThru
}
function Paste-And-Scan($window, [string]$url) {
    $box = Find-ByName $window 'رابط الحلقة أو الفيلم' ([System.Windows.Automation.ControlType]::Edit)
    if ($null -eq $box) { throw 'the link box was not found in the window' }
    Set-Text $box $url
    $scan = Find-ScanButton $window $box
    if ($null -eq $scan) { throw 'the scan button was not found in the window' }
    Invoke-Element $scan | Out-Null
    return $box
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

# ---- season page, episode list, one episode to a closed file -----------------------------------

function Run-SeasonFlow {
    $result = New-Result 'season-episode'
    $app = $null
    try {
        $seriesUrl = Find-SeriesUrl
        if ($seriesUrl -eq '') { return (Finish $result 'blocked' 'no season page could be found on the site listing') }
        Write-Log $result "season page: $seriesUrl"
        $result.Metrics['seasonUrl'] = $seriesUrl
        Reset-AppState
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window $seriesUrl | Out-Null

        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) {
            $texts = Get-Texts $window
            Write-Log $result ('no episode list appeared. texts: ' + ($texts -join ' ~ '))
            $result.Metrics['windowTexts'] = ($texts -join ' | ')
            Save-Frame $window (Join-Path $OutDir 'season-no-list.png')
            return (Finish $result 'fail' ('the season page produced no episode list; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
        }
        # The batch dialog's rows are check boxes; radio buttons belong to the film's quality picker.
        $radios = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
        $labels = Get-Names $radios
        Write-Log $result ('episodes listed: ' + ($labels -join ' | '))
        $result.Metrics['episodes'] = ($labels -join ' | ')
        $result.Metrics['episodeCount'] = "$($labels.Count)"
        if ($labels.Count -eq 0) { return (Finish $result 'fail' 'the episode list was empty') }
        # The dialog opens with every episode ticked; this scenario is about one episode, so untick the rest.
        for ($i = 1; $i -lt $radios.Count; $i++) {
            try {
                $toggle = $radios[$i].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                if ($toggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On) { $toggle.Toggle() }
            } catch { }
        }
        Start-Sleep -Seconds 1
        $result.Metrics['picked'] = $labels[0]
        Save-Frame $window (Join-Path $OutDir 'season-list.png')

        # Choosing the episode rebuilds the dialog's footer, so the button handle taken before the choice is
        # stale by the time it is pressed. Press-Button re-finds it before every attempt, waits for it to be
        # enabled, and falls back to a real click when the Invoke pattern is not there.
        $started = Get-Date
        $attempt = Press-Button $window 'episode download'
        $pressed = $attempt.Pressed
        Write-Log $result "pressed the episode download: $pressed (last error: $($attempt.LastError))"
        $result.Metrics['pressed'] = "$pressed"
        $result.Metrics['pressError'] = $attempt.LastError
        if (-not $pressed) { return (Finish $result 'fail' ('the episode download button refused three presses: ' + $attempt.LastError)) }
        $closed = Wait-Until { $null -eq (Find-DownloadButton $window) } 90 500
        Write-Log $result "the episode dialog closed: $closed"
        $result.Metrics['dialogClosed'] = "$closed"
        if (-not $closed) { return (Finish $result 'fail' 'the episode dialog stayed open after the download was pressed') }
        $done = Wait-Until { $f = Get-QueueFacts; @($f.History).Count -ge 1 } $MaxWaitSeconds 1000
        $elapsed = ((Get-Date) - $started).TotalSeconds
        $result.Metrics['elapsedSeconds'] = [math]::Round($elapsed, 1)
        Save-Frame $window (Join-Path $OutDir 'season-after.png')
        if (-not $done) {
            $facts = Get-QueueFacts
            $row = $null; if (@($facts.Jobs).Count -gt 0) { $row = @($facts.Jobs)[0] }
            $result.Metrics['rowState'] = [string]$row.status
            $result.Metrics['rowReason'] = [string]$row.noteCode
            return (Finish $result 'fail' ("no episode reached a closed file in $([math]::Round($elapsed,1)) s; row state " + [string]$row.status + ' code ' + [string]$row.noteCode))
        }
        $record = @((Get-QueueFacts).History)[0]
        $path = [string]$record.finalPath
        $size = 0; if ($null -ne $record.total) { $size = [long]$record.total }
        $onDisk = -1; if (Test-Path $path) { $onDisk = (Get-Item $path).Length }
        Write-Log $result "finished: $path, $onDisk bytes on disk, record $size, in $([math]::Round($elapsed,1)) s"
        $result.Metrics['finalPath'] = $path
        $result.Metrics['bytesOnDisk'] = "$onDisk"
        $result.Metrics['recordSize'] = "$size"
        $result.Metrics['title'] = [string]$record.title
        $script:seasonPath = $path
        $script:seasonPageUrl = $seriesUrl

        $problems = New-Object System.Collections.ArrayList
        if ($onDisk -le 0) { [void]$problems.Add("no file exists at $path") }
        if ($size -gt 0 -and $onDisk -ne $size) { [void]$problems.Add("the file is $onDisk bytes, the row recorded $size") }
        if ([string]$record.title -notmatch 'الحلقة') { [void]$problems.Add("the finished row is not an episode: " + [string]$record.title) }
        if ($problems.Count -eq 0) {
            return (Finish $result 'pass' ("episode from a season page finished: " + [string]$record.title + ", $onDisk bytes in $([math]::Round($elapsed,1)) s, size matches the row"))
        }
        return (Finish $result 'fail' ($problems -join '; '))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

# ---- «عندك»: a second ask starts nothing, and the label goes when the file does -----------------

function Run-AlreadyHave {
    $result = New-Result 'already-have'
    $app = $null
    try {
        if ($script:seasonPath -eq '' -or -not (Test-Path $script:seasonPath)) {
            return (Finish $result 'blocked' 'no finished episode from the season flow to ask for again')
        }
        $before = (Get-FinishedFiles).Count
        $beforeJobs = @((Get-QueueFacts).Jobs).Count
        Reset-QueueOnly
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window $script:seasonPageUrl | Out-Null
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) { return (Finish $result 'fail' 'the episode list did not come back on the second ask') }
        $labels = Get-Names (Get-ByType $window ([System.Windows.Automation.ControlType]::RadioButton))
        Write-Log $result ('episodes listed on the second ask: ' + ($labels -join ' | '))
        $result.Metrics['episodes'] = ($labels -join ' | ')
        $have = @($labels | Where-Object { $_ -like '*عندك*' })
        $result.Metrics['haveLabels'] = ($have -join ' | ')
        Save-Frame $window (Join-Path $OutDir 'already-have.png')
        if ($have.Count -eq 0) { return (Finish $result 'fail' 'no episode in the list said «عندك» although one of them is on the disk') }

        $attempt = Press-Button $window 'episode download, second ask'
        $pressed = $attempt.Pressed
        Write-Log $result "pressed the episode download on the second ask: $pressed (last error: $($attempt.LastError))"
        $result.Metrics['pressed'] = "$pressed"
        Start-Sleep -Seconds 20
        $facts = Get-QueueFacts
        $afterJobs = @($facts.Jobs).Count
        $afterFiles = (Get-FinishedFiles).Count
        Write-Log $result ("after pressing: jobs $beforeJobs -> $afterJobs, files $before -> $afterFiles")
        $result.Metrics['jobsAfter'] = "$afterJobs"
        $result.Metrics['filesAfter'] = "$afterFiles"
        $problems = New-Object System.Collections.ArrayList
        if ($afterJobs -gt 0) { [void]$problems.Add("$afterJobs download row(s) started although the episode is on the disk") }
        if ($afterFiles -gt $before) { [void]$problems.Add('a second file was written for an episode already on the disk') }
        if ($problems.Count -eq 0) {
            return (Finish $result 'pass' ('the list said «عندك» and pressing download started nothing: ' + $have.Count + ' episode(s) marked, no new row, no new file'))
        }
        return (Finish $result 'fail' ($problems -join '; '))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

function Reset-QueueOnly {
    Remove-Item $appQueue -Force -ErrorAction SilentlyContinue
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}

function Run-HaveGone {
    $result = New-Result 'have-gone'
    $app = $null
    try {
        if ($script:seasonPath -eq '' -or -not (Test-Path $script:seasonPath)) {
            return (Finish $result 'blocked' 'no finished episode to delete')
        }
        Remove-Item $script:seasonPath -Force
        Write-Log $result ("deleted outside the app: " + $script:seasonPath)
        Reset-QueueOnly
        $app = Start-App @()
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        Paste-And-Scan $window $script:seasonPageUrl | Out-Null
        $listed = Wait-Until {
            $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
            $script:boxes.Count -gt 0
        } 180 700
        if (-not $listed) { return (Finish $result 'fail' 'the episode list did not come back after the file was deleted') }
        $labels = Get-Names (Get-ByType $window ([System.Windows.Automation.ControlType]::RadioButton))
        Write-Log $result ('episodes listed after the delete: ' + ($labels -join ' | '))
        $result.Metrics['episodes'] = ($labels -join ' | ')
        $have = @($labels | Where-Object { $_ -like '*عندك*' })
        $result.Metrics['haveLabels'] = ($have -join ' | ')
        Save-Frame $window (Join-Path $OutDir 'have-gone.png')
        if ($have.Count -gt 0) { return (Finish $result 'fail' ('the list still says «عندك» for a file that is no longer on the disk: ' + ($have -join ' | '))) }
        return (Finish $result 'pass' 'with the file deleted outside the app, no episode in the list claims «عندك»')
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

# ---- the one-press switch ----------------------------------------------------------------------

function Run-FastFlow([bool]$on) {
    $name = 'fast-flow-on'
    if (-not $on) { $name = 'fast-flow-off' }
    $result = New-Result $name
    $app = $null
    try {
        Reset-AppState
        if ($on) { $app = Start-App @('--fast-flow') } else { $app = Start-App @() }
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        $started = Get-Date
        Paste-And-Scan $window $FilmUrl | Out-Null
        $sawDialog = $false
        $sawRow = $false
        $sawButton = $false
        if ($on) {
            # With the switch on, the scan press leaves the size on the button («نزّل 1.6 جيجا»): that press is
            # the download. Press it, then expect a row without any dialog in between.
            $appeared = Wait-Until {
                $script:onePress = Find-DownloadButton $window
                $null -ne $script:onePress
            } 90 500
            $sawButton = $appeared
            $result.Metrics['onePressButton'] = ""
            if ($appeared) {
                try { $result.Metrics['onePressButton'] = $script:onePress.Current.Name } catch { }
                Write-Log $result ("one-press button: " + $result.Metrics['onePressButton'])
                $onePress = Press-Button $window 'one-press download'
                Write-Log $result ("pressed the one-press button: " + $onePress.Pressed + " (last error: " + $onePress.LastError + ")")
                $result.Metrics['onePressPressed'] = "$($onePress.Pressed)"
                $result.Metrics['onePressError'] = $onePress.LastError
            } else {
                Write-Log $result 'no one-press download button appeared after the scan'
            }
        }
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline) {
            if ($null -ne (Find-ByName $window 'تحميل' ([System.Windows.Automation.ControlType]::Button))) { $sawDialog = $true; break }
            if (@((Get-QueueFacts).Jobs).Count -gt 0) { $sawRow = $true; break }
            Start-Sleep -Milliseconds 500
        }
        $result.Metrics['dialog'] = "$sawDialog"
        $result.Metrics['row'] = "$sawRow"
        $result.Metrics['onePressSeen'] = "$sawButton"
        Save-Frame $window (Join-Path $OutDir ($name + '.png'))
        Write-Log $result "switch on=$on dialog=$sawDialog row=$sawRow onePressButton=$sawButton"
        if ($on) {
            if ($sawDialog) { return (Finish $result 'fail' 'the quality dialog opened although the one-press switch was on') }
            if (-not $sawRow) { return (Finish $result 'fail' 'no download started within 120 s with the switch on') }
            $done = Wait-Until { @((Get-QueueFacts).History).Count -ge 1 } $MaxWaitSeconds 1000
            $elapsed = ((Get-Date) - $started).TotalSeconds
            $result.Metrics['elapsedSeconds'] = [math]::Round($elapsed, 1)
            if (-not $done) { return (Finish $result 'fail' 'the one-press download did not reach a closed file') }
            $record = @((Get-QueueFacts).History)[0]
            $path = [string]$record.finalPath
            $onDisk = -1; if (Test-Path $path) { $onDisk = (Get-Item $path).Length }
            $result.Metrics['bytesOnDisk'] = "$onDisk"
            if ($onDisk -le 0) { return (Finish $result 'fail' "no file at $path") }
            return (Finish $result 'pass' ("with the switch on the download started with no dialog and closed a file of $onDisk bytes in $([math]::Round($elapsed,1)) s"))
        }
        if (-not $sawDialog) { return (Finish $result 'fail' 'with the switch off the quality dialog never appeared') }
        return (Finish $result 'pass' 'with the switch off the quality dialog still comes up')
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

# ---- run ---------------------------------------------------------------------------------------

$script:seasonPath = ''
$script:seasonPageUrl = ''
foreach ($step in @('season-episode', 'already-have', 'have-gone', 'fast-flow-on', 'fast-flow-off')) {
    Write-Host ('=== ' + $step)
    switch ($step) {
        'season-episode' { $r = Run-SeasonFlow }
        'already-have' { $r = Run-AlreadyHave }
        'have-gone' { $r = Run-HaveGone }
        'fast-flow-on' { $r = Run-FastFlow $true }
        'fast-flow-off' { $r = Run-FastFlow $false }
    }
    Write-Host ('--- ' + $step + ': ' + $r.Status + ' ' + $r.Detail)
    [void]$results.Add($r)
}

$report = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; scenarios = @($results) }
Set-Content -Path (Join-Path $OutDir 'flow-scenarios.json') -Value (ConvertTo-Json -InputObject $report -Depth 8) -Encoding UTF8
Write-Host (Get-Content (Join-Path $OutDir 'flow-scenarios.json') -Raw)
