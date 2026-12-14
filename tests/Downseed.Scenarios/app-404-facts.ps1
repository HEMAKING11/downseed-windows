# What the app itself recorded about a row that ended badly, and the literal address it asked for.
#
# The point of this script is to hand plain-request.ps1 an address the app really used, instead of one this
# harness guesses. It reads only what the app wrote: its diagnostic log and its queue file. A row that has an
# episode page keeps no file address in the queue (the address is signed and dies, so it is re-resolved), so the
# literal address can only come from a log line. When no log line carries one, this says so plainly and names
# every row it did find, rather than inventing a URL to compare.
param(
    [string]$OutDir = 'scenario-out',
    [string]$DiagLog = '',
    [string]$QueueFile = '',
    [int]$MaxLines = 400
)

$ErrorActionPreference = 'Continue'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

function Protect-Url([string]$u) {
    if (-not $u) { return '' }
    if ($u -notmatch '^https?://') { return $u }
    try {
        $i = $u.IndexOf('?')
        if ($i -lt 0) { return $u }
        $q = $u.Substring($i + 1)
        $sha = [System.Security.Cryptography.SHA256]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes($q))
        $hex = -join ($sha[0..3] | ForEach-Object { $_.ToString('x2') })
        return $u.Substring(0, $i) + '?<redacted:' + $q.Length + ' chars sha8=' + $hex + '>'
    } catch { return '<unparsable address>' }
}

function Find-Files([string[]]$patterns) {
    $found = @()
    foreach ($p in $patterns) {
        try { $found += @(Get-ChildItem -Path $p -File -ErrorAction SilentlyContinue) } catch { }
    }
    return $found
}

# ---- the diagnostic log -------------------------------------------------------------------------------
$logs = @()
if ($DiagLog -and (Test-Path $DiagLog)) {
    $logs += (Get-Item $DiagLog)
} else {
    $cands = @()
    if ($env:LOCALAPPDATA) {
        $cands += (Join-Path $env:LOCALAPPDATA 'Downseed\*.log')
        $cands += (Join-Path $env:LOCALAPPDATA 'Downseed\**\*.log')
    }
    if ($env:RUNNER_TEMP) { $cands += (Join-Path $env:RUNNER_TEMP '**\*.log') }
    $cands += (Join-Path $OutDir '**\*.log')
    $cands += 'downseed-shot.log'
    $logs += Find-Files $cands
}
$logs = $logs | Sort-Object -Property LastWriteTime -Descending | Select-Object -Unique -First 6

$interesting = @()
$urlCandidates = @()
$linesSeen = 0
foreach ($log in $logs) {
    Write-Host ("404-FACTS log: " + $log.FullName + " (" + $log.Length + " bytes, " + $log.LastWriteTime + ")")
    $all = @()
    try { $all = Get-Content -Path $log.FullName -ErrorAction SilentlyContinue } catch { }
    $linesSeen += $all.Count
    foreach ($line in $all) {
        if ($line -match '(?i)404|410|file_gone|refused|gone|not found') {
            if ($interesting.Count -lt $MaxLines) { $interesting += ("[" + $log.Name + "] " + $line.Trim()) }
        }
        foreach ($m in [regex]::Matches($line, 'https?://[^\s"''<>\\)]+')) {
            $u = $m.Value.TrimEnd('.', ',', ';', ')', ']')
            if ($u -match '\.(mp4|mkv|avi|m3u8|zip|rar|srt|vtt)(\?|$)') { $urlCandidates += $u }
            elseif ($line -match '(?i)404|410|file_gone|refused|gone') { $urlCandidates += $u }
        }
    }
}
$urlCandidates = $urlCandidates | Select-Object -Unique

# ---- the queue file -----------------------------------------------------------------------------------
$queues = @()
if ($QueueFile -and (Test-Path $QueueFile)) {
    $queues += (Get-Item $QueueFile)
} else {
    $qc = @()
    if ($env:LOCALAPPDATA) { $qc += (Join-Path $env:LOCALAPPDATA 'Downseed\queue.json') }
    $qc += (Join-Path $OutDir '**\queue.json')
    $qc += (Join-Path $OutDir 'queue.json')
    $queues += Find-Files $qc
}
$queues = $queues | Sort-Object -Property LastWriteTime -Descending | Select-Object -Unique -First 3

$rows = @()
foreach ($q in $queues) {
    Write-Host ("404-FACTS queue: " + $q.FullName + " (" + $q.Length + " bytes, " + $q.LastWriteTime + ")")
    $doc = $null
    try { $doc = Get-Content -Path $q.FullName -Raw | ConvertFrom-Json } catch { Write-Host ("404-FACTS queue unreadable: " + $_.Exception.Message) }
    if ($null -eq $doc) { continue }
    foreach ($bucket in @('jobs', 'history')) {
        $list = $null
        try { $list = $doc.$bucket } catch { }
        if ($null -eq $list) { continue }
        foreach ($r in $list) {
            $rows += [pscustomobject]@{
                bucket     = $bucket
                id         = [string]$r.id
                name       = [string]$r.name
                title      = [string]$r.title
                quality    = [string]$r.quality
                status     = [string]$r.status
                noteCode   = [string]$r.noteCode
                noteWhy    = [string]$r.noteWhy
                pageUrl    = [string]$r.pageUrl
                url        = [string]$r.url
                referer    = [string]$r.referer
                bytes      = $r.bytes
                total      = $r.total
                linkGone   = $r.linkGone
                httpStatus = $r.httpStatus
            }
        }
    }
}

# Anything the app wrote as a single address for one row, whatever a diagnostic build calls the file: any json
# under the app's own folder or the run's output that carries a url pointing at a media object.
$addressFiles = @()
if ($env:LOCALAPPDATA) { $addressFiles += Find-Files @((Join-Path $env:LOCALAPPDATA 'Downseed\*.json')) }
$addressFiles += Find-Files @((Join-Path $OutDir 'app\*.json'), (Join-Path $OutDir '*.json'))
$addresses = @()
foreach ($f in ($addressFiles | Select-Object -Unique)) {
    if ($f.Name -in @('plain-request.json', 'app-404-facts.json')) { continue }
    $doc = $null
    try { $doc = Get-Content -Path $f.FullName -Raw | ConvertFrom-Json } catch { continue }
    if ($null -eq $doc) { continue }
    foreach ($m in [regex]::Matches(($doc | ConvertTo-Json -Depth 6 -Compress), 'https?://[^"'']+?\.(?:mp4|mkv|avi|m3u8)(?:\?[^"'']*)?')) {
        $addresses += $m.Value
    }
}
$addresses = $addresses | Select-Object -Unique
if ($addresses.Count -gt 0) { Write-Host ("404-FACTS address files: " + @($addresses).Count + " literal address(es) written by the app") }

# A row that ended as gone, or any row carrying a literal address, is the one worth comparing.
$bad = $rows | Where-Object { $_.noteCode -match '(?i)gone|404|410|refus' -or $_.status -match '(?i)fail|gone|refus' -or $_.linkGone -eq $true }
$literal = ''
$referer = ''
if ($bad) {
    $withUrl = $bad | Where-Object { $_.url -and $_.url -match '^https?://' } | Select-Object -First 1
    if ($withUrl) { $literal = $withUrl.url; $referer = $withUrl.pageUrl }
}
if (-not $literal -and $addresses.Count -gt 0) { $literal = $addresses[0] }
if (-not $literal -and $urlCandidates.Count -gt 0) {
    # Only a candidate the log tied to a bad line: better than nothing, and labelled as such.
    $literal = $urlCandidates[0]
}

$out = [ordered]@{
    when          = (Get-Date).ToString('o')
    machine       = $env:COMPUTERNAME
    logs          = @($logs | ForEach-Object { $_.FullName })
    logLinesSeen  = $linesSeen
    badLines      = $interesting
    urlCandidates = @($urlCandidates)
    queues        = @($queues | ForEach-Object { $_.FullName })
    rows          = @($rows)
    badRows       = @($bad)
    literalFileUrl = $literal
    referer       = $referer
    hasFailingRow = [bool]$bad
}
# The full address goes to a file this job reads and the artifact never gets; the written copy is redacted.
if ($literal) {
    $fullPath = if ($env:RUNNER_TEMP) { Join-Path $env:RUNNER_TEMP 'app-404-address.txt' } else { Join-Path $OutDir '.app-404-address.txt' }
    # Both the address and the page it came from, since the redacted copy in the artifact cannot be asked with.
    Set-Content -Path $fullPath -Value (@{ url = $literal; referer = $referer } | ConvertTo-Json -Compress) -Encoding utf8
    Set-Content -Path (Join-Path $OutDir 'app-404-address-path.txt') -Value $fullPath -Encoding utf8
    Write-Host ("404-FACTS full address kept out of the artifact, at " + $fullPath)
}
$out.literalFileUrl = (Protect-Url $literal)
$out.referer = (Protect-Url $referer)
$out.urlCandidates = @($urlCandidates | ForEach-Object { Protect-Url $_ })
function Redact-Row($r) {
    return [pscustomobject]@{
        bucket     = $r.bucket
        id         = $r.id
        name       = $r.name
        title      = $r.title
        quality    = $r.quality
        status     = $r.status
        noteCode   = $r.noteCode
        noteWhy    = (Protect-Url $r.noteWhy)
        pageUrl    = (Protect-Url $r.pageUrl)
        url        = (Protect-Url $r.url)
        referer    = (Protect-Url $r.referer)
        bytes      = $r.bytes
        total      = $r.total
        linkGone   = $r.linkGone
        httpStatus = $r.httpStatus
    }
}
$out.rows = @($rows | ForEach-Object { Redact-Row $_ })
$out.badRows = @($bad | ForEach-Object { Redact-Row $_ })
$path = Join-Path $OutDir 'app-404-facts.json'
$out | ConvertTo-Json -Depth 8 | Set-Content -Path $path -Encoding utf8

Write-Host ("404-FACTS rows: " + @($rows).Count + ", bad: " + @($bad).Count)
foreach ($r in @($bad)) {
    Write-Host ("404-FACTS bad row: name='" + $r.name + "' quality='" + $r.quality + "' status='" + $r.status + "' noteCode='" + $r.noteCode + "' url='" + $r.url + "' pageUrl='" + $r.pageUrl + "'")
}
if ($literal) { Write-Host ("404-FACTS literal address: " + (Protect-Url $literal)) }
else { Write-Host '404-FACTS no literal address in anything the app wrote: a page row keeps no file address, so there is nothing to compare yet' }
Write-Host ("404-FACTS written: " + $path)
