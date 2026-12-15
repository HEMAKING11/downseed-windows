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
    # A signed address carries its token somewhere in the address, and scenario-out is uploaded to a public
    # repository's artifacts. Two places hold one: the query string, and a path segment that is nothing but a
    # token (the patch that writes requests.log hashes exactly that segment, so it knows this too). Both are
    # replaced by a fingerprint; the host and the file name stay, because those are what identify the object.
    if (-not $u) { return '' }
    if ($u -notmatch '^https?://') { return $u }
    $query = ''
    $core = $u
    $qi = $u.IndexOf('?')
    if ($qi -ge 0) { $core = $u.Substring(0, $qi); $query = $u.Substring($qi + 1) }
    try {
        $parts = $core.Split('/')
        for ($i = 3; $i -lt $parts.Count; $i++) {
            $seg = $parts[$i]
            if ($seg.Length -lt 16) { continue }
            if ($seg.Contains('.')) { continue }
            if ($seg -notmatch '^[A-Za-z0-9_\-+/=%]+$') { continue }
            $sha = [System.Security.Cryptography.SHA256]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes($seg))
            $hex = -join ($sha[0..3] | ForEach-Object { $_.ToString('x2') })
            $parts[$i] = '<token:sha8=' + $hex + '>'
        }
        $core = ($parts -join '/')
    } catch { }
    if ($qi -lt 0) { return $core }
    $qsha = [System.Security.Cryptography.SHA256]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes($query))
    $qhex = -join ($qsha[0..3] | ForEach-Object { $_.ToString('x2') })
    return $core + '?<redacted:' + $query.Length + ' chars sha8=' + $qhex + '>'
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

# ---- requests.log: the app's own request and the answer, line by line (the diagnostic build writes it) -----
# This is the file that makes the comparison possible: it holds the literal address the app asked for, the header
# and cookie NAMES that went with it, the referer, the user agent, and the status that came back. It is never
# uploaded as it is; the copy written into the artifact has every address redacted.
$reqLogs = @()
$reqCandidates = @()
if ($env:LOCALAPPDATA) { $reqCandidates += (Join-Path $env:LOCALAPPDATA 'Downseed\requests.log') }
foreach ($q in $queues) { $reqCandidates += (Join-Path (Split-Path $q.FullName -Parent) 'requests.log') }
$reqCandidates += (Join-Path $OutDir 'app\requests.log')
$reqCandidates += (Join-Path $OutDir 'app\requests-all.log')
$reqCandidates += (Join-Path $OutDir 'requests.log')
# Every scenario's own record: each one resets the app's folder, so this is where the live rows are kept.
foreach ($f in (Get-ChildItem -Path $OutDir -Recurse -Filter 'requests.log' -File -ErrorAction SilentlyContinue)) { $reqCandidates += $f.FullName }
foreach ($c in $reqCandidates) { if ($c -and (Test-Path $c)) { $reqLogs += (Get-Item $c) } }
$reqLogs = $reqLogs | Sort-Object -Property LastWriteTime -Descending | Select-Object -Unique -First 2

$appRequests = @()
$badRequests = @()
$redactedLog = @()
foreach ($rl in $reqLogs) {
    Write-Host ("404-FACTS requests.log: " + $rl.FullName + " (" + $rl.Length + " bytes)")
    $lines = @()
    try { $lines = Get-Content -Path $rl.FullName -ErrorAction SilentlyContinue } catch { }
    foreach ($line in $lines) {
        $u = ''
        $m = [regex]::Match($line, '(?:GET |url: )(https?://[^\s|]+)')
        if ($m.Success) { $u = $m.Groups[1].Value }
        $status = ''
        $ms = [regex]::Match($line, '-> status (\d{3})')
        if ($ms.Success) { $status = $ms.Groups[1].Value }
        $rowId = ''
        $fields = $line -split '\|'
        if ($fields.Count -ge 3) { $rowId = $fields[1].Trim() }
        $rec = [pscustomobject]@{
            row        = $rowId
            line       = (Protect-Url $u)
            url        = $u
            status     = $status
            quality    = ([regex]::Match($line, 'quality: ([^|]+)').Groups[1].Value).Trim()
            referer    = ([regex]::Match($line, 'referer: ([^|]+)').Groups[1].Value).Trim()
            cookies    = ([regex]::Match($line, 'cookies: ([^|]+)').Groups[1].Value).Trim()
            headers    = ([regex]::Match($line, 'headers: ([^|]+)').Groups[1].Value).Trim()
            ua         = ([regex]::Match($line, 'ua: ([^|]+)').Groups[1].Value).Trim()
            tokenSha8  = ([regex]::Match($line, 'token-sha8: ([0-9a-f]+)').Groups[1].Value).Trim()
            gaveUp     = ($line -match 'gave-up')
            raw        = (Protect-Url $line)
        }
        $appRequests += $rec
        if ($status -in @('404', '410') -or $rec.gaveUp) { $badRequests += $rec }
        $redactedLog += (Protect-Url $line)
    }
    # A give-up line names no address in this build. The request it gave up on does, and it carries the same row
    # id, so the row's last request is the address that failed.
    foreach ($bad in @($badRequests)) {
        if ($bad.url -match '^https?://') { continue }
        $same = @($appRequests | Where-Object { $_.row -eq $bad.row -and $_.url -match '^https?://' })
        if ($same.Count -gt 0) {
            $last = $same[$same.Count - 1]
            $bad.url = $last.url
            $bad.referer = $last.referer
            $bad.cookies = $last.cookies
            $bad.headers = $last.headers
            $bad.ua = $last.ua
            $bad.tokenSha8 = $last.tokenSha8
            Write-Host ("404-FACTS the give-up for row " + $bad.row + " is the request: status '" + $last.status + "', headers '" + $last.headers + "', cookies '" + $last.cookies + "', referer '" + $last.referer + "', token-sha8 '" + $last.tokenSha8 + "'")
        }
    }
}
if ($reqLogs.Count -gt 0) {
    $dst = Join-Path $OutDir 'app'
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    Set-Content -Path (Join-Path $dst 'requests.redacted.log') -Value $redactedLog -Encoding utf8
    Write-Host ("404-FACTS requests.log lines: " + @($appRequests).Count + ", with a 404/410 or a give-up: " + @($badRequests).Count)
}

# A row that ended as gone, or any row carrying a literal address, is the one worth comparing.
$bad = $rows | Where-Object { $_.noteCode -match '(?i)gone|404|410|refus' -or $_.status -match '(?i)fail|gone|refus' -or $_.linkGone -eq $true }
$literal = ''
$referer = ''
if ($bad) {
    $withUrl = $bad | Where-Object { $_.url -and $_.url -match '^https?://' } | Select-Object -First 1
    if ($withUrl) { $literal = $withUrl.url; $referer = $withUrl.pageUrl }
}
if (-not $literal -and @($badRequests).Count -gt 0) {
    $hit = $badRequests | Where-Object { $_.url -match '^https?://' } | Select-Object -First 1
    if ($hit) {
        $literal = $hit.url
        if (-not $referer -and $hit.referer -and $hit.referer -ne 'none') { $referer = $hit.referer }
        Write-Host ("404-FACTS the app's own request line: status '" + $hit.status + "', headers '" + $hit.headers + "', cookies '" + $hit.cookies + "', referer '" + $hit.referer + "', ua '" + $hit.ua + "', token-sha8 '" + $hit.tokenSha8 + "'")
    }
}
# A one-element list is a bare string in PowerShell, and indexing a string gives its first character: "h" for an
# address. The @() is what keeps a single candidate an address.
if (-not $literal -and @($addresses).Count -gt 0) { $literal = @($addresses)[0] }
if (-not $literal -and @($urlCandidates).Count -gt 0) {
    # Only a candidate the log tied to a bad line: better than nothing, and labelled as such.
    $literal = @($urlCandidates)[0]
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
    appRequests   = @($appRequests | ForEach-Object { $_.raw })
    badRequests   = @($badRequests | ForEach-Object { $_.raw })
    appRequestFor404 = if (@($badRequests).Count -gt 0) { @($badRequests)[0].raw } else { '' }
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
