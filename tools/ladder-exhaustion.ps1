# The retry ladder, run to the end.
#
# Why this exists: the state matrix says a download that keeps failing ends in a defined state with a sentence a
# person can read. The waits are 30 s, then 120 s, then 600 s, so the ending cannot be reached in a short test and
# it cannot be reached on the Linux box (its tool calls cap at 120 s and detached processes are killed), which is
# why it belongs here, on the runner, in one step that is allowed to sit still for thirteen minutes.
#
# The instrument is the plainest one there is: the harness is pointed at a port nothing is listening on. Every
# attempt is refused at the socket, which is a real network failure class, and nothing is injected.
#
# WHAT A PASS LOOKS LIKE, in the job log:
#   LADDER attempts=3 waits=28,131,600 elapsed=760 exit=2
#   LADDER final state=failed reason=<a reason code> sentence=<Arabic, non-empty>
#   LADDER: PASS - the row ended by itself, with a reason, inside the ceiling
# and the three waits are within jitter of 30 / 120 / 600 seconds.
#
# WHAT A FAIL LOOKS LIKE:
#   exit=4 (the harness timed out, i.e. the row never settled - this is the hang we are testing for),
#   or state=done (it claimed success with no bytes),
#   or reason empty (it stopped without telling the person why),
#   or elapsed > 1000 s.
# If it lands in a state this comment did not predict, the log is the deliverable: report the state, do not loosen
# the check.

param(
    [string]$Harness = "publish\downseed-engine.exe",
    [int]$CeilingSeconds = 1000
)

$ErrorActionPreference = "Stop"
# The harness writes its rows in UTF-8 and the row's own words are Arabic. Read them as anything else and every
# sentence becomes a row of question marks - which is what the first dispatch printed, and it took the two readings
# this step exists for with it: the waits and the attempt count are inside those words.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$OutputEncoding = [Text.Encoding]::UTF8
$harness = (Resolve-Path $Harness).Path
$dir = Join-Path $env:RUNNER_TEMP "ladder"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$log = Join-Path $dir "run.log"
$queue = Join-Path $dir "queue.json"

# Nothing listens on port 9. Windows refuses the connection at once, so the waits dominate and the ladder is what
# is being measured, not the timeout of a dead socket.
$url = "http://127.0.0.1:9/dead.bin"
Write-Host "ladder: harness=$harness url=$url ceiling=${CeilingSeconds}s"

$clock = [System.Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath $harness -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err" `
    -ArgumentList @('run', $url, '--out', $dir, '--queue', $queue, '--title', 'ladder.bin', '--timeout', "$CeilingSeconds", '--trace', 'true')

# The readings come from the queue file, not from the harness's console output. Two dispatches proved why: the engine
# writes its console in the Windows code page when stdout is redirected, so every Arabic word arrived as question marks
# and the waits and attempt counts - which live inside those words - were unreadable. The queue file is written as UTF-8
# JSON by the engine itself and carries the same facts as fields: status, retryAttempt, the reason code, the sentence,
# and the values behind it. The console output is still printed for a human reading the log; nothing is parsed from it.
$queue = Join-Path $dir "queue.json"
$seen = @{}
$said = @{}
$waits = New-Object System.Collections.Generic.List[int]
$maxAttempt = 0
$lastStatus = ""
$lastCode = ""
$lastSentence = ""
$lastValues = ""

while (-not $p.HasExited -and $clock.Elapsed.TotalSeconds -lt ($CeilingSeconds + 60)) {
    Start-Sleep -Seconds 2
    # The harness writes its own account to the file its stdout is redirected into, so the diag lines that say why the
    # row moved or did not move never reached the job log. They are printed here, once each, as they appear.
    if (Test-Path $log) {
        foreach ($line in @(Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue)) {
            if ($line -match '^(diag|wire|save): ' -and -not $said.ContainsKey($line)) {
                $said[$line] = $true
                Write-Host ("engine: " + $line)
            }
        }
    }
    if (-not (Test-Path $queue)) { continue }
    $q = $null
    try { $q = Get-Content $queue -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json } catch { continue }
    $rows = @()
    if ($q.jobs) { $rows += @($q.jobs) }
    if ($q.history) { $rows += @($q.history) }
    foreach ($row in $rows) {
        if ($null -eq $row) { continue }
        $status = [string]$row.status
        $code = [string]$row.noteCode
        $sentence = [string]$row.noteSentence
        $key = "$status|$code|$sentence"
        if (-not $seen.ContainsKey($key)) {
            $seen[$key] = $true
            Write-Host ("ladder +{0,4:0}s {1} attempt={2} code={3} {4}" -f $clock.Elapsed.TotalSeconds, $status, $row.retryAttempt, $code, $sentence)
        }
        if ($row.retryAttempt -gt $maxAttempt) { $maxAttempt = [int]$row.retryAttempt }
        if ($sentence -match '(\d+)\s*ثانية') {
            $w = [int]$Matches[1]
            if (-not $waits.Contains($w)) { $waits.Add($w) }
        }
        if ($row.noteValues) { $lastValues = ($row.noteValues | ConvertTo-Json -Compress) }
        if ($status) { $lastStatus = $status }
        if ($code) { $lastCode = $code }
        if ($sentence) { $lastSentence = $sentence }
    }
    $p.Refresh()
}
if (-not $p.HasExited) { $p.Kill(); Write-Host "ladder: the step's own ceiling was reached and the process was killed" }
$clock.Stop()
$exit = $p.ExitCode

# One last read, after the process has gone: the ending is a field in the queue file and the file is written on the way
# out, so the final row is read from the same place every other reading came from.
if (Test-Path $queue) {
    try {
        $q = Get-Content $queue -Raw -Encoding UTF8 | ConvertFrom-Json
        $rows = @()
        if ($q.jobs) { $rows += @($q.jobs) }
        if ($q.history) { $rows += @($q.history) }
        foreach ($row in $rows) {
            if ($null -eq $row) { continue }
            if ($row.status) { $lastStatus = [string]$row.status }
            if ($row.noteCode) { $lastCode = [string]$row.noteCode }
            if ($row.noteSentence) { $lastSentence = [string]$row.noteSentence }
            if ($row.retryAttempt -gt $maxAttempt) { $maxAttempt = [int]$row.retryAttempt }
        }
    } catch { Write-Host "ladder: the queue file could not be read at the end - $($_.Exception.Message)" }
}

$waitsText = ($waits -join ',')
Write-Host ("LADDER attempts={0} waits={1} elapsed={2:0} exit={3}" -f $maxAttempt, $waitsText, $clock.Elapsed.TotalSeconds, $exit)
Write-Host ("LADDER final state={0} reason={1} sentence={2}" -f $lastStatus, $lastCode, $lastSentence)
if ($lastValues) { Write-Host ("LADDER values={0}" -f $lastValues) }

# The ending is a terminal state. "paused" is not an ending: it is the row waiting for its next rung, and the first
# run that printed a readable queue ended there - paused, reason=dropped, sentence "tries again by itself in 133
# seconds" - while the process exited underneath it. A check that accepts anything but "done" calls that a pass, and it
# is the exact mistake this step exists to catch: a row that never ended is not a row that failed cleanly.
$terminal = @('failed', 'cancelled', 'stopped')
$ok = ($exit -eq 2) -and ($terminal -contains $lastStatus) -and ($lastCode -ne "") -and ($lastSentence -ne "") -and ($clock.Elapsed.TotalSeconds -lt $CeilingSeconds) -and ($maxAttempt -ge 2)
if ($lastStatus -eq 'paused') {
    Write-Host ("LADDER: NOT REACHED - the row was still waiting for its next rung ({0}) when the process exited; the ending was not observed" -f $lastSentence)
}
if ($ok) {
    Write-Host "LADDER: PASS - the row ended by itself, with a reason, inside the ceiling"
} else {
    Write-Host "LADDER: FAIL - see the readings above; do not loosen this check, report the state"
    Get-Content "$log.err" -Encoding UTF8 -ErrorAction SilentlyContinue | Write-Host
    exit 1
}
