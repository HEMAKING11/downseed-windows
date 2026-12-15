# Every scenario this branch owns, in one job, in one order, with one list at the end.
#
# One dispatch of this costs about 40 billed minutes at the Windows 2x multiplier; see COST.md. That is why it
# runs every script in sequence inside a single job instead of paying a checkout, a restore and a runner for
# each one, and why a script that fails does not stop the ones behind it: the point of the run is the list.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [Parameter(Mandatory = $true)][string]$ScenariosExe,
    [string]$Only = 'all',
    [int]$BudgetMinutes = 38,
    [string]$Focus = 'no'
)

$ErrorActionPreference = 'Continue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

# ---- who built what ------------------------------------------------------------------------------
# Every artifact this script writes carries the identity of the run that produced it, and the hash of the
# engine assembly that was actually on disk when it ran. A report that cannot be tied to a run and to a
# built engine cannot be read as evidence for anything.
function Get-FileHashOrNone([string]$path) {
    try { if (Test-Path $path) { return (Get-FileHash -Algorithm SHA256 -Path $path).Hash.ToLower() } } catch { }
    return 'missing'
}
$engineCopies = @()
foreach ($candidate in @(
        (Join-Path $PublishDir 'Downseed.Engine.dll'),
        (Join-Path (Split-Path -Parent $ScenariosExe) 'Downseed.Engine.dll'))) {
    if (Test-Path $candidate) { $engineCopies += ($candidate + ' sha256=' + (Get-FileHashOrNone $candidate)) }
}
$identity = [pscustomobject]@{
    runId      = "$env:GITHUB_RUN_ID"
    runAttempt = "$env:GITHUB_RUN_ATTEMPT"
    job        = "$env:GITHUB_JOB"
    sha        = "$env:GITHUB_SHA"
    ref        = "$env:GITHUB_REF"
    machine    = $env:COMPUTERNAME
    startedAt  = (Get-Date).ToString('o')
    scenarioExe = $ScenariosExe
    scenarioExeSha256 = Get-FileHashOrNone $ScenariosExe
    publishDir = $PublishDir
    appExeSha256 = Get-FileHashOrNone (Join-Path $PublishDir 'Downseed.exe')
    engineAssemblies = $engineCopies
}
$identity | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $OutDir 'identity.json') -Encoding UTF8
Write-Host ('=== identity: run ' + $identity.runId + ' attempt ' + $identity.runAttempt + ' sha ' + $identity.sha + ' on ' + $identity.machine)
foreach ($line in $engineCopies) { Write-Host ('    engine assembly: ' + $line) }
Write-Host ('    app: ' + $identity.appExeSha256 + ' ; runner: ' + $identity.scenarioExeSha256)

$clock = [System.Diagnostics.Stopwatch]::StartNew()
$ran = New-Object System.Collections.ArrayList

$deadline = (Get-Date).AddMinutes($BudgetMinutes)

function Step([string]$name, [scriptblock]$body) {
    if ((Get-Date) -gt $deadline) {
        Write-Host ('=== ' + $name + ' skipped: the time budget of ' + $BudgetMinutes + ' minutes is spent')
        [void]$ran.Add([pscustomobject]@{ Step = $name; Seconds = 0; Skipped = $true })
        return
    }
    $started = Get-Date
    Write-Host ('=== ' + $name)
    try { & $body }
    catch { Write-Host ('!!! ' + $name + ' threw: ' + $_) }
    $took = ((Get-Date) - $started).TotalSeconds
    Write-Host ('--- ' + $name + ' finished in ' + [math]::Round($took, 1) + ' s')
    [void]$ran.Add([pscustomobject]@{ Step = $name; Seconds = [math]::Round($took, 1) })
}

# The engine matrix: a real server, a real disk, a real process kill. No window, but it has only ever run here.
if ($Focus -eq 'yes') {
    # A focused run: the named engine fixtures and the two save-path window scenarios, nothing else. No live
    # site, no flows, no screen-reader pass - the point is a few minutes of runner time on one defect.
    if ($Only -and $Only -ne 'all') {
        Step 'engine scenarios' { & $ScenariosExe --out $OutDir --only $Only }
    }
    # Which one window case this focused run is. A named window case runs alone; anything else means the
    # retarget baseline, so a focused run can never quietly become two cases or none.
    $windowCases = @('save-path-retarget-settings', 'picker-confirm', 'alt-quality', 'silent-skip', 'preflight-keep-going', 'settings-picker-route')
    $focusOnly = 'save-path-retarget-settings'
    foreach ($case in $windowCases) { if ($Only -eq $case) { $focusOnly = $case } }
    $focusApp = Join-Path (Resolve-Path $PublishDir -ErrorAction SilentlyContinue).Path 'Downseed.exe'
    if (Test-Path $focusApp) {
        Step ('window case: ' + $focusOnly) { & (Join-Path $here 'batch-rules.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 420 -Only $focusOnly }
        # Exactly one fixture, or this was not the run that was authorized. Read the artifact back and fail the
        # step if a second scenario, or a different one, is in it.
        $batchFile = Join-Path $OutDir 'batch-rules.json'
        if (Test-Path $batchFile) {
            $batchDoc = Get-Content $batchFile -Raw | ConvertFrom-Json
            $ranNames = @($batchDoc.scenarios | ForEach-Object { $_.Name })
            if ($ranNames.Count -ne 1 -or $ranNames[0] -ne $focusOnly) {
                throw ('the focused run was to be one case (' + $focusOnly + ') and the artifact holds ' + $ranNames.Count + ': ' + ($ranNames -join ', '))
            }
            Write-Host ('one fixture only: ' + $ranNames[0])
        } else {
            throw 'the focused run produced no batch-rules.json, so nothing about it can be read'
        }
    } else {
        Write-Host 'the published app is missing: the two window scenarios are blocked'
    }
}
else {
if ($Only -eq 'all') {
    Step 'engine scenarios' { & $ScenariosExe --out $OutDir }
}

$appExe = Join-Path (Resolve-Path $PublishDir -ErrorAction SilentlyContinue).Path 'Downseed.exe'
if (-not (Test-Path $appExe)) {
    # The app did not build. Every window scenario is blocked by that, and each file says so in its own words
    # rather than the list quietly losing five scripts.
    Write-Host 'the published app is missing: every window scenario is blocked'
    foreach ($file in @('ui-scenarios.json', 'live-site.json', 'flow-scenarios.json', 'batch-rules.json', 'bulk-a11y.json')) {
        $blockedReport = [pscustomobject]@{
            startedAt = (Get-Date).ToString('o')
            machine = $env:COMPUTERNAME
            scenarios = @([pscustomobject]@{
                    Name = 'app-not-published'; Status = 'blocked'
                    Detail = 'the app did not build, so nothing that needs a window was measured'; Metrics = @{}
                })
        }
        $blockedReport | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $OutDir $file) -Encoding UTF8
    }
} else {
    # The heavy lists get a run of their own: batch-rules alone outran a fifty-minute job and took everything
    # photographed before it down with it.
    $liveNames = @('site-reachable', 'live-film', 'moved-old-link', 'dead-page-sentence', 'live-episode')
    if ($Only -eq 'batch') {
        Step 'batch rules' { & (Join-Path $here 'batch-rules.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 300 }
    } elseif ($Only -eq 'screen-reader') {
        Step 'screen reader' { & (Join-Path $here 'bulk-a11y.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 180 }
    } elseif ($liveNames -contains $Only) {
        Step ('live site: ' + $Only) { & (Join-Path $here 'live-site.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 240 -Only $Only }
    } else {
    Step 'window scenarios' { & (Join-Path $here 'ui-scenarios.ps1') -PublishDir $PublishDir -ScenariosExe $ScenariosExe -OutDir $OutDir }
    Step 'live site' { & (Join-Path $here 'live-site.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 240 }
    if ($Only -eq 'all') {
        Step 'flows' { & (Join-Path $here 'flow-scenarios.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 180 }
        Step 'batch rules' { & (Join-Path $here 'batch-rules.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 300 }
        Step 'screen reader' { & (Join-Path $here 'bulk-a11y.ps1') -PublishDir $PublishDir -OutDir $OutDir -MaxWaitSeconds 180 }
    }
    }
}
}

# ---- one list -----------------------------------------------------------------------------------

$files = @('scenarios.json', 'ui-scenarios.json', 'live-site.json', 'flow-scenarios.json', 'batch-rules.json', 'bulk-a11y.json')
$all = New-Object System.Collections.ArrayList
Write-Host ''
Write-Host '================ THE LIST ================'
foreach ($file in $files) {
    $path = Join-Path $OutDir $file
    if (-not (Test-Path $path)) { Write-Host ($file + ': not written'); continue }
    try { $doc = Get-Content $path -Raw | ConvertFrom-Json } catch { Write-Host ($file + ': unreadable: ' + $_); continue }
    foreach ($s in @($doc.scenarios)) {
        Write-Host ("{0,-26} {1,-8} {2}" -f $s.Name, $s.Status, $s.Detail)
        [void]$all.Add([pscustomobject]@{
                Name = $s.Name; Status = $s.Status; Detail = $s.Detail
                Metrics = $s.Metrics; File = $file
            })
    }
}
$passed = @($all | Where-Object { $_.Status -eq 'pass' }).Count
$failed = @($all | Where-Object { $_.Status -eq 'fail' }).Count
$blocked = @($all | Where-Object { $_.Status -eq 'blocked' }).Count
Write-Host ''
Write-Host ("TOTAL: {0} pass, {1} fail, {2} blocked, {3} scenarios; {4} minutes of runner time in this job" -f
    $passed, $failed, $blocked, $all.Count, [math]::Round($clock.Elapsed.TotalMinutes, 1))
foreach ($step in $ran) { Write-Host ("  {0,-22} {1,6} s" -f $step.Step, $step.Seconds) }

$report = [pscustomobject]@{
    identity = $identity
    startedAt = (Get-Date).ToString('o')
    machine = $env:COMPUTERNAME
    scenarios = @($all)
    steps = @($ran)
    totals = [pscustomobject]@{ pass = $passed; fail = $failed; blocked = $blocked; count = $all.Count }
}
$report | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'all.json') -Encoding UTF8
