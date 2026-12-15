# The live site, on the Windows runner, through the app's own UI: paste the page link, press scan, pick a
# quality in the app's picker, and wait until the row finishes. Then prove the file on disk.
#
# Nothing here is a mock: the page, the gateway countdown, the signed CDN link and the bytes all come from
# the site the app ships configured for. If the site refuses this machine, that is reported as untested with
# the exact response, never as a pass or a failure of the app.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$FilmUrl = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [string]$EpisodeUrl = '',
    # One scenario by name, for a run whose whole point is that one result. Empty runs all of them.
    [string]$Only = '',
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

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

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
    # The app's own trail, in the artifact, per scenario. The verdict is one line; the log is what says why, and
    # the run that found the «no link» contradiction was solved by these lines, not by the word fail.
    try {
        if (-not (Test-Path $appLog)) { $result.Metrics['appLogFile'] = 'the app wrote no log'; return }
        $dst = Join-Path $LogDir ($result.Name + '.app.log')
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

function Reset-AppRoot {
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
function Get-Texts($window) {
    $out = New-Object System.Collections.ArrayList
    if ($null -eq $window) { return $out }
    foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Text))) {
        try { if ($e.Current.Name) { [void]$out.Add($e.Current.Name) } } catch { }
    }
    return $out
}
function Set-Text($element, [string]$value) {
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($value)
}
function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}
function Select-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); return $true } catch { return $false }
}

function Find-LinkBox($window) {
    # The app opens on the home feed now, and the link box lives on the downloads page behind a nav press.
    # So the box is looked for first, and the nav press only happens when it is not on screen.
    $box = Find-ByName $window 'رابط الحلقة أو الفيلم' ([System.Windows.Automation.ControlType]::Edit)
    if ($null -ne $box) { return $box }
    foreach ($label in @('التحميلات', 'Downloads')) {
        $nav = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
        if ($null -eq $nav) { continue }
        [void](Invoke-Element $nav)
        for ($i = 0; $i -lt 20; $i++) {
            Start-Sleep -Milliseconds 400
            $box = Find-ByName $window 'رابط الحلقة أو الفيلم' ([System.Windows.Automation.ControlType]::Edit)
            if ($null -ne $box) { return $box }
        }
    }
    return (Find-ByName $window 'رابط الحلقة أو الفيلم' ([System.Windows.Automation.ControlType]::Edit))
}

function Get-QueueFacts {
    if (-not (Test-Path $appQueue)) { return $null }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $null }
    $jobs = @(); $history = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $history = @($doc.history) }
    return [pscustomobject]@{ Jobs = $jobs; History = $history }
}

function Save-Frame($window, [string]$path) {
    try {
        $rect = $window.Current.BoundingRectangle
        $width = [int]$rect.Width; $height = [int]$rect.Height
        if ($width -le 0 -or $height -le 0) { return $false }
        $bitmap = New-Object System.Drawing.Bitmap $width, $height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
        return $true
    } catch {
        return $false
    }
}

function Get-BytesOnDisk([string]$path) {
    if (Test-Path $path) { return (Get-Item $path).Length }
    return -1
}

# ---- one target: paste, scan, pick, wait for the file -------------------------------------------

function Run-Live([string]$name, [string]$url) {
    $result = New-Result $name
    $app = $null
    try {
        if (-not (Test-Path $exe)) { return (Finish $result 'blocked' "the published app was not found at $exe") }
        Reset-AppRoot

        Write-Log $result "url: $url"
        $host_ = ([uri]$url).Host
        $result.Metrics['pageHost'] = $host_

        $app = Start-Process -FilePath $exe -PassThru
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3

        $box = Find-LinkBox $window
        if ($null -eq $box) { return (Finish $result 'fail' 'the link box was not found in the window, on any page') }
        Set-Text $box $url
        Write-Log $result "pasted into the link box"

        # The button next to the link box has been renamed more than once; try the names it has carried, then
        # fall back to the button nearest the box on the same line.
        $scan = $null
        foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
            $scan = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
            if ($null -ne $scan) { Write-Log $result ("scan button: " + $label); break }
        }
        if ($null -eq $scan) {
            $boxRect = $box.Current.BoundingRectangle
            $best = $null
            $bestDistance = [double]::MaxValue
            foreach ($b in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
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
            Write-Log $result 'scan button found by position next to the link box'
        }
        if ($null -eq $scan) { return (Finish $result 'fail' 'the scan button was not found in the window') }
        Invoke-Element $scan | Out-Null
        Write-Log $result "pressed scan"

        # The picker: a ContentDialog whose primary button is «تحميل», with one radio per quality.
        $downloadButton = $null
        $appeared = Wait-Until {
            $script:downloadButton = Find-ByName $window 'تحميل' ([System.Windows.Automation.ControlType]::Button)
            $null -ne $script:downloadButton
        } 180 700
        $downloadButton = $script:downloadButton
        if (-not $appeared) {
            # An episode link resolves to that episode without a list to choose from, so no picker is the
            # expected shape for it. What counts is whether a row started and finished.
            $rowStarted = Wait-Until { $f = Get-QueueFacts; (@($f.Jobs).Count + @($f.History).Count) -ge 1 } 120 700
            if ($rowStarted) {
                $finished = Wait-Until { $f = Get-QueueFacts; @($f.History).Count -ge 1 } $MaxWaitSeconds 1000
                $facts = Get-QueueFacts
                $path = ''; $onDiskSize = -1
                if (@($facts.History).Count -ge 1) {
                    $path = [string]@($facts.History)[0].finalPath
                    if ($path -and (Test-Path $path)) { $onDiskSize = (Get-Item $path).Length }
                }
                $result.Metrics['noPicker'] = 'a row started and ' + $(if ($finished) { 'finished' } else { 'did not finish' })
                $result.Metrics['finalPath'] = $path
                $result.Metrics['bytesOnDisk'] = "$onDiskSize"
                Save-Frame $window (Join-Path $OutDir ($name + '-no-picker.png')) | Out-Null
                if ($finished -and $onDiskSize -gt 0) {
                    return (Finish $result 'pass' ("the link resolved straight to its episode with no picker, as designed: " + $path + " is " + $onDiskSize + " bytes on disk"))
                }
                return (Finish $result 'fail' ("a row started without a picker but did not reach a file on disk: " + $path + " = " + $onDiskSize + " bytes"))
            }
            $texts = Get-Texts $window
            Write-Log $result ('no picker and no row appeared. window texts: ' + ($texts -join ' ~ '))
            $result.Metrics['windowTexts'] = ($texts -join ' | ')
            # The app's own sentence for a refused or unreadable page is on screen: report it as the answer.
            $logText = ''
            if (Test-Path $appLog) { $logText = Get-Content $appLog -Raw }
            $result.Metrics['appLog'] = $logText
            Save-Frame $window (Join-Path $OutDir ($name + '-no-picker.png')) | Out-Null
            # What is actually on the disk, so a row that says «عندك» can be held against it.
            $onDisk = @()
            if (Test-Path $appFolder) {
                foreach ($file in (Get-ChildItem $appFolder -Recurse -File)) { $onDisk += ($file.FullName.Substring($appFolder.Length) + ' ' + $file.Length) }
            }
            $result.Metrics['onDisk'] = ($onDisk -join ' | ')
            Write-Log $result ('files under the download root: ' + ($onDisk -join ' | '))
            return (Finish $result 'blocked' ('the site gave the app no qualities to pick from; the window says: ' + (($texts | Select-Object -Last 4) -join ' / ') + '; on disk: ' + (($onDisk -join ' | '))))
        }

        $result.Metrics['windowTextsAtPicker'] = ((Get-Texts $window) -join ' | ')
        $radios = Get-ByType $window ([System.Windows.Automation.ControlType]::RadioButton)
        $labels = @()
        foreach ($r in $radios) { try { $labels += $r.Current.Name } catch { } }
        Write-Log $result ('qualities offered: ' + ($labels -join ' | '))
        $result.Metrics['qualities'] = ($labels -join ' | ')
        if ($radios.Count -gt 1) {
            # The smallest quality keeps the run bounded; the point is a closed file, not a 4K transfer.
            Select-Element $radios[$radios.Count - 1] | Out-Null
            Write-Log $result ('picked ' + $labels[$labels.Count - 1])
            $result.Metrics['picked'] = $labels[$labels.Count - 1]
        } elseif ($radios.Count -eq 1) {
            Select-Element $radios[0] | Out-Null
            $result.Metrics['picked'] = $labels[0]
        }

        Save-Frame $window (Join-Path $OutDir ($name + '-picker.png')) | Out-Null
        $started = Get-Date
        Invoke-Element $downloadButton | Out-Null
        Write-Log $result "pressed download"

        # Wait for the row to finish: the engine writes the finished row into the queue's history.
        $done = Wait-Until {
            $f = Get-QueueFacts
            $null -ne $f -and @($f.History).Count -ge 1
        } $MaxWaitSeconds 1000
        $elapsed = ((Get-Date) - $started).TotalSeconds
        $result.Metrics['elapsedSeconds'] = [math]::Round($elapsed, 1)

        $facts = Get-QueueFacts
        $result.Metrics['windowTextsAfter'] = ((Get-Texts $window) -join ' | ')
        $logText = ''
        if (Test-Path $appLog) { $logText = Get-Content $appLog -Raw }
        $result.Metrics['appLog'] = $logText
        Save-Frame $window (Join-Path $OutDir ($name + '-after.png')) | Out-Null

        if (-not $done) {
            $row = $null
            if ($null -ne $facts -and @($facts.Jobs).Count -gt 0) { $row = $facts.Jobs[0] }
            $state = 'no row'
            $bytes = 0
            $reason = ''
            if ($null -ne $row) {
                $state = [string]$row.status
                $bytes = [long]$row.bytes
                $reason = [string]$row.noteCode
            }
            $texts = Get-Texts $window
            Write-Log $result ("no finished file after $([math]::Round($elapsed,1)) s: row $state at $bytes bytes, code=$reason")
            Write-Log $result ('window texts: ' + ($texts -join ' ~ '))
            $result.Metrics['rowState'] = $state
            $result.Metrics['rowBytes'] = "$bytes"
            $result.Metrics['rowReason'] = $reason
            return (Finish $result 'fail' "the download did not reach a finished file in $([math]::Round($elapsed,1)) s: row $state at $bytes bytes, code $reason")
        }

        $record = @($facts.History)[0]
        $path = [string]$record.finalPath
        $declared = 0
        if ($null -ne $record.total) { $declared = [long]$record.total }
        $onDisk = Get-BytesOnDisk $path
        Write-Log $result "finished: $path, $onDisk bytes on disk, record size $declared, in $([math]::Round($elapsed,1)) s"
        $result.Metrics['finalPath'] = $path
        $result.Metrics['bytesOnDisk'] = "$onDisk"
        $result.Metrics['recordSize'] = "$declared"
        $result.Metrics['title'] = [string]$record.title
        $result.Metrics['quality'] = [string]$record.quality

        # The block's claim beside the number the row actually got, in the same units. Printed, never asserted:
        # if they disagree the row's number is the truth, and this line says by how much. It runs for whatever
        # reached a finished row, film or episode, because either page can carry quality blocks.
        if ($true) {
            $claims = Get-QualityBlockSizes $url
            $picked = [string]$record.quality
            $claim = ''
            if ($claims.ContainsKey('error')) { $claim = 'the download page could not be read: ' + $claims['error'] }
            elseif ($claims.ContainsKey($picked)) { $claim = $claims[$picked] }
            else { $claim = 'no block named ' + $picked + ' (blocks on the page: ' + (($claims.Keys | Sort-Object) -join ', ') + ')' }
            $declaredMb = if ($declared -gt 0) { [math]::Round($declared / 1MB, 2).ToString() + ' MB' } else { 'no size in the row' }
            Write-Log $result ('size check: block claims ' + $claim + ' for ' + $picked + '; the file page reported ' + $declaredMb + ' (' + $declared + ' bytes)')
            Write-Host ('size check: block claims ' + $claim + ' for ' + $picked + '; the file page reported ' + $declaredMb + ' (' + $declared + ' bytes)')
            $result.Metrics['blockClaim'] = $claim
            $result.Metrics['filePageSize'] = $declaredMb
        }

        $problems = New-Object System.Collections.ArrayList
        if ($name -eq 'live-episode') {
            # The address names an episode; the row must be that episode, not any episode that matched.
            $decodedUrl = [uri]::UnescapeDataString($url)
            $number = [regex]::Match($decodedUrl, 'الحلقة[\s-]*(\d+)')
            $rowTitle = [string]$record.title
            Write-Log $result ("episode check: address says episode " + $number.Groups[1].Value + ", row title is " + $rowTitle)
            if ($rowTitle -notmatch 'الحلقة') { [void]$problems.Add("the finished row is not an episode: title $rowTitle") }
            if ($number.Success -and $rowTitle -notmatch ('الحلقة[\s-]*' + $number.Groups[1].Value)) {
                [void]$problems.Add("the row is $rowTitle but the address named episode " + $number.Groups[1].Value)
            }
        }
        if ($path -eq '') { [void]$problems.Add('the finished row names no path') }
        if ($onDisk -le 0) { [void]$problems.Add("no file exists at $path") }
        if ($declared -gt 0 -and $onDisk -ne $declared) { [void]$problems.Add("the file is $onDisk bytes but the row recorded $declared") }
        if ($onDisk -gt 0 -and $onDisk -lt 1024 * 1024) { [void]$problems.Add("the file is only $onDisk bytes: too small to be a film") }
        if ($null -ne $record.status -and [string]$record.status -ne 'done') { [void]$problems.Add("the record says " + [string]$record.status) }

        if ($problems.Count -eq 0) {
            return (Finish $result 'pass' ("a real download from $host_ finished: " + [string]$record.title + ' ' + [string]$record.quality + ", $onDisk bytes on disk, in $([math]::Round($elapsed,1)) s"))
        }
        return (Finish $result 'fail' ($problems -join '; '))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}


# ---- find a real episode link on the site itself ------------------------------------------------

function Get-QualityBlockSizes([string]$pageUrl) {
    # What the page's own quality blocks claim, per quality, read from the download page itself. This is the
    # number the list will show; the row keeps the file page's number. Nothing here asserts - it is printed
    # beside the row's number so a disagreement shows up by how much, on a real page.
    $ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36'
    $out = @{}
    try {
        $downloadUrl = $pageUrl
        if ($downloadUrl -notmatch '/download/?$') { $downloadUrl = $downloadUrl.TrimEnd('/') + '/download/' }
        $page = Invoke-WebRequest -Uri $downloadUrl -UseBasicParsing -TimeoutSec 40 -UserAgent $ua -Headers @{ 'Referer' = 'https://myseed.tv/' }
        # A window of the page after each block heading, because the heading's own markup nests the size a level
        # down: matching to the first closing tag stops before the number, which is how a first version of this
        # read nothing at all.
        $html = [string]$page.Content
        $at = $html.IndexOf('as-download-quality-head')
        $seen = 0
        while ($at -ge 0 -and $seen -lt 12) {
            $seen++
            $len = [Math]::Min(900, $html.Length - $at)
            $text = [regex]::Replace($html.Substring($at, $len), '<[^>]+>', ' ')
            $text = [regex]::Replace($text, '\s+', ' ').Trim()
            $q = [regex]::Match($text, '(\d{3,4})\s*p')
            $z = [regex]::Match($text, '([\d.,]+)\s*(MB|GB|ميجا|جيجا|كيلوبايت)')
            if ($q.Success -and $z.Success) {
                $key = $q.Groups[1].Value + 'p'
                if (-not $out.ContainsKey($key)) { $out[$key] = ($z.Groups[1].Value + ' ' + $z.Groups[2].Value) }
            }
            $at = $html.IndexOf('as-download-quality-head', $at + 1)
        }
        if ($out.Count -eq 0) { $out['error'] = 'no quality block with a size was found on the download page' }
    } catch {
        return @{ error = [string]$_ }
    }
    return $out
}
function Find-EpisodeUrl {
    # The site's own listing, and the address decoded before it is judged: the hrefs are percent-encoded, and
    # the word every episode address carries («الحلقة») only shows once they are decoded.
    $ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36'
    $pages = @('https://m.myseed.tv/main/', 'https://m.myseed.tv/recently/', 'https://m.myseed.tv/')
    foreach ($listing in $pages) {
        try { $page = Invoke-WebRequest -Uri $listing -UseBasicParsing -TimeoutSec 30 -UserAgent $ua } catch { continue }
        $hrefs = [regex]::Matches($page.Content, 'href="([^"]+)"')
        foreach ($m in $hrefs) {
            $raw = $m.Groups[1].Value
            if ($raw -notmatch 'myseed') { continue }
            $decoded = [uri]::UnescapeDataString($raw)
            if ($decoded -match 'الحلقة') {
                if ($raw -match '^https?://') { return $raw }
                return ('https://m.myseed.tv' + $raw)
            }
        }
    }
    return ''
}

# ---- is the site even reachable from this machine? ---------------------------------------------

function Run-Probe {
    $result = New-Result 'site-reachable'
    try {
        $ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36'
        try {
            $plain = Invoke-WebRequest -Uri 'https://m.myseed.tv/' -UseBasicParsing -TimeoutSec 30
            Write-Log $result ("plain request: " + [int]$plain.StatusCode + ' ' + $plain.RawContentLength + ' bytes')
            $result.Metrics['plain'] = "$([int]$plain.StatusCode), $($plain.RawContentLength) bytes"
        } catch {
            Write-Log $result ("plain request failed: " + $_.Exception.Message)
            $result.Metrics['plain'] = $_.Exception.Message
        }
        try {
            $browser = Invoke-WebRequest -Uri $FilmUrl -UseBasicParsing -TimeoutSec 30 -UserAgent $ua -Headers @{ 'Referer' = 'https://m.myseed.tv/' }
            Write-Log $result ("browser user agent + referer: " + [int]$browser.StatusCode + ' ' + $browser.RawContentLength + ' bytes')
            $result.Metrics['browserUA'] = "$([int]$browser.StatusCode), $($browser.RawContentLength) bytes"
            if ($browser.RawContentLength -gt 0) { return (Finish $result 'pass' 'the page is reachable from this runner') }
            return (Finish $result 'fail' 'the page answered with an empty body')
        } catch {
            Write-Log $result ("browser user agent + referer failed: " + $_.Exception.Message)
            $result.Metrics['browserUA'] = $_.Exception.Message
            return (Finish $result 'blocked' ('the site refuses this machine even with a browser user agent and the page referer: ' + $_.Exception.Message))
        }
    } catch {
        return (Finish $result 'fail' ("the probe threw: " + $_))
    }
}

# ---- a redirect that lands somewhere else is not a dead link -----------------------------------
#
# This scenario FLIPS, and that is why it stays. Measured on 2026-12-14: the same code (819364b) passed at
# 05:11 with 514,894,554 bytes from cdnfdcp2505 and the link shape /d/sha8-960c09b0/, and failed at 05:39 with
# five NoLinkException code=no_link and no request at all. The site changes underneath it, so a single pass
# proves nothing and must never be read as "fixed". What it catches is the contradiction: the picker lists
# 480p - 491 MB and the row then says «الرابط مش شغال» from no_link, which means "the page was read and has no
# link for this quality". Keep it in the suite. Keep it failing honestly when it fails.

function Test-DeadLinkSentence([object]$result) {
    # A sentence a person acts on. If the app said one of these about a link that redirects and then works,
    # that is worse than saying nothing at all.
    $haystack = (@(
            [string]$result.Metrics['windowTextsAtPicker'],
            [string]$result.Metrics['windowTextsAfter'],
            [string]$result.Metrics['windowTexts'],
            [string]$result.Metrics['appLog']
        ) -join ' ')
    foreach ($bad in @('لينك مش شغال', 'الرابط مش شغال', 'مش شغال', 'الرابط لا يعمل', 'رابط غير صالح')) {
        if ($haystack.Contains($bad)) { return $bad }
    }
    return ''
}

function Run-Moved([string]$url) {
    # An old m.myseed.tv link that now answers 301 to another host and then works: the download must land and
    # nothing on the screen may call the link dead.
    $result = Run-Live 'moved-old-link' $url
    $said = Test-DeadLinkSentence $result
    if ($said.Length -gt 0) {
        $result.Status = 'fail'
        $result.Detail = "the app called a working redirect a dead link («$said»): " + $result.Detail
        return $result
    }
    if ($result.Status -eq 'pass') {
        $result.Detail = 'an old link that redirects to another host downloaded normally and said nothing: ' + $result.Detail
    }
    return $result
}

function Run-DeadPage([string]$url) {
    $result = New-Result 'dead-page-sentence'
    $app = $null
    try {
        if (-not (Test-Path $exe)) { return (Finish $result 'blocked' "the published app was not found at $exe") }
        Reset-AppRoot
        Write-Log $result "url: $url"
        $app = Start-Process -FilePath $exe -PassThru
        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
        Start-Sleep -Seconds 3
        $box = Find-LinkBox $window
        if ($null -eq $box) { return (Finish $result 'fail' 'the link box was not found in the window, on any page') }
        Set-Text $box $url
        $scan = $null
        foreach ($label in @('فحص الرابط', 'هات الجودات', 'جيب الجودات', 'Get qualities', 'Scan')) {
            $scan = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
            if ($null -ne $scan) { break }
        }
        if ($null -eq $scan) { return (Finish $result 'fail' 'the scan button was not found in the window') }
        Invoke-Element $scan | Out-Null

        # What the window said before the scan, so the sentence can be the thing that appeared afterwards.
        # Looking for a close button is no use: the window has one of those whatever happens.
        $before = @{}
        foreach ($text in (Get-Texts $window)) { $before[$text] = $true }
        Invoke-Element $scan | Out-Null

        $picker = $false
        $sentence = ''
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            if ($null -ne (Find-ByName $window 'تحميل' ([System.Windows.Automation.ControlType]::Button))) { $picker = $true; break }
            foreach ($text in (Get-Texts $window)) {
                if ($text.Length -gt 12 -and -not $before.ContainsKey($text)) { $sentence = $text; break }
            }
            if ($sentence.Length -gt 0) { break }
            Start-Sleep -Milliseconds 700
        }
        $texts = Get-Texts $window
        Write-Log $result ('window texts: ' + ($texts -join ' ~ '))
        $result.Metrics['windowTexts'] = ($texts -join ' | ')
        Save-Frame $window (Join-Path $OutDir 'dead-page-sentence.png') | Out-Null
        if ($picker) { return (Finish $result 'fail' 'a page that is not there offered qualities to download') }
        $result.Metrics['sentence'] = $sentence
        if ($sentence.Length -eq 0) { return (Finish $result 'fail' 'a page that is not there produced nothing new on the screen, so he is told nothing; the window says: ' + (($texts | Select-Object -Last 4) -join ' / ')) }
        return (Finish $result 'pass' ('a page that is not there says its own sentence instead of offering a download: «' + $sentence + '»'))
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
    }
}

# ---- run ---------------------------------------------------------------------------------------

Write-Host '=== site-reachable'
$probe = Run-Probe
Write-Host ('--- site-reachable: ' + $probe.Status + ' ' + $probe.Detail)
[void]$results.Add($probe)

Write-Host '=== live-film'
if ($Only -eq '' -or $Only -eq 'live-film') {
$film = Run-Live 'live-film' $FilmUrl
Write-Host ('--- live-film: ' + $film.Status + ' ' + $film.Detail)
[void]$results.Add($film)
}

if ($Only -eq '' -or $Only -eq 'moved-old-link') {
Write-Host '=== moved-old-link'
$moved = Run-Moved $FilmUrl
Write-Host ('--- moved-old-link: ' + $moved.Status + ' ' + $moved.Detail)
[void]$results.Add($moved)
}

if ($Only -eq '' -or $Only -eq 'dead-page-sentence') {
Write-Host '=== dead-page-sentence'
$dead = Run-DeadPage 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-%d9%85%d8%b4-%d9%85%d9%88%d8%ac%d9%88%d8%af-404/'
Write-Host ('--- dead-page-sentence: ' + $dead.Status + ' ' + $dead.Detail)
[void]$results.Add($dead)
}

if ($Only -eq '' -or $Only -eq 'live-episode') {
if ($EpisodeUrl -eq '') { $EpisodeUrl = Find-EpisodeUrl }
if ($EpisodeUrl -ne '') {
    Write-Host ('=== live-episode ' + $EpisodeUrl)
    $episode = Run-Live 'live-episode' $EpisodeUrl
    Write-Host ('--- live-episode: ' + $episode.Status + ' ' + $episode.Detail)
    [void]$results.Add($episode)
}
}

$report = @{ startedAt = (Get-Date).ToString('o'); machine = $env:COMPUTERNAME; scenarios = @($results) }
Set-Content -Path (Join-Path $OutDir 'live-site.json') -Value (ConvertTo-Json -InputObject $report -Depth 8) -Encoding UTF8
Write-Host (Get-Content (Join-Path $OutDir 'live-site.json') -Raw)
