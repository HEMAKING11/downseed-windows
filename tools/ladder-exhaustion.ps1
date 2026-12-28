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
    -ArgumentList @('run', $url, '--out', $dir, '--queue', $queue, '--title', 'ladder.bin', '--timeout', "$CeilingSeconds")

# One line per change of the row's own words, stamped, so the waits are read from the app's voice and not from a
# summary of it.
$seen = @{}
$attempts = New-Object System.Collections.Generic.HashSet[int]
$waits = New-Object System.Collections.Generic.List[int]
$lastState = ""
$lastReason = ""
$lastSentence = ""

while (-not $p.HasExited -and $clock.Elapsed.TotalSeconds -lt ($CeilingSeconds + 60)) {
    Start-Sleep -Seconds 2
    if (-not (Test-Path $log)) { continue }
    $lines = @(Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue)
    foreach ($line in $lines) {
        if ($line -match '^\[[0-9a-f]+\]\s+(\w+)\s+(\S+)\s+.*?(\d+)?%?\s*(.*)$') {
            $state = $Matches[1]; $status = $Matches[2]; $rest = $Matches[4]
            $key = "$state|$status|$rest"
            if (-not $seen.ContainsKey($key)) {
                $seen[$key] = $true
                Write-Host ("ladder +{0,4:0}s {1} {2} {3}" -f $clock.Elapsed.TotalSeconds, $state, $status, $rest)
            }
            $lastState = $state
            if ($rest -match 'بعد\s+(\d+)\s+ثانية') { $w = [int]$Matches[1]; if ($waits.Count -eq 0 -or $waits[$waits.Count - 1] -ne $w) { $waits.Add($w) } }
            if ($rest -match '\((\d+)\s+من\s+(\d+)\)') { [void]$attempts.Add([int]$Matches[1]) }
        }
        if ($line -match 'EXIT\s+(\S+)\s+(\S*)\s+(\S*)') { $lastState = $Matches[1]; $lastReason = $Matches[3] }
    }
    $p.Refresh()
}
if (-not $p.HasExited) { $p.Kill(); Write-Host "ladder: the step's own ceiling was reached and the process was killed" }
$clock.Stop()
$exit = $p.ExitCode

$sentence = ""
$exits = @(Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_ -match '^EXIT ' })
if ($exits.Count -gt 0) {
    $parts = $exits[-1] -split '\s+'
    $lastState = $parts[1]; $lastReason = $parts[3]
}
$sentenceLine = @(Get-Content $log -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_ -match '\|' })
if ($sentenceLine.Count -gt 0) { $sentence = ($sentenceLine[-1] -split '\|')[-1].Trim() }

$waitsText = ($waits -join ',')
Write-Host ("LADDER attempts={0} waits={1} elapsed={2:0} exit={3}" -f $attempts.Count, $waitsText, $clock.Elapsed.TotalSeconds, $exit)
Write-Host ("LADDER final state={0} reason={1} sentence={2}" -f $lastState, $lastReason, $sentence)

$ok = ($exit -eq 2) -and ($lastState -ne "done") -and ($lastReason -ne "") -and ($clock.Elapsed.TotalSeconds -lt $CeilingSeconds) -and ($attempts.Count -ge 2)
if ($ok) {
    Write-Host "LADDER: PASS - the row ended by itself, with a reason, inside the ceiling"
} else {
    Write-Host "LADDER: FAIL - see the readings above; do not loosen this check, report the state"
    Get-Content "$log.err" -Encoding UTF8 -ErrorAction SilentlyContinue | Write-Host
    exit 1
}
