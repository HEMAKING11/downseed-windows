# The server tiles on real episodes, fetched the way the app fetches them: the same user agent the site client
# uses, and redirects followed by hand because the app's SiteHttp does not follow them itself.
#
# Nothing here asserts. Hema asked for raw values: what each tile's address answers, how long it takes, whether
# the body is a page that wants a person (captcha, countdown, "wait N seconds"), whether any media address is
# reachable from it, and whether a second request changes anything.

param(
    [string]$OutDir = 'scenario-out',
    [string]$EpisodeUrl = '',
    [int]$Episodes = 3,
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

$RX = [System.Text.RegularExpressions.RegexOptions]

function Get-Title([string]$html) {
    $m = [regex]::Match($html, '<title[^>]*>(.*?)</title>', $RX::Singleline)
    if (-not $m.Success) { return '' }
    return ([regex]::Replace($m.Groups[1].Value, '\s+', ' ')).Trim()
}

function Get-Hits([string]$html, [string]$pattern) {
    # The terms that matched, not a yes/no: "captcha=True" from a loose pattern says nothing a reader can check.
    $hits = @()
    foreach ($m in [regex]::Matches($html, $pattern, $RX::IgnoreCase)) {
        $v = $m.Value.Trim()
        if ($v.Length -gt 40) { $v = $v.Substring(0, 40) }
        if ($hits -notcontains $v) { $hits += $v }
        if ($hits.Count -ge 6) { break }
    }
    return $hits
}

function Get-VisibleText([string]$html, [int]$max = 220) {
    $t = [regex]::Replace($html, '(?s)<script.*?</script>', ' ')
    $t = [regex]::Replace($t, '(?s)<style.*?</style>', ' ')
    $t = [regex]::Replace($t, '<[^>]+>', ' ')
    $t = [regex]::Replace($t, '\s+', ' ').Trim()
    if ($t.Length -gt $max) { $t = $t.Substring(0, $max) + ' ...' }
    return $t
}

function Save-Body([string]$folder, [string]$url, [byte[]]$bytes) {
    # The body exactly as it arrived, named by the address it came from, so a fixture says where it is from.
    try {
        $h = (Get-HostOf $url)
        $tail = (([uri]$url).AbsolutePath.Trim('/') -replace '[^A-Za-z0-9._-]', '-')
        if ($tail.Length -gt 40) { $tail = $tail.Substring(0, 40) }
        $name = ($h -replace '[^A-Za-z0-9._-]', '-') + '_' + $tail + '_' + $bytes.Length + '.html'
        $path = Join-Path $folder $name
        [System.IO.File]::WriteAllBytes($path, $bytes)
        return $name
    } catch { return '' }
}
function Get-Fetch([string]$url, [hashtable]$extra = @{}, [string]$saveFolder = '') {
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, $url)
    foreach ($k in $extra.Keys) { [void]$req.Headers.TryAddWithoutValidation($k, $extra[$k]) }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $resp = $null
    $body = ''
    $err = ''
    $readNote = ''
    $savedAs = ''
    try {
        $resp = $http.SendAsync($req, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $type = ''
        if ($null -ne $resp.Content.Headers.ContentType) { $type = $resp.Content.Headers.ContentType.ToString() }
        if ($type -match 'text|json|xml|javascript|html') {
            $raw = $resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            if ($raw.Length -gt 4000000) { $raw = $raw[0..3999999] ; $readNote = 'kept the first 4,000,000 bytes' }
            $body = [System.Text.Encoding]::UTF8.GetString($raw)
            if ($saveFolder -ne '') { $savedAs = Save-Body $saveFolder $url $raw }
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
        captcha     = @()
        wait        = @()
        challenge   = @()
        media       = @()
        note        = $readNote
        savedAs     = $savedAs
        text        = ''
        html        = ''
    }
    if ($null -ne $resp) {
        $r.status = [int]$resp.StatusCode
        if ($null -ne $resp.Headers.Location) { $r.location = $resp.Headers.Location.ToString() }
        if ($null -ne $resp.Content.Headers.ContentType) { $r.contentType = $resp.Content.Headers.ContentType.ToString() }
        if ($null -ne $resp.Content.Headers.ContentLength) { $r.declared = [long]$resp.Content.Headers.ContentLength }
        $r.chars = $body.Length
        $r.title = Get-Title $body
        $r.captcha = @(Get-Hits $body 'captcha|recaptcha|hcaptcha|turnstile|not a robot|لست روبوت|أنا لست روبوت|تحقق من أنك|التحقق')
        $r.wait = @(Get-Hits $body 'wait\s*\d+\s*sec|waiting\s*\d|countdown|انتظر\s*\d|ثانية|ثواني|يرجى الانتظار')
        $r.challenge = @(Get-Hits $body 'just a moment|cf-mitigated|checking your browser|cf-challenge|__cf_chl')
        $found = @()
        foreach ($m in [regex]::Matches($body, '(?:href|src|data-[a-z-]+)\s*=\s*"([^"]+)"', $RX::IgnoreCase)) {
            $u = $m.Groups[1].Value
            if ($u -match '\.(mp4|mkv|avi|zip)(\?|$)|/d/|download|get_file|/file/') { $found += $u }
        }
        foreach ($m in [regex]::Matches($body, '"(https?://[^"]+\.(?:mp4|mkv))"', $RX::IgnoreCase)) { $found += $m.Groups[1].Value }
        $r.media = @($found | Select-Object -Unique | Select-Object -First 5)
        $r.text = Get-VisibleText $body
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

function Find-EpisodeUrls([int]$want) {
    $urls = @()
    foreach ($page in @('https://myseed.tv/recently/', 'https://myseed.tv/main/')) {
        try {
            $r = Invoke-WebRequest -Uri $page -UseBasicParsing -TimeoutSec 40 -UserAgent $UA
            foreach ($m in [regex]::Matches($r.Content, 'href="(https://myseed\.tv/[^"]*%d8%a7%d9%84%d8%ad%d9%84%d9%82%d8%a9[^"]*)"')) {
                $u = $m.Groups[1].Value
                if ($u -match '/watch/|/download/') { continue }
                if ($urls -notcontains $u) { $urls += $u }
                if ($urls.Count -ge $want) { return $urls }
            }
        } catch { }
    }
    return $urls
}

function Measure-Episode([string]$episodeUrl) {
    $out = [ordered]@{ episode = $episodeUrl; quality = ''; blockSize = ''; pageStatus = -1; pageChars = 0; tiles = @() }
    $downloadUrl = $episodeUrl.TrimEnd('/') + '/download/'
    $page = Get-Fetch $downloadUrl @{ 'Referer' = 'https://myseed.tv/' }
    $out.pageStatus = $page.status
    $out.pageChars = $page.chars
    Write-Host ('=== download page -> ' + $page.status + ' ' + $page.contentType + ', ' + $page.chars + ' chars, ' + $page.seconds + ' s')

    $tiles = New-Object System.Collections.ArrayList
    $quality = ''
    $blockSize = ''
    foreach ($m in [regex]::Matches($page.html, 'as-download-quality-head')) {
        $seg = $page.html.Substring($m.Index, [Math]::Min(4000, $page.html.Length - $m.Index))
        $plain = [regex]::Replace($seg, '<[^>]+>', ' ')
        $q = [regex]::Match($plain, '(\d{3,4})\s*p')
        $z = [regex]::Match($plain, '([\d.,]+)\s*(MB|GB|ميجا|جيجا)')
        if ($q.Success) { $quality = $q.Groups[1].Value + 'p' }
        if ($z.Success) { $blockSize = $z.Groups[1].Value + ' ' + $z.Groups[2].Value }
        foreach ($a in [regex]::Matches($seg, '<a[^>]+href="([^"]+)"[^>]*>(.*?)</a>', $RX::Singleline)) {
            $href = $a.Groups[1].Value
            if ($href -notmatch '/l/|^https?://') { continue }
            $label = ([regex]::Replace($a.Groups[2].Value, '<[^>]+>', ' ')) -replace '\s+', ' '
            [void]$tiles.Add([pscustomobject]@{ label = $label.Trim(); href = $href; target = (Decode-Tile $href) })
        }
        break
    }
    $out.quality = $quality
    $out.blockSize = $blockSize
    Write-Host ('=== quality ' + $quality + ' claims ' + $blockSize + '; tiles found: ' + $tiles.Count)

    $i = 0
    foreach ($tile in $tiles) {
        $i++
        $target = $tile.target
        Write-Host ''
        Write-Host ('--- tile ' + $i + ': ' + $tile.label + ' -> ' + (Get-HostOf $target))
        $fixtures = Join-Path $OutDir 'fixtures'
        New-Item -ItemType Directory -Force -Path $fixtures | Out-Null
        $hops = New-Object System.Collections.ArrayList
        $current = $target
        for ($h = 0; $h -lt $MaxHops; $h++) {
            $r = Get-Fetch $current @{ 'Referer' = 'https://myseed.tv/' } $fixtures
            [void]$hops.Add($r)
            if ($r.savedAs) { Write-Host ('    saved: ' + $r.savedAs) }
            if ($r.status -ge 300 -and $r.status -lt 400 -and $r.location) {
                $next = $r.location
                if ($next -notmatch '^https?://') { try { $next = ([uri]::new([uri]$current, $next)).AbsoluteUri } catch { break } }
                $current = $next
                continue
            }
            break
        }
        $last = $hops[$hops.Count - 1]
        foreach ($h in $hops) {
            Write-Host ('    hop ' + (Get-HostOf $h.url) + ' -> ' + $h.status + ', type ' + $h.contentType + ', declared ' + $h.declared + ', ' + $h.chars + ' chars, ' + $h.seconds + ' s' + $(if ($h.location) { ', location ' + $h.location } else { '' }) + $(if ($h.note) { ', ' + $h.note } else { '' }) + $(if ($h.error) { ', error ' + $h.error } else { '' }))
            if ($h.title) { Write-Host ('      title: ' + $h.title) }
            Write-Host ('      captcha terms: [' + ($h.captcha -join ' | ') + '] ; wait terms: [' + ($h.wait -join ' | ') + '] ; challenge terms: [' + ($h.challenge -join ' | ') + ']')
            if ($h.text) { Write-Host ('      visible text: ' + $h.text) }
        }
        $mediaProbe = 'no media address was found in the body'
        if ($last.media.Count -gt 0) {
            $first = [string]$last.media[0]
            if ($first -notmatch '^https?://') {
                try { $first = ([uri]::new([uri]$last.url, $first)).AbsoluteUri } catch { }
            }
            $head = Get-Fetch $first @{ 'Referer' = $last.url }
            $mediaProbe = 'first media address ' + (Get-HostOf $first) + ' -> ' + $head.status + ', type ' + $head.contentType + ', declared ' + $head.declared + ', ' + $head.seconds + ' s, title "' + $head.title + '", ' + $head.note
            Write-Host ('    media: ' + $mediaProbe)
            Write-Host ('      media candidates in the body: ' + (($last.media | ForEach-Object { Get-HostOf $_ }) -join ', '))
        } else {
            Write-Host ('    media: ' + $mediaProbe)
        }
        $again = Get-Fetch $target @{ 'Referer' = 'https://myseed.tv/' }
        Write-Host ('    second request to the same tile: ' + $again.status + ', ' + $again.chars + ' chars, ' + $again.seconds + ' s, title "' + $again.title + '", same title=' + ($again.title -eq $last.title) + ', same status=' + ($again.status -eq $last.status))
        $out.tiles += @{
            label         = $tile.label
            host          = (Get-HostOf $target)
            finalStatus   = $last.status
            finalHost     = (Get-HostOf $last.url)
            finalUrl      = $last.url
            fixture       = $last.savedAs
            contentType   = $last.contentType
            declared      = $last.declared
            chars         = $last.chars
            seconds       = $last.seconds
            title         = $last.title
            captchaTerms  = $last.captcha
            waitTerms     = $last.wait
            challengeTerms = $last.challenge
            hops          = $hops.Count
            mediaCount    = $last.media.Count
            mediaProbe    = $mediaProbe
            visibleText   = $last.text
            secondStatus  = $again.status
            secondChars   = $again.chars
            secondSeconds = $again.seconds
            secondSameTitle = ($again.title -eq $last.title)
        }
    }
    return $out
}

$report = [ordered]@{
    startedAt = (Get-Date).ToString('o')
    machine   = $env:COMPUTERNAME
    userAgent = $UA
    episodes  = @()
}

$targets = @()
if ($EpisodeUrl -ne '') { $targets = @($EpisodeUrl) } else { $targets = @(Find-EpisodeUrls $Episodes) }
Write-Host ('=== live-servers: ' + $targets.Count + ' episode(s) to measure')

foreach ($ep in $targets) {
    Write-Host ''
    Write-Host ('=== episode ' + $ep)
    $report.episodes += (Measure-Episode $ep)
}

$report | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'live-servers.json') -Encoding UTF8
Write-Host ''
Write-Host 'live-servers: done'
exit 0
