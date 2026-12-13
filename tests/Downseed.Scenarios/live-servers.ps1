# The three server tiles on a real episode, fetched the way the app fetches them: the same user agent the site
# client uses, and redirects followed by hand because the app's SiteHttp does not follow them itself.
#
# Nothing here asserts. Hema asked for raw values: what each tile's address answers, how long it takes, whether
# the body is a page that wants a person (captcha, countdown, "wait N seconds"), whether any media address is
# reachable from it, and whether a second request changes anything.

param(
    [string]$OutDir = 'scenario-out',
    [string]$EpisodeUrl = '',
    [int]$MaxHops = 5
)

$ErrorActionPreference = 'Continue'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# The app's own user agent, from SiteClient/SeriesClient/SearchClient (DefaultUserAgent).
$UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36'

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.AllowAutoRedirect = $false
$handler.AutomaticDecompression = [System.Net.DecompressionMethods]::All
$http = New-Object System.Net.Http.HttpClient($handler)
[void]$http.DefaultRequestHeaders.TryAddWithoutValidation('User-Agent', $UA)
$http.Timeout = [TimeSpan]::FromSeconds(60)

function Get-Title([string]$html) {
    $m = [regex]::Match($html, '<title[^>]*>(.*?)</title>', [System.Text.RegularExpressions.RegexOptions]::Singleline)
    if (-not $m.Success) { return '' }
    return ([regex]::Replace($m.Groups[1].Value, '\s+', ' ')).Trim()
}

function Test-Text([string]$html, [string]$pattern) {
    return ([regex]::IsMatch($html, $pattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase))
}

function Get-Fetch([string]$url, [hashtable]$extra = @{}) {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, $url)
    foreach ($k in $extra.Keys) { [void]$req.Headers.TryAddWithoutValidation($k, $extra[$k]) }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $resp = $null
    $body = ''
    $err = ''
    $readNote = ''
    try {
        $resp = $http.SendAsync($req, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $type = ''
        if ($null -ne $resp.Content.Headers.ContentType) { $type = $resp.Content.Headers.ContentType.ToString() }
        if ($type -match 'text|json|xml|javascript|html') {
            $stream = $resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            $reader = New-Object System.IO.StreamReader($stream)
            $buffer = New-Object char[] 200000
            $taken = $reader.ReadBlock($buffer, 0, $buffer.Length)
            $body = -join $buffer[0..([Math]::Max(0, $taken - 1))]
            $reader.Dispose()
            if ($resp.Content.Headers.ContentLength -gt $body.Length) { $readNote = 'read the first ' + $body.Length + ' chars of ' + $resp.Content.Headers.ContentLength }
        } else {
            $readNote = 'binary body not read'
        }
    } catch {
        $err = [string]$_.Exception.Message
    }
    $sw.Stop()
    $r = [ordered]@{
        url         = $url
        status      = -1
        location    = ''
        contentType = ''
        declared    = -1
        chars       = 0
        seconds     = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        error       = $err
        title       = ''
        captcha     = $false
        wait        = $false
        challenge   = $false
        media       = @()
        note        = $readNote
        html        = ''
    }
    if ($null -ne $resp) {
        $r.status = [int]$resp.StatusCode
        if ($null -ne $resp.Headers.Location) { $r.location = $resp.Headers.Location.ToString() }
        if ($null -ne $resp.Content.Headers.ContentType) { $r.contentType = $resp.Content.Headers.ContentType.ToString() }
        if ($null -ne $resp.Content.Headers.ContentLength) { $r.declared = [long]$resp.Content.Headers.ContentLength }
        $r.chars = $body.Length
        $r.title = Get-Title $body
        $r.captcha = Test-Text $body 'captcha|recaptcha|hcaptcha|turnstile|not a robot|لست روبوت|تحقق|التحقق'
        $r.wait = Test-Text $body 'countdown|wait\s+\d|waiting|seconds|انتظر|الانتظار|ثانية|ثواني|الثواني'
        $r.challenge = Test-Text $body 'just a moment|cf-mitigated|checking your browser|challenge'
        $found = @()
        foreach ($m in [regex]::Matches($body, '(?:href|src)\s*=\s*"([^"]+)"')) {
            $u = $m.Groups[1].Value
            if ($u -match '\.(mp4|mkv|avi|zip)(\?|$)|/d/|download') { $found += $u }
        }
        $r.media = @($found | Select-Object -Unique | Select-Object -First 5)
        $r.html = $body
    }
    return [pscustomobject]$r
}

function Follow-Chain([string]$url, [hashtable]$extra = @{}, [int]$maxHops = 5) {
    # Redirects followed by hand, one hop at a time, the way the site client does it. Every hop is kept.
    $hops = New-Object System.Collections.ArrayList
    $current = $url
    for ($i = 0; $i -lt $maxHops; $i++) {
        $r = Get-Fetch $current $extra
        [void]$hops.Add($r)
        if ($r.status -ge 300 -and $r.status -lt 400 -and $r.location) {
            $next = $r.location
            if ($next -notmatch '^https?://') {
                try { $next = ([uri]::new([uri]$current, $next)).AbsoluteUri } catch { break }
            }
            $current = $next
            continue
        }
        break
    }
    return , $hops
}

function Get-HostOf([string]$u) {
    try { return ([uri]$u).Host } catch { return '?' }
}

function Decode-Tile([string]$href) {
    # A tile is usually the site's own redirector: /l/<base64 of the real address>.
    $m = [regex]::Match($href, '/l/([A-Za-z0-9+/=]+)')
    if ($m.Success) {
        try { return [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($m.Groups[1].Value)) } catch { }
    }
    return $href
}

function Find-EpisodeUrl {
    $ua = $UA
    foreach ($page in @('https://myseed.tv/recently/', 'https://myseed.tv/main/')) {
        try {
            $r = Invoke-WebRequest -Uri $page -UseBasicParsing -TimeoutSec 40 -UserAgent $ua
            $links = [regex]::Matches($r.Content, 'href="(https://myseed\.tv/[^"]*%d8%a7%d9%84%d8%ad%d9%84%d9%82%d8%a9[^"]*)"')
            foreach ($m in $links) {
                $u = $m.Groups[1].Value
                if ($u -notmatch '/watch/|/download/') { return $u }
            }
        } catch { }
    }
    return ''
}

$report = [ordered]@{
    startedAt = (Get-Date).ToString('o')
    machine   = $env:COMPUTERNAME
    userAgent = $UA
    episode   = ''
    quality   = ''
    blockSize = ''
    tiles     = @()
}

if ($EpisodeUrl -eq '') { $EpisodeUrl = Find-EpisodeUrl }
Write-Host ('=== live-servers: episode ' + $EpisodeUrl)
$report.episode = $EpisodeUrl

if ($EpisodeUrl -eq '') {
    Write-Host 'live-servers: no episode link was found on the site pages, so nothing was measured'
    $report | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'live-servers.json') -Encoding UTF8
    exit 0
}

$downloadUrl = $EpisodeUrl.TrimEnd('/') + '/download/'
$page = Get-Fetch $downloadUrl @{ 'Referer' = 'https://myseed.tv/' }
Write-Host ('live-servers: download page ' + $downloadUrl + ' -> ' + $page.status + ' ' + $page.contentType + ', ' + $page.chars + ' chars, ' + $page.seconds + ' s')

# The quality blocks and their tiles, in page order, so the first tile is the site's own and the rest are the
# external hosts - whatever they are on this page.
$tiles = New-Object System.Collections.ArrayList
$quality = ''
$blockSize = ''
foreach ($m in [regex]::Matches($page.html, 'as-download-quality-head')) {
    $start = $m.Index
    $len = [Math]::Min(4000, $page.html.Length - $start)
    $seg = $page.html.Substring($start, $len)
    if ($quality -eq '') {
        $q = [regex]::Match(([regex]::Replace($seg, '<[^>]+>', ' ')), '(\d{3,4})\s*p')
        $z = [regex]::Match(([regex]::Replace($seg, '<[^>]+>', ' ')), '([\d.,]+)\s*(MB|GB|ميجا|جيجا)')
        if ($q.Success) { $quality = $q.Groups[1].Value + 'p' }
        if ($z.Success) { $blockSize = $z.Groups[1].Value + ' ' + $z.Groups[2].Value }
        foreach ($a in [regex]::Matches($seg, '<a[^>]+href="([^"]+)"[^>]*>(.*?)</a>', 'Singleline')) {
            $href = $a.Groups[1].Value
            if ($href -notmatch '/l/|^https?://') { continue }
            $label = ([regex]::Replace($a.Groups[2].Value, '<[^>]+>', ' ')) -replace '\s+', ' '
            [void]$tiles.Add([pscustomobject]@{ label = $label.Trim(); href = $href; target = (Decode-Tile $href) })
        }
        break
    }
}
$report.quality = $quality
$report.blockSize = $blockSize
Write-Host ('live-servers: quality ' + $quality + ' claims ' + $blockSize + '; tiles found: ' + $tiles.Count)

$i = 0
foreach ($tile in $tiles) {
    $i++
    $target = $tile.target
    Write-Host ''
    Write-Host ('--- tile ' + $i + ': ' + $tile.label + ' -> ' + (Get-HostOf $target))
    $hops = Follow-Chain $target @{ 'Referer' = 'https://myseed.tv/' } $MaxHops
    $last = $hops[$hops.Count - 1]
    foreach ($h in $hops) {
        Write-Host ('    hop ' + (Get-HostOf $h.url) + ' -> ' + $h.status + ', type ' + $h.contentType + ', declared ' + $h.declared + ', ' + $h.chars + ' chars, ' + $h.seconds + ' s' + $(if ($h.note) { ', ' + $h.note } else { '' }) + $(if ($h.location) { ', location ' + (Get-HostOf $h.location) } else { '' }) + $(if ($h.error) { ', error ' + $h.error } else { '' }))
        if ($h.title) { Write-Host ('      title: ' + $h.title) }
        Write-Host ('      captcha=' + $h.captcha + ' wait=' + $h.wait + ' challenge=' + $h.challenge)
    }
    $mediaProbe = 'no media address was found in the body'
    if ($last.media.Count -gt 0) {
        $first = [string]$last.media[0]
        if ($first -notmatch '^https?://') {
            try { $first = ([uri]::new([uri]$last.url, $first)).AbsoluteUri } catch { }
        }
        $head = Get-Fetch $first @{ 'Referer' = $last.url }
        $mediaProbe = 'first media address ' + (Get-HostOf $first) + ' -> ' + $head.status + ', type ' + $head.contentType + ', declared ' + $head.declared + ', ' + $head.seconds + ' s, title "' + $head.title + '"'
        Write-Host ('    media: ' + $mediaProbe)
        Write-Host ('      media candidates in the body: ' + (($last.media | ForEach-Object { Get-HostOf $_ }) -join ', '))
    } else {
        Write-Host ('    media: ' + $mediaProbe)
    }
    $again = Get-Fetch $target @{ 'Referer' = 'https://myseed.tv/' }
    Write-Host ('    second request to the same tile: ' + $again.status + ', ' + $again.chars + ' chars, ' + $again.seconds + ' s, title "' + $again.title + '", same title=' + ($again.title -eq $last.title) + ', same status=' + ($again.status -eq $last.status))
    [void]$report.tiles.Add([ordered]@{
            label       = $tile.label
            host        = (Get-HostOf $target)
            finalStatus = $last.status
            finalHost   = (Get-HostOf $last.url)
            contentType = $last.contentType
            declared    = $last.declared
            chars       = $last.chars
            seconds     = $last.seconds
            title       = $last.title
            captcha     = $last.captcha
            wait        = $last.wait
            challenge   = $last.challenge
            hops        = $hops.Count
            mediaCount  = $last.media.Count
            mediaProbe  = $mediaProbe
            secondStatus = $again.status
            secondChars = $again.chars
            secondSeconds = $again.seconds
            secondSameTitle = ($again.title -eq $last.title)
        })
}

$report | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'live-servers.json') -Encoding UTF8
Write-Host ''
Write-Host 'live-servers: done'
exit 0
