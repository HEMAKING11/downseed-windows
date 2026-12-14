# One address, asked two ways, from the same machine.
#
# The question this answers: when the app reports 404 for a file address, is that the site's answer or the app's?
# So the address is asked again from the same runner with a plain request, twice: once the way the app asks
# (its own user agent, its Accept and Accept-Language, the episode page as Referer, and the cookies that page
# handed out) and once cold, with nothing but the address. A redirect is not followed automatically: each hop is
# recorded, because a 404 behind a redirect is a different fact from a 404 at the address itself.
#
# Nothing here is asserted. It records what came back: status, headers, byte length, the first 200 characters.
param(
    [Parameter(Mandatory = $true)][string]$Url,
    [string]$Referer = '',
    [string]$OutDir = 'scenario-out',
    [string]$Label = 'failing-row',
    [string]$Cookies = '',          # "name=value; name2=value2" from a hop the app made, when one is known
    [int]$BodyChars = 200,
    [int]$MaxHops = 4
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

# Exactly what src/Downseed.Site/SiteHttp.cs puts on the wire.
$Ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36'
$Accept = 'text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8'
$AcceptLanguage = 'ar,en;q=0.8'

function Headers-Browser {
    return @{
        'User-Agent'      = $Ua
        'Accept'          = $Accept
        'Accept-Language' = $AcceptLanguage
        'Accept-Encoding' = 'gzip, deflate, br'
    }
}

function Headers-Plain {
    # No user agent at all, which is what curl and Invoke-WebRequest send by default. The contrast is the point:
    # if the app's answer and this one differ, the difference is in what was asked, not in the site.
    return @{}
}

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

function Flatten($v) {
    if ($null -eq $v) { return '' }
    if ($v -is [string]) { return $v }
    try { return (@($v) -join ', ') } catch { return [string]$v }
}

function Headers-Of($r) {
    $h = @{}
    try {
        foreach ($k in $r.Headers.Keys) { $h[[string]$k] = (Flatten $r.Headers[$k]) }
    } catch { }
    return $h
}

function First-Chars($content, $n) {
    if ($null -eq $content) { return '' }
    $s = ''
    if ($content -is [byte[]]) {
        $take = [Math]::Min($content.Length, 4096)
        $s = [System.Text.Encoding]::UTF8.GetString($content, 0, $take)
    } else {
        $s = [string]$content
    }
    $s = ($s -replace '\s+', ' ').Trim()
    if ($s.Length -gt $n) { $s = $s.Substring(0, $n) }
    return $s
}

function Ask-Hops([string]$Start, [hashtable]$Headers, $Session, [string]$Ref) {
    $hops = @()
    $current = $Start
    for ($i = 0; $i -lt $MaxHops; $i++) {
        $hopHeaders = @{}
        foreach ($k in $Headers.Keys) { $hopHeaders[$k] = $Headers[$k] }
        if ($Ref -and $i -eq 0) { $hopHeaders['Referer'] = $Ref }
        $call = @{
            Uri                = $current
            Method             = 'Get'
            Headers            = $hopHeaders
            MaximumRedirection = 0
            SkipHttpErrorCheck = $true
            TimeoutSec         = 25
        }
        if ($null -ne $Session) { $call['WebSession'] = $Session }
        $hop = [ordered]@{ url = $current; status = 0; location = ''; bytes = 0; bodyFirst200 = ''; headers = @{}; sentHeaders = @{}; error = '' }
        try {
            $r = Invoke-WebRequest @call
            $hop.status = [int]$r.StatusCode
            $hh = Headers-Of $r
            $hop.headers = $hh
            if ($hh.ContainsKey('Location')) { $hop.location = $hh['Location'] }
            elseif ($hh.ContainsKey('location')) { $hop.location = $hh['location'] }
            try { $hop.bytes = [int64]$r.RawContentLength } catch { }
            $hop.bodyFirst200 = First-Chars $r.Content $BodyChars
            try {
                # What actually went on the wire, as one block: the comparison is about the request as much as
                # the answer, and a header the handler added on its own (Accept-Encoding, Host) belongs in it.
                $msg = $r.BaseResponse.RequestMessage
                $hop.sentHeaders = @{
                    method     = [string]$msg.Method
                    requestUri = (Protect-Url ([string]$msg.RequestUri))
                    raw        = (($msg.Headers.ToString()) -replace '\r?\n', ' | ').Trim()
                }
            } catch { }
        } catch {
            $hop.error = $_.Exception.Message
        }
        $hops += [pscustomobject]$hop
        if ($hop.error -ne '') { break }
        if ($hop.status -in 301, 302, 303, 307, 308 -and $hop.location) {
            $next = $hop.location
            if ($next -notmatch '^https?://') {
                try { $next = ([Uri]::new([Uri]$current, $next)).AbsoluteUri } catch { break }
            }
            $current = $next
            $Ref = $current
            continue
        }
        break
    }
    return $hops
}

function Ask-Curl([string]$u, [string]$ref) {
    # The third voice: curl as it comes, no user agent, no Accept, no cookies, one hop. If the app, PowerShell
    # and curl all get the same status, the answer is the server's. If curl differs, the request is the story.
    $cmd = Get-Command curl.exe -ErrorAction SilentlyContinue
    if (-not $cmd) { $cmd = Get-Command curl -ErrorAction SilentlyContinue }
    if (-not $cmd) { return $null }
    $tag = [guid]::NewGuid().ToString('N')
    $hf = Join-Path ([System.IO.Path]::GetTempPath()) ('curl-h-' + $tag + '.txt')
    $bf = Join-Path ([System.IO.Path]::GetTempPath()) ('curl-b-' + $tag + '.bin')
    $cargs = @('-sS', '-o', $bf, '-D', $hf, '-w', '%{http_code} %{size_download}', '--max-redirs', '0', '-A', '')
    if ($ref) { $cargs += @('-e', $ref) }
    $cargs += $u
    $hop = [ordered]@{ url = $u; status = 0; location = ''; bytes = 0; bodyFirst200 = ''; headers = @{}; sentHeaders = @{}; error = '' }
    try {
        $raw = (& $cmd.Source @cargs 2>&1 | Out-String).Trim()
        $exit = $LASTEXITCODE
        $parts = ($raw -split '\s+')
        if ($parts.Count -ge 2 -and $parts[0] -match '^[0-9]{3}$') {
            $hop.status = [int]$parts[0]
            $hop.bytes = [int64]$parts[1]
        } else {
            # A status of 0 with no bytes is not an answer: it is curl failing, and its own words are the record.
            $hop.error = 'curl exited ' + $exit + ' and said: ' + $raw
        }
        if (Test-Path $hf) {
            $h = @{}
            $first = $true
            foreach ($line in (Get-Content $hf)) {
                if ($first) { $first = $false; continue }
                if ($line -match '^\s*$') { continue }
                $i = $line.IndexOf(':')
                if ($i -gt 0) { $h[$line.Substring(0, $i).Trim()] = $line.Substring($i + 1).Trim() }
            }
            $hop.headers = $h
            if ($h.ContainsKey('Location')) { $hop.location = $h['Location'] }
        }
        if (Test-Path $bf) {
            $len = (Get-Item $bf).Length
            $bytesRead = [System.IO.File]::ReadAllBytes($bf)
            $take = [Math]::Min($bytesRead.Length, 4096)
            $txt = ($([System.Text.Encoding]::UTF8.GetString($bytesRead, 0, $take)) -replace '\s+', ' ').Trim()
            if ($txt.Length -gt $BodyChars) { $txt = $txt.Substring(0, $BodyChars) }
            $hop.bodyFirst200 = $txt
        }
        $hop.sentHeaders = @{ method = 'GET (curl)'; requestUri = (Protect-Url $u); raw = 'curl with no user agent and no Accept headers' }
    } catch {
        $hop.error = $_.Exception.Message
    } finally {
        try { Remove-Item $hf, $bf -Force -ErrorAction SilentlyContinue } catch { }
    }
    return @([pscustomobject]$hop)
}

function Save-Pass([string]$name, [string]$why, $hops, [string]$note) {
    $last = $null
    if ($hops.Count -gt 0) { $last = $hops[$hops.Count - 1] }
    $failed = ''
    foreach ($h in $hops) { if ($h.error) { $failed = $h.error; break } }
    return [pscustomobject]@{
        failed      = $failed
        pass        = $name
        what        = $why
        startUrl    = $Url
        referer     = $Referer
        finalStatus = if ($null -ne $last) { $last.status } else { 0 }
        finalUrl    = if ($null -ne $last) { $last.url } else { $Url }
        finalBytes  = if ($null -ne $last) { $last.bytes } else { 0 }
        bodyFirst200 = if ($null -ne $last) { $last.bodyFirst200 } else { '' }
        note        = $note
        hops        = $hops
    }
}

$passes = @()

# 1. The way the app asks: warm the jar on the episode page first, then ask the address with the page as Referer.
$sApp = New-Object Microsoft.PowerShell.Commands.WebRequestSession
if ($Referer) {
    $warm = Ask-Hops $Referer (Headers-Browser) $sApp ''
    $passes += Save-Pass 'warm-up: the episode page' 'the hop the app makes before it asks for the file' $warm ''
}
if ($Cookies) {
    foreach ($pair in ($Cookies -split ';')) {
        $kv = $pair.Trim()
        if ($kv -notmatch '=') { continue }
        $n = $kv.Substring(0, $kv.IndexOf('='))
        $v = $kv.Substring($kv.IndexOf('=') + 1)
        try { $sApp.Cookies.Add((New-Object System.Net.Cookie($n, $v, '/', ([Uri]$Url).Host))) } catch { }
    }
}
$appHops = Ask-Hops $Url (Headers-Browser) $sApp $Referer
$passes += Save-Pass 'the app, asked again' 'the app''s own user agent, Accept, Accept-Language, Referer and cookie jar' $appHops ''

# 2. Cold: the address alone, no user agent, no referer, no cookies.
$sCold = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$coldHops = Ask-Hops $Url (Headers-Plain) $sCold ''
$passes += Save-Pass 'plain, cold' 'no user agent, no referer, no cookies' $coldHops ''

# 3. curl as it comes, which is what "a normal program" means to most people.
$curlHops = Ask-Curl $Url ''
if ($null -ne $curlHops) { $passes += Save-Pass 'plain, curl' 'curl as it comes: no user agent, no Accept, no cookies, one hop' $curlHops '' }

# 4. A sibling at random under the same folder: does this host 404 arbitrary paths, or just this object?
$sib = ''
try {
    $u = [Uri]$Url
    $dir = $u.AbsoluteUri.Substring(0, $u.AbsoluteUri.LastIndexOf('/') + 1)
    $sib = $dir + 'downseed-probe-' + [guid]::NewGuid().ToString('N').Substring(0, 10)
} catch { }
if ($sib) {
    $sibHops = Ask-Hops $sib (Headers-Browser) (New-Object Microsoft.PowerShell.Commands.WebRequestSession) $Referer
    $passes += Save-Pass 'a sibling that cannot exist' 'the same folder, a name that was never there: whether the host 404s arbitrary paths' $sibHops $sib
}

# The artifact copy: every address redacted, every status and header kept.
$safePasses = @()
foreach ($p in $passes) {
    $safeHops = @()
    foreach ($h in $p.hops) {
        $safeHops += [pscustomobject]@{
            url          = (Protect-Url $h.url)
            status       = $h.status
            location     = (Protect-Url $h.location)
            bytes        = $h.bytes
            bodyFirst200 = $h.bodyFirst200
            headers      = $h.headers
            sentHeaders  = $h.sentHeaders
            error        = $h.error
        }
    }
    $safePasses += [pscustomobject]@{
        failed = $p.failed; pass = $p.pass; what = $p.what; startUrl = (Protect-Url $p.startUrl); referer = (Protect-Url $p.referer)
        finalStatus = $p.finalStatus; finalUrl = (Protect-Url $p.finalUrl); finalBytes = $p.finalBytes
        bodyFirst200 = $p.bodyFirst200; note = (Protect-Url $p.note); hops = $safeHops
    }
}

$out = [ordered]@{
    label   = $Label
    url     = (Protect-Url $Url)
    referer = (Protect-Url $Referer)
    when    = (Get-Date).ToString('o')
    machine = $env:COMPUTERNAME
    passes  = $safePasses
}
$path = Join-Path $OutDir 'plain-request.json'
$out | ConvertTo-Json -Depth 8 | Set-Content -Path $path -Encoding utf8

# One line per pass, so the log says the answer without opening the json.
foreach ($p in $passes) {
    if ($p.failed) {
        # A client that never got an answer has no status. Printing 0 beside a real 200 is how a failure gets
        # read as an answer, so this line says it did not answer and stops there.
        Write-Host ("PLAIN-REQUEST [{0}] {1} -> DID NOT ANSWER: {2}" -f $p.pass, $p.what, $p.failed)
        continue
    }
    Write-Host ("PLAIN-REQUEST [{0}] {1} -> status {2}, {3} bytes, url {4}" -f $p.pass, $p.what, $p.finalStatus, $p.finalBytes, $p.finalUrl)
    if ($p.bodyFirst200) { Write-Host ("    body: " + $p.bodyFirst200) }
}
$appPass = $passes | Where-Object { $_.pass -eq 'the app, asked again' } | Select-Object -First 1
foreach ($other in ($passes | Where-Object { $_.pass -in @('plain, cold', 'plain, curl') })) {
    if ($null -eq $appPass) { break }
    if ($other.failed) {
        Write-Host ("PLAIN-REQUEST compare: {0} did not answer ({1}), so it is not part of the comparison" -f $other.pass, $other.failed)
        continue
    }
    $same = ($appPass.finalStatus -eq $other.finalStatus)
    Write-Host ("PLAIN-REQUEST compare: app-style {0} vs {1} {2} -> {3}" -f $appPass.finalStatus, $other.pass, $other.finalStatus, $(if ($same) { 'the same answer, so the status is the server speaking to both' } else { 'different answers, so what was asked changed the answer' }))
}
Write-Host ("PLAIN-REQUEST written: " + $path)
