# The site proof, run again and again, the way a person uses it: not once on a good day.
#
# One green run is not evidence. This runs the whole site proof N times, varying what the runner can vary - a press
# straight after the card appears and a press after a wait, one download and two at once, a cold profile and one that
# has already been to the site - and writes one line per run plus the cause of any failure. The count that matters is
# how many of the N passed, not that one of them did.
#
# Usage:  ./verify-repeat.ps1 -Zip dist/downseed-link-opener-<version>.zip [-Repeat 10] [-OutDir proof]

param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [int]$Repeat = 10,
    [string]$OutDir = "proof"
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
# A marker written before anything else: if this file is missing after a run, the campaign never got this far and the
# reason is not in the table. It travels with the proof like every other .txt in this folder.
$started = Join-Path $OutDir 'campaign-started.txt'
Set-Content -Path $started -Encoding utf8 -Value @(
    "run-id=$env:GITHUB_RUN_ID started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') on $env:COMPUTERNAME",
    "pwsh=$($PSVersionTable.PSVersion) repeat=$Repeat zip=$Zip out=$OutDir"
)
$summary = Join-Path $OutDir 'repeat.txt'
# The run id and a nonce go in the first lines, so a file left over from an earlier run can never be read as this
# one's: the same table, the same shape, and no way to tell them apart otherwise.
$nonce = [guid]::NewGuid().ToString('N').Substring(0, 8)
Set-Content -Path $summary -Encoding utf8 -Value @(
    "# Downseed Link Opener - the site proof, repeated",
    "run-id=$env:GITHUB_RUN_ID nonce=$nonce",
    "started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') on $env:COMPUTERNAME",
    "runs=$Repeat",
    ""
)

function Say([string]$line) {
    Write-Host $line
    Add-Content -Path $summary -Value $line -Encoding utf8
}

$warmProfile = Join-Path $env:RUNNER_TEMP 'link-opener-warm-profile'
$passed = 0
$failed = 0
try {
for ($i = 1; $i -le $Repeat; $i++) {
    $runDir = Join-Path $OutDir ("run-" + $i)
    New-Item -ItemType Directory -Force -Path $runDir | Out-Null
    $delay = if ($i % 2 -eq 1) { 0 } else { 4 }
    $one = ($i % 2 -eq 0)
    $profile = if ($i % 3 -eq 0) { $warmProfile } else { "" }
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'verify-site.ps1'),
        '-Zip', $Zip, '-OutDir', $runDir, '-Port', (9346 + $i), '-PressDelay', $delay)
    if ($one) { $argList += '-OneDownload' }
    if ($profile) { $argList += @('-Profile', $profile) }
    $varied = "delay={0}s downloads={1} profile={2}" -f $delay, $(if ($one) { 'one' } else { 'two' }), $(if ($profile) { 'warm' } else { 'cold' })
    Say ("run {0} starting {1}" -f $i, $varied)

    $log = Join-Path $runDir 'console.txt'
    # The child's output goes to its file first, and is echoed afterwards. Piping it through the pipeline with
    # $ErrorActionPreference = 'Stop' turns the first line the child writes to stderr into a terminating error in
    # *this* script, which killed the campaign a minute into run 1 and left a table that looked like a product
    # failure. A file cannot do that.
    & pwsh @argList > $log 2>&1
    $code = $LASTEXITCODE
    if (Test-Path $log) { Get-Content -Path $log -Encoding UTF8 | ForEach-Object { Write-Host $_ } }

    $report = Join-Path $runDir 'last-site-run.txt'
    $result = 'no-report'
    $cause = ''
    if (Test-Path $report) {
        $lines = Get-Content $report -Encoding UTF8
        if ($lines -match 'PROOF: PASS') { $result = 'pass' }
        elseif ($lines -match 'PROOF: FAIL') { $result = 'fail' }
        $causeLine = $lines | Where-Object { $_ -match 'error=|PROOF: FAIL|second-press=none|both-arrived=no|worker-restart card-still-reports=no|two-at-once=no|foreign=no|saved=0|saved=1|saved=2|page-kept=no|tabs-restored=no|card=no|worker-restart card-still-reports=no|after-tab-closed second|two-at-once first=' } | Select-Object -First 1
        if ($causeLine) { $cause = ($causeLine -replace '\s+', ' ').Trim() }
        $facts = ($lines | Where-Object { $_ -match '^PROOF result' }) -join ' | '
        Say ("run {0} result={1} exit={2} {3}" -f $i, $result, $code, $varied)
        if ($facts) { Say ("run {0} facts {1}" -f $i, $facts) }
        if ($cause) { Say ("run {0} cause {1}" -f $i, $cause) }
    }
    else {
        Say ("run {0} result=no-report exit={1} {2}" -f $i, $code, $varied)
    }
    if ($result -eq 'pass') { $passed += 1 } else { $failed += 1 }
    if ($i -lt $Repeat) { Start-Sleep -Seconds 5 }
}

# The frames of the last run are the ones kept beside the summary: a table of ten results is worth little without the
# pixels of one of them.
$lastDir = Join-Path $OutDir ("run-" + $Repeat)
if (Test-Path $lastDir) {
    Get-ChildItem -Path $lastDir -Filter 'frame-*.png' -ErrorAction SilentlyContinue | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $OutDir $_.Name) -Force
    }
    # The pages the panel did not mount on travel with the proof: they are the only record of that failure, and the
    # plain request cannot fetch them.
    Get-ChildItem -Path $OutDir -Filter 'no-panel-*.txt' -ErrorAction SilentlyContinue | ForEach-Object {
        Say ("kept capture {0} ({1} bytes)" -f $_.Name, $_.Length)
    }
    Say ("frames kept from run {0}" -f $Repeat)
}

}
catch {
    # The campaign died. Whatever killed it goes into a file this run wrote, because the job log is not readable from
    # outside the repository and a step that dies without a word is a cause nobody can act on.
    $why = ($_ | Out-String)
    Set-Content -Path (Join-Path $OutDir 'campaign-error.txt') -Encoding utf8 -Value @(
        "run-id=$env:GITHUB_RUN_ID campaign failed after $($i - 1) runs",
        $why
    )
    Say ("PROOF campaign-error " + ($_.Exception.Message))
    throw
}

Say ""
Say ("PROOF repeat passed={0} failed={1} of {2}" -f $passed, $failed, $Repeat)
if ($failed -eq 0 -and $passed -eq $Repeat) {
    Say "PROOF: PASS - the site proof passed every one of its runs"
    exit 0
}
Say "PROOF: FAIL - see the run lines above for which run failed and why"
exit 1
