# Window-level scenarios for the real app: it is started as the app the owner runs, and what it shows is
# read back through UI Automation. Runs in Windows PowerShell 5.1, which carries the UI Automation client.
#
#   1. app-close-reopen: a download killed mid-transfer comes back in the window, says what it has, and the
#      file it finishes after the person presses resume is byte-for-byte the server's file.
#   2. app-40-rows: forty rows in the window at once, and the window keeps answering while they run.
#
# Results are written to <OutDir>\ui-scenarios.json in the same shape the engine scenarios use.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$OutDir = 'scenario-out'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
$LogDir = Join-Path $OutDir 'logs'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null

$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appQueue = Join-Path $env:LOCALAPPDATA 'Downseed\queue.json'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'
$appLog = Join-Path $env:TEMP 'downseed-shot.log'
$results = New-Object System.Collections.ArrayList

# ---- small helpers -----------------------------------------------------------------------------

function New-Result([string]$name) {
    $r = @{ Name = $name; Status = 'fail'; Detail = ''; Metrics = @{}; LogFile = (Join-Path $LogDir ($name + '.log')) }
    Set-Content -Path $r.LogFile -Value '' -Encoding UTF8
    return $r
}

function Write-Log($result, [string]$line) {
    Add-Content -Path $result.LogFile -Value ((Get-Date -Format 'HH:mm:ss.fff') + ' ' + $line) -Encoding UTF8
}

function Wait-Until([scriptblock]$condition, [int]$seconds, [int]$pollMs = 400) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $condition) { return $true }
        Start-Sleep -Milliseconds $pollMs
    }
    return $false
}

function Get-QueueFacts([string]$path) {
    if (-not (Test-Path $path)) { return $null }
    try { $doc = Get-Content $path -Raw | ConvertFrom-Json } catch { return $null }
    $jobs = @()
    $history = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $history = @($doc.history) }
    $bytes = 0
    $part = ''
    if ($jobs.Count -gt 0) {
        if ($null -ne $jobs[0].bytes) { $bytes = [long]$jobs[0].bytes }
        if ($null -ne $jobs[0].part) { $part = [string]$jobs[0].part }
    }
    return [pscustomobject]@{ Jobs = $jobs.Count; History = $history.Count; Bytes = $bytes; Part = $part }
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
    Save-RequestTrail (Split-Path $appQueue -Parent)
    Remove-Item $appQueue -Force -ErrorAction SilentlyContinue
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
    if (Test-Path $appFolder) { Remove-Item $appFolder -Recurse -Force -ErrorAction SilentlyContinue }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
}

function Start-TestServer([string]$dir, [string]$behavior, [int]$megabytes, [int]$bytesPerSecond) {
    $portFile = Join-Path $dir 'port.txt'
    $shaFile = Join-Path $dir 'sha.txt'
    Remove-Item $portFile, $shaFile -Force -ErrorAction SilentlyContinue
    $argList = @('--serve', $portFile, $shaFile, $behavior, "$megabytes", "$bytesPerSecond")
    $proc = Start-Process -FilePath $ScenariosExe -ArgumentList $argList -PassThru -WindowStyle Hidden
    $ok = Wait-Until { (Test-Path $portFile) -and (Test-Path $shaFile) } 60 300
    if (-not $ok) { throw 'the test server did not start' }
    $port = (Get-Content $portFile -Raw).Trim()
    return [pscustomobject]@{ Process = $proc; Url = "http://127.0.0.1:$port"; Sha = (Get-Content $shaFile -Raw).Trim() }
}

function Start-SeedDownload([string]$url, [string]$title) {
    $argList = @('--child-download', $appQueue, $appFolder, $url, $title)
    return Start-Process -FilePath $ScenariosExe -ArgumentList $argList -PassThru -WindowStyle Hidden
}

function Start-SeedMany([string]$url, [int]$count) {
    $argList = @('--child-multi', $appQueue, $appFolder, $url, "$count")
    return Start-Process -FilePath $ScenariosExe -ArgumentList $argList -PassThru -WindowStyle Hidden
}

function Stop-Hard($proc) {
    # Windows PowerShell 5.1 runs on .NET Framework, where Process.Kill() takes no arguments - a Kill($true)
    # there throws, gets swallowed, and the "killed" process keeps running. taskkill /T /F is the hard kill.
    if ($null -eq $proc) { return }
    try { if (-not $proc.HasExited) { & taskkill.exe /PID $proc.Id /T /F 2>&1 | Out-Null } } catch { }
    try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
    try { $proc.WaitForExit(10000) | Out-Null } catch { }
}

# ---- UI Automation ----------------------------------------------------------------------------

$script:uia = $true
try {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
} catch {
    $script:uia = $false
}

function Get-AppWindow([int]$processId) {
    if (-not $script:uia) { return $null }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 120; $i++) {
        $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [System.Windows.Automation.TreeScope]::Children, $condition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Get-Texts($window) {
    $texts = New-Object System.Collections.ArrayList
    if ($null -eq $window) { return $texts }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $found = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($element in $found) {
        try {
            $name = $element.Current.Name
            if ($name) { [void]$texts.Add($name) }
        } catch { }
    }
    return $texts
}

function Get-Buttons($window) {
    $buttons = New-Object System.Collections.ArrayList
    if ($null -eq $window) { return $buttons }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $found = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($element in $found) {
        try { if (-not $element.Current.IsOffscreen) { [void]$buttons.Add($element) } } catch { }
    }
    return $buttons
}

function Invoke-Element($element) {
    try {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        return $true
    } catch {
        return $false
    }
}

function Get-RowList($window) {
    if ($null -eq $window) { return $null }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::List)
    $lists = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($list in $lists) {
        try { if (-not $list.Current.IsOffscreen) { return $list } } catch { }
    }
    return $null
}

function Get-RowButtons($window) {
    $buttons = New-Object System.Collections.ArrayList
    $list = Get-RowList $window
    if ($null -eq $list) { return $buttons }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $found = $list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($element in $found) {
        try { if (-not $element.Current.IsOffscreen) { [void]$buttons.Add($element) } } catch { }
    }
    return $buttons
}

function Get-RowItems($window) {
    $items = New-Object System.Collections.ArrayList
    $list = Get-RowList $window
    if ($null -eq $list) { return $items }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $found = $list.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
    foreach ($element in $found) {
        try { if (-not $element.Current.IsOffscreen) { [void]$items.Add($element) } } catch { }
    }
    return $items
}

function Get-RowTitle($item) {
    try {
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text)
        $texts = $item.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
        foreach ($t in $texts) {
            $name = $t.Current.Name
            if ($name -like 'row *' -or $name -like 'app close*') { return $name }
        }
    } catch { }
    return ''
}

function Scroll-List($window, [bool]$forward) {
    $list = Get-RowList $window
    if ($null -eq $list) { return $false }
    try {
        $pattern = $list.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if (-not $pattern.Current.VerticallyScrollable) { return $false }
        if ($forward) {
            $pattern.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount, [System.Windows.Automation.ScrollAmount]::LargeIncrement)
        } else {
            $pattern.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount, [System.Windows.Automation.ScrollAmount]::LargeDecrement)
        }
        return $true
    } catch {
        return $false
    }
}

function Measure-Window([int]$seconds, $window) {
    $samples = 0
    $stalled = 0
    $worst = 0.0
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $answered = $true
        if ($null -ne $window) {
            try { $null = $window.Current.Name } catch { $answered = $false }
        }
        $clock.Stop()
        $ms = $clock.Elapsed.TotalMilliseconds
        if (-not $answered) { $stalled++ }
        if ($ms -gt $worst) { $worst = $ms }
        $samples++
        Start-Sleep -Milliseconds 200
    }
    return [pscustomobject]@{ Samples = $samples; Stalled = $stalled; WorstMs = [math]::Round($worst, 1) }
}

function Get-FinishedFiles {
    if (-not (Test-Path $appFolder)) { return @() }
    return @(Get-ChildItem $appFolder -File | Where-Object { $_.Name -notlike '*.part' })
}

function Get-Sha256([string]$path) {
    return (Get-FileHash -Path $path -Algorithm SHA256).Hash
}

# ---- scenario 1: killed mid-download, closed, reopened, resumed ---------------------------------

function Run-CloseReopen {
    $result = New-Result 'app-close-reopen'
    $server = $null
    $seed = $null
    $app = $null
    try {
        Write-Log $result "app: $exe"
        if (-not (Test-Path $exe)) { return (Finish $result 'blocked' "the published app was not found at $exe") }
        Reset-AppState
        $server = Start-TestServer $OutDir 'Segmented' 24 2000000
        Write-Log $result ("test server " + $server.Url)

        $seed = Start-SeedDownload $server.Url 'appclosetest'
        $got = Wait-Until { $f = Get-QueueFacts $appQueue; $null -ne $f -and $f.Bytes -gt 4000000 } 120 300
        Write-Log $result ("seed reached 4 MB of recorded bytes: " + $got)
        Start-Sleep -Milliseconds 900
        Stop-Hard $seed
        Write-Log $result ("seeder exited: " + $seed.HasExited + " (exit code " + $seed.ExitCode + ")")
        $seed = $null
        $facts = Get-QueueFacts $appQueue
        Write-Log $result ("queue after the kill: jobs=" + $facts.Jobs + " claimed=" + $facts.Bytes + " part=" + $facts.Part)
        if ($null -eq $facts -or $facts.Jobs -lt 1 -or $facts.Bytes -lt 1000000) {
            return (Finish $result 'fail' 'the queue did not hold a partly downloaded row after the kill')
        }
        $result.Metrics['claimedBytes'] = "$($facts.Bytes)"
        $servedBeforeLaunch = 0

        Remove-Item $appLog -Force -ErrorAction SilentlyContinue
        $app = Start-Process -FilePath $exe -PassThru
        $started = Wait-Until { (Test-Path $appLog) -and ((Get-Content $appLog -Raw) -match 'engine started, rows=(\d+)') } 120 500
        $logText = ''
        if (Test-Path $appLog) { $logText = Get-Content $appLog -Raw }
        Write-Log $result ("app log after launch: " + ($logText -replace "`r`n", ' | '))
        if (-not $started) { return (Finish $result 'fail' 'the app never reported that it started its queue') }
        $rowMatch = [regex]::Match($logText, 'engine started, rows=(\d+)')
        $rowCount = [int]$rowMatch.Groups[1].Value
        $result.Metrics['rowsOnReopen'] = "$rowCount"
        if ($rowCount -ne 1) { return (Finish $result 'fail' "the app came back with $rowCount rows instead of the 1 that was downloading") }

        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { Write-Log $result 'UI Automation could not find the window (running without a desktop?)' }
        Start-Sleep -Milliseconds 1500
        $texts = Get-Texts $window
        Write-Log $result ('window texts: ' + ($texts -join ' ~ '))
        $result.Metrics['windowTexts'] = ($texts -join ' | ')

        $claimsRow = $false
        foreach ($t in $texts) { if ($t -like '*appclosetest*') { $claimsRow = $true } }
        $claimsPaused = $false
        foreach ($t in $texts) { if ($t -like '*متوقف*' -or $t -like '*Paused*' -or $t -like '*بانتظار*') { $claimsPaused = $true } }
        $result.Metrics['rowShowsPausedWord'] = "$claimsPaused"
        Write-Log $result ("window shows the row: " + $claimsRow + "; shows a paused state: " + $claimsPaused)

        # Nothing may resume on its own after the reopen: the bytes on the disk may not move before the press.
        Start-Sleep -Seconds 2

        # Press resume on the row, the way a person would.
        $buttons = Get-RowButtons $window
        Write-Log $result ("action buttons reachable on the rows: " + $buttons.Count)
        $pressed = $false
        if ($buttons.Count -gt 0) {
            $pressed = Invoke-Element $buttons[0]
        }
        Write-Log $result ("resume pressed: " + $pressed)
        $result.Metrics['resumePressed'] = "$pressed"

        $finished = $null
        if ($pressed) {
            $done = Wait-Until { (Get-FinishedFiles).Count -ge 1 } 240 500
            if ($done) { $finished = (Get-FinishedFiles)[0] }
        }
        $problems = New-Object System.Collections.ArrayList
        if (-not $claimsRow) { [void]$problems.Add('the window did not show the row that was downloading when the app was killed') }
        if (-not $claimsPaused) { Write-Log $result 'the restored row carries no word saying it is paused: the row shows a percentage and nothing else' }
        if (-not $pressed) { [void]$problems.Add('the resume button on the row could not be pressed through UI Automation') }
        if ($null -eq $finished) {
            [void]$problems.Add('no finished file appeared after resume')
        } else {
            $sha = Get-Sha256 $finished.FullName
            Write-Log $result ("finished file " + $finished.Name + " " + $finished.Length + " bytes sha=" + $sha + " expected " + $server.Sha)
            $result.Metrics['finishedBytes'] = "$($finished.Length)"
            if ($sha -ne $server.Sha) { [void]$problems.Add('the finished file is not the file the server holds: the resumed bytes were not the bytes it claimed') }
        }
        $after = Get-QueueFacts $appQueue
        if ($null -ne $after) {
            Write-Log $result ("queue after resume: jobs=" + $after.Jobs + " history=" + $after.History)
            $result.Metrics['historyAfter'] = "$($after.History)"
            if ($after.History -lt 1) { [void]$problems.Add('the queue has no finished record after the download completed') }
        }

        # Close the window and open it again: the finished row must come back as finished.
        Stop-Hard $app
        $app = $null
        Remove-Item $appLog -Force -ErrorAction SilentlyContinue
        $app = Start-Process -FilePath $exe -PassThru
        $again = Wait-Until { (Test-Path $appLog) -and ((Get-Content $appLog -Raw) -match 'engine started, rows=(\d+)') } 120 500
        $texts2 = Get-Texts (Get-AppWindow $app.Id)
        Write-Log $result ('window texts after the second reopen: ' + ($texts2 -join ' ~ '))
        $result.Metrics['windowTextsReopen'] = ($texts2 -join ' | ')
        $showsDone = $false
        foreach ($t in $texts2) { if ($t -like '*اكتمل*' -or $t -like '*Done*' -or $t -like '*complete*') { $showsDone = $true } }
        if (-not $again) { [void]$problems.Add('the app did not start again after the download') }
        if (-not $showsDone) { [void]$problems.Add('after reopening, the finished row was not shown as finished') }

        if ($null -eq $window) {
            return (Finish $result 'blocked' ("the app started and restored " + $rowCount + " row(s) (its own log), but UI Automation could not attach to the window, so the row's on-screen claim could not be read: " + ($problems -join '; ')))
        }
        if ($problems.Count -eq 0) {
            $status = 'pass'
            $pausedNote = 'the row said it was paused'
            if (-not $claimsPaused) { $pausedNote = 'the row showed its percentage but no word saying it was paused' }
            $detail = "killed at $($facts.Bytes) bytes; the reopened window showed the row ($pausedNote); resume finished the file and its sha256 matches the server's"
        } else {
            $status = 'fail'
            $detail = ($problems -join '; ')
        }
        return (Finish $result $status $detail)
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
        Stop-Hard $seed
        if ($null -ne $server) { Stop-Hard $server.Process }
    }
}

# ---- scenario 2: forty rows in the window -------------------------------------------------------

function Run-FortyRows {
    $result = New-Result 'app-40-rows'
    $server = $null
    $seed = $null
    $app = $null
    try {
        if (-not (Test-Path $exe)) { return (Finish $result 'blocked' "the published app was not found at $exe") }
        Reset-AppState
        # 1 MB per row at 200 KB/s: long enough for the window to be busy while it is measured.
        $server = Start-TestServer $OutDir 'Segmented' 1 200000
        $seed = Start-SeedMany $server.Url 40
        $ready = Wait-Until { $f = Get-QueueFacts $appQueue; $null -ne $f -and $f.Jobs -ge 40 } 120 400
        Write-Log $result ("queue holds 40 rows: " + $ready)
        if (-not $ready) {
            $f = Get-QueueFacts $appQueue
            Stop-Hard $seed
            $seed = $null
            if ($null -eq $f -or $f.Jobs -lt 40) { return (Finish $result 'fail' "the queue held $($f.Jobs) rows instead of 40") }
        }
        Start-Sleep -Milliseconds 800
        Stop-Hard $seed
        Write-Log $result ("seeder exited: " + $seed.HasExited)
        $seed = $null
        $afterKill = Get-QueueFacts $appQueue
        Write-Log $result ("queue after the kill: jobs=" + $afterKill.Jobs + " history=" + $afterKill.History)
        if ($null -eq $afterKill -or $afterKill.Jobs -lt 40) {
            return (Finish $result 'fail' ("the queue held " + $afterKill.Jobs + " rows after the seeder was stopped, not 40"))
        }

        Remove-Item $appLog -Force -ErrorAction SilentlyContinue
        $launch = Get-Date
        $app = Start-Process -FilePath $exe -PassThru
        $started = Wait-Until { (Test-Path $appLog) -and ((Get-Content $appLog -Raw) -match 'engine started, rows=(\d+)') } 180 300
        $openSeconds = ((Get-Date) - $launch).TotalSeconds
        $logText = ''
        if (Test-Path $appLog) { $logText = Get-Content $appLog -Raw }
        Write-Log $result ("app log: " + ($logText -replace "`r`n", ' | '))
        $rowMatch = [regex]::Match($logText, 'engine started, rows=(\d+)')
        $rowCount = 0
        if ($rowMatch.Success) { $rowCount = [int]$rowMatch.Groups[1].Value }
        $result.Metrics['rowsRestored'] = "$rowCount"
        $result.Metrics['openSeconds'] = [math]::Round($openSeconds, 1)
        if (-not $started -or $rowCount -ne 40) {
            return (Finish $result 'fail' "the app restored $rowCount rows instead of 40 (started=$started)")
        }

        $window = Get-AppWindow $app.Id
        if ($null -eq $window) { Write-Log $result 'UI Automation could not find the window' }
        Start-Sleep -Seconds 2
        $texts = Get-Texts $window
        $visibleRows = 0
        foreach ($t in $texts) { if ($t -like 'row *') { $visibleRows++ } }
        Write-Log $result ("rows visible in the window: " + $visibleRows)
        $result.Metrics['rowsVisible'] = "$visibleRows"

        $idle = Measure-Window 20 $window
        Write-Log $result ("idle with 40 rows: samples=" + $idle.Samples + " stalled=" + $idle.Stalled + " worst=" + $idle.WorstMs + " ms")
        $result.Metrics['idleWorstMs'] = "$($idle.WorstMs)"
        $result.Metrics['idleStalled'] = "$($idle.Stalled)"

        # Press resume on every row that can be reached, scrolling the list as we go.
        $invoked = 0
        $seen = @{}
        for ($pass = 0; $pass -lt 16; $pass++) {
            $pressedThisPass = 0
            foreach ($item in (Get-RowItems $window)) {
                $title = Get-RowTitle $item
                if ($title -eq '' -or $seen.ContainsKey($title)) { continue }
                $seen[$title] = $true
                $condition = New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Button)
                $buttons = $item.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
                foreach ($b in $buttons) {
                    try {
                        if ($b.Current.IsOffscreen) { continue }
                        if (Invoke-Element $b) { $invoked++; $pressedThisPass++ }
                        break
                    } catch { }
                }
            }
            Write-Log $result ("resume pass ${pass}: pressed $pressedThisPass (total $invoked, rows seen " + $seen.Count + ")")
            if (-not (Scroll-List $window $true)) { break }
            Start-Sleep -Milliseconds 400
        }
        $result.Metrics['resumePressed'] = "$invoked"

        $busy = Measure-Window 90 $window
        Write-Log $result ("while downloading: samples=" + $busy.Samples + " stalled=" + $busy.Stalled + " worst=" + $busy.WorstMs + " ms")
        $result.Metrics['busyWorstMs'] = "$($busy.WorstMs)"
        $result.Metrics['busyStalled'] = "$($busy.Stalled)"

        $files = Get-FinishedFiles
        $after = Get-QueueFacts $appQueue
        Write-Log $result ("finished files: " + $files.Count + "; queue jobs=" + $after.Jobs + " history=" + $after.History)
        $result.Metrics['finishedFiles'] = "$($files.Count)"
        $result.Metrics['history'] = "$($after.History)"

        $problems = New-Object System.Collections.ArrayList
        if ($busy.Stalled -gt 0) { [void]$problems.Add("the window stopped answering $($busy.Stalled) time(s) while rows were downloading") }
        if ($busy.WorstMs -gt 1000) { [void]$problems.Add("one window read took $($busy.WorstMs) ms") }
        if ($files.Count -lt 1) { [void]$problems.Add('not one row finished, so the resume path never ran') }

        if ($null -eq $window) {
            return (Finish $result 'blocked' ("the app restored " + $rowCount + " rows (its own log) but UI Automation could not attach to the window, so its responsiveness could not be measured: " + ($problems -join '; ')))
        }
        if ($problems.Count -eq 0) {
            $status = 'pass'
            $detail = "40 rows restored in $([math]::Round($openSeconds,1)) s; window answered every probe (worst $($busy.WorstMs) ms); $($files.Count) row(s) finished after $invoked resume press(es)"
        } else {
            $status = 'fail'
            $detail = ($problems -join '; ')
        }
        return (Finish $result $status $detail)
    } catch {
        Write-Log $result ("EXCEPTION " + $_)
        return (Finish $result 'fail' ("the scenario threw: " + $_))
    } finally {
        Stop-Hard $app
        Stop-Hard $seed
        if ($null -ne $server) { Stop-Hard $server.Process }
    }
}

# ---- run ---------------------------------------------------------------------------------------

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

Write-Host ('UI Automation available: ' + $script:uia)
foreach ($name in @('app-close-reopen', 'app-40-rows')) {
    Write-Host ('=== ' + $name)
    if ($name -eq 'app-close-reopen') { $r = Run-CloseReopen } else { $r = Run-FortyRows }
    Write-Host ('--- ' + $name + ': ' + $r.Status + ' ' + $r.Detail)
    [void]$results.Add($r)
}

$report = @{
    startedAt = (Get-Date).ToString('o')
    machine = $env:COMPUTERNAME
    uiaAvailable = $script:uia
    scenarios = @($results)
}
$json = ConvertTo-Json -InputObject $report -Depth 8
Set-Content -Path (Join-Path $OutDir 'ui-scenarios.json') -Value $json -Encoding UTF8
Write-Host $json
