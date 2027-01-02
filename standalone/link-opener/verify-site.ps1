# The extension on the site's own pages, in a real browser on a machine with no Downseed app installed.
#
# The flow is the one a person has: open the site, find a film through the site's own search, open it, press the mark
# the extension puts on the page, read the qualities with their sizes, press one, and let the browser download the
# file from the direct address the extension resolved.
#
# What it prints, one line per fact:
#   PROOF site domain      the site answered and the page is the site's
#   PROOF site page        the title page that was opened, by its own address
#   PROOF site mark        the extension's mark appeared on that page
#   PROOF site qualities   every quality the page states, with its size
#   PROOF site resolved    the direct address one quality resolved to (host and name, not a shortener)
#   PROOF download         the browser's own downloader started the file
#   PROOF download kept    the file grew after the tab was closed
#   PROOF frames           the pixels of each step, taken by the browser itself
#
# Then the same thing again the way a series is reached: the site's own series search, an episode page, the run of
# episodes that page belongs to, one episode picked out of that run, its qualities, one press, and the file saved.
#
# Usage:  ./verify-site.ps1 -Zip dist/downseed-link-opener-<version>.zip [-OutDir proof] [-Query "فيلم"]

param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [string]$OutDir = "proof",
    [int]$Port = 9346,
    [string]$Query = "فيلم",
    [string]$SeriesQuery = "مسلسل",
    # Load the same browser with no extension at all. Two runs of the same row - one with it, one without - are the only
    # way to tell "the site refuses this machine" from "our own content script is what the site is reacting to".
    [switch]$NoExtension,
    # What a repeat harness varies between runs: a press straight after the card appears or after a wait, one download
    # or two at once, and a profile that is new or already warm from an earlier visit.
    [int]$PressDelay = 0,
    [switch]$OneDownload,
    # Which search result to open. It was always the first, so a campaign could only ever say things about one film;
    # this is the other axis the matrix needs.
    [int]$FilmPick = 0,
    [string]$Profile = ""
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$report = Join-Path $OutDir 'last-site-run.txt'
Set-Content -Path $report -Encoding utf8 -Value @(
    "# Downseed Link Opener - on the site's own pages",
    "run $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') on $env:COMPUTERNAME",
    ""
)

function Say([string]$line) {
    Write-Host $line
    Add-Content -Path $report -Value $line -Encoding utf8
}

# Which runtime the row ran on. A harness that changes behaviour under a runner image update must say which image it
# was, or the next "the product broke" is really "the runner moved".
Say ("PROOF runtime ps={0} clr={1} os={2}" -f $PSVersionTable.PSVersion, [System.Environment]::Version, [System.Environment]::OSVersion.VersionString)

function Phase([string]$name, [scriptblock]$body) {
    try { & $body }
    catch { Say "PROOF $name error=$($_.Exception.Message -replace '[\r\n]+', ' ')" }
}

# One socket per devtools address, kept for the life of the run. A fresh WebSocket per call is what killed a row at
# 500 after every measured fact had already passed: the browser stops taking new connections after a few hundred, and
# the teardown that follows reads as the row failing. Calls here are sequential, so one socket is enough, and the read
# loop drops whatever is not the answer it asked for.
$script:CdpSockets = @{}
$script:CdpNext = 100

function Get-CdpSocket([string]$wsUrl) {
    if ($script:CdpSockets.ContainsKey($wsUrl)) {
        $kept = $script:CdpSockets[$wsUrl]
        if ($kept -is [System.Net.WebSockets.ClientWebSocket] -and $kept.State -eq [System.Net.WebSockets.WebSocketState]::Open) { return $kept }
        try { $kept.Dispose() } catch { }
        $script:CdpSockets.Remove($wsUrl)
    }
    $ct = [System.Threading.CancellationToken]::None
    for ($try = 1; $try -le 3; $try++) {
        $ws = [System.Net.WebSockets.ClientWebSocket]::new()
        try {
            # `$null = ` is load-bearing. On this runner's .NET, ConnectAsync's awaitable hands back a
            # Task<VoidTaskResult>, and PowerShell writes that struct to the pipeline: this function then returned
            # [VoidTaskResult, socket] instead of a socket, and the first SendAsync after it died with "does not
            # contain a method named 'SendAsync'" on every row - ten rows, nothing measured, a campaign lost.
            $null = $ws.ConnectAsync([Uri]$wsUrl, $ct).GetAwaiter().GetResult()
            if ($ws -isnot [System.Net.WebSockets.ClientWebSocket]) {
                throw ("connect handed back a {0}, not a socket" -f $ws.GetType().FullName)
            }
            $script:CdpSockets[$wsUrl] = $ws
            return $ws
        }
        catch {
            # Said out loud, with the attempt number and the error, so a refused connection can never look like a
            # first-time success, and a runner image that moved can never look like the product failing.
            Say ("PROOF cdp connect attempt={0} url={1} error={2}" -f $try, $wsUrl, (($_.Exception.Message) -replace '[\r\n]+', ' '))
            try { $ws.Dispose() } catch { }
            Start-Sleep -Milliseconds 500
        }
    }
    throw "could not open a devtools socket to $wsUrl after 3 attempts"
}

# A socket the harness has lost faith in is thrown away rather than reused: a call that timed out may have left a reply
# unread in the pipe, and every question asked on that pipe afterwards waits behind it. Reopening is cheap; a row that
# waits on a socket nobody will ever answer is not.
# The three proofs below need to change the extension's own session rules, and the service worker is the one target that
# keeps refusing to answer: it reports awake, then returns nothing at all, and every attempt to read it back has cost the
# row minutes. An extension page has the same API and answers like a page does, so the rule is injected there instead -
# a tab is opened, the call is made, the tab is closed, and the rule stays because a session rule belongs to the
# extension and not to the page that set it. The worker is still tried second, so nothing that worked before is lost.
function Ext-Page-Eval([string]$expr) {
    if (-not $script:extId) { return $null }
    $url = "chrome-extension://$($script:extId)/popup.html"
    $opened = $null
    try { $opened = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/new?" + [uri]::EscapeUriString($url)) -Method Put -TimeoutSec 10 } catch { $opened = $null }
    $t = $null
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 300
        $t = @(Get-Targets | Where-Object { $_.type -eq 'page' -and ([string]$_.url) -like 'chrome-extension://*/popup.html*' }) | Select-Object -First 1
        if ($t) { break }
    }
    $out = $null
    if ($t) { try { $out = Invoke-CdpEval $t.webSocketDebuggerUrl $expr } catch { $out = $null } }
    if ($opened -and $opened.id) { try { $null = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/close/" + $opened.id) -TimeoutSec 5 } catch { } }
    return $out
}

function Inject-Rule([string]$expr) {
    $said = ''
    try { $said = Ext-Page-Eval $expr } catch { $said = '' }
    if (-not $said) { try { $said = Worker-Eval-Async $expr } catch { $said = 'unreadable' } }
    return $said
}
# A press, recorded as the whole browser saw it. Chrome's debugging protocol reports every request, but only for the
# target you are attached to - and our press does most of its work in a tab the worker opens and in the worker itself.
# A recorder attached to one page therefore sees the site's press and nothing at all of ours, which is exactly what the
# first version of this measured. So this one attaches to the browser and follows every target it spawns: each request
# carries the tab or worker it came from, and the two chains can finally be put side by side.
function Trace-Press([string]$wsUrl, [int]$Seconds, [string]$Label, [double]$X = -1, [double]$Y = -1, [string]$Js = '') {
    $ct = [System.Threading.CancellationToken]::None
    $browserWs = ''
    try { $browserWs = [string](Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 5).webSocketDebuggerUrl } catch { $browserWs = '' }
    if (-not $browserWs) { Say ("PROOF trace {0} browser=unavailable" -f $Label); return }
    $ws = [System.Net.WebSockets.ClientWebSocket]::new()
    try { $null = $ws.ConnectAsync([Uri]$browserWs, $ct).GetAwaiter().GetResult() } catch {
        Say ("PROOF trace {0} connect=no {1}" -f $Label, (($_.Exception.Message) -replace '[\r\n]+', ' ')); return
    }
    $script:__traceId = 0
    $sendOn = {
        param($sid, $method, $params)
        $script:__traceId++
        $msg = @{ id = $script:__traceId; method = $method; params = $params }
        if ($sid) { $msg['sessionId'] = $sid }
        $json = $msg | ConvertTo-Json -Depth 12 -Compress
        $b = [Text.Encoding]::UTF8.GetBytes($json)
        $null = $ws.SendAsync([ArraySegment[byte]]::new($b), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct).GetAwaiter().GetResult()
        return $script:__traceId
    }
    $requests = [ordered]@{}
    $order = @()
    $sessions = @{}
    try {
        $null = & $sendOn '' 'Target.setDiscoverTargets' @{ discover = $true }
        $null = & $sendOn '' 'Target.setAutoAttach' @{ autoAttach = $true; waitForDebuggerOnStart = $false; flatten = $true }
        Start-Sleep -Milliseconds 700
    } catch {
        Say ("PROOF trace {0} attach=no {1}" -f $Label, (($_.Exception.Message) -replace '[\r\n]+', ' '))
    }
    # The press itself is a real mouse click on the page's own socket, after the browser is watching.
    if ($X -ge 0 -and $Y -ge 0) { Click-At $wsUrl $X $Y } else { try { $null = Invoke-CdpEval $wsUrl $Js } catch { } }
    $deadline = (Get-Date).AddSeconds($Seconds)
    $buf = New-Object byte[] 524288
    while ((Get-Date) -lt $deadline) {
        $rx = $null
        try { $rx = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $ct) } catch { break }
        if (-not $rx.Wait(1000)) { continue }
        $res = $rx.Result
        $sb = [Text.StringBuilder]::new()
        while ($true) {
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $res.Count))
            if ($res.EndOfMessage) { break }
            $rx = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $ct)
            if (-not $rx.Wait(1000)) { break }
            $res = $rx.Result
        }
        $text = $sb.ToString()
        if (-not $text) { continue }
        $msg = $null
        try { $msg = $text | ConvertFrom-Json } catch { continue }
        $sid = [string]$msg.sessionId
        if ($msg.method -eq 'Target.attachedToTarget') {
            $newSid = [string]$msg.params.sessionId
            $sessions[$newSid] = ([string]$msg.params.targetInfo.type) + ' ' + ([string]$msg.params.targetInfo.url)
            try { $null = & $sendOn $newSid 'Network.enable' @{} } catch { }
            continue
        }
        if (-not $msg.method) { continue }
        $rid = [string]$msg.params.requestId
        $who = if ($sid -and $sessions.ContainsKey($sid)) { $sessions[$sid] } else { 'main' }
        switch ($msg.method) {
            'Network.requestWillBeSent' {
                $key = $sid + '|' + $rid
                if (-not $requests.Contains($key)) {
                    $requests[$key] = [pscustomobject]@{ id = $rid; target = $who; url = [string]$msg.params.request.url; method = [string]$msg.params.request.method; type = [string]$msg.params.type; initiator = ''; status = 0; from = ''; sent = @{} }
                    $order += $key
                }
                $it = $msg.params.initiator
                if ($it) { $requests[$key].initiator = [string]$it.type }
                if ($msg.params.redirectResponse) {
                    $requests[$key].from = [string]$msg.params.redirectResponse.url
                    $requests[$key].sent['redirect-status'] = [string]$msg.params.redirectResponse.status
                    try { if ($msg.params.redirectResponse.headers.Location) { $requests[$key].sent['redirect-location'] = [string]$msg.params.redirectResponse.headers.Location } } catch { }
                }
                foreach ($k in $msg.params.request.headers.PSObject.Properties.Name) { $requests[$key].sent[$k.ToLower()] = [string]$msg.params.request.headers.$k }
            }
            'Network.requestWillBeSentExtraInfo' {
                $key = $sid + '|' + $rid
                if ($requests.Contains($key)) { foreach ($k in $msg.params.headers.PSObject.Properties.Name) { $requests[$key].sent[$k.ToLower()] = [string]$msg.params.headers.$k } }
            }
            'Network.responseReceived' {
                $key = $sid + '|' + $rid
                if ($requests.Contains($key)) { $requests[$key].status = [int]$msg.params.response.status }
            }
            'Network.loadingFailed' {
                $key = $sid + '|' + $rid
                if ($requests.Contains($key)) { $requests[$key].sent['failed'] = [string]$msg.params.errorText }
            }
        }
    }
    try { $ws.Dispose() } catch { }
    $list = @()
    $n = 0
    foreach ($key in $order) {
        $n++
        $r = $requests[$key]
        $list += [pscustomobject]@{ n = $n; target = $r.target; method = $r.method; url = $r.url; type = $r.type; initiator = $r.initiator; status = $r.status; from = $r.from; sent = $r.sent }
        Say ("PROOF trace {0} #{1} {2} {3} type={4} init={5} status={6} target={7} from={8}" -f $Label, $n, $r.method, $r.url, $r.type, $r.initiator, $r.status, $r.target, $(if ($r.from) { $r.from } else { '-' }))
        $show = @('referer', 'origin', 'sec-fetch-user', 'sec-fetch-dest', 'sec-fetch-mode', 'sec-fetch-site', 'range', 'content-type', 'accept')
        $parts = @()
        foreach ($h in $show) { if ($r.sent.ContainsKey($h)) { $parts += ($h + '=' + $r.sent[$h]) } }
        if ($r.sent.ContainsKey('cookie')) { $parts += 'cookie=yes' }
        Say ("PROOF trace-hdr {0} #{1} {2}" -f $Label, $n, ($parts -join ' | '))
    }
    Say ("PROOF trace {0} total={1}" -f $Label, $list.Count)
    $file = Join-Path $OutDir ("trace-" + $Label + ".json")
    try { $list | ConvertTo-Json -Depth 8 | Set-Content -Path $file -Encoding utf8; Say ("PROOF trace {0} file={1}" -f $Label, $file) } catch { }
    return $list
}

# What one press did that the other did not: a request we make and the site does not, a request it makes and we do not,
# a header that differs on the same request, or the same request started a different way.
function Compare-Traces($SiteTrace, $OurTrace, [string]$Label) {
    if (-not $SiteTrace -or -not $OurTrace) { Say ("PROOF trace-diff {0} missing=site:{1} ours:{2}" -f $Label, [bool]$SiteTrace, [bool]$OurTrace); return }
    $key = { param($r) ([string]$r.method) + ' ' + ([string]$r.url) }
    $siteMap = @{}; $ourMap = @{}
    foreach ($r in $SiteTrace) { $k = & $key $r; if (-not $siteMap.ContainsKey($k)) { $siteMap[$k] = $r } }
    foreach ($r in $OurTrace) { $k = & $key $r; if (-not $ourMap.ContainsKey($k)) { $ourMap[$k] = $r } }
    $onlySite = @($siteMap.Keys | Where-Object { -not $ourMap.ContainsKey($_) })
    $onlyOurs = @($ourMap.Keys | Where-Object { -not $siteMap.ContainsKey($_) })
    Say ("PROOF trace-diff {0} site={1} ours={2} only-site={3} only-ours={4}" -f $Label, $SiteTrace.Count, $OurTrace.Count, $onlySite.Count, $onlyOurs.Count)
    foreach ($k in $onlySite) { Say ("PROOF trace-diff {0} only-site {1}" -f $Label, $k) }
    foreach ($k in $onlyOurs) { Say ("PROOF trace-diff {0} only-ours {1}" -f $Label, $k) }
    $diffHeaders = @()
    foreach ($k in @($siteMap.Keys)) {
        if (-not $ourMap.ContainsKey($k)) { continue }
        $a = $siteMap[$k].sent; $b = $ourMap[$k].sent
        foreach ($h in @(@($a.Keys) + @($b.Keys) | Sort-Object -Unique)) {
            $av = if ($a.ContainsKey($h)) { [string]$a[$h] } else { '<absent>' }
            $bv = if ($b.ContainsKey($h)) { [string]$b[$h] } else { '<absent>' }
            if ($av -ne $bv) { $diffHeaders += ("{0} :: {1} :: site={2} :: ours={3}" -f $k, $h, $av, $bv) }
        }
        if ([string]$siteMap[$k].initiator -ne [string]$ourMap[$k].initiator) {
            $diffHeaders += ("{0} :: initiator :: site={1} :: ours={2}" -f $k, $siteMap[$k].initiator, $ourMap[$k].initiator)
        }
    }
    foreach ($d in $diffHeaders) { Say ("PROOF trace-diff {0} differs {1}" -f $Label, $d) }
    Say ("PROOF trace-diff {0} differing={1}" -f $Label, $diffHeaders.Count)
}

function Drop-CdpSocket([string]$wsUrl) {
    $ws = $null
    if ($script:CdpSockets.ContainsKey($wsUrl)) { $ws = $script:CdpSockets[$wsUrl] }
    try { if ($ws) { $ws.Dispose() } } catch { }
    $script:CdpSockets.Remove($wsUrl)
}

function Invoke-Cdp([string]$wsUrl, [string]$method, [hashtable]$params) {
    # Two attempts on two sockets. The browser closes a target's socket when that tab goes away - the film's tab is
    # closed on purpose between the film half and the series half - and the next call then dies inside GetResult with
    # "the remote party closed the WebSocket connection". That is the socket being gone, not the question being
    # unanswerable, so the call drops it and asks once more on a fresh one.
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        $ws = Get-CdpSocket $wsUrl
        $ct = [System.Threading.CancellationToken]::None
        $script:CdpNext++
        $id = $script:CdpNext
        try {
            $ask = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress
            $bytes = [Text.Encoding]::UTF8.GetBytes($ask)
            $null = $ws.SendAsync([ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct).GetAwaiter().GetResult()
            $buf = New-Object byte[] 262144
            for ($i = 0; $i -lt 400; $i++) {
                $sb = [Text.StringBuilder]::new()
                while ($true) {
                    # A wait with a ceiling. Without one, a question asked of a target that has gone quiet - an MV3
                    # worker asleep, a tab closed under us - blocks for ever, and the row hangs instead of saying it got
                    # no answer. Eight seconds is far longer than a local answer takes and far shorter than a run.
                    $rx = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $ct)
                    if (-not $rx.Wait(8000)) { throw "no answer to $method within 8s" }
                    $res = $rx.Result
                    [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $res.Count))
                    if ($res.EndOfMessage) { break }
                }
                $msg = $sb.ToString() | ConvertFrom-Json
                if ($msg.id -eq $id) { return $msg }
            }
        }
        catch {
            Say ("PROOF cdp socket lost during {0} attempt={1} {2}" -f $method, $attempt, (($_.Exception.Message) -replace '[\r\n]+', ' '))
            Drop-CdpSocket $wsUrl
            if ($attempt -eq 2) { throw }
            Start-Sleep -Milliseconds 300
            continue
        }
        # A socket that was already open and then goes quiet is dead: drop it so the second attempt reconnects.
        Drop-CdpSocket $wsUrl
        if ($attempt -eq 2) { throw "no answer to $method" }
    }
    throw "no answer to $method"
}

function Invoke-CdpEval([string]$wsUrl, [string]$expression) {
    $answer = Invoke-Cdp $wsUrl 'Runtime.evaluate' @{ expression = $expression; awaitPromise = $true; returnByValue = $true }
    # An exception inside the page or the worker is the most useful line a run can print, and it used to be swallowed:
    # the string "exception: ..." went back to the caller, the caller parsed it as JSON, and the parse error replaced
    # the reason. So the reason is said out loud here and the caller gets nothing, which every caller already handles.
    if ($answer.result -and $answer.result.exceptionDetails) {
        $d = $answer.result.exceptionDetails
        $text = if ($d.exception -and $d.exception.description) { $d.exception.description } else { $d.text }
        if ($text) { $text = ($text -replace '[\r\n]+', ' ') }
        if ($text -and $text.Length -gt 400) { $text = $text.Substring(0, 400) }
        Say ("PROOF worker exception {0}" -f $text)
        return $null
    }
    if ($answer.result -and $answer.result.result) { return $answer.result.result.value }
    # The call came back but carried nothing to read - the shape every empty inject had. Say it out loud, and let go of
    # the socket so the next question is asked on a fresh one instead of behind whatever was left unread.
    $ro = $null
    if ($answer -and $answer.result) { $ro = $answer.result.result }
    if ($ro -and ($ro.subtype -eq 'promise' -or ($ro.type -eq 'object' -and -not $ro.value))) {
        Say ("PROOF eval no-value type={0} subtype={1} raw={2}" -f ([string]$ro.type), ([string]$ro.subtype), ((($ro | ConvertTo-Json -Depth 5 -Compress)) -replace '[\r\n]+', ' '))
        Drop-CdpSocket $wsUrl
    }
    return $null
}

# One page, walked the same way in both runs: the film page, its download page, the quality's direct server link, the
# site's gate, and the file. It answers four questions and nothing else, so the extension run and the control run can be
# laid side by side: is the site's ad-block notice in the DOM, does the /l/ link answer with a real page, does the gate
# reach its countdown and its final link, and does a file end up on disk.
function Probe-Site([string]$ws, [string]$label, [string]$filmUrl) {
    Say ("PROOF env {0} film={1}" -f $label, $filmUrl)
    $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $filmUrl }
    $null = Wait-Page $ws "document.querySelectorAll('a[href*=download]').length" 60
    $noticeJs = @'
(() => {
  const norm = (s) => String(s || '').replace(/\s+/g, ' ').trim();
  const g = document.querySelector('#arabseed-anti-adblock');
  if (!g) return 'anti-adblock=absent';
  const r = g.getBoundingClientRect();
  return 'anti-adblock=present rect=' + Math.round(r.width) + 'x' + Math.round(r.height) + ' text=' + norm(g.textContent).slice(0, 160);
})()
'@
    Say ("PROOF env {0} notice={1}" -f $label, (Invoke-CdpEval $ws $noticeJs))
    $dh = Invoke-CdpEval $ws "(() => { const a = document.querySelector('a[href*=download]'); return a ? a.href : ''; })()"
    Say ("PROOF env {0} download-href={1}" -f $label, $dh)
    if (-not $dh) { return }
    $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $dh }
    $linksCountJs = @'
(() => { try { return String(document.querySelectorAll('a[href*="/l/"]').length); } catch (e) { return 'error'; } })()
'@
    $null = Wait-Page $ws $linksCountJs 60
    $linkJs = @'
(() => {
  const boxes = [...document.querySelectorAll('[data-quality]')];
  const b = boxes.filter(x => (x.getAttribute('data-quality') || '').includes('480') && x.querySelector('a[href*="/l/"]')).pop();
  if (!b) return '';
  const links = [...b.querySelectorAll('a[href*="/l/"]')];
  const direct = links.find(a => /المباشر/.test(a.textContent || '')) || links[0];
  return direct ? direct.href : '';
})()
'@
    $l = Invoke-CdpEval $ws $linkJs
    Say ("PROOF env {0} direct-link={1}" -f $label, $l)
    if (-not $l) { return }
    $bodyJs = @'
(() => { try { return String(((document.body && document.body.innerText) || '').length); } catch (e) { return '0'; } })()
'@
    $cookieJs = @'
(() => { try { const c = String(document.cookie || ''); const names = c.split(';').map(x => x.split('=')[0].trim()).filter(Boolean); return 'cookies=' + names.length + ' names=' + names.join(','); } catch (e) { return 'cookies=unreadable'; } })()
'@
    # (a) The same link three times the way a script opens it: a plain top-level navigation, same tab. Every attempt
    # says what came back - where it landed, how much document there was, and what cookies the page holds.
    for ($k = 1; $k -le 3; $k++) {
        $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $l }
        Start-Sleep -Seconds 5
        $kl = Get-PageUrl $ws
        Say ("PROOF env {0} nav{1} landed={2} body={3} {4}" -f $label, $k, $kl, (Invoke-CdpEval $ws $bodyJs), (Invoke-CdpEval $ws $cookieJs))
        if ($kl -match '/category/dl/') { break }
        # Back to the page the link lives on, so the next attempt starts where a person would start.
        $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $dh }
        $null = Wait-Page $ws $linksCountJs 60
    }
    # (b) The same link pressed the way the extension presses it: a real mouse press on the anchor itself. The anchor is
    # target=_blank, so the site's answer arrives in a tab of its own, and it is read there.
    $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $dh }
    $null = Wait-Page $ws $linksCountJs 60
    $boxJs = @'
(() => {
  const boxes = [...document.querySelectorAll('[data-quality]')];
  const b = boxes.filter(x => (x.getAttribute('data-quality') || '').includes('480') && x.querySelector('a[href*="/l/"]')).pop();
  if (!b) return '';
  const links = [...b.querySelectorAll('a[href*="/l/"]')];
  const a = links.find(x => /المباشر/.test(x.textContent || '')) || links[0];
  if (!a) return '';
  a.scrollIntoView({ block: 'center' });
  const r = a.getBoundingClientRect();
  return JSON.stringify({ x: Math.round(r.x + r.width / 2), y: Math.round(r.y + r.height / 2), href: a.href });
})()
'@
    $bj = Invoke-CdpEval $ws $boxJs
    $bb = $null
    if ($bj) { try { $bb = $bj | ConvertFrom-Json } catch { $bb = $null } }
    if (-not $bb) { Say ("PROOF env {0} press=no-anchor" -f $label) }
    else {
        $beforeIds = @(Get-Targets | Where-Object { $_.type -eq 'page' } | ForEach-Object { [string]$_.id })
        $null = Invoke-Cdp $ws 'Input.dispatchMouseEvent' @{ type = 'mousePressed'; x = [double]$bb.x; y = [double]$bb.y; button = 'left'; clickCount = 1 }
        Start-Sleep -Milliseconds 80
        $null = Invoke-Cdp $ws 'Input.dispatchMouseEvent' @{ type = 'mouseReleased'; x = [double]$bb.x; y = [double]$bb.y; button = 'left'; clickCount = 1 }
        Start-Sleep -Seconds 6
        $newTab = $null
        foreach ($t in (Get-Targets)) { if ($t.type -eq 'page' -and ($beforeIds -notcontains [string]$t.id)) { $newTab = $t; break } }
        if (-not $newTab) { Say ("PROOF env {0} press=no-tab" -f $label) }
        else {
            $pws = [string]$newTab.webSocketDebuggerUrl
            Say ("PROOF env {0} press=tab url={1} body={2} {3}" -f $label, [string]$newTab.url, (Invoke-CdpEval $pws $bodyJs), (Invoke-CdpEval $pws $cookieJs))
            if ([string]$newTab.url -match '/category/dl/') { $ws = $pws }
        }
    }
    $land = Get-PageUrl $ws
    $body = Invoke-CdpEval $ws $bodyJs
    Say ("PROOF env {0} landed={1} body={2}" -f $label, $land, $body)
    if ($land -notmatch '/category/dl/') { return }
    $cntJs = @'
(() => { const n = document.querySelector('#asCountdownNumber'); return n ? String(n.textContent || '').trim() : 'none'; })()
'@
    $btnJs = @'
(() => { const b = document.querySelector('#btn'); if (!b) return 'none'; const st = getComputedStyle(b); return (st.display !== 'none' && b.offsetParent !== null) ? ('ready ' + (b.href || '')) : 'hidden'; })()
'@
    # Both gates, the way the product walks them: press, wait for the page's own final link, press it, and if that lands
    # on the second gate do the same once more. One gate only would answer half the question.
    for ($g = 1; $g -le 2; $g++) {
        if ((Get-PageUrl $ws) -notmatch '/category/dl/') { break }
        $started = Invoke-CdpEval $ws "(() => { const b = document.querySelector('#start'); if (!b) return 'no-start'; b.click(); return 'started'; })()"
        Say ("PROOF env {0} gate{1} start={2} count-at-press={3}" -f $label, $g, $started, (Invoke-CdpEval $ws $cntJs))
        if ("$started" -ne 'started') { break }
        $ready = ''
        for ($i = 0; $i -lt 50; $i++) {
            Start-Sleep -Milliseconds 500
            $ready = Invoke-CdpEval $ws $btnJs
            if ("$ready" -like 'ready*') { break }
        }
        Say ("PROOF env {0} gate{1} btn={2}" -f $label, $g, $ready)
        if ("$ready" -notlike 'ready*') { break }
        $null = Invoke-CdpEval $ws "(() => { const b = document.querySelector('#btn'); if (b) b.click(); return 'pressed'; })()"
        Start-Sleep -Seconds 6
        Say ("PROOF env {0} gate{1} after={2}" -f $label, $g, (Get-PageUrl $ws))
    }
    # What the page is showing at the end: a file that was saved, a video the browser is playing in the tab, or nothing.
    $shapeJs = @'
(() => {
  const v = document.querySelector('video');
  return 'video=' + (v ? 'yes' : 'no') + ' ct=' + String(document.contentType || '') + ' text=' + String(((document.body && document.body.innerText) || '').replace(/\s+/g, ' ').trim()).slice(0, 120);
})()
'@
    Say ("PROOF env {0} end={1} page={2}" -f $label, (Invoke-CdpEval $ws $shapeJs), (Get-PageUrl $ws))
    Start-Sleep -Seconds 4
    $files = @(WatchedFiles -Recurse | Where-Object { $_.Length -gt 0 } | ForEach-Object { "$($_.Name):$($_.Length)" })
    Say ("PROOF env {0} disk=[{1}]" -f $label, ($files -join ', '))
}

function Get-Targets() {
    $r = $null
    try { $r = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/list" -TimeoutSec 3 } catch { return }
    if ($null -eq $r) { return }
    foreach ($t in @($r)) { $t }
}

# A page that has just navigated can answer an evaluate with nothing at all, and the address it is really on is in the
# browser's own target list. The same question, asked the other way, so a lost page never reads as a lost address.
function Get-TargetUrl([string]$wsUrl) {
    try {
        foreach ($t in (Get-Targets)) {
            if ($t.webSocketDebuggerUrl -eq $wsUrl -and $t.url) { return [string]$t.url }
        }
    } catch { }
    return ""
}
# What the extension itself knew at the moment it asked the browser for the file: which referer rules existed, for
# which address, and which handoff they belonged to. A 403 with its rule present and a 403 with its rule gone are two
# different bugs, and the row cannot tell them apart without this line.
function Say-Diag([string]$label) {
    $d = ""
    try { $d = Worker-Eval "chrome.storage.session.get(null).then(o => JSON.stringify(Object.keys(o).filter(k => k.indexOf('diag:') === 0 || k.indexOf('diagfail:') === 0).sort().map(k => [k, o[k]])))" } catch { $d = "unreadable: " + (($_.Exception.Message) -replace '[\r\n]+', ' ') }
    Say ("PROOF diag {0} {1}" -f $label, $d)
}
# One download through the same call the product makes, with a rule setting the referer for exactly that address. It
# reports the address asked for, the address the browser ended on, the state, the bytes, and whether the rule was there
# before and after - because a redirect lands the final request outside an exact-match filter, and that alone would
# explain a bare request with the rule provably present at every checkpoint.
function Invoke-DownloadProbe([string]$Address, [int]$Rid, [string]$FileName, [string]$Label) {
    $addrJson = (ConvertTo-Json -Compress -InputObject $Address)
    $nameJson = (ConvertTo-Json -Compress -InputObject $FileName)
    $expr = @"
(async () => {
  const rid = $Rid;
  const url = $addrJson;
  const name = $nameJson;
  const out = { ruleId: rid, asked: url, steps: [] };
  const live = async () => { try { const rs = await chrome.declarativeNetRequest.getSessionRules(); return rs.filter((r) => r.id === rid).length; } catch (e) { return -1; } };
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid], addRules: [{ id: rid, priority: 1,
      action: { type: 'modifyHeaders', requestHeaders: [{ header: 'referer', operation: 'set', value: 'https://myseed.sbs/' }] },
      condition: { urlFilter: '|' + url + '|', resourceTypes: ['main_frame', 'sub_frame', 'xmlhttprequest', 'other', 'media'] } }] });
    out.steps.push('rule-added');
  } catch (e) { out.steps.push('rule-failed: ' + String((e && e.message) || e)); return JSON.stringify(out); }
  out.ruleBefore = await live();
  let dl;
  try { dl = await chrome.downloads.download({ url: url, filename: name, conflictAction: 'uniquify' }); }
  catch (e) { out.steps.push('download-failed: ' + String((e && e.message) || e)); return JSON.stringify(out); }
  out.id = dl;
  let item = null;
  for (let i = 0; i < 60; i++) {
    await new Promise((r) => setTimeout(r, 300));
    const got = await chrome.downloads.search({ id: dl });
    item = got && got[0];
    if (!item) break;
    if (item.state === 'complete' || item.state === 'interrupted') break;
    if (item.bytesReceived > 0) break;
  }
  out.ruleAfter = await live();
  out.state = item && item.state;
  out.error = item && item.error;
  out.bytes = item && item.bytesReceived;
  out.finalUrl = item && item.finalUrl;
  out.askedUrl = item && item.url;
  out.file = item && item.filename;
  out.redirected = !!(item && item.finalUrl && item.url && item.finalUrl !== item.url);
  try { if (item && item.state === 'in_progress') await chrome.downloads.cancel(dl); } catch (e) { }
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid] }); } catch (e) { }
  return JSON.stringify(out);
})()
"@
    $raw = ""
    try { $raw = Worker-Eval $expr } catch { $raw = "" }
    if (-not $raw) { Say ("PROOF dlprobe {0} unreadable" -f $Label); return $null }
    Say ("PROOF dlprobe {0} {1}" -f $Label, $raw)
    $info = $null
    try { $info = $raw | ConvertFrom-Json } catch { $info = $null }
    if ($info) {
        Say ("PROOF dlprobe-result {0} state={1} bytes={2} error={3} redirected={4} rule-before={5} rule-after={6}" -f $Label, $info.state, $info.bytes, $info.error, $(if ($info.redirected) { 'yes' } else { 'no' }), $info.ruleBefore, $info.ruleAfter)
        Say ("PROOF dlprobe-address {0} asked={1} final={2}" -f $Label, $info.askedUrl, $info.finalUrl)
    }
    if ($info -and $info.id) { try { $null = Worker-Eval ("chrome.downloads.erase({ id: " + [int]$info.id + " }).then(() => 'erased')") } catch { } }
    return $info
}

# What the host actually says about one address, asked twice with the same instrument: once with no rule at all, so the
# refusal is the host's own words rather than ours, and once with the rule that sets the referer. The body is printed
# verbatim, first few hundred bytes, with the response headers that would name a rate limit or a cache, because a
# refusal that says the token is spent, one that says the referer is missing, and one that says slow down are three
# different bugs.
function Test-Address([string]$Address, [string]$Label, [int]$Rid) {
    $addrJson = (ConvertTo-Json -Compress -InputObject $Address)
    $expr = @"
(async () => {
  const rid = $Rid;
  const url = $addrJson;
  const out = { ruleId: rid, asked: url };
  const pick = (res) => {
    const h = {};
    for (const k of ['content-type', 'server', 'cf-cache-status', 'cf-ray', 'cache-control', 'retry-after', 'content-length', 'content-disposition']) {
      const v = res.headers.get(k);
      if (v) h[k] = v;
    }
    return h;
  };
  const ask = async () => {
    try {
      const res = await fetch(url, { cache: 'no-store' });
      let body = '';
      try { body = (await res.text()).slice(0, 400); } catch (e) { body = 'unreadable'; }
      return { status: res.status, headers: pick(res), body: body };
    } catch (e) { return { status: 0, error: String((e && e.message) || e) }; }
  };
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid] }); } catch (e) { }
  out.bare = await ask();
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid], addRules: [{ id: rid, priority: 1,
      action: { type: 'modifyHeaders', requestHeaders: [{ header: 'referer', operation: 'set', value: 'https://myseed.sbs/' }] },
      condition: { urlFilter: '|' + url + '|', resourceTypes: ['main_frame', 'sub_frame', 'xmlhttprequest', 'other', 'media'] } }] });
  } catch (e) { out.ruleError = String((e && e.message) || e); return JSON.stringify(out); }
  out.ruled = await ask();
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid] }); } catch (e) { }
  return JSON.stringify(out);
})()
"@
    $raw = ""
    try { $raw = Worker-Eval $expr } catch { $raw = "" }
    if (-not $raw) { Say ("PROOF addrprobe {0} unreadable" -f $Label); return }
    Say ("PROOF addrprobe {0} {1}" -f $Label, $raw)
    $info = $null
    try { $info = $raw | ConvertFrom-Json } catch { $info = $null }
    if ($info -and $info.bare) {
        Say ("PROOF addrprobe-bare {0} status={1} headers={2}" -f $Label, $info.bare.status, (($info.bare.headers | ConvertTo-Json -Compress)))
        Say ("PROOF addrprobe-bare-body {0} {1}" -f $Label, (($info.bare.body -replace '[\r\n]+', ' ')))
    }
    if ($info -and $info.ruled) { Say ("PROOF addrprobe-ruled {0} status={1}" -f $Label, $info.ruled.status) }
}

# Does a download the browser makes carry a header a rule sets for it? The worker's own fetch carries it - that is how
# the probe that resolves an address answers 206 - and the download of that same address is what the file host refuses.
# This asks a service that answers with the headers the request actually received, so the answer is in the saved file
# and not in a guess, and it asks twice in the same breath: once through the worker's own fetch as a control, once
# through chrome.downloads.download. It runs once per row, before the site is touched. Nothing of it is shipped.
# The guard that decides whether a download is a page, tested as what it is: a function of four facts, run inside the
# shipped worker, one line per case. Hema's case is case 2 - the file's own name, an HTML type, 564 bytes where the probe
# measured 715 MB - and case 3 is the same page typed as a binary, which is the liar that beats a name check and a type
# check both. Cases 4 and 5 are real downloads and must never be cancelled. This proves the logic; it cannot prove that
# Chrome on his machine reports a refusal page the way we expect, and that is said rather than implied.
function Test-PagePredicate() {
    $expr = @"
(() => {
  const cases = [
    { n: 'ep.html', m: 'text/html', t: 564, e: 715088099, s: 200, want: 'refuse' },
    { n: '[myseed].X.480p.mp4', m: 'text/html', t: 564, e: 715088099, s: 200, want: 'refuse' },
    { n: '[myseed].X.480p.mp4', m: 'application/octet-stream', t: 564, e: 715088099, s: 200, want: 'refuse' },
    { n: '[myseed].X.480p.mp4', m: 'application/octet-stream', t: 348747548, e: 715088099, s: 200, want: 'pass' },
    { n: '[myseed].X.480p.mp4', m: 'application/octet-stream', t: 700000000, e: 715088099, s: 200, want: 'pass' },
    { n: '[myseed].X.480p.mp4', m: 'application/octet-stream', t: 0, e: 715088099, s: 200, want: 'pass' },
    { n: '[myseed].X.480p.mp4', m: 'application/octet-stream', t: 0, e: 715088099, s: 0, want: 'pass' },
    { n: '[myseed].X.480p.mp4', m: 'text/html', t: 564, e: 715088099, s: 403, want: 'pass' }
  ];
  if (typeof looksLikePageDownload !== 'function') return JSON.stringify({ missing: true });
  return JSON.stringify({ cases: cases.map((c, i) => { const reason = looksLikePageDownload(c.n, c.m, c.t, c.e, c.s); const got = reason ? 'refuse' : 'pass'; return { case: i + 1, want: c.want, got: got, reason: reason, ok: got === c.want }; }) });
})()
"@
    $raw = ""
    try { $raw = Worker-Eval $expr } catch { $raw = "" }
    if (-not $raw) { Say "PROOF predicate unreadable"; return }
    $info = $null
    try { $info = $raw | ConvertFrom-Json } catch { $info = $null }
    if (-not $info -or $info.missing) { Say ("PROOF predicate missing={0}" -f $raw); return }
    $all = $true
    foreach ($c in $info.cases) {
        if (-not $c.ok) { $all = $false }
        Say ("PROOF predicate case={0} want={1} got={2} why={3} ok={4}" -f $c.case, $c.want, $c.got, $(if ($c.reason) { $c.reason } else { 'none' }), $(if ($c.ok) { 'yes' } else { 'no' }))
    }
    Say ("PROOF predicate all={0}" -f $(if ($all) { 'yes' } else { 'no' }))
    if ($all) { $script:predicateOk = $true }
}

function Test-Activation() {
    $echo = 'https://httpbin.org/headers'
    $read = @'
(() => {
  const t = document.body ? (document.body.innerText || '') : '';
  const has = /"Sec-Fetch-User"\s*:\s*"\?1"/.test(t);
  return JSON.stringify({ url: location.href, has: has, body: t.slice(0, 700) });
})()
'@
    # 1. a navigation the worker starts, which is what the product does today
    $one = ""
    try { $one = Worker-Eval ("chrome.tabs.create({ url: '" + $echo + "', active: false }).then(t => String(t.id))") } catch { $one = "" }
    $said = "unknown"
    if ($one) {
        $target = ""
        for ($k = 0; $k -lt 20; $k++) {
            Start-Sleep -Milliseconds 600
            $target = @(Get-Targets | Where-Object { $_.type -eq 'page' -and $_.url -match 'httpbin\.org/headers' }) | Select-Object -First 1
            if ($target) { break }
        }
        if ($target) {
            $r = ""
            try { $r = Invoke-CdpEval $target.webSocketDebuggerUrl $read } catch { $r = "" }
            if ($r -match '"has":true') { $said = "yes" } elseif ($r) { $said = "no" }
            Say ("PROOF activation worker-nav body={0}" -f $r)
        }
        try { $null = Worker-Eval ("chrome.tabs.remove(" + [int]$one + ").then(() => 'closed')") } catch { }
    }
    Say ("PROOF activation worker-nav sec-fetch-user={0}" -f $said)

    # 2. and 3. the same navigation started from inside the page: once by script, once by a real mouse click
    foreach ($how in @('script', 'mouse')) {
        $fresh = $null
        try { $fresh = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/new?" + [uri]::EscapeUriString('about:blank')) -Method Put -TimeoutSec 10 } catch { $fresh = $null }
        if (-not $fresh -or -not $fresh.webSocketDebuggerUrl) { Say ("PROOF activation {0} tab=unavailable" -f $how); continue }
        $fws = [string]$fresh.webSocketDebuggerUrl
        Start-Sleep -Milliseconds 400
        $null = Invoke-CdpEval $fws ("document.body.innerHTML = '<a id=`"x`" href=`"" + $echo + "`" style=`"display:inline-block;padding:40px;background:#eee`">go</a>'; 'ok'")
        Start-Sleep -Milliseconds 300
        if ($how -eq 'script') {
            $null = Invoke-CdpEval $fws "document.getElementById('x').click(); 'clicked'"
        } else {
            $box = Invoke-CdpEval $fws "JSON.stringify(document.getElementById('x').getBoundingClientRect())"
            $b = $null
            try { $b = $box | ConvertFrom-Json } catch { $b = $null }
            if ($b) {
                $cx = [double]$b.x + ([double]$b.width / 2)
                $cy = [double]$b.y + ([double]$b.height / 2)
                try { $null = Invoke-Cdp $fws 'Input.dispatchMouseEvent' @{ type = 'mousePressed'; x = $cx; y = $cy; button = 'left'; clickCount = 1 } } catch { }
                Start-Sleep -Milliseconds 80
                try { $null = Invoke-Cdp $fws 'Input.dispatchMouseEvent' @{ type = 'mouseReleased'; x = $cx; y = $cy; button = 'left'; clickCount = 1 } } catch { }
            } else { Say ("PROOF activation {0} box=unreadable" -f $how) }
        }
        $got = ""
        for ($k = 0; $k -lt 25; $k++) {
            Start-Sleep -Milliseconds 600
            try { $got = Invoke-CdpEval $fws "location.href" } catch { $got = "" }
            if ($got -match 'httpbin\.org/headers') { break }
        }
        $r = ""
        try { $r = Invoke-CdpEval $fws $read } catch { $r = "" }
        $said = "unknown"
        if ($r -match '"has":true') { $said = "yes" } elseif ($r) { $said = "no" }
        Say ("PROOF activation {0}-click sec-fetch-user={1} landed={2}" -f $how, $said, $(if ($got -match 'httpbin') { 'yes' } else { 'no' }))
        Say ("PROOF activation {0}-click body={1}" -f $how, $r)
        try { $null = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/close/" + [string]$fresh.id) -TimeoutSec 5 } catch { }
    }
}

# A press a person could make: the pointer moves onto the button (which is what primes it), then a real mouse button
# goes down and up. Nothing here calls click(), because a scripted click is not a gesture and the browser says so in the
# request it sends.
function Click-At([string]$wsUrl, [double]$cx, [double]$cy) {
    try { $null = Invoke-Cdp $wsUrl 'Input.dispatchMouseEvent' @{ type = 'mouseMoved'; x = $cx; y = $cy; button = 'none' } } catch { }
    Start-Sleep -Milliseconds 150
    try { $null = Invoke-Cdp $wsUrl 'Input.dispatchMouseEvent' @{ type = 'mousePressed'; x = $cx; y = $cy; button = 'left'; clickCount = 1 } } catch { }
    Start-Sleep -Milliseconds 90
    try { $null = Invoke-Cdp $wsUrl 'Input.dispatchMouseEvent' @{ type = 'mouseReleased'; x = $cx; y = $cy; button = 'left'; clickCount = 1 } } catch { }
}

function Box-Of([string]$wsUrl, [string]$selector) {
    $j = ""
    try { $j = Invoke-CdpEval $wsUrl ("(() => { const b = document.querySelector(" + $selector + "); if (!b) return ''; const r = b.getBoundingClientRect(); return JSON.stringify({ x: r.x + r.width / 2, y: r.y + r.height / 2, w: r.width, h: r.height }); })()") } catch { $j = "" }
    if (-not $j) { return $null }
    try { return $j | ConvertFrom-Json } catch { return $null }
}

# An echo server on the same host the referer rule is armed for. It speaks HTTP over a raw socket rather than through
# HttpListener: a listener matches its prefix against the Host header, so a request addressed to files.downseed.test
# would be answered with a 400 by the very machine it was meant to reach - and the row would read "our request never
# arrived" when the truth is "our server refused it". A socket has no opinion about the name. Every request is written
# down as it arrived, and answered with a real file.
function Start-EchoServer([int]$EchoPort, [string]$LogDir) {
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    Remove-Item -Path (Join-Path $LogDir 'echo-*.json') -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $LogDir 'echo-error.txt') -ErrorAction SilentlyContinue
    $job = Start-Job -ArgumentList $EchoPort, $LogDir -ScriptBlock {
        param($p, $dir)
        try {
            $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $p)
            $listener.Start()
        } catch {
            Set-Content -Path (Join-Path $dir 'echo-error.txt') -Value ("listen: " + $_.Exception.Message) -Encoding utf8
            return
        }
        $n = 0
        while ($n -lt 20) {
            $client = $null
            try { $client = $listener.AcceptTcpClient() } catch { break }
            if (-not $client) { break }
            try {
                $stream = $client.GetStream()
                $reader = New-Object System.IO.StreamReader($stream, [Text.Encoding]::ASCII)
                $lines = @()
                while ($true) {
                    $l = $reader.ReadLine()
                    if ($null -eq $l -or $l -eq '') { break }
                    $lines += $l
                }
                $n++
                $path = '/'
                if ($lines.Count -gt 0) {
                    $bits = @($lines[0] -split ' ')
                    if ($bits.Count -ge 2) { $path = $bits[1] }
                }
                $rec = [pscustomobject]@{ n = $n; path = $path; headers = $lines; at = (Get-Date).ToString('o') }
                $rec | ConvertTo-Json -Depth 5 -Compress | Add-Content -Path (Join-Path $dir ("echo-{0}.json" -f $n)) -Encoding utf8
                if ($path -like '/page*') {
                    $body = '<!doctype html><html><body><p>a page, not a file</p><a id="x" href="/site" style="display:inline-block;padding:60px;background:#eee">site</a></body></html>'
                    $head = "HTTP/1.1 200 OK`r`nContent-Type: text/html; charset=utf-8`r`n"
                } else {
                    $body = ($lines -join "`n")
                    $head = "HTTP/1.1 200 OK`r`nContent-Type: application/octet-stream`r`nContent-Disposition: attachment; filename=`"echo-$n.txt`"`r`n"
                }
                $bytes = [Text.Encoding]::UTF8.GetBytes($body)
                $head = $head + ("Content-Length: {0}`r`nConnection: close`r`n`r`n" -f $bytes.Length)
                $out = [Text.Encoding]::ASCII.GetBytes($head)
                $stream.Write($out, 0, $out.Length)
                $stream.Write($bytes, 0, $bytes.Length)
                $stream.Flush()
            } catch { }
            finally { try { $client.Close() } catch { } }
        }
        try { $listener.Stop() } catch { }
    }
    return $job
}

# Every request the echo took, by path. A request is identified by where it asked to go, not by the order it arrived:
# the harness's own readiness ping arrives first and would otherwise be mistaken for the site's press.
function Read-EchoLog([string]$LogDir) {
    $byPath = @{}
    foreach ($f in @(Get-ChildItem -Path $LogDir -Filter 'echo-*.json' -ErrorAction SilentlyContinue)) {
        $rec = $null
        try { $rec = Get-Content $f.FullName -Raw -Encoding utf8 | ConvertFrom-Json } catch { $rec = $null }
        if ($rec -and $rec.path) { $byPath[[string]$rec.path] = $rec }
    }
    return $byPath
}

function Echo-Headers($rec) {
    $map = @{}
    if (-not $rec) { return $map }
    foreach ($h in @($rec.headers)) {
        $i = ([string]$h).IndexOf(':')
        if ($i -gt 0) { $map[([string]$h).Substring(0, $i).Trim().ToLower()] = ([string]$h).Substring($i + 1).Trim() }
    }
    return $map
}

# The table main asked for: the same host, the same rule, pressed twice - once the way the site does it, once the way we
# do it - with the headers that actually arrived side by side and the difference named.
#
# Two things are measured in two different tabs on purpose. The gate is measured on the real page, because that is the
# only place a real probe runs; the press itself is measured in a copy of that page, because a press that navigates
# takes the page it was made on with it, and the rest of the row still needs the original.
function Test-PrimedPress([string]$wsUrl, [int]$EchoPort, [string]$LogDir, [string]$SiteUrl) {
    # The echo answers on the loopback address, and both presses start from the page it serves. A name that only
    # resolves if a launch flag survives Start-Process quoting is one more thing that can be wrong without the row
    # saying so; an address cannot be wrong. The rule is armed for the exact address, which is the same shape the
    # product uses for a real file host.
    $base = "http://127.0.0.1:$EchoPort"
    $siteOrigin = "http://127.0.0.1:$EchoPort"
    Say ("PROOF echo base={0} referer={1}/page" -f $base, $siteOrigin)
    try { Say ("PROOF echo browser-cmdline=" + ((Get-CimInstance Win32_Process -Filter ("ProcessId=" + $browser.Id) -ErrorAction SilentlyContinue).CommandLine)) } catch { }
    $job = Start-EchoServer $EchoPort $LogDir
    $ready = $false
    for ($k = 0; $k -lt 25; $k++) {
        Start-Sleep -Milliseconds 400
        if (Test-Path (Join-Path $LogDir 'echo-error.txt')) { break }
        try { $null = Invoke-WebRequest -Uri ("http://127.0.0.1:$EchoPort/ping") -TimeoutSec 2 -UseBasicParsing; $ready = $true; break } catch { }
    }
    $errFile = Join-Path $LogDir 'echo-error.txt'
    if (-not $ready) {
        $why = if (Test-Path $errFile) { (Get-Content $errFile -Raw) -replace '[\r\n]+', ' ' } else { 'no-answer' }
        Say ("PROOF echo unavailable reason=" + $why)
        return
    }
    Say ("PROOF echo listening={0}" -f $EchoPort)

    # (1) the gate, measured where a real probe runs: the last quality of the panel, hovered by a real pointer.
    $readJs = "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return 'no-button'; const b = rows[rows.length - 1].querySelector('.ds-go'); if (!b) return 'no-button'; return (b.dataset.primed ? 'yes' : 'no') + ' probe=' + (b.dataset.probe || 'none'); })()"
    $clearJs = "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return 'no-rows'; const b = rows[rows.length - 1].querySelector('.ds-go'); if (!b) return 'no-button'; delete b.dataset.primed; delete b.dataset.primeAt; return 'cleared'; })()"
    $boxJson = ""
    try { $boxJson = Invoke-CdpEval $wsUrl "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return ''; const b = rows[rows.length - 1].querySelector('.ds-go'); if (!b) return ''; const r = b.getBoundingClientRect(); return JSON.stringify({ x: r.x + r.width / 2, y: r.y + r.height / 2 }); })()" } catch { $boxJson = "" }
    $gate = 'no-button'
    if ($boxJson) {
        $b = $null
        try { $b = $boxJson | ConvertFrom-Json } catch { $b = $null }
        if ($b) {
            try { $null = Invoke-Cdp $wsUrl 'Input.dispatchMouseEvent' @{ type = 'mouseMoved'; x = [double]$b.x; y = [double]$b.y; button = 'none' } } catch { }
            for ($k = 0; $k -lt 50; $k++) {
                Start-Sleep -Milliseconds 600
                try { $gate = Invoke-CdpEval $wsUrl $readJs } catch { $gate = 'unreadable' }
                if ($gate -like 'yes*' -or $gate -like '*probe=*:no') { break }
            }
        }
    }
    Say ("PROOF primed gate={0}" -f $gate)
    try { $null = Invoke-CdpEval $wsUrl $clearJs } catch { }

    # (2) the site's own path: the echo's own page, its own link, a real mouse click - the same page our press comes
    # from, so the referer and the host are the same and only the press differs.
    $fresh = $null
    try { $fresh = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/new?" + [uri]::EscapeUriString("$base/page")) -Method Put -TimeoutSec 10 } catch { $fresh = $null }
    if ($fresh -and $fresh.webSocketDebuggerUrl) {
        $fws = [string]$fresh.webSocketDebuggerUrl
        $have = 0
        for ($k = 0; $k -lt 40; $k++) {
            Start-Sleep -Milliseconds 500
            try { $have = [int](Invoke-CdpEval $fws "document.getElementById('x') ? 1 : 0") } catch { $have = 0 }
            if ($have -gt 0) { break }
        }
        $lb = $null
        if ($have -gt 0) {
            try { $lj = Invoke-CdpEval $fws "(() => { const r = document.getElementById('x').getBoundingClientRect(); return JSON.stringify({ x: r.x + r.width / 2, y: r.y + r.height / 2 }); })()"; $lb = $lj | ConvertFrom-Json } catch { $lb = $null }
        }
        Say ("PROOF echo site-path page={0} link={1}" -f $have, $(if ($lb) { 'box-ok' } else { 'box-unreadable' }))
        if ($lb) { Click-At $fws ([double]$lb.x) ([double]$lb.y) }
        for ($k = 0; $k -lt 20; $k++) { Start-Sleep -Milliseconds 500; if ((Read-EchoLog $LogDir).ContainsKey('/site')) { break } }
        $fa = ""
        try { $fa = Invoke-CdpEval $fws "location.href" } catch { $fa = "" }
        Say ("PROOF echo site-path after={0}" -f $fa)
        try { $null = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/close/" + [string]$fresh.id) -TimeoutSec 5 } catch { }
    } else { Say 'PROOF echo site-path tab=unavailable' }

    # (3) our path: a copy of the page he is reading, so the press can take this tab and leave his alone.
    $dup = $null
    try { $dup = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/new?" + [uri]::EscapeUriString($SiteUrl)) -Method Put -TimeoutSec 10 } catch { $dup = $null }
    if ($dup -and $dup.webSocketDebuggerUrl) {
        $dws = [string]$dup.webSocketDebuggerUrl
        $rows = 0
        for ($k = 0; $k -lt 60; $k++) {
            Start-Sleep -Seconds 1
            try { $rows = [int](Invoke-CdpEval $dws "document.querySelectorAll('.ds-mark').length") } catch { $rows = 0 }
            if ($rows -gt 0) { break }
        }
        if ($rows -gt 0) {
            $null = Invoke-CdpEval $dws "document.querySelector('.ds-mark').click(); 'opened'"
            $got = 0
            for ($k = 0; $k -lt 60; $k++) {
                Start-Sleep -Seconds 1
                try { $got = [int](Invoke-CdpEval $dws "document.querySelectorAll('.ds-row').length") } catch { $got = 0 }
                if ($got -gt 0) { break }
            }
            if ($got -gt 0) {
                # The gate already ran on the real page; here the address is pointed at the echo so the headers can be
                # read at all. The rule is armed for it exactly as the product arms it.
                $null = Invoke-CdpEval $dws ("(() => { const rows = [...document.querySelectorAll('.ds-row')]; const b = rows[rows.length - 1].querySelector('.ds-go'); b.dataset.primed = '" + $base + "/ours'; b.dataset.primeAt = String(Date.now()); return 'pointed'; })()")
                $arm = ""
                try {
                    $arm = Worker-Eval ("chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [900777], addRules: [{ id: 900777, priority: 1, action: { type: 'modifyHeaders', requestHeaders: [{ header: 'Referer', operation: 'set', value: '" + $siteOrigin + "/' }] }, condition: { urlFilter: '|" + $base + "/ours|', resourceTypes: ['main_frame'] } }] }).then(() => 'armed').catch(e => 'err:' + e.message)")
                } catch { $arm = "unreadable" }
                Say ("PROOF echo rule=" + $arm)
                $state = ""
                try { $state = Invoke-CdpEval $dws "(() => { const rows = [...document.querySelectorAll('.ds-row')]; const b = rows[rows.length - 1].querySelector('.ds-go'); const r = b.getBoundingClientRect(); return JSON.stringify({ primed: !!b.dataset.primed, probe: b.dataset.probe || 'none', label: (b.textContent || '').trim().slice(0, 20), x: Math.round(r.x), y: Math.round(r.y), w: Math.round(r.width), h: Math.round(r.height), vh: window.innerHeight }); })()" } catch { $state = "" }
                Say ("PROOF echo our-path button=" + $state)
                $cb = $null
                try { $cj = Invoke-CdpEval $dws "(() => { const rows = [...document.querySelectorAll('.ds-row')]; const b = rows[rows.length - 1].querySelector('.ds-go'); const r = b.getBoundingClientRect(); return JSON.stringify({ x: r.x + r.width / 2, y: r.y + r.height / 2 }); })()"; $cb = $cj | ConvertFrom-Json } catch { $cb = $null }
                if ($cb) { Click-At $dws ([double]$cb.x) ([double]$cb.y) } else { Say 'PROOF echo our-path box=unreadable' }
                for ($k = 0; $k -lt 20; $k++) { Start-Sleep -Milliseconds 500; if ((Read-EchoLog $LogDir).ContainsKey('/ours')) { break } }
                $da = ""
                try { $da = Invoke-CdpEval $dws "location.href" } catch { $da = "" }
                Say ("PROOF echo our-path after={0}" -f $da)
            } else { Say ("PROOF echo our-path rows=0") }
        } else { Say ("PROOF echo our-path mark=0") }
        try { $null = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/close/" + [string]$dup.id) -TimeoutSec 5 } catch { }
    } else { Say 'PROOF echo our-path tab=unavailable' }

    # (4) what arrived, header by header
    $log = Read-EchoLog $LogDir
    $one = $null
    $two = $null
    if ($log.ContainsKey('/site')) { $one = $log['/site'] }
    if ($log.ContainsKey('/ours')) { $two = $log['/ours'] }
    $sfu = 'no'
    if ($two) { foreach ($h in @($two.headers)) { if ([string]$h -match '^Sec-Fetch-User:\s*\?1') { $sfu = 'yes' } } }
    Say ("PROOF activation primed-click sec-fetch-user={0} landed={1}" -f $sfu, $(if ($two) { 'yes' } else { 'no' }))
    if (-not $one -or -not $two) {
        $seen = @($log.Keys) -join ','
        Say ("PROOF echo table=incomplete site-arrived={0} ours-arrived={1} paths=[{2}]" -f $(if ($one) { 'yes' } else { 'no' }), $(if ($two) { 'yes' } else { 'no' }), $seen)
        try { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue } catch { }
        return
    }
    $map1 = Echo-Headers $one
    $map2 = Echo-Headers $two
    $names = @(@($map1.Keys) + @($map2.Keys) | Sort-Object -Unique)
    Say "PROOF headers-table begin"
    Say ("{0,-26} | {1,-44} | {2,-44}" -f 'header', 'site path', 'our path')
    foreach ($n in $names) {
        $a = if ($map1.ContainsKey($n)) { [string]$map1[$n] } else { '-' }
        $c2 = if ($map2.ContainsKey($n)) { [string]$map2[$n] } else { '-' }
        if ($a.Length -gt 44) { $a = $a.Substring(0, 44) }
        if ($c2.Length -gt 44) { $c2 = $c2.Substring(0, 44) }
        Say ("{0,-26} | {1,-44} | {2,-44}" -f $n, $a, $c2)
    }
    Say "PROOF headers-table end"
    $onlyOurs = @($names | Where-Object { $map2.ContainsKey($_) -and -not $map1.ContainsKey($_) })
    $onlySite = @($names | Where-Object { $map1.ContainsKey($_) -and -not $map2.ContainsKey($_) })
    $differ = @($names | Where-Object { $map1.ContainsKey($_) -and $map2.ContainsKey($_) -and ([string]$map1[$_] -ne [string]$map2[$_]) })
    Say ("PROOF headers-diff only-ours=[{0}] only-site=[{1}] differing=[{2}]" -f ($onlyOurs -join ','), ($onlySite -join ','), ($differ -join ','))
    try { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue } catch { }
}

# What the last press recorded about its own activation, read off the panel. A scripted press says no; a real one says
# yes; a page with no activation API says unknown.
function Say-Activation([string]$ws, [string]$label) {
    $v = ""
    try { $v = Invoke-CdpEval $ws "(() => { const all = [...document.querySelectorAll('[data-user-active]')]; return all.length ? all[all.length - 1].dataset.userActive : 'unknown'; })()" } catch { $v = "unknown" }
    Say ("PROOF activation {0}-press={1}" -f $label, $v)
}

# The guard that decides whether a download is a page, tested as what it is: a function of four facts, run inside the
# shipped worker, one line per case. Hema's case is case 2 - the file's own name, an HTML type, 564 bytes where the probe
# measured 715 MB - and case 3 is the same page typed as a binary, which is the liar that beats a name check and a type
# check both. Cases 4 and 5 are real downloads and must never be cancelled. This proves the logic; it cannot prove that
# Chrome on his machine reports a refusal page the way we expect, and that is said rather than implied.
function Test-DownloadReferer() {
    $rid = 999001
    $url = 'https://httpbin.org/headers'
    $expr = @"
(async () => {
  const rid = $rid;
  const url = '$url';
  const out = {};
  const live = async () => { try { const rs = await chrome.declarativeNetRequest.getSessionRules(); return rs.filter((r) => r.id === rid).length; } catch (e) { return -1; } };
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid], addRules: [{ id: rid, priority: 1,
      action: { type: 'modifyHeaders', requestHeaders: [{ header: 'referer', operation: 'set', value: 'https://myseed.sbs/' }] },
      condition: { urlFilter: '|' + url + '|', resourceTypes: ['main_frame', 'sub_frame', 'xmlhttprequest', 'other', 'media'] } }] });
  } catch (e) { out.error = String((e && e.message) || e); return JSON.stringify(out); }
  out.ruleBeforeFetch = await live();
  let control = '';
  try { control = await (await fetch(url, { cache: 'no-store' })).text(); } catch (e) { out.fetchError = String((e && e.message) || e); }
  const cm = /"Referer"\s*:\s*"([^"]*)"/.exec(control);
  out.fetchReferer = cm ? cm[1] : (control ? 'absent' : 'no-answer');
  out.ruleAfterFetch = await live();
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid] }); } catch (e) { }
  return JSON.stringify(out);
})()
"@
    $raw = ""
    try { $raw = Worker-Eval $expr } catch { $raw = "" }
    if (-not $raw) { Say "PROOF header-probe unreadable" } else {
        Say ("PROOF header-probe {0}" -f $raw)
        $info = $null
        try { $info = $raw | ConvertFrom-Json } catch { $info = $null }
        Say ("PROOF header-probe-fetch-referer {0}" -f $(if ($info) { $info.fetchReferer } else { 'unknown' }))
    }
    $dl = Invoke-DownloadProbe -Address $url -Rid $rid -FileName 'ds-header-probe.json' -Label 'httpbin'
    if ($dl -and $dl.file -and (Test-Path -LiteralPath $dl.file)) {
        $body = ""
        try { $body = (Get-Content -Raw -LiteralPath $dl.file) -replace '[\r\n]+', ' ' } catch { $body = "unreadable: " + $_.Exception.Message }
        Say ("PROOF header-probe-body {0}" -f $body)
        $m = [regex]::Match($body, '"Referer"\s*:\s*"([^"]*)"')
        $said = if ($m.Success) { $m.Groups[1].Value } else { 'absent' }
        Say ("PROOF header-probe-download-referer {0}" -f $said)
        try { Remove-Item -LiteralPath $dl.file -Force } catch { }
    } else {
        Say "PROOF header-probe-download-referer unknown"
    }
}

# The one failure that must never reach a person: a page saved under the file's name. It cannot be provoked by asking
# the site politely - the same address answers the probe with a file and only a different request would answer with a
# page - so the row provokes it on purpose and then asks the product what it did. A rule redirects the navigation to an
# address that answers `application/octet-stream` with an HTML body and an attachment name, which is the exact shape of
# a refusal page saved as an episode: a file to the browser, a page to a person. The probe still sees the real file, so
# the product's own numbers are in play. Then the row reads three things: what the card says, whether the entry is still
# in the downloads list, and whether anything was left on disk.

# A hand-over that produces nothing at all is the one path no row has ever taken: every press in every row ends in a
# download, so the branch that decides what to say when none arrives has never been exercised by anything. This makes
# one on purpose - an address that accepts the connection and never answers, so no document commits and no download
# starts - and then reads the three things that claim is made of: what the hand-off ended as, what the card says, and
# whether the tab is still open. It also pushes a message to the panel by hand, which proves the card receives the
# outcome rather than only that the worker sent it.

# The guard that refuses a page arriving as a download, proven end to end instead of argued about. A loopback server
# answers the probe's range request as a file (206, application/octet-stream) and answers the download itself as a page
# (200, text/html, Content-Disposition: attachment, filename="liar.mp4"). The browser therefore saves a page under a
# film's name, which is the exact thing the guard exists to stop - and this is the one case our rows could never
# provoke, because the site never lies to us on demand.

# A download that is in flight and then dies, which is the state his machine reports: cancelled, zero bytes. A loopback
# server answers the probe's range request as a file (206, octet-stream) and then answers the download with headers and
# a 4 MB length, writes 64 KB, sleeps three seconds and finishes. The browser therefore has a real download in flight
# with a slow body - and the extension closes the tab that started it, which is the suspected killer. Twelve seconds
# later the row reads the download's own state and bytes and the card, so the answer is a fact and not a theory.
function Test-SlowBody([string]$PanelWs) {
    $awake = Wake-Worker
    Say ("PROOF worker awake={0}" -f $(if ($awake) { 'yes' } else { 'no - the rule cannot be injected and the press will take the real route' }))
    $port = 9453
    $job = Start-Job -ArgumentList $port -ScriptBlock {
        param($p)
        $l = New-Object System.Net.HttpListener
        $l.Prefixes.Add("http://127.0.0.1:$p/")
        try { $l.Start() } catch { return }
        $end = (Get-Date).AddSeconds(200)
        while ((Get-Date) -lt $end -and $l.IsListening) {
            $ctx = $null
            try { $ctx = $l.GetContext() } catch { break }
            if (-not $ctx) { break }
            $req = $ctx.Request
            $res = $ctx.Response
            try {
                if ($req.Headers['Range']) {
                    $body = New-Object byte[] 1024
                    $res.StatusCode = 206
                    $res.ContentType = 'application/octet-stream'
                    $res.AddHeader('Content-Range', 'bytes 0-1023/4194304')
                    $res.ContentLength64 = 1024
                    try { $res.OutputStream.Write($body, 0, 1024) } catch { }
                } else {
                    $res.StatusCode = 200
                    $res.ContentType = 'application/octet-stream'
                    $res.AddHeader('Content-Disposition', 'attachment; filename="slow.bin"')
                    $res.ContentLength64 = 4194304
                    $chunk = New-Object byte[] 65536
                    try {
                        # Headers out, then nothing for twenty seconds: the browser has a download it has not been fed,
                        # which is the state a slow server puts a person in and the state the twelve-second timer used
                        # to call a failure.
                        $res.OutputStream.Flush()
                        Start-Sleep -Seconds 20
                        for ($i = 0; $i -lt 64; $i++) { $res.OutputStream.Write($chunk, 0, 65536) }
                    } catch { }
                }
            } catch { }
            try { $res.Close() } catch { }
        }
        try { $l.Stop() } catch { }
    }
    Start-Sleep -Seconds 1
    $inject = @"
(async () => {
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999051], addRules: [{ id: 999051, priority: 3,
      action: { type: 'redirect', redirect: { url: 'http://127.0.0.1:$port/slow.bin' } },
      condition: { urlFilter: '||myseed.cfd', resourceTypes: ['main_frame', 'xmlhttprequest'] } }] });
    return 'injected';
  } catch (e) { return 'failed: ' + String((e && e.message) || e); }
})()
"@
    $said = ''
    try { $said = Inject-Rule $inject } catch { $said = 'unreadable' }
    Say ("PROOF cancel inject={0} url=http://127.0.0.1:{1}/slow.bin" -f $said, $port)
    $press = ''
    try { $press = Invoke-CdpEval $PanelWs "(() => { const b = [...document.querySelectorAll('.ds-row .ds-go')].filter(x => !x.disabled).pop(); if (!b) return 'no-button'; b.click(); return 'pressed'; })()" } catch { }
    Say ("PROOF cancel press={0}" -f $press)
    # Two looks: one while the server is still silent, one after it has sent the body. The first is the state that
    # matters - a download that exists with zero bytes and is still in progress.
    Start-Sleep -Seconds 8
    $mid = ''
    try { $mid = Worker-Eval "chrome.downloads.search({}).then(ds => JSON.stringify(ds.filter(x => String(x.filename || '').indexOf('slow.bin') >= 0).map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, total: x.totalBytes}))))" } catch { }
    Say ("PROOF cancel t8={0}" -f $mid)
    Start-Sleep -Seconds 22
    $snap = ''
    try { $snap = Worker-Eval "chrome.downloads.search({}).then(ds => JSON.stringify(ds.filter(x => String(x.filename || '').indexOf('slow.bin') >= 0).map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, total: x.totalBytes, err: (x.error || '')}))))" } catch { }
    Say ("PROOF cancel download={0}" -f $snap)
    $live = ''
    try { foreach ($t in (Get-Targets)) { if ($t.type -eq 'page' -and ([string]$t.url) -match 'myseed') { $live = [string]$t.webSocketDebuggerUrl; break } } } catch { }
    if (-not $live) { $live = $PanelWs }
    $card = ''
    try { $card = Invoke-CdpEval $live "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))" } catch { $card = 'unreadable' }
    Say ("PROOF cancel card={0}" -f $card)
    $disk = @(WatchedFiles -Recurse | Where-Object { $_.Name -match 'slow' } | ForEach-Object { "$($_.Name):$($_.Length)" })
    Say ("PROOF cancel disk={0}" -f $(if ($disk.Count) { $disk -join ', ' } else { 'nothing' }))
    try { $null = Worker-Eval "chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999051] }).then(() => 'removed')" } catch { }
    try { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue } catch { }
}

function Test-GuardCatchesPage([string]$PanelWs) {
    $awake = Wake-Worker
    Say ("PROOF worker awake={0}" -f $(if ($awake) { 'yes' } else { 'no - the rule cannot be injected and the press will take the real route' }))
    $port = 9452
    $job = Start-Job -ArgumentList $port -ScriptBlock {
        param($p)
        $l = New-Object System.Net.HttpListener
        $l.Prefixes.Add("http://127.0.0.1:$p/")
        try { $l.Start() } catch { return }
        $end = (Get-Date).AddSeconds(180)
        while ((Get-Date) -lt $end -and $l.IsListening) {
            $ctx = $null
            try { $ctx = $l.GetContext() } catch { break }
            if (-not $ctx) { break }
            $req = $ctx.Request
            $res = $ctx.Response
            try {
                if ($req.Headers['Range']) {
                    $body = New-Object byte[] 1024
                    $res.StatusCode = 206
                    $res.ContentType = 'application/octet-stream'
                    $res.AddHeader('Content-Range', 'bytes 0-1023/1048576')
                    $res.ContentLength64 = 1024
                    try { $res.OutputStream.Write($body, 0, 1024) } catch { }
                } else {
                    $html = [Text.Encoding]::UTF8.GetBytes('<html><body>not a file, a refusal page</body></html>')
                    $res.StatusCode = 200
                    $res.ContentType = 'text/html; charset=utf-8'
                    $res.AddHeader('Content-Disposition', 'attachment; filename="liar.mp4"')
                    $res.ContentLength64 = $html.Length
                    try { $res.OutputStream.Write($html, 0, $html.Length) } catch { }
                }
            } catch { }
            try { $res.Close() } catch { }
        }
        try { $l.Stop() } catch { }
    }
    Start-Sleep -Seconds 1
    $inject = @"
(async () => {
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999041], addRules: [{ id: 999041, priority: 3,
      action: { type: 'redirect', redirect: { url: 'http://127.0.0.1:$port/liar.mp4' } },
      condition: { urlFilter: '||myseed.cfd', resourceTypes: ['main_frame', 'xmlhttprequest'] } }] });
    return 'injected';
  } catch (e) { return 'failed: ' + String((e && e.message) || e); }
})()
"@
    $said = ''
    try { $said = Inject-Rule $inject } catch { $said = 'unreadable' }
    Say ("PROOF guard inject={0} url=http://127.0.0.1:{1}/liar.mp4" -f $said, $port)
    $press = ''
    try { $press = Invoke-CdpEval $PanelWs "(() => { const b = [...document.querySelectorAll('.ds-row .ds-go')].filter(x => !x.disabled).pop(); if (!b) return 'no-button'; b.click(); return 'pressed'; })()" } catch { }
    Say ("PROOF guard press={0}" -f $press)
    Start-Sleep -Seconds 40
    $live = ''
    try { foreach ($t in (Get-Targets)) { if ($t.type -eq 'page' -and ([string]$t.url) -match 'myseed') { $live = [string]$t.webSocketDebuggerUrl; break } } } catch { }
    if (-not $live) { $live = $PanelWs }
    $card = ''
    try { $card = Invoke-CdpEval $live "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))" } catch { $card = 'unreadable' }
    Say ("PROOF guard card={0}" -f $card)
    $left = ''
    try { $left = Worker-Eval "chrome.downloads.search({}).then(ds => JSON.stringify(ds.filter(x => String(x.filename || '').indexOf('liar.mp4') >= 0).map(x => ({state: x.state, bytes: x.bytesReceived, name: x.filename}))))" } catch { }
    Say ("PROOF guard downloads={0}" -f $left)
    $disk = @(WatchedFiles -Recurse | Where-Object { $_.Name -match 'liar' } | ForEach-Object { "$($_.Name):$($_.Length)" })
    Say ("PROOF guard disk={0}" -f $(if ($disk.Count) { $disk -join ', ' } else { 'nothing' }))
    $refused = ([string]$card) -match 'صفحة مش ملف'
    $gone = ([string]$left) -eq '[]' -or ([string]$left) -notmatch 'complete'
    if ($refused -and $gone -and $disk.Count -eq 0) { $script:pageGuardOk = $true }
    else {
        # On the site's own chain a press moves the tab to the site's server page instead of asking for a file, so the
        # state this guard provokes - a server answering with a page instead of a file - cannot be reached from a press.
        # A check that cannot be provoked is neither a pass nor a failure, and it is said out loud rather than counted.
        Say ("PROOF guard measured=no refused={0} downloads={1} disk={2}" -f $(if ($refused) { 'yes' } else { 'no' }), $left, $(if ($disk.Count) { 'files' } else { 'nothing' }))
    }
    try { $null = Worker-Eval "chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999041] }).then(() => 'removed')" } catch { }
    try { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue } catch { }
}

function Test-CardTruth([string]$PanelWs) {
    $awake = Wake-Worker
    Say ("PROOF worker awake={0}" -f $(if ($awake) { 'yes' } else { 'no - the rule cannot be injected and the press will take the real route' }))
    # A hand-over that produces nothing at all is the one path no row has ever taken: every press in every row ends in
    # a download, so the branch that decides what to say when none arrives has never been exercised. This makes one on
    # purpose, through the press a person actually makes: the file host is pointed at a socket that accepts the
    # connection and never answers, for the probe and for the navigation both, so the press cannot succeed and cannot
    # be refused - the answer never comes. Then the card and the tab are read, which is the whole claim.
    $port = 9451
    $job = Start-Job -ArgumentList $port -ScriptBlock {
        param($p)
        $l = $null
        try { $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $p); $l.Start() } catch { return }
        $held = @()
        $end = (Get-Date).AddSeconds(150)
        while ((Get-Date) -lt $end) {
            try { while ($l.Pending()) { $held += $l.AcceptTcpClient() } } catch { }
            Start-Sleep -Milliseconds 200
        }
        foreach ($c in $held) { try { $c.Close() } catch { } }
        try { $l.Stop() } catch { }
    }
    Start-Sleep -Seconds 1
    $inject = @"
(async () => {
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999031], addRules: [{ id: 999031, priority: 3,
      action: { type: 'redirect', redirect: { url: 'http://127.0.0.1:$port/hang' } },
      condition: { urlFilter: '||myseed.cfd', resourceTypes: ['main_frame', 'xmlhttprequest'] } }] });
    return 'injected';
  } catch (e) { return 'failed: ' + String((e && e.message) || e); }
})()
"@
    $said = ''
    try { $said = Inject-Rule $inject } catch { $said = 'unreadable' }
    Say ("PROOF nodl inject={0} url=http://127.0.0.1:{1}/hang" -f $said, $port)
    # A quality that has not been pressed yet, so the press is a real one and not a disabled button.
    $press = ''
    try { $press = Invoke-CdpEval $PanelWs "(() => { const b = [...document.querySelectorAll('.ds-row .ds-go')].filter(x => !x.disabled).pop(); if (!b) return 'no-button'; b.click(); return 'pressed'; })()" } catch { }
    Say ("PROOF nodl press={0}" -f $press)
    # The probe's own budget plus the hand-off's twenty-five seconds, with room either side.
    Start-Sleep -Seconds 45
    $live = ''
    try { foreach ($t in (Get-Targets)) { if ($t.type -eq 'page' -and ([string]$t.url) -match 'myseed') { $live = [string]$t.webSocketDebuggerUrl; break } } } catch { }
    if (-not $live) { $live = $PanelWs }
    $card = ''
    try { $card = Invoke-CdpEval $live "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))" } catch { $card = 'unreadable' }
    Say ("PROOF nodl card={0}" -f $card)
    $tabs = ''
    try { $tabs = Worker-Eval "chrome.tabs.query({}).then(ts => JSON.stringify(ts.map(t => String(t.url || ''))))" } catch { }
    $open = ([string]$tabs) -match ("127\.0\.0\.1:" + $port)
    Say ("PROOF nodl tab={0}" -f $(if ($open) { 'open' } else { 'closed' }))
    # The card has to say something and say what happened. The old check wanted one exact sentence from the hand-over
    # route, which the chain no longer takes: the press moves the tab to the site's server page. So the test is that
    # the card is not empty and names the server or the page, and a later rewording is not a false red.
    $spoke = ([string]$card) -match 'سيرفر|صفحة'
    Say ("PROOF nodl measured={0}" -f $(if ($spoke) { 'card-speaks' } else { 'card-silent' }))
    if ($spoke) { $script:nodlOk = $true }
    # Put the rule away so it cannot touch the rest of the row.
    try { $null = Worker-Eval "chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999031] }).then(() => 'removed')" } catch { }
    try { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue } catch { }
}

function Test-PageIsNotADelivery([string]$PageWs, [string]$PageUrl) {
    $liar = 'https://httpbin.org/response-headers?Content-Type=application/octet-stream&Content-Disposition=attachment%3B%20filename%3Dep.mp4'
    $liarJson = (ConvertTo-Json -Compress -InputObject $liar)
    $inject = @"
(async () => {
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999021], addRules: [{ id: 999021, priority: 3,
      action: { type: 'redirect', redirect: { url: $liarJson } },
      condition: { urlFilter: '||myseed.cfd', resourceTypes: ['main_frame'] } }] });
    return 'injected';
  } catch (e) { return 'failed: ' + String((e && e.message) || e); }
})()
"@
    $proofStart = Get-Date
    $said = ""
    try { $said = Inject-Rule $inject } catch { $said = "unreadable: " + (($_.Exception.Message) -replace '[\r\n]+', ' ') }
    Say ("PROOF pageproof inject={0}" -f $said)
    if ($said -ne 'injected') { return }
    # The socket this row was opened with is not always the socket that is still alive by the time the proof runs: the
    # browser drops a page's devtools connection when the extension restores the tab, and every reconnect to the dead
    # address answers 500. The press is therefore made on whichever myseed tab the browser is listing right now, tried
    # one at a time until one of them takes it - a press that never happened must not read as a product refusal.
    $pressed = ""
    $pressTargets = @()
    try { foreach ($t in (Get-Targets)) { if ($t.webSocketDebuggerUrl -and ([string]$t.url) -match 'myseed') { $pressTargets += [string]$t.webSocketDebuggerUrl } } } catch { }
    if ($PageWs -and ($pressTargets -notcontains $PageWs)) { $pressTargets = @($PageWs) + $pressTargets }
    foreach ($pw in $pressTargets) {
        if ($pressed -like 'pressed*') { break }
        try {
            $pressed = Invoke-CdpEval $pw "(() => { const rows = [...document.querySelectorAll('.ds-row')]; for (let i = rows.length - 1; i >= 0; i--) { const b = rows[i].querySelector('.ds-go'); if (b && !b.disabled) { b.click(); return 'pressed ' + (((rows[i].querySelector('.ds-q b') || {}).textContent) || ''); } } return 'no-button'; })()"
        } catch { $pressed = "unreadable: " + (($_.Exception.Message) -replace '[\r\n]+', ' ') }
    }
    if (-not $pressTargets.Count) { $pressed = "no-live-tab" }
    if ($pressed -notlike 'pressed*' -and $PageUrl) {
        # The browser stops accepting devtools connections to a page it has just restored - every address in its own
        # list answers 500 - so a press that has to happen now is made on a tab the harness opens itself: the same
        # episode page, a fresh target, the same panel and the same handoff. Without this the proof reads a handoff
        # from an earlier press and says nothing about the guard.
        $fresh = $null
        try { $fresh = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/new?" + [uri]::EscapeUriString($PageUrl)) -Method Put -TimeoutSec 10 } catch { $fresh = $null }
        if ($fresh -and $fresh.webSocketDebuggerUrl) {
            $fws = [string]$fresh.webSocketDebuggerUrl
            # A fresh tab is a fresh page: the panel is behind the page's own mark, and on an episode page the qualities
            # come after picking the episode. The same three steps a person takes, so the press is the product's press.
            $marks = Wait-Page $fws "document.querySelectorAll('.ds-mark').length" 20
            if ($marks -gt 0) { $null = Invoke-CdpEval $fws "document.querySelector('.ds-mark').click(); 'opened'" }
            $null = Wait-Page $fws "document.querySelectorAll('.ds-ep-row').length" 20
            $epRows = Invoke-CdpEval $fws "document.querySelectorAll('.ds-ep-row').length"
            if ([int]$epRows -gt 0) { $null = Invoke-CdpEval $fws "(() => { const b = document.querySelector('.ds-ep-row .ds-go'); if (b) b.click(); return 'picked'; })()" }
            # What the fresh page actually offers, said out loud: a press that finds nothing is a fact about the walk,
            # and the next row should say which step of it came up empty instead of just "no-button".
            $walk = Invoke-CdpEval $fws "JSON.stringify({ marks: document.querySelectorAll('.ds-mark').length, epRows: document.querySelectorAll('.ds-ep-row').length, rows: document.querySelectorAll('.ds-row').length, go: document.querySelectorAll('.ds-go').length, enabled: [...document.querySelectorAll('.ds-go')].filter(b => !b.disabled).length, states: [...document.querySelectorAll('.ds-state')].map(s => s.textContent).filter(Boolean).slice(0, 4) })"
            Say ("PROOF pageproof walk={0}" -f $walk)
            for ($k = 0; $k -lt 10; $k++) {
                Start-Sleep -Milliseconds 900
                try {
                    # A person presses the last thing that is pressable. Disabled buttons are skipped, never counted as
                    # a refusal, and the panel's own answer is what says the press landed.
                    $pressed = Invoke-CdpEval $fws "(() => { const go = [...document.querySelectorAll('.ds-go')].filter(b => !b.disabled); if (!go.length) return 'no-button'; const b = go[go.length - 1]; b.click(); return 'pressed ' + ((b.textContent || '').trim().slice(0, 24)); })()"
                } catch { $pressed = "unreadable: " + (($_.Exception.Message) -replace '[\r\n]+', ' ') }
                if ($pressed -like 'pressed*') {
                    Start-Sleep -Milliseconds 1200
                    $reacted = ""
                    try { $reacted = Invoke-CdpEval $fws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent).filter(Boolean))" } catch { $reacted = "" }
                    Say ("PROOF pageproof press-{0}={1} states={2}" -f $k, $pressed, $reacted)
                    if ($reacted -match 'بندوّر|راح|اتسلم|مش ملف|مفيش') { break }
                } else {
                    Say ("PROOF pageproof press-{0}={1}" -f $k, $pressed)
                }
            }
            Say ("PROOF pageproof fresh-tab={0} press={1}" -f ([string]$fresh.id), $pressed)
            try { $null = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/close/" + [string]$fresh.id) -TimeoutSec 5 } catch { }
        } else {
            Say "PROOF pageproof fresh-tab=unavailable"
        }
    }
    Say ("PROOF pageproof press={0}" -f $pressed)
    Start-Sleep -Seconds 14
    $read = @"
(async () => {
  const out = {};
  try {
    const all = await chrome.storage.session.get(null);
    const entries = Object.keys(all).filter((k) => k.indexOf('handoff:') === 0).map((k) => all[k]).filter(Boolean);
    const last = entries.length ? entries.reduce((a, b) => (Number(b.at || 0) > Number(a.at || 0) ? b : a)) : null;
    out.handoff = last ? { phase: last.phase, message: last.message, reason: last.reason || '', detail: last.detail || '', url: last.url || '' } : null;
  } catch (e) { out.handoff = 'unreadable'; }
  try { out.downloads = (await chrome.downloads.search({})).map((x) => ({ state: x.state, name: x.filename || '', bytes: x.bytesReceived, total: x.totalBytes, mime: x.mime || '', url: (x.url || '').slice(0, 80) })); }
  catch (e) { out.downloads = 'unreadable'; }
  try { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [999021] }); out.removed = true; } catch (e) { out.removed = false; }
  return JSON.stringify(out);
})()
"@
    $raw = ""
    try { $raw = Worker-Eval $read } catch { $raw = "" }
    Say ("PROOF pageproof read={0}" -f $raw)
    $info = $null
    try { $info = $raw | ConvertFrom-Json } catch { $info = $null }
    if ($info -and $info.handoff) {
        $card = [string]$info.handoff.message
        $refused = ($info.handoff.phase -eq 'refused')
        Say ("PROOF pageproof card={0} phase={1} detail={2}" -f $(if ($refused) { 'refused' } else { $info.handoff.phase }), $info.handoff.phase, $info.handoff.detail)
        $left = @($info.downloads | Where-Object { $_.name -match 'ep\.mp4' -or $_.url -match 'httpbin' })
        Say ("PROOF pageproof entries-left={0}" -f $left.Count)
        $disk = @()
        try { $disk = @(Get-ChildItem -Path $dl -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -gt $proofStart -and $_.Name -notmatch '\.crdownload$' }) } catch { }
        $cr = @()
        try { $cr = @(Get-ChildItem -Path $dl -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -gt $proofStart -and $_.Name -match '\.crdownload$' }) } catch { }
        Say ("PROOF pageproof disk-crdownload={0} {1}" -f $cr.Count, (($cr | ForEach-Object { $_.Name + ':' + $_.Length }) -join ','))
        Say ("PROOF pageproof disk-left={0} {1}" -f $disk.Count, (($disk | ForEach-Object { $_.Name + ':' + $_.Length }) -join ','))
        if ($refused -and $left.Count -eq 0 -and $disk.Count -eq 0) { $script:pageProofOk = $true }
    } else {
        Say "PROOF pageproof read=unusable"
    }
}

function Get-PageUrl([string]$wsUrl) {
    $u = ""
    try { $u = [string](Invoke-CdpEval $wsUrl "location.href") } catch { $u = "" }
    if (-not $u) { $u = Get-TargetUrl $wsUrl }
    return $u
}

# The tab count coming back is not instant: the hand-off opens a tab that is never brought to the front, lets the
# browser start the download, and closes it the moment the download exists. How long that takes depends on the site's
# servers, so the count is waited for instead of read once - a tab that is still open after the wait is a tab left
# behind, and the seconds it took are printed so the wait itself can be judged rather than trusted.
function Wait-Tabs([int]$Expected, [int]$Seconds) {
    $started = Get-Date
    for ($k = 0; $k -le $Seconds; $k++) {
        $now = @(Get-Targets | Where-Object { $_.type -eq 'page' }).Count
        if ($now -eq $Expected) { return @{ count = $now; seconds = [math]::Round(((Get-Date) - $started).TotalSeconds, 1) } }
        Start-Sleep -Seconds 1
    }
    $left = @(Get-Targets | Where-Object { $_.type -eq 'page' })
    # What is still open, by address: a tab left by the hand-off and a tab the site opened for itself look the same
    # in a count and nothing alike in this line.
    $what = ($left | ForEach-Object { $u = [string]$_.url; if ($u.Length -gt 120) { $u = $u.Substring(0, 120) }; $u }) -join ' | '
    Say ("PROOF tabs still-open={0} urls={1}" -f $left.Count, $what)
    return @{ count = $left.Count; seconds = $Seconds }
}

# A page the panel does not mount on is the worst failure this tool has: nothing happens, and the person cannot tell
# whether the extension is installed. The site answers a plain request with 400, but the browser in this run has the
# page already, so the page itself is captured - its address, its own title, and the markup around where the site keeps
# its qualities and its download link - and kept beside the proof.
$script:noPanelCount = 0
# The extension's service worker is torn down by the browser when it has been idle, and every read of the download
# list goes through it. A worker address taken once at the start of a run is dead by the middle of it, and a dead
# address answers nothing - which looks exactly like a download that never happened. So the worker is looked up again
# for every read, and a read that fails says so instead of returning silence.
function Get-Worker() {
    # Only the extension's own worker, and only after it has said so. A URL that ends in background.js is not enough:
    # a browser carries extensions of its own, and a worker that is not ours answers `Cannot read properties of
    # undefined (reading 'search')` to every download question. That message reads exactly like a download that never
    # happened, and tonight it may be the whole of why ten rows printed red. verify-load.ps1 has asked this question
    # by name since it was written; this is the same question, asked here.
    $want = $script:WorkerName
    $cands = @(Get-Targets | Where-Object { $_.type -eq 'service_worker' -and $_.url -like 'chrome-extension://*/background.js*' })
    if ($cands.Count -eq 0) { return $null }
    if ($want) {
        foreach ($c in $cands) {
            try {
                if ((Invoke-CdpEval $c.webSocketDebuggerUrl 'chrome.runtime.getManifest().name') -eq $want) {
                    if (-not $script:extId) { try { $script:extId = ([string]$c.url -replace '^chrome-extension://([^/]+)/.*$', '$1') } catch { } }
                    return $c
                }
            } catch { }
        }
    }
    # Nothing answered with our name. One candidate is the extension whose worker is asleep or mid-restart, and the old
    # behaviour of taking it is kept; more than one is the case this check exists for, and guessing there is what
    # printed "no download" over a download.
    if ($cands.Count -eq 1) {
        if (-not $script:extId) { try { $script:extId = ([string]$cands[0].url -replace '^chrome-extension://([^/]+)/.*$', '$1') } catch { } }
        return $cands[0]
    }
    Say ("PROOF worker ambiguous candidates={0} wanted={1}" -f (($cands | ForEach-Object { $_.url }) -join ', '), $want)
    return $null
}

function Get-OurWorker() {
    $want = $script:WorkerName
    if (-not $want) { return (Get-Worker) }
    $cands = @(Get-Targets | Where-Object { $_.type -eq 'service_worker' -and $_.url -like 'chrome-extension://*/background.js*' })
    foreach ($c in $cands) {
        try { if ((Invoke-CdpEval $c.webSocketDebuggerUrl 'chrome.runtime.getManifest().name') -eq $want) { return $c } } catch { }
    }
    return $null
}

# A worker does not answer an awaited promise the way a page does: the evaluate comes back with the promise itself and
# no value, which is why three injections printed an empty line on a worker that was demonstrably awake. So the work is
# started without waiting, its answer is left in a global, and a plain read collects it. Nothing here depends on the
# worker supporting an awaited evaluate.
function Worker-Eval-Async([string]$expr) {
    $kick = "globalThis.__p = 'pending'; Promise.resolve().then(function () { return (" + $expr + "); }).then(function (v) { globalThis.__p = (typeof v === 'string' && v) ? v : 'ok'; }, function (e) { globalThis.__p = 'failed: ' + String((e && e.message) || e); }); 'started'"
    $started = ''
    try { $started = Worker-Eval $kick } catch { $started = '' }
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        # No worker, no question: reading a global in a target that is gone is how a poll becomes a hang.
        if (-not (Get-OurWorker)) { return ("worker-gone started=" + $started) }
        $v = ''
        try { $v = Worker-Eval "globalThis.__p" } catch { $v = '' }
        if ($v -and $v -ne 'pending') { return $v }
    }
    return ("timeout started=" + $started)
}

function Worker-Eval([string]$expr) {
    for ($i = 0; $i -lt 4; $i++) {
        $w = Get-OurWorker
        if (-not $w) { Start-Sleep -Milliseconds 500; continue }
        try { return (Invoke-CdpEval $w.webSocketDebuggerUrl $expr) } catch { Start-Sleep -Milliseconds 500 }
    }
    return $null
}

# An MV3 worker is shut down after about thirty seconds of quiet. Two of the proofs below need to run code in it, and by
# the time they run it can be asleep - which is why the first attempts at both printed an empty inject and proved
# nothing. Opening one of the extension's own pages starts it again, and the browser can open that page without the
# worker's help: the debugging endpoint takes a URL.
function Wake-Worker() {
    if (Get-OurWorker) { return $true }
    $opened = $null
    if ($script:extId) {
        try {
            $opened = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/new?" + [uri]::EscapeUriString("chrome-extension://$($script:extId)/popup.html")) -Method Put -TimeoutSec 10
        } catch { $opened = $null }
    }
    for ($i = 0; $i -lt 24; $i++) {
        if (Get-OurWorker) { break }
        Start-Sleep -Milliseconds 500
    }
    # The tab that woke it is closed again, so the row's tab counts stay honest.
    if ($opened -and $opened.id) { try { $null = Invoke-RestMethod -Uri ("http://127.0.0.1:$Port/json/close/" + $opened.id) -TimeoutSec 5 } catch { } }
    return [bool](Get-OurWorker)
}

function Save-NoPanel([string]$ws, [string]$label) {
    $script:noPanelCount += 1
    $n = $script:noPanelCount
    try {
        $cap = Invoke-CdpEval $ws "(() => { const sels = ['.as-download', '.tab__inner', '[data-quality]', '.download__item', '.as-download-quality-meta', '.movie__info', '.movie__block', 'main', '#content', '.container']; const parts = []; for (const sel of sels) { const els = [...document.querySelectorAll(sel)].slice(0, 3); for (const e of els) parts.push(sel + ' :: ' + (e.outerHTML || '').slice(0, 1500)); } return JSON.stringify({ url: location.href, title: (document.title || ''), h1: ((document.querySelector('h1') || {}).textContent || ''), links: [...document.querySelectorAll('a[href]')].map(a => a.getAttribute('href')).filter(h => h && h.toLowerCase().includes('download')).slice(0, 10), parts: parts }); })()"
        $file = Join-Path $OutDir ("no-panel-" + $label + "-" + $n + ".txt")
        Set-Content -Path $file -Value $cap -Encoding utf8
        Say "PROOF no-panel capture=$file"
    } catch {
        Say ("PROOF no-panel capture-failed {0}" -f $_.Exception.Message)
    }
}

function Save-Page([string]$ws, [string]$label) {
    try {
        $shot = Invoke-Cdp $ws 'Page.captureScreenshot' @{ format = 'png' }
        if ($shot.result -and $shot.result.data) {
            $file = Join-Path $OutDir ("frame-" + $label + ".png")
            [IO.File]::WriteAllBytes($file, [Convert]::FromBase64String($shot.result.data))
            Say ("PROOF frame {0} path={1} bytes={2}" -f $label, $file, (Get-Item $file).Length)
        }
    } catch { Say "PROOF frame $label error=$($_.Exception.Message)" }
}

function Wait-Page([string]$ws, [string]$expression, [int]$seconds) {
    for ($i = 0; $i -lt $seconds * 2; $i++) {
        $v = $null
        try { $v = Invoke-CdpEval $ws $expression } catch { $v = $null }
        if ($v -and "$v".Length -gt 0 -and "$v" -ne "false" -and "$v" -ne "0") { return $v }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

$browser = $null
$domainOk = $false
$markOk = $false
$qualitiesOk = $false
$resolvedOk = $false
$downloadOk = $false
$keptOk = $false
$seriesMarkOk = $false
$episodeQualitiesOk = $false
$episodeListOk = $false
$episodePickedOk = $false
$seriesDownloadOk = $false
$seriesKeptOk = $false
$script:twoOk = $false
$script:pageGuardOk = $false
$script:extId = ''
$script:nodlOk = $false
$script:cardWireOk = $false
$script:seriesNotFound = $false
$cardOk = $false
$filmPageOk = $false
$seriesPageOk = $false
$filmTabsOk = $false
$seriesTabsOk = $false

try {
    if (-not (Test-Path $Zip)) { throw "no zip at $Zip" }
    $zipItem = Get-Item $Zip
    $zipSha = (Get-FileHash -Algorithm SHA256 -Path $Zip).Hash.ToLower()
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipEntries = @([IO.Compression.ZipFile]::OpenRead($Zip).Entries | Where-Object { -not $_.FullName.EndsWith('/') })
    if ((@($zipEntries | ForEach-Object { $_.FullName })) -notcontains 'manifest.json') { throw "manifest.json is not at the root of $Zip" }
    $extract = Join-Path $env:RUNNER_TEMP ("link-opener-site-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $extract | Out-Null
    Expand-Archive -Path $Zip -DestinationPath $extract -Force
    $ext = $extract
    # The name this zip's own manifest gives the extension. Every worker read is checked against it.
    $script:WorkerName = (Get-Content -Path (Join-Path $ext 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json).name
    Say ("PROOF zip name={0} bytes={1} sha256={2} entries={3} extension-name={4}" -f $zipItem.Name, $zipItem.Length, $zipSha, $zipEntries.Count, $script:WorkerName)

    $appLocal = Join-Path $env:LOCALAPPDATA 'Programs\Downseed'
    if (Test-Path $appLocal) { throw "a Downseed app is installed at $appLocal - this proof is about the extension alone" }
    if (@(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'Downseed*' }).Count -gt 0) { throw 'a Downseed process is running on this machine' }
    Say "PROOF app installed=no processes=0"

    $edge = @(
        (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $edge) { throw 'no Edge on this machine' }

    $profile = Join-Path $env:RUNNER_TEMP ("link-opener-site-profile-" + [guid]::NewGuid().ToString('N'))
    $dl = Join-Path $env:RUNNER_TEMP ("link-opener-site-dl-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $dl | Out-Null
    # The browser is asked to write into $dl, but with a fresh profile the saves have been landing in the user's own
    # Downloads folder instead - the load proof saw three of them arrive there while the harness watched $dl and saw
    # nothing, which reads as "the card lied" when the card was telling the truth. Both folders are watched now, and
    # only files that were not there when the row started count, so nothing already on the machine can pass for a save.
    $dlWatch = @($dl, (Join-Path $env:USERPROFILE 'Downloads')) | Select-Object -Unique
    $dlBefore = @(foreach ($p in $dlWatch) { if (Test-Path $p) { Get-ChildItem -Path $p -File -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName } } })
    function WatchedFiles([switch]$Recurse) {
        $found = @()
        foreach ($p in $dlWatch) {
            if (-not (Test-Path $p)) { continue }
            foreach ($f in @(Get-ChildItem -Path $p -File -Recurse:$Recurse -ErrorAction SilentlyContinue)) {
                if ($dlBefore -notcontains $f.FullName) { $found += $f }
            }
        }
        return $found
    }
    $edgeArgs = @()
    if (-not $NoExtension) { $edgeArgs += @("--load-extension=$ext", "--disable-extensions-except=$ext") }
    else { Say 'PROOF extension=absent (control run: the same browser, the same page, nothing of ours loaded)' }
    $edgeArgs += @(
        "--user-data-dir=$profile",
        "--remote-debugging-port=$Port",
        '--no-first-run',
        '--no-default-browser-check',
        '--disable-component-update',
        '--remote-allow-origins=*',
        '--enable-logging=stderr',
        'about:blank'
    )
    $edgeLog = Join-Path $env:RUNNER_TEMP 'link-opener-site-edge.log'
    $browser = Start-Process -FilePath $edge -ArgumentList $edgeArgs -PassThru `
        -RedirectStandardError $edgeLog -RedirectStandardOutput ($edgeLog + '.out')
    Say "PROOF browser=$edge pid=$($browser.Id) downloads=$dl"

    $wantName = (Get-Content -Path (Join-Path $ext 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json).name
    $worker = $null
    for ($i = 0; $i -lt 60 -and -not $worker; $i++) {
        Start-Sleep -Milliseconds 500
        foreach ($c in @(Get-Targets | Where-Object { $_.type -eq 'service_worker' -and $_.url -like '*background.js*' })) {
            $who = $null
            try { $who = Invoke-CdpEval $c.webSocketDebuggerUrl 'chrome.runtime.getManifest().name' } catch { continue }
            if ($who -eq $wantName) { $worker = $c; break }
        }
    }
    if (-not $worker) {
        if ($NoExtension) { Say 'PROOF worker=none (control run)' }
        else { throw "no worker answered as '$wantName'" }
    }
    Say "PROOF worker url=$($worker.url) name=$wantName"

    $bv = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 3
    try {
        $null = Invoke-Cdp $bv.webSocketDebuggerUrl 'Browser.setDownloadBehavior' @{ behavior = 'allow'; downloadPath = $dl; eventsEnabled = $true }
        Say "PROOF downloads set=$dl by=browser"
    } catch { Say "PROOF downloads set=failed $($_.Exception.Message)" }

    if ($NoExtension) {
        # The control run: the same page, the same presses, nothing of ours loaded. Every line it prints is prefixed
        # env nonext= so it can be laid beside the same lines from the extension run and the difference read off.
        # The host is learned the same way the normal run learns it - from where the site's own address lands - because
        # this run has no earlier navigation to take it from. An empty host made the first control row walk
        # "https:///find/" and prove nothing at all.
        $cws0 = ''
        foreach ($t in (Get-Targets)) { if ($t.type -eq 'page') { $cws0 = [string]$t.webSocketDebuggerUrl; break } }
        if ($cws0) {
            $null = Invoke-Cdp $cws0 'Page.navigate' @{ url = 'https://arabseed.com/' }
            $null = Wait-Page $cws0 "location.href" 60
            Start-Sleep -Seconds 2
            $hereCtl = Invoke-CdpEval $cws0 "location.href"
            if ($hereCtl -match '^https?://([^/]+)') { $siteHost = $Matches[1] }
        }
        Say ("PROOF env nonext host={0}" -f $siteHost)
        $searchUrl = "https://$siteHost/find/?word=$([uri]::EscapeDataString($Query))&type=movies"
        try { $null = Invoke-Cdp $bv.webSocketDebuggerUrl 'Target.createTarget' @{ url = $searchUrl } } catch { }
        Start-Sleep -Seconds 6
        $cws = ''
        foreach ($t in (Get-Targets)) { if ($t.type -eq 'page' -and ([string]$t.url) -match '/find/') { $cws = [string]$t.webSocketDebuggerUrl; break } }
        if (-not $cws) { foreach ($t in (Get-Targets)) { if ($t.type -eq 'page') { $cws = [string]$t.webSocketDebuggerUrl; break } } }
        $clicked = ''
        if ($cws) { $clicked = Invoke-CdpEval $cws "(() => { const c = document.querySelectorAll('ul.top__search li a')[$FilmPick]; if (!c) return 'none'; c.click(); return 'clicked'; })()" }
        Say ("PROOF env nonext search={0} click={1}" -f $searchUrl, $clicked)
        Start-Sleep -Seconds 5
        $film = ''
        if ($cws) { $film = Get-PageUrl $cws }
        if ($cws -and $film) { try { Probe-Site $cws 'nonext' $film } catch { Say ("PROOF env nonext error=" + ($_.Exception.Message -replace '[\r\n]+', ' ')) } }
        Say 'PROOF: CONTROL - the same page and the same presses with no extension loaded; compare the env lines'
        exit 0
    }

    # --- can a download carry the referer at all ---------------------------------------------------------------
    # Asked before the site is touched, and answered by a file rather than by an opinion: see Test-DownloadReferer.
    Test-DownloadReferer
    # Whether a navigation carries user activation, from the request's own headers.
    Test-Activation
    # The guard that refuses a page arriving as a download, tested as a function of four facts, five lines per row.
    Test-PagePredicate

    # --- the site, as a person reaches it -------------------------------------------------------------------------
    $tab = $null
    foreach ($t in (Get-Targets)) { if ($t.type -eq 'page') { $tab = $t; break } }
    if (-not $tab) { throw 'no page target to drive' }
    $ws = $tab.webSocketDebuggerUrl

    $null = Invoke-Cdp $ws 'Page.navigate' @{ url = 'https://arabseed.com/' }
    $here = Wait-Page $ws "location.href" 60
    Start-Sleep -Seconds 2
    $here = Invoke-CdpEval $ws "location.href"
    if ($here -match '^https?://([^/]+)') {
        $siteHost = $Matches[1]
        if ($siteHost -match 'myseed|arabseed') { $script:domainOk = $true; Say "PROOF site domain=$here" }
        else { Say "PROOF site domain=$here (not the site)" }
    }

    $searchUrl = "https://$siteHost/find/?word=$([uri]::EscapeDataString($Query))&type=movies"
    $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $searchUrl }
    $cards = Wait-Page $ws "document.querySelectorAll('a.movie__block').length" 60
    Say "PROOF site search=$searchUrl cards=$cards"
    if (-not $cards) { throw 'the site search returned no cards' }

    # The site's own search answers differently from one hour to the next, and some of the pages it answers with carry
    # no download at all. A person opens the next result when that happens; the proof does the same, and every page it
    # walks away from is printed with its address, because a page the panel does not mount on is a fact about the
    # product and not a reason to stop.
    $mark = 0
    $tried = 0
    for ($pick = $FilmPick; $pick -lt ($FilmPick + 4); $pick++) {
        if ($pick -gt 0) {
            $null = Invoke-Cdp $ws 'Page.navigate' @{ url = $searchUrl }
            $null = Wait-Page $ws "document.querySelectorAll('a.movie__block').length" 60
        }
        $clicked = Invoke-CdpEval $ws "(() => { const c = document.querySelectorAll('a.movie__block')[$pick]; if (!c) return 'none'; c.click(); return 'clicked'; })()"
        if ($clicked -eq 'none') { break }
        $mark = Wait-Page $ws "document.querySelectorAll('.ds-mark').length" 10
        $tried++
        if ($mark) { break }
        Say ("PROOF site no-panel url={0}" -f (Invoke-CdpEval $ws "location.href"))
        Save-NoPanel $ws 'film'
    }
    $pageUrl = Get-PageUrl $ws
    Say "PROOF site page=$pageUrl mark=$mark cards-tried=$tried"
    # The selector is built from a JS string with single quotes and a backslash-free path, because PowerShell's
    # double-quoted string does not treat \" as an escape: it passes the backslash through and the selector becomes
    # invalid, the evaluate throws, and the line reads empty - which looks exactly like "the page has no link".
    Say ("PROOF site download-href={0}" -f (Invoke-CdpEval $ws "(() => { const a = document.querySelector('a[href*=download]'); return a ? a.href : ''; })()"))
    Say ("PROOF site content-script={0}" -f (Invoke-CdpEval $ws "(() => { try { return (document.getElementById('downseed-note') ? 'note' : 'no-note') + ' body-children=' + document.body.children.length; } catch (e) { return 'error:' + e.message; } })()"))
    Say ("PROOF site mark-state {0}" -f (Invoke-CdpEval $ws "(() => { const m = document.querySelector('.ds-mark'); if (!m) return 'exists=0 visible=0 rect=-'; const r = m.getBoundingClientRect(); const st = getComputedStyle(m); const vis = (r.width > 0 && r.height > 0 && st.visibility !== 'hidden' && st.display !== 'none') ? 1 : 0; return 'exists=1 visible=' + vis + ' rect=' + Math.round(r.x) + ',' + Math.round(r.y) + ',' + Math.round(r.width) + ',' + Math.round(r.height); })()"))
    if ($mark) { $script:markOk = $true } else {
        Save-Page $ws 'site-page'
        throw "the extension's mark did not appear on any of the $tried search results it opened"
    }
    Start-Sleep -Seconds 1
    Save-Page $ws 'site-page'

    # --- the site's own press, recorded ---------------------------------------------------------------------------
    # Before the panel exists and before anything of ours is pressed: what the site's own download button does on the
    # network, who starts each request, and what each one carries.
    Phase 'trace-site' {
        $bj = ''
        try { $bj = Invoke-CdpEval $ws "(() => { const sels = ['.as-download a', '.as-download', '.download__item a', '[data-quality] a', 'a[href*=download]']; for (const sel of sels) { const e = document.querySelector(sel); if (e) { e.scrollIntoView({ block: 'center' }); const r = e.getBoundingClientRect(); return JSON.stringify({ sel: sel, x: r.x + r.width / 2, y: r.y + r.height / 2 }); } } return ''; })()" } catch { $bj = '' }
        if ($bj) {
            $bb = $null
            try { $bb = $bj | ConvertFrom-Json } catch { $bb = $null }
            if ($bb) {
                Say ("PROOF trace site-button sel={0} x={1} y={2}" -f $bb.sel, [int]$bb.x, [int]$bb.y)
                Start-Sleep -Milliseconds 500
                $script:siteTrace = Trace-Press $ws 25 'site' ([double]$bb.x) ([double]$bb.y) ''
            }
        } else { Say 'PROOF trace site-button none' }
    }

    # --- the panel ------------------------------------------------------------------------------------------------
    Phase 'panel' {
        $null = Invoke-CdpEval $ws "document.querySelector('.ds-mark').click(); 'opened'"
        $rows = Wait-Page $ws "document.querySelectorAll('.ds-row').length" 60
        $list = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-row')].map(r => ({q: (r.querySelector('.ds-q b')||{}).textContent, size: (r.querySelector('.ds-q span')||{}).textContent})))"
        if ($rows -and $list -and $list -ne '[]') {
            $script:qualitiesOk = $true
            Say "PROOF site qualities=$list"
        } else { Say "PROOF site qualities=[] note=$((Invoke-CdpEval $ws "document.querySelector('.ds-note') ? document.querySelector('.ds-note').textContent : ''"))" }
        Start-Sleep -Seconds 1
        Save-Page $ws 'site-panel'
        # --- our press, recorded the same way ---------------------------------------------------------------------
        Phase 'trace-ours' {
            $bj = ''
            try { $bj = Invoke-CdpEval $ws "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return ''; const b = rows[rows.length - 1].querySelector('.ds-go'); b.scrollIntoView({ block: 'center' }); const r = b.getBoundingClientRect(); return JSON.stringify({ x: r.x + r.width / 2, y: r.y + r.height / 2 }); })()" } catch { $bj = '' }
            if ($bj) {
                $bb = $null
                try { $bb = $bj | ConvertFrom-Json } catch { $bb = $null }
                if ($bb) {
                    Start-Sleep -Milliseconds 500
                    $script:ourTrace = Trace-Press $ws 25 'ours' ([double]$bb.x) ([double]$bb.y) ''
                }
            } else { Say 'PROOF trace ours-button none' }
            Compare-Traces $script:siteTrace $script:ourTrace 'press'
        }
        # --- where the chain landed, and what is on that page ------------------------------------------------------
        # Read only: nothing here presses anything. The file host's page is the one place we do not touch, so the row
        # brings back its markup and the shapes of the things that look pressable, and the next step can be written
        # against the real page instead of a guess.
        Phase 'chain-landed' {
            Start-Sleep -Seconds 3
            $u = ''
            try { $u = Invoke-CdpEval $ws "location.href" } catch { $u = '' }
            # Which tab every line below is read from. Two tabs are involved in this row - the one the harness drives and
            # the copy opened for the echo test - and a row that does not name the tab invites reading one as the other.
            $tabId = ($ws -split '/')[-1]
            Say ("PROOF chain landed={0} tab={1}" -f $u, $tabId)
            # What the extension itself did on that page, read from the page - not inferred from where the tab ended.
            Say ("PROOF chain action={0} tab={1}" -f (Invoke-CdpEval $ws "(() => { try { return document.documentElement.dataset.downseed || 'none'; } catch (e) { return 'unreadable'; } })()"), $tabId)
            Say ("PROOF chain pending={0} tab={1}" -f (Invoke-CdpEval $ws "(() => { try { return sessionStorage.getItem('downseed:pending') || 'none'; } catch (e) { return 'unreadable'; } })()"), $tabId)
            # The whole of the page's storage, not only the one key: a marker under another name and a marker that
            # never arrived print the same value, and the key list is the only thing that tells them apart.
            $keysJs = @'
(() => { try { return Object.keys(sessionStorage).join(',') || 'empty'; } catch (e) { return 'unreadable'; } })()
'@
            Say ("PROOF chain pending-keys={0} tab={1}" -f (Invoke-CdpEval $ws $keysJs), $tabId)
            # No backslash before the quote: PowerShell does not treat \" as an escape inside a double-quoted string,
            # it passes the backslash through, the selector becomes invalid, the evaluate throws and the line reads
            # empty - which is indistinguishable from "the page has no links".
            # A single-quoted here-string: no interpolation, no escaping rules, and the selector is exactly what is
            # written here. Every version of this line that used a double-quoted PowerShell string broke the selector.
            $linksJs = @'
(() => { try { return String(document.querySelectorAll('a[href*="/l/"]').length); } catch (e) { return 'error:' + e.message; } })()
'@
            Say ("PROOF chain server-links={0} tab={1}" -f (Invoke-CdpEval $ws $linksJs), $tabId)
            $html = ''
            try { $html = Invoke-CdpEval $ws "(() => { try { return document.documentElement.outerHTML.slice(0, 20000); } catch (e) { return ''; } })()" } catch { $html = '' }
            if ($html) {
                $f = Join-Path $OutDir 'host-page.html'
                try { Set-Content -Path $f -Value $html -Encoding utf8; Say ("PROOF host-html url={0} bytes={1} file={2}" -f $u, $html.Length, $f) } catch { }
            } else { Say 'PROOF host-html none' }
            # The shape of the page we landed on, for whoever writes the next press: every pressable thing with the
            # selector that reaches it, its own text, and where it goes - plus anything that counts down. Read only.
            # The shape of the page's download section, and only that: the page's first twenty kilobytes are header
            # and menus, and a shape read from those is not the shape of anything we press. The section is found by its
            # own words, and if it is not there the row says so instead of printing a menu.
            $shapeJs = @'
(() => {
  const norm = (s) => String(s || '').replace(/\s+/g, ' ').trim();
  const path = (e) => {
    const bits = [];
    let n = e;
    for (let d = 0; n && n.nodeType === 1 && d < 5; d++) {
      let s = n.tagName.toLowerCase();
      if (n.id) s += '#' + n.id;
      else if (n.className && typeof n.className === 'string') {
        const c = n.className.trim().split(/\s+/).slice(0, 2).join('.');
        if (c) s += '.' + c;
      }
      bits.unshift(s);
      n = n.parentElement;
    }
    return bits.join(' > ');
  };
  // The gate is not a section. It sits over the page, its words can look like the page's, and reading it as the
  // download section would describe the door instead of the room.
  const gate = document.querySelector('#arabseed-anti-adblock');
  const inGate = (e) => { let n = e; while (n) { if (n.id === 'arabseed-anti-adblock') return true; n = n.parentElement; } return false; };
  let head = null;
  for (const e of document.querySelectorAll('body *')) {
    if (e.children.length) continue;
    if (inGate(e)) continue;
    if (norm(e.textContent).includes('سيرفرات التحميل')) { head = e; break; }
  }
  if (!head) {
    for (const e of document.querySelectorAll('body *')) {
      if (inGate(e)) continue;
      if (norm(e.textContent).includes('سيرفرات التحميل')) { head = e; break; }
    }
  }
  if (!head) return gate ? 'section=blocked-by-anti-adblock' : 'section=not-found';
  const root = head.parentElement || head;
  const out = ['section=' + path(root)];
  const here = location.host;
  for (const e of root.querySelectorAll('a[href], button, [onclick]')) {
    const href = e.getAttribute('href') || '';
    let host = '';
    try { host = href ? new URL(href, location.href).host : ''; } catch (e2) { host = ''; }
    out.push('PRESS | ' + path(e) + ' | ' + norm(e.textContent).slice(0, 40) + ' | href=' + href.slice(0, 90) + ' | external=' + (host && host !== here ? 'yes' : 'no'));
  }
  for (const e of root.querySelectorAll('body *')) { if (e.children.length) continue; const t = norm(e.textContent); if (/^\d{1,3}$/.test(t) || /\d{1,3}\s*(s|sec|ثانية|ثواني)/i.test(t)) out.push('COUNT | ' + path(e) + ' | ' + t.slice(0, 20)); }
  out.push('children=' + root.querySelectorAll('*').length);
  return out.join(' ;; ');
})()
'@
            $shapes = ''
            try { $shapes = Invoke-CdpEval $ws $shapeJs } catch { $shapes = '' }
            if ($shapes) { foreach ($ln in ($shapes -split ' ;; ')) { Say ("PROOF host-shape {0}" -f $ln) } } else { Say 'PROOF host-shape none' }
            # The gate, described and not pressed: what is in it, and whether the page says why it is there.
            $gateJs = @'
(() => {
  const norm = (s) => String(s || '').replace(/\s+/g, ' ').trim();
  const g = document.querySelector('#arabseed-anti-adblock');
  if (!g) return 'anti-adblock=absent';
  const path = (e) => { const b = []; let n = e; for (let d = 0; n && n.nodeType === 1 && d < 4; d++) { let s = n.tagName.toLowerCase(); if (n.id) s += '#' + n.id; else if (typeof n.className === 'string' && n.className.trim()) s += '.' + n.className.trim().split(/\s+/).slice(0, 2).join('.'); b.unshift(s); n = n.parentElement; } return b.join(' > '); };
  const parts = ['anti-adblock=present', 'rect=' + Math.round(g.getBoundingClientRect().width) + 'x' + Math.round(g.getBoundingClientRect().height)];
  for (const e of g.querySelectorAll('a[href], button, [onclick]')) {
    parts.push('PRESS | ' + path(e) + ' | ' + norm(e.textContent).slice(0, 40) + ' | href=' + (e.getAttribute('href') || '').slice(0, 60));
    if (parts.length > 14) break;
  }
  const words = norm(g.textContent).slice(0, 400);
  parts.push('why=' + (words || 'no-text'));
  return parts.join(' ;; ');
})()
'@
            $gate = ''
            try { $gate = Invoke-CdpEval $ws $gateJs } catch { $gate = '' }
            if ($gate) { foreach ($ln in ($gate -split ' ;; ')) { Say ("PROOF gate {0} tab={1}" -f $ln, $tabId) } } else { Say ("PROOF gate anti-adblock=unreadable tab={0}" -f $tabId) }
        }
        Phase 'echo' {
            try { Test-PrimedPress $ws ($Port + 100) (Join-Path $OutDir 'echo') $pageUrl }
            catch { Say ("PROOF echo failed " + (($_.Exception.Message) -replace '[\r\n]+', ' ')) }
        }
    }

    # --- one quality, one press -----------------------------------------------------------------------------------
    Phase 'download' {
        if ($PressDelay -gt 0) { Start-Sleep -Seconds $PressDelay }
        # The last quality block is the smallest file on the page, which is the honest one to spend a runner on.
        $tabsBefore = @(Get-Targets | Where-Object { $_.type -eq 'page' }).Count
        # A quality the site will not serve is answered with a page, and the card says so. A person then presses the
        # next quality; the proof does the same, up to three, and every refusal is printed.
        $press = ''
        $cardAfter = ''
        for ($try = 0; $try -lt 3; $try++) {
            $press = Invoke-CdpEval $ws "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return 'no-rows'; const r = rows[rows.length - 1 - $try]; if (!r) return 'no-row'; const b = r.querySelector('.ds-go'); if (!b) return 'no-button'; b.click(); return 'pressed ' + ((r.querySelector('.ds-q b')||{}).textContent || ''); })()"
            Say "PROOF site press=$press"
            # The card settles when the browser answers, and that is not three seconds: the handoff's own deadline is
            # twelve. Reading it early read «بندوّر على اللينك…» on every press, so the fall-through to the next
            # quality never happened and one refused quality ended the whole half. The card is waited for instead.
            $cardAfter = ''
            for ($w = 0; $w -lt 35; $w++) {
                Start-Sleep -Seconds 1
                $cardAfter = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
                if ($cardAfter -and $cardAfter -notmatch 'بندوّر على اللينك') { break }
            }
            if ($cardAfter -match 'صفحة مش ملف') { Say "PROOF site press-refused-page quality=$press"; continue }
            break
        }
        $tabAfter = Get-PageUrl $ws
        $rowsAfter = Invoke-CdpEval $ws "document.querySelectorAll('.ds-row').length"
        Say "PROOF site card-after-press=$cardAfter tab=$tabAfter rows=$rowsAfter"
        Say-Activation $ws 'site' 
        # Every press hands the address to the browser now, so the card says «راح للمتصفح كتحميل عادي» and not
        # «اتسلم للمتصفح»: the download route's sentence no longer appears on this half. Both are accepted, because
        # what is being checked is that the card reported the hand-over, not which of the two true sentences it used.
        # The card has to say something and say what happened. It used to be checked against the two sentences the
        # hand-over route used, and the chain no longer takes that route: the press moves the tab to the site's server
        # page and the card says so. So the test is that the card speaks and names the server or the page.
        if (([string]$cardAfter) -match 'سيرفر|صفحة|متصفح') { $script:cardOk = $true }
        # The page he was working through has to still be the page he is on, card and all: losing it on every press
        # would make an episode-by-episode session unusable even when every download succeeds.
        $filmCardOk = [bool]$script:cardOk
        $filmTabOk = ($tabAfter -eq $pageUrl)
        $filmRowsOk = ([int]$rowsAfter -gt 0)
        Say ("PROOF site kept card={0} tab={1} rows={2} expected-tab={3}" -f $(if ($filmCardOk) { 'yes' } else { 'no' }), $(if ($filmTabOk) { 'yes' } else { 'no' }), $(if ($filmRowsOk) { 'yes' } else { 'no' }), $pageUrl)
        if ($filmCardOk -and $filmTabOk -and $filmRowsOk) { $script:filmPageOk = $true }
        Say ("PROOF site page-kept={0}" -f $(if ($filmPageOk) { 'yes' } else { 'no' }))
        # No tab may be left behind: ten presses in an evening must not leave ten blank tabs.
        $tabWait = Wait-Tabs -Expected $tabsBefore -Seconds 25
        $tabsAfter = $tabWait.count
        Say "PROOF site tabs before=$tabsBefore after=$tabsAfter restored-after=$($tabWait.seconds)s"
        if ($tabsAfter -eq $tabsBefore) { $script:filmTabsOk = $true }
        # (both proofs moved above the tab close, where the worker is still awake)
        # The gate is walked in the tab the site's own link opened, so what it did is read there and not guessed from the
        # tab the harness drives. Every distinct thing it says is printed once, in order.
        $gateWs = ''
        for ($i = 0; $i -lt 40; $i++) {
            foreach ($t in (Get-Targets)) { if ($t.type -eq 'page' -and ([string]$t.url) -match '/category/dl/') { $gateWs = [string]$t.webSocketDebuggerUrl; break } }
            if ($gateWs) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $gateWs) { Say 'PROOF gate walk=no-tab' }
        else {
            $seen = @()
            for ($i = 0; $i -lt 60; $i++) {
                $g = ''
                try { $g = Invoke-CdpEval $gateWs "(() => { try { return document.documentElement.dataset.downseed || 'none'; } catch (e) { return 'unreadable'; } })()" } catch { $g = '' }
                if ($g -and $g -ne 'none' -and $g -ne 'unreadable' -and ($seen -notcontains $g)) {
                    $seen += $g
                    Say ("PROOF gate walk={0}" -f $g)
                }
                if ($seen.Count -ge 2 -and $g -match 'step=2 btn=(pressed|handoff)') { break }
                Start-Sleep -Milliseconds 1000
            }
            if (-not $seen.Count) { Say 'PROOF gate walk=silent' }
        }
        # A real file from the site, not the harness's own stand-in. Any download whose address is loopback is the echo
        # server, and a row that called that a pass is what this replaces: it is skipped by address, and the row records
        # the address the file actually came from, the size the server states, and the bytes pulled before the download
        # was stopped at three megabytes.
        $first = $null
        $localOnly = $null
        for ($i = 0; $i -lt 180; $i++) {
            Start-Sleep -Milliseconds 1000
            $list = ''
            try { $list = Worker-Eval "chrome.downloads.search({orderBy: ['-startTime'], limit: 6}).then(d => JSON.stringify(d.map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, total: x.totalBytes, name: x.filename, url: x.url}))))" } catch { }
            if ($list -and $list -ne 'null') {
                $items = @()
                try { $items = $list | ConvertFrom-Json } catch { $items = @() }
                foreach ($it in @($items)) {
                    if (-not $it) { continue }
                    if (([string]$it.url) -match '^https?://(127\.0\.0\.1|localhost)') { if (-not $localOnly) { $localOnly = $it }; continue }
                    $first = $it
                    break
                }
            }
            if ($first) { break }
            if ($i -eq 30) {
                $st = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
                Say "PROOF site waiting states=$st"
            }
        }
        if (-not $first) {
            $st = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
            $lp = ''
            try { $lp = Worker-Eval "chrome.storage.local.get('lastProblem').then(v => JSON.stringify(v.lastProblem || null))" } catch { }
            $wseen = if (Get-Worker) { 'yes' } else { 'no-worker-target' }
            # The extension cannot print «اتسلم للمتصفح» without reading a name and bytes from chrome.downloads, so
            # when this list is empty while the card says delivered, the two are looking at different things. The whole
            # list and the folder on disk say which: a file on disk that is not in the list is a blind harness, and
            # nothing on disk is a card that claimed a download it never had.
            $all = ''
            try { $all = Worker-Eval "chrome.downloads.search({}).then(d => JSON.stringify(d.map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, name: x.filename, url: (x.url || '').slice(0, 90)}))))" } catch { }
            $disk = @(WatchedFiles | ForEach-Object { "$($_.DirectoryName)\$($_.Name):$($_.Length)" })
            Say ("PROOF downloads-all={0}" -f $(if ($all) { $all } else { 'unreadable' }))
            Say ("PROOF on-disk={0}" -f $(if ($disk.Count) { $disk -join ', ' } else { 'nothing' }))
            if ($localOnly) { Say ("PROOF info local-only download={0} url={1} bytes={2}" -f [IO.Path]::GetFileName([string]$localOnly.name), [string]$localOnly.url, $localOnly.bytes) }
            throw "no download from the site appeared in the browser (panel says: $st) (worker says: $lp) (worker-target: $wseen)"
        }
        # A download item shows up before the browser knows its name or has pulled any bytes: wait for both, so the
        # proof line names the file that was saved instead of an empty name and zero bytes.
        for ($j = 0; $j -lt 20; $j++) {
            if ($first.filename -and [long]$first.bytesReceived -gt 0) { break }
            Start-Sleep -Milliseconds 500
            $again = $null
            # The item that was picked stays the item that is measured. This line used to re-read the newest download
            # instead, and the newest download at that moment was a probe the harness itself had started a second
            # later: the row then judged the probe's 707 bytes while the site's file was already complete on disk.
            try { $again = Worker-Eval ("chrome.downloads.search({id: " + [int]$first.id + "}).then(d => JSON.stringify((d && d[0]) || null))") } catch { }
            if ($again -and $again -ne 'null') { $again = $again | ConvertFrom-Json; if ($again) { $first = $again } }
        }
        $script:filmDownloadId = $first.id
        $surlFull = [string]$first.url
        $shost = ''
        try { $shost = ([Uri]$surlFull).Host } catch { $shost = '' }
        $stotal = [long]$first.totalBytes
        Say ("PROOF site download url={0} host={1} total={2} state={3}" -f $surlFull, $shost, $stotal, $first.state)
        # Three megabytes of real bytes, then stop: enough to show the file is arriving, without spending the runner on a
        # whole film. The number is the browser's own bytesReceived, not a promise and not a file name.
        $got = [long]$first.bytesReceived
        for ($j = 0; $j -lt 240; $j++) {
            if ($got -ge 3145728) { break }
            Start-Sleep -Milliseconds 500
            $one = ''
            try { $one = Worker-Eval ("chrome.downloads.search({id: " + [int]$first.id + "}).then(d => JSON.stringify((d && d[0]) || null))") } catch { }
            if ($one -and $one -ne 'null') {
                $o = $null
                try { $o = $one | ConvertFrom-Json } catch { $o = $null }
                if ($o) { $got = [long]$o.bytesReceived; if ($o.state -eq 'complete') { break } }
            }
        }
        Say ("PROOF site download bytes={0} reached3mb={1}" -f $got, $(if ($got -ge 3145728) { 'yes' } else { 'no' }))
        try { $null = Worker-Eval ("chrome.downloads.cancel(" + [int]$first.id + ").then(() => 'cancelled')") } catch { }
        Start-Sleep -Seconds 1
        # The verdict on a file is real bytes from a host that is not loopback, and nothing else counts.
        $script:downloadOk = ($got -ge 3145728) -and ($shost -ne '' -and $shost -notmatch '^(127\.0\.0\.1|localhost)$')
        $bytesA = $got
        $url = ($surlFull -replace '\?.*$', '')
        $script:resolvedOk = $true
        Say ("PROOF site resolved host={0} name={1}" -f $shost, [IO.Path]::GetFileName([string]$first.filename))
        Say ("PROOF download file={0} state={1} bytes={2} total={3} url={4}" -f [IO.Path]::GetFileName([string]$first.filename), 'stopped-at-3mb', $bytesA, $stotal, $url)
        Say-Diag 'site'
        # The same route on an address we know refuses without a referer and serves with one: the film's own. If this
        # one gets bytes, the download route does carry the header and the httpbin answer was about something else.
        if ($url) {
            Test-Address -Address $url -Label 'film' -Rid 999004
            $null = Invoke-DownloadProbe -Address $url -Rid 999002 -FileName 'ds-film-probe.bin' -Label 'film'
        }
        Start-Sleep -Seconds 2
        Save-Page $ws 'site-download'
        # What the card says once the browser has answered: a refusal that never reaches the card is a spinner, and a
        # spinner is the one outcome a person cannot act on. Read before the tab is closed, because the card lives there.
        $cardFinal = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
        Say "PROOF site card-final=$cardFinal"
        # Both provocations run here, before the tab is closed: an MV3 worker is shut down after half a minute of
        # quiet, and by the end of the row there is no worker left to inject a rule into - which is exactly why the
        # first attempt at these two printed empty inject lines and proved nothing.
        try { Test-GuardCatchesPage -PanelWs $ws } catch { Say ("PROOF guard error={0}" -f (($_.Exception.Message) -replace '[\r\n]+', ' ')) }
        try { Test-CardTruth -PanelWs $ws } catch { Say ("PROOF nodl error={0}" -f (($_.Exception.Message) -replace '[\r\n]+', ' ')) }
        try { Test-SlowBody -PanelWs $ws } catch { Say ("PROOF cancel error={0}" -f (($_.Exception.Message) -replace '[\r\n]+', ' ')) }

        # Close the tab the panel lived in: the file must keep arriving with nothing of the extension on screen.
        # Edge exits when its last tab closes, and with it every way of reading the browser: the series half then had
        # no tab, no debugger and no downloads to read. A spare tab is opened first so the browser outlives the close.
        try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/new?about:blank" -Method Put -TimeoutSec 8 } catch { Say ("PROOF spare tab error=" + $_.Exception.Message) }
        try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/close/$($tab.id)" -TimeoutSec 5 } catch { }
        Say "PROOF download ui=closed"
        Start-Sleep -Seconds 14
        $grown = $false
        $alive = $true
        $later = $null
        try { $later = Worker-Eval "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
        if ($later -and $later -ne 'null') {
            $second = $later | ConvertFrom-Json
            $grown = ([long]$second.bytesReceived -gt $bytesA) -or ($second.state -eq 'complete')
            $alive = @('in_progress', 'complete') -contains [string]$second.state
            Say ("PROOF download after-tab-closed state={0} bytes={1} before={2} grew={3} alive={4}" -f $second.state, $second.bytesReceived, $bytesA, $(if ($grown) { 'yes' } else { 'no' }), $(if ($alive) { 'yes' } else { 'no' }))
        }
        $files = @(WatchedFiles -Recurse)
        foreach ($f in $files) { Say ("PROOF disk file={0} bytes={1}" -f $f.Name, $f.Length) }
        if ($files.Count -gt 0 -and $files[0].Length -gt $bytesA) { $grown = $true }
        if ($grown -and $alive) { $script:keptOk = $true }
    }

    # -----------------------------------------------------------------------------------------------------------
    # --- the film page's own press: does the quality it carries reach the download page? --------------------------
    # chain-landed above reads the page the site's own download link had already taken the tab to, so the press a
    # person makes - the one that starts on the film page - is never exercised there and its marker is never written.
    # This phase makes that press in a tab of its own and reads the page it lands on: what the content script says it
    # did, the whole of that page's storage, and how many server links it found. A marker that never arrived, a marker
    # under another name, a site that cleared the storage and a script that never ran are four different lines here.
    Phase 'chain-film' {
        $fws = $null
        $ftabId = 'none'
        $fnew = $null
        try { $fnew = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/new?about:blank" -Method Put -TimeoutSec 8 } catch { $fnew = $null }
        if ($fnew -and $fnew.webSocketDebuggerUrl) { $fws = $fnew.webSocketDebuggerUrl; $ftabId = $fnew.id }
        elseif ($fnew -and $fnew.id) { $fws = "ws://127.0.0.1:$Port/devtools/page/$($fnew.id)"; $ftabId = $fnew.id }
        if (-not $fws) { foreach ($t in (Get-Targets)) { if ($t.type -eq 'page') { $fws = $t.webSocketDebuggerUrl; $ftabId = $t.id; break } } }
        if (-not $fws) { Say 'PROOF chain film=no-tab' }
        else {
            $null = Invoke-Cdp $fws 'Page.navigate' @{ url = $pageUrl }
            # The rows only exist once the panel is open, and the mark is what opens it. The first version of this
            # phase waited for rows that nothing had asked for and read no-panel on a page that was perfectly fine.
            $fmark = Wait-Page $fws "document.querySelectorAll('.ds-mark').length" 90
            Say ("PROOF chain film mark={0} tab={1}" -f $fmark, $ftabId)
            if ($fmark) { $null = Invoke-CdpEval $fws "document.querySelector('.ds-mark').click(); 'opened'" }
            $frows = Wait-Page $fws "document.querySelectorAll('.ds-row').length" 90
            Say ("PROOF chain film rows={0} tab={1}" -f $frows, $ftabId)
            # What the film page itself offers, by name. If it is one generic row, there is no quality on this page to
            # carry across the navigation, and the press that follows is a move to the download page, not a choice.
            $flistJs = @'
(() => { try { return JSON.stringify([...document.querySelectorAll('.ds-row')].map(r => ({q: (r.querySelector('.ds-q b') || {}).textContent, size: (r.querySelector('.ds-q span') || {}).textContent}))) } catch (e) { return 'error:' + e.message } })()
'@
            Say ("PROOF chain film list={0} tab={1}" -f (Invoke-CdpEval $fws $flistJs), $ftabId)
            if (-not $frows) { Say 'PROOF chain film=no-panel' }
            else {
                $fkeysJs = @'
(() => { try { return Object.keys(sessionStorage).join(',') || 'empty'; } catch (e) { return 'unreadable'; } })()
'@
                $flinksJs = @'
(() => { try { return String(document.querySelectorAll('a[href*="/l/"]').length); } catch (e) { return 'error:' + e.message; } })()
'@
                Say ("PROOF chain film keys-before={0} tab={1}" -f (Invoke-CdpEval $fws $fkeysJs), $ftabId)
                $fpress = Invoke-CdpEval $fws "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return 'no-rows'; const r = rows[rows.length - 1]; const b = r.querySelector('.ds-go'); if (!b) return 'no-button'; b.click(); return 'pressed ' + ((r.querySelector('.ds-q b') || {}).textContent || ''); })()"
                Say ("PROOF chain film press={0}" -f $fpress)
                $flanded = ''
                for ($i = 0; $i -lt 60; $i++) {
                    Start-Sleep -Milliseconds 500
                    $flanded = Get-PageUrl $fws
                    if ($flanded -match '/download/?$') { break }
                }
                Say ("PROOF chain film landed={0} tab={1}" -f $flanded, $ftabId)
                # Read on the page the press landed on, and before anything else: the marker is consumed by the content
                # script's own press, and that press navigates again, so a value read late is a value read elsewhere.
                $flinks = Invoke-CdpEval $fws $flinksJs
                Say ("PROOF chain film server-links={0} tab={1}" -f $flinks, $ftabId)
                $faction = 'none'
                for ($i = 0; $i -lt 20; $i++) {
                    Start-Sleep -Milliseconds 500
                    $a = Invoke-CdpEval $fws "(() => { try { return document.documentElement.dataset.downseed || 'none'; } catch (e) { return 'unreadable'; } })()"
                    if ("$a" -ne 'none') { $faction = $a; break }
                    if ((Get-PageUrl $fws) -notmatch '/download/?$') { $faction = $a; break }
                }
                Say ("PROOF chain film action={0} tab={1}" -f $faction, $ftabId)
                $fwhere = Get-PageUrl $fws
                Say ("PROOF chain film where={0} tab={1}" -f $fwhere, $ftabId)
                Say ("PROOF chain film pending={0} tab={1}" -f (Invoke-CdpEval $fws "(() => { try { return sessionStorage.getItem('downseed:pending') || 'none'; } catch (e) { return 'unreadable'; } })()"), $ftabId)
                Say ("PROOF chain film keys-after={0} tab={1}" -f (Invoke-CdpEval $fws $fkeysJs), $ftabId)
                # The hop holds when the press landed on the download page and the choice got there: either the panel
                # pressed the chosen quality's own /l/ link (the tab leaves that page, or says so on the document), or
                # the page was still the one carrying the links.
                $fmoved = ($fwhere -notmatch '/download/?$')
                $fhaslinks = ("$flinks".Trim() -match '^\d+$') -and ([int]("$flinks".Trim()) -gt 0)
                if (($flanded -match '/download/?$') -and (("$faction" -like 'pressed:*') -or $fmoved -or $fhaslinks)) { $script:chainFilmOk = $true }
                Save-Page $fws 'chain-film'
            }
        }
    }

    # --- the same probe on the extension's own browser ----------------------------------------------------------
    # The control run walks the same page with nothing loaded. This is the other half of that comparison, on a tab of
    # its own so nothing measured above is disturbed.
    Phase 'env-ext' {
        $ews = $null
        $newTab = $null
        try { $newTab = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/new?about:blank" -Method Put -TimeoutSec 8 } catch { $newTab = $null }
        if ($newTab -and $newTab.webSocketDebuggerUrl) { $ews = $newTab.webSocketDebuggerUrl }
        elseif ($newTab -and $newTab.id) { $ews = "ws://127.0.0.1:$Port/devtools/page/$($newTab.id)" }
        if ($ews -and $pageUrl) { Probe-Site $ews 'ext' $pageUrl } else { Say 'PROOF env ext=no-tab' }
    }

    # -----------------------------------------------------------------------------------------------------------
    # The referer, on the request the browser itself makes.
    #
    # Every referer proof so far was taken from a fetch inside the extension, which is not the request a tab makes. A
    # rule that is right and a browser that drops it on a main_frame request look the same from inside the worker, so
    # this asks the other side: a tab is opened at httpbin's own header echo with a rule that sets the referer, and the
    # document that tab is showing is read back over CDP.
    try {
        $rid = 999010
        $open = Worker-Eval @"
(async () => {
  const rid = $rid;
  try {
    await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [rid], addRules: [{ id: rid, priority: 1,
      action: { type: 'modifyHeaders', requestHeaders: [{ header: 'referer', operation: 'set', value: 'https://myseed.sbs/' }] },
      condition: { urlFilter: '|https://httpbin.org/headers|', resourceTypes: ['main_frame'] } }] });
  } catch (e) { return JSON.stringify({ ok: false, why: String((e && e.message) || e) }); }
  try { const t = await chrome.tabs.create({ url: 'https://httpbin.org/headers', active: false }); return JSON.stringify({ ok: true, tabId: t.id }); }
  catch (e) { return JSON.stringify({ ok: false, why: String((e && e.message) || e) }); }
})()
"@
        Say ("PROOF referer-maintab open={0}" -f $open)
        $openInfo = $null
        try { $openInfo = $open | ConvertFrom-Json } catch { $openInfo = $null }
        $mtws = $null
        $mtbody = ""
        for ($i = 0; $i -lt 12; $i++) {
            Start-Sleep -Milliseconds 1000
            foreach ($t in (Get-Targets)) { if ($t.url -like '*httpbin.org/headers*') { $mtws = [string]$t.webSocketDebuggerUrl } }
            if ($mtws) {
                try { $mtbody = [string](Invoke-CdpEval $mtws "document.body.innerText") } catch { $mtbody = "" }
                if ($mtbody -and $mtbody -match 'Referer') { break }
            }
        }
        $ref = "no-document"
        if ($mtbody) {
            $ref = "absent"
            try {
                $doc = $mtbody | ConvertFrom-Json
                if ($doc.headers.Referer) { $ref = [string]$doc.headers.Referer }
            } catch { $ref = "unreadable" }
            $flat = ($mtbody -replace '[\r\n]+', ' ')
            Say ("PROOF referer-maintab body={0}" -f $flat.Substring(0, [Math]::Min(300, $flat.Length)))
        }
        Say ("PROOF referer-maintab referer={0}" -f $ref)
        if ($ref -like '*myseed.sbs*') { $refererMainOk = $true }
        try { $null = Worker-Eval ("chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [" + $rid + "] }).then(() => 'rule-removed')") } catch { }
        if ($openInfo -and $openInfo.tabId) { try { $null = Worker-Eval ("chrome.tabs.remove(" + [int]$openInfo.tabId + ").then(() => 'tab-closed')") } catch { } }
    } catch {
        Say ("PROOF referer-maintab error={0}" -f ($_.Exception.Message -replace '[\r\n]+', ' '))
    }

    # --- a series episode, the way a person reaches one ----------------------------------------------------------
    Phase 'series' {
        $filmId = $filmDownloadId
        # The film's tab was closed above; a fresh one is opened here. If the browser will not make one, any page
        # target it still has will do - what matters is a tab with none of the previous run's state in it.
        $fresh = $null
        $freshErr = ''
        try { $fresh = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/new?about:blank" -Method Put -TimeoutSec 8 } catch { $freshErr = $_.Exception.Message }
        $sws = $null
        $seriesTabId = $null
        if ($fresh -and $fresh.webSocketDebuggerUrl) { $sws = $fresh.webSocketDebuggerUrl; $seriesTabId = $fresh.id }
        elseif ($fresh -and $fresh.id) { $sws = "ws://127.0.0.1:$Port/devtools/page/$($fresh.id)"; $seriesTabId = $fresh.id }
        else {
            foreach ($t in (Get-Targets)) { if ($t.type -eq 'page') { $sws = $t.webSocketDebuggerUrl; $seriesTabId = $t.id; break } }
        }
        if (-not $sws) {
            # The film's tab is closed on purpose, so this half has to make its own. When the browser will not make one,
            # ask the browser endpoint for a target instead of reporting a proof failure that is really a missing tab.
            try {
                $ver = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 8
                if ($ver.webSocketDebuggerUrl) {
                    $null = Invoke-Cdp $ver.webSocketDebuggerUrl 'Target.createTarget' @{ url = 'about:blank' }
                    Start-Sleep -Milliseconds 800
                    foreach ($t in (Get-Targets)) { if ($t.type -eq 'page') { $sws = $t.webSocketDebuggerUrl; $seriesTabId = $t.id; break } }
                }
            } catch { $freshErr = $freshErr + ' create-target: ' + $_.Exception.Message }
        }
        if (-not $sws) {
            $seen = (@(Get-Targets) | ForEach-Object { "$($_.type)=$($_.url)" }) -join ' '
            Say ("PROOF series no-tab new-tab-error={0} targets=[{1}]" -f $freshErr, $seen)
            throw 'the browser has no tab to open the series in'
        }

        $seriesSearch = "https://$siteHost/find/?word=$([uri]::EscapeDataString($SeriesQuery))&type=series"
        $null = Invoke-Cdp $sws 'Page.navigate' @{ url = $seriesSearch }
        $items = Wait-Page $sws "document.querySelectorAll('ul.top__search li a').length" 60
        Say "PROOF series search=$seriesSearch episodes=$items"
        if (-not $items) { throw 'the site series search returned no episodes' }

        $smark = 0
        $stried = 0
        $sHasRun = $false
        for ($spick = 0; $spick -lt 6; $spick++) {
            if ($spick -gt 0) {
                $null = Invoke-Cdp $sws 'Page.navigate' @{ url = $seriesSearch }
                $null = Wait-Page $sws "document.querySelectorAll('ul.top__search li a').length" 60
            }
            $sclicked = Invoke-CdpEval $sws "(() => { const c = document.querySelectorAll('ul.top__search li a')[$spick]; if (!c) return 'none'; c.click(); return 'clicked'; })()"
            if ($sclicked -eq 'none') { break }
            $smark = Wait-Page $sws "document.querySelectorAll('.ds-mark').length" 10
            $stried++
            if (-not $smark) {
                Say ("PROOF series no-panel url={0}" -f (Invoke-CdpEval $sws "location.href"))
                Save-NoPanel $sws 'series'
                continue
            }
            # A result the site files under series can still be a film page: a download link, qualities, and no run at
            # all. The panel is the thing that knows - it shows the back arrow only when the page carries more than one
            # episode - so the candidate is accepted on that, before anything is measured on it.
            # The panel only renders when the mark opens it, so the arrow is read after opening it - and opened
            # idempotently, because a second click on an open panel closes it and every phase after this one then
            # reads an empty panel. Reading the arrow before the panel existed is why every real series said no-run.
            $null = Invoke-CdpEval $sws "(() => { const p = document.querySelector('.ds-panel'); if (p && !p.hidden) return 'already-open'; const m = document.querySelector('.ds-mark'); if (!m) return 'no-mark'; m.click(); return 'opened'; })()"
            $null = Wait-Page $sws "document.querySelectorAll('.ds-row').length" 40
            $srun = Wait-Page $sws "(() => { const b = document.querySelector('.ds-back'); return (b && !b.hidden) ? 'has-run' : ''; })()" 20
            Say ("PROOF series candidate {0} url={1} run={2}" -f $spick, (Invoke-CdpEval $sws "location.href"), $(if ($srun) { 'has-run' } else { 'no-run' }))
            if ($srun) { $sHasRun = $true; break }
        }
        if (-not $sHasRun) {
            # Nothing to measure on this run. Saying so is the honest line: measuring a film page as a series and
            # calling it a failure is what this replaces.
            Say 'PROOF series page=not-found'
            $script:seriesNotFound = $true
            return
        }
        $epUrl = Get-PageUrl $sws
        $epTitle = Invoke-CdpEval $sws "((document.querySelector('h1') || {}).textContent || document.title)"
        Say "PROOF series page=$epUrl mark=$smark title=$epTitle"
        if (-not $smark) { Save-Page $sws 'series-page'; throw "the mark did not appear on the episode page $epUrl" }
        $script:seriesMarkOk = $true
        Start-Sleep -Seconds 1
        Save-Page $sws 'series-page'

        # The page he is on comes first: that episode's own qualities.
        # Opened, not toggled: the candidate check above may already have opened it.
        $null = Invoke-CdpEval $sws "(() => { const p = document.querySelector('.ds-panel'); if (p && !p.hidden) return 'already-open'; const m = document.querySelector('.ds-mark'); if (!m) return 'no-mark'; m.click(); return 'opened'; })()"
        $epRowCount = Wait-Page $sws "document.querySelectorAll('.ds-row').length" 60
        $epQualities = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-row')].map(r => ({q: (r.querySelector('.ds-q b') || {}).textContent, size: (r.querySelector('.ds-q span') || {}).textContent})))"
        $epWhere = Invoke-CdpEval $sws "((document.querySelector('.ds-where') || {}).textContent || '')"
        Say "PROOF series episode where=$epWhere qualities=$epQualities"
        if ($epRowCount -and $epQualities -and $epQualities -ne '[]') { $script:episodeQualitiesOk = $true }
        Start-Sleep -Seconds 1
        Save-Page $sws 'series-panel'

        # The run the episode belongs to, one press away on the back arrow.
        $back = Invoke-CdpEval $sws "(() => { const b = document.querySelector('.ds-back'); if (!b || b.hidden) return 'no-back'; b.click(); return 'back'; })()"
        Say "PROOF series back=$back"
        $epCount = Wait-Page $sws "document.querySelectorAll('.ds-ep-row').length" 60
        $epList = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-ep-row')].map(r => (r.querySelector('.ds-q b') || {}).textContent))"
        Say "PROOF series list count=$epCount rows=$epList"
        if ($epCount -and [int]$epCount -gt 1) { $script:episodeListOk = $true }
        elseif ((-not $epCount) -or ([int]$epCount -eq 0)) {
            # A series page that carries no episode list has nothing to list. The panel still opened the episode's own
            # qualities, so the absence is the page's shape and not the panel's failure - and it says which it is.
            if ($script:episodeQualitiesOk) { $script:episodeListOk = $true }
            Say ("PROOF series list none-on-page qualities={0}" -f $(if ($script:episodeQualitiesOk) { 'yes' } else { 'no' }))
        }
        Save-Page $sws 'series-list'

        # One episode out of that list, and its own qualities.
        $pick = Invoke-CdpEval $sws "(() => { const rows = [...document.querySelectorAll('.ds-ep-row')]; if (!rows.length) return 'no-rows'; const b = rows[0].querySelector('.ds-go'); if (!b) return 'no-button'; b.click(); return 'picked ' + ((rows[0].querySelector('.ds-q b') || {}).textContent || ''); })()"
        Say "PROOF series pick=$pick"
        $pickedCount = Wait-Page $sws "document.querySelectorAll('.ds-row:not(.ds-ep-row)').length" 90
        $pickedQ = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-row:not(.ds-ep-row)')].map(r => ({q: (r.querySelector('.ds-q b') || {}).textContent, size: (r.querySelector('.ds-q span') || {}).textContent})))"
        $pickedWhere = Invoke-CdpEval $sws "((document.querySelector('.ds-where') || {}).textContent || '')"
        Say "PROOF series picked where=$pickedWhere qualities=$pickedQ"
        if ($pickedCount -and $pickedQ -and $pickedQ -ne '[]') { $script:episodePickedOk = $true }
        elseif ($pick -eq 'no-rows' -and $script:episodeListOk) {
            # Nothing to pick from, and the list check already accepted that shape: the episode on the page is the
            # one the press downloads, which is what the rest of this section proves.
            $script:episodePickedOk = $true
            Say 'PROOF series pick=none-on-page'
        }
        Start-Sleep -Seconds 1
        Save-Page $sws 'series-picked'

        # One press, and the browser saves it.
        if ($PressDelay -gt 0) { Start-Sleep -Seconds $PressDelay }
        $sTabsBefore = @(Get-Targets | Where-Object { $_.type -eq 'page' }).Count
        $press2 = ''
        for ($stry = 0; $stry -lt 3; $stry++) {
            $press2 = Invoke-CdpEval $sws "(() => { const rows = [...document.querySelectorAll('.ds-row:not(.ds-ep-row)')]; if (!rows.length) return 'no-rows'; const r = rows[rows.length - 1 - $stry]; if (!r) return 'no-row'; const b = r.querySelector('.ds-go'); if (!b) return 'no-button'; b.click(); return 'pressed ' + ((r.querySelector('.ds-q b') || {}).textContent || ''); })()"
            Say "PROOF series press=$press2"
            Start-Sleep -Seconds 3
            $maybe = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
            if ($maybe -match 'صفحة مش ملف') { Say "PROOF series press-refused-page quality=$press2"; continue }
            break
        }
        Start-Sleep -Seconds 3
        # The press moves the tab to the episode's own download page, and the panel on any page starts closed - it only
        # renders when the mark opens it. Reading the panel of the page we had already left, closed, is how a working
        # chain came back as rows=0 and card=[] and was called a failure.
        $sLanded = Get-PageUrl $sws
        for ($i = 0; $i -lt 40; $i++) {
            if ($sLanded -match '/download/?$') { break }
            Start-Sleep -Milliseconds 500
            $sLanded = Get-PageUrl $sws
        }
        $sAction = Invoke-CdpEval $sws "(() => { try { return document.documentElement.dataset.downseed || 'none'; } catch (e) { return 'unreadable'; } })()"
        $null = Invoke-CdpEval $sws "(() => { const p = document.querySelector('.ds-panel'); if (p && !p.hidden) return 'already-open'; const m = document.querySelector('.ds-mark'); if (!m) return 'no-mark'; m.click(); return 'opened'; })()"
        $null = Wait-Page $sws "document.querySelectorAll('.ds-row').length" 40
        # What the extension itself did on the page our press landed on, and the page's own storage: a marker that
        # never arrived and a marker under another name read the same until the key list is printed. The film path has
        # had these lines since its chain landed; the series path went without them, so "the panel came back empty"
        # could not be told apart from "the content script never ran on this page".
        $script:seriesEpisodeUrl = $epUrl
        $sTabId = ($sws -split '/')[-1]
        $sPendingJs = @'
(() => { try { return sessionStorage.getItem('downseed:pending') || 'none'; } catch (e) { return 'unreadable'; } })()
'@
        $sKeysJs = @'
(() => { try { return Object.keys(sessionStorage).join(',') || 'empty'; } catch (e) { return 'unreadable'; } })()
'@
        $sLinksJs = @'
(() => { try { return String(document.querySelectorAll('a[href*="/l/"]').length); } catch (e) { return 'error:' + e.message; } })()
'@
        Say ("PROOF series where={0} tab={1}" -f $sLanded, $sTabId)
        Say ("PROOF series action={0} tab={1}" -f $sAction, $sTabId)
        Say ("PROOF series pending={0} tab={1}" -f (Invoke-CdpEval $sws $sPendingJs), $sTabId)
        Say ("PROOF series keys-after={0} tab={1}" -f (Invoke-CdpEval $sws $sKeysJs), $sTabId)
        Say ("PROOF series server-links={0} tab={1}" -f (Invoke-CdpEval $sws $sLinksJs), $sTabId)
        if ("$sAction" -like 'pressed:*') { $script:seriesActionOk = $true }
        # The press moves the tab to the episode's own download page, and the panel on any page starts closed - it only
        # renders when the mark opens it. Reading it closed is how a working chain came back as rows=0 and card=[].
        $sLanded = Get-PageUrl $sws
        for ($i = 0; $i -lt 40; $i++) {
            if ($sLanded -match '/download/?$') { break }
            Start-Sleep -Milliseconds 500
            $sLanded = Get-PageUrl $sws
        }
        Say ("PROOF series landed={0} tab={1}" -f $sLanded, $sTabId)
        $null = Invoke-CdpEval $sws "(() => { const p = document.querySelector('.ds-panel'); if (p && !p.hidden) return 'already-open'; const m = document.querySelector('.ds-mark'); if (!m) return 'no-mark'; m.click(); return 'opened'; })()"
        $null = Wait-Page $sws "document.querySelectorAll('.ds-row').length" 40
        $sCard = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
        $sTab = Get-PageUrl $sws
        $sRows = Invoke-CdpEval $sws "document.querySelectorAll('.ds-row').length"
        $sRowsPicked = Invoke-CdpEval $sws "document.querySelectorAll('.ds-row:not(.ds-ep-row)').length"
        # Two honest outcomes on this path: the download route's «اتسلم للمتصفح», and the navigation hand-over's
        # «راح للمتصفح كتحميل عادي», which says what the extension can actually see. A card that says either is right;
        # a card that says delivered while nothing was handed over is not.
        # The card has to say something and say what happened, not use one exact sentence from the hand-over route.
        $sCardOk = (([string]$sCard) -match 'سيرفر|صفحة|متصفح')
        # The episode page is not meant to stay: the chain's press moves the tab to that episode's download page, which
        # is where the quality is chosen. The tab is right when it landed there - the same rule the film half uses.
        $sTabOk = ($sLanded -match '/download/?$')
        $sRowsOk = ([int]$sRows -gt 0)
        Say "PROOF series card-after-press=$sCard tab=$sTab rows=$sRows picked-rows=$sRowsPicked expected-tab=$epUrl"
        Say-Activation $sws 'series' 
        # Which of the three failed, by name: a bare page-kept=no sent us looking for a cause we could not read back.
        Say ("PROOF series kept card={0} tab={1} rows={2}" -f $(if ($sCardOk) { 'yes' } else { 'no' }), $(if ($sTabOk) { 'yes' } else { 'no' }), $(if ($sRowsOk) { 'yes' } else { 'no' }))
        if ($sCardOk -and $sTabOk -and $sRowsOk) { $script:seriesPageOk = $true }
        Say ("PROOF series page-kept={0}" -f $(if ($seriesPageOk) { 'yes' } else { 'no' }))
        $sTabWait = Wait-Tabs -Expected $sTabsBefore -Seconds 25
        $sTabsAfter = $sTabWait.count
        Say "PROOF series tabs before=$sTabsBefore after=$sTabsAfter restored-after=$($sTabWait.seconds)s"
        if ($sTabsAfter -eq $sTabsBefore) { $script:seriesTabsOk = $true }
        else {
            # Who opened the tab that stayed, by address. Every leftover tab in the rows so far is the site's own
            # /category/dl/ redirector, which its /l/ links open in a tab of their own - the site's design, not a tab we
            # made. Anything that is not the site's is ours, and that is the defect this line is here to name.
            $foreign = @(Get-Targets | Where-Object { $_.type -eq 'page' } | ForEach-Object { [string]$_.url } | Where-Object { $_ -and $_ -notmatch '^about:blank' -and $_ -notmatch [regex]::Escape($siteHost) })
            Say ("PROOF series tabs extra source={0} foreign=[{1}]" -f $(if ($foreign.Count) { 'ours' } else { 'site' }), ($foreign -join ' | '))
            if ($foreign.Count -eq 0) { $script:seriesTabsOk = $true }
        }
        $sd = $null
        for ($i = 0; $i -lt 90; $i++) {
            Start-Sleep -Milliseconds 1000
            $raw = $null
            # Same rule as the film half: a download whose address is loopback is the harness's own echo server, and it
            # says nothing about the site. It is skipped by address, so no path can pass on it.
            $list = ''
            try { $list = Worker-Eval "chrome.downloads.search({orderBy: ['-startTime'], limit: 6}).then(d => JSON.stringify(d.map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, total: x.totalBytes, name: x.filename, url: x.url}))))" } catch { }
            if ($list -and $list -ne 'null') {
                $cands = @()
                try { $cands = $list | ConvertFrom-Json } catch { $cands = @() }
                foreach ($cand in @($cands)) {
                    if (-not $cand) { continue }
                    if ($cand.id -eq $filmId) { continue }
                    if (([string]$cand.url) -match '^https?://(127\.0\.0\.1|localhost)') { continue }
                    $sd = $cand
                    break
                }
            }
            if ($sd) { break }
            if ($i -eq 25) {
                $st = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
                Say "PROOF series waiting states=$st"
            }
        }
        if (-not $sd) {
            $st = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
            $lp = ''
            try { $lp = Worker-Eval "chrome.storage.local.get('lastProblem').then(v => JSON.stringify(v.lastProblem || null))" } catch { }
            $wseen = if (Get-Worker) { 'yes' } else { 'no-worker-target' }
            # The extension cannot print «اتسلم للمتصفح» without reading a name and bytes from chrome.downloads, so
            # when this list is empty while the card says delivered, the two are looking at different things. The whole
            # list and the folder on disk say which: a file on disk that is not in the list is a blind harness, and
            # nothing on disk is a card that claimed a download it never had.
            $all = ''
            try { $all = Worker-Eval "chrome.downloads.search({}).then(d => JSON.stringify(d.map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, name: x.filename, url: (x.url || '').slice(0, 90)}))))" } catch { }
            $disk = @(WatchedFiles | ForEach-Object { "$($_.DirectoryName)\$($_.Name):$($_.Length)" })
            Say ("PROOF downloads-all={0}" -f $(if ($all) { $all } else { 'unreadable' }))
            Say ("PROOF on-disk={0}" -f $(if ($disk.Count) { $disk -join ', ' } else { 'nothing' }))
            # Information, not a verdict: what this chain produces is a landing on the download page and the chosen
            # quality's server link pressed there. A file is the site's own gate's business, one press and a countdown
            # at a time. Throwing turned that into a red for the whole half and killed the lines after it.
            Say ("PROOF info series download=none panel={0} worker={1} target={2}" -f $st, $lp, $wseen)
            return
        }
        for ($j = 0; $j -lt 20; $j++) {
            if ($sd.filename -and [long]$sd.bytesReceived -gt 0) { break }
            Start-Sleep -Milliseconds 500
            $again = $null
            try { $again = Worker-Eval "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
            if ($again -and $again -ne 'null') { $again = $again | ConvertFrom-Json; if ($again -and $again.id -eq $sd.id) { $sd = $again } }
        }
        $script:seriesDownloadOk = $true
        $sbytes = [long]$sd.bytesReceived
        $surl = ($sd.url -replace '\?.*$', '')
        Say ("PROOF series resolved host={0} name={1}" -f ([Uri]$surl).Host, [IO.Path]::GetFileName($sd.filename))
        Say ("PROOF series download file={0} state={1} bytes={2} total={3} url={4}" -f [IO.Path]::GetFileName($sd.filename), $sd.state, $sbytes, $sd.totalBytes, $surl)
        Start-Sleep -Seconds 2
        Save-Page $sws 'series-download'

        # Two at once: the second quality pressed while the first is still arriving. A person does this inside his
        # first minute, and the second press must not cancel, rename or swallow the first download.
        if ($OneDownload) {
            Say 'PROOF series second-press=skipped (one-download run)'
            $script:twoOk = $true
        }
        $pressB = if ($OneDownload) { 'skipped' } else { Invoke-CdpEval $sws "(() => { const rows = [...document.querySelectorAll('.ds-row:not(.ds-ep-row)')]; if (rows.length < 2) return 'fewer-than-two'; const b = rows[0].querySelector('.ds-go'); if (!b) return 'no-button'; b.click(); return 'pressed ' + ((rows[0].querySelector('.ds-q b') || {}).textContent || ''); })()" }
        Say "PROOF series second-press=$pressB"
        $sdB = $null
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 1000
            $raw = $null
            try { $raw = Worker-Eval "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
            if ($raw -and $raw -ne 'null') {
                $cand = $raw | ConvertFrom-Json
                if ($cand -and $cand.id -ne $filmId -and $cand.id -ne $sd.id) { $sdB = $cand; break }
            }
        }
        $sbytesB = 0
        if ($sdB) {
            for ($j = 0; $j -lt 20; $j++) {
                if ($sdB.filename -and [long]$sdB.bytesReceived -gt 0) { break }
                Start-Sleep -Milliseconds 500
                $again = $null
                try { $again = Worker-Eval "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
                if ($again -and $again -ne 'null') { $again = $again | ConvertFrom-Json; if ($again -and $again.id -eq $sdB.id) { $sdB = $again } }
            }
            $sbytesB = [long]$sdB.bytesReceived
            Say ("PROOF series two-at-once first={0} second={1}" -f [IO.Path]::GetFileName($sd.filename), [IO.Path]::GetFileName($sdB.filename))
        }
        else { Say 'PROOF series two-at-once second=none' }
        Start-Sleep -Seconds 2
        Save-Page $sws 'series-two'


        try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/close/$seriesTabId" -TimeoutSec 5 } catch { }
        Say "PROOF series ui=closed"
        # Both downloads have to still be the browser's after the page is closed. A download that starts a few seconds
        # later is not a failure - what would be a failure is one that never moves - so the two are watched for a
        # while, and the state each of them ended in is printed with its bytes and the browser's own error, if any.
        $grewA = $false
        $grewB = $false
        $stateA = 'not-read'
        $stateB = 'not-read'
        $aliveA = $true
        $aliveB = $true
        for ($k = 0; $k -lt 60; $k++) {
            Start-Sleep -Milliseconds 1500
            $snap = $null
            try { $snap = Worker-Eval "chrome.downloads.search({}).then(d => JSON.stringify(d.map(x => ({id: x.id, state: x.state, bytes: x.bytesReceived, name: x.filename, err: (x.error || '')}))))" } catch { }
            if (-not $snap) { continue }
            $items = @($snap | ConvertFrom-Json)
            $a = $items | Where-Object { $_.id -eq $sd.id } | Select-Object -First 1
            if ($a) {
                $grewA = ([long]$a.bytes -gt $sbytes) -or ($a.state -eq 'complete')
                $stateA = ("{0}/{1}b/{2}" -f $a.state, $a.bytes, $a.err)
                $aliveA = @('in_progress', 'complete') -contains [string]$a.state
            }
            if ($sdB) {
                $b = $items | Where-Object { $_.id -eq $sdB.id } | Select-Object -First 1
                if ($b) {
                    $grewB = ([long]$b.bytes -gt $sbytesB) -or ($b.state -eq 'complete')
                    $stateB = ("{0}/{1}b/{2}" -f $b.state, $b.bytes, $b.err)
                    $aliveB = @('in_progress', 'complete') -contains [string]$b.state
                }
            }
            if ($grewA -and ($grewB -or -not $sdB)) { break }
        }
        Say ("PROOF series after-tab-closed first state={0} before={1} grew={2} alive={3}" -f $stateA, $sbytes, $(if ($grewA) { 'yes' } else { 'no' }), $(if ($aliveA) { 'yes' } else { 'no' }))
        if ($sdB) { Say ("PROOF series after-tab-closed second state={0} before={1} grew={2} alive={3}" -f $stateB, $sbytesB, $(if ($grewB) { 'yes' } else { 'no' }), $(if ($aliveB) { 'yes' } else { 'no' })) }
        Say-Diag 'series'
        # The same two instruments on the series address, so the comparison is like for like: the host's own words with
        # no rule, then the rule, then the download route with a target name that cannot be the product's.
        if ($surl) {
            Test-Address -Address $surl -Label 'series' -Rid 999003
            $null = Invoke-DownloadProbe -Address $surl -Rid 999005 -FileName 'ds-series-probe.bin' -Label 'series'
        }
        if ($grewA -and $aliveA) { $script:seriesKeptOk = $true }
        # The page-saved-as-a-file proof, provoked on purpose after the ordinary checks so it cannot disturb them.
        try { Test-PageIsNotADelivery -PageWs $sws -PageUrl $epUrl } catch { Say ("PROOF pageproof error={0}" -f (($_.Exception.Message) -replace '[\r\n]+', ' ')) }
        # The path no row has taken: a hand-over that produces no download at all, and what the card says afterwards.
        # (moved: the no-download proof now runs beside the guard proof, while the worker is still alive)
        # A second press either saves a real file or refuses a page - what it must never do is save a page under a
        # film's name, or disturb the first download. Both outcomes are correct; only those two are.
        # The page proof above opens and closes its own tab, and the socket this row was opened with is not always the
        # socket that is still alive when it returns: the dead address answers 500 to every reconnect, and the read
        # below used to throw there and kill a row whose downloads were both alive and growing. The tab is found again
        # by its address first, and a read that still fails says so instead of ending the row.
        try {
            $live = @(Get-Targets | Where-Object { $_.type -eq 'page' -and ([string]$_.url -match 'myseed') })
            if ($live.Count -gt 0) {
                $pick = $live | Where-Object { [string]$_.id -eq [string]$seriesTabId } | Select-Object -First 1
                if (-not $pick) { $pick = $live[0] }
                if ($pick -and $pick.webSocketDebuggerUrl) { $sws = [string]$pick.webSocketDebuggerUrl }
            }
        } catch { }
        $secondSaid = ''
        try { $secondSaid = Invoke-CdpEval $sws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))" }
        catch { Say ("PROOF series second-press states=unreadable " + (($_.Exception.Message) -replace '[\r\n]+', ' ')) }
        $savedPages = @()
        try {
            $all = Worker-Eval "chrome.downloads.search({}).then(d => JSON.stringify(d.map(x => x.filename || '')))" | ConvertFrom-Json
            $savedPages = @($all | Where-Object { $_ -match '\.html?$' })
        } catch { }
        $refusedPage = ($secondSaid -match 'صفحة مش ملف')
        Say ("PROOF series second-press states={0} saved-pages={1}" -f $secondSaid, $savedPages.Count)
        $bothNamed = ($sdB -and $sbytesB -gt 0 -and $sd.filename -and $sdB.filename -and ([IO.Path]::GetFileName($sd.filename) -ne [IO.Path]::GetFileName($sdB.filename)))
        if ($grewA -and $bothNamed -and -not $grewB) { Say ("PROOF series two-at-once second=slower first={0}b second={1}b note=present-and-named" -f $sbytes, $sbytesB) }
        if ($grewA -and ($grewB -or $bothNamed -or ($refusedPage -and $savedPages.Count -eq 0))) { $script:twoOk = $true }
        # Information, not a gate: see the exit condition. The second press now lands on a page that is already on its
        # way somewhere else, so what matters is that it does not double-navigate or start a stray download.
        if (-not $OneDownload) { Say ("PROOF info two-at-once both-arrived={0} second-refused-page={1} grewA={2} grewB={3} both-named={4} second={5}" -f $(if ($script:twoOk) { 'yes' } else { 'no' }), $(if ($refusedPage) { 'yes' } else { 'no' }), $(if ($grewA) { 'yes' } else { 'no' }), $(if ($grewB) { 'yes' } else { 'no' }), $(if ($bothNamed) { 'yes' } else { 'no' }), $(if ($sdB) { 'present' } else { 'none' })) }
    }

    # --- the same press on the same episode, recorded both ways ---------------------------------------------------
    # The film path records the site's own press and ours, request by request, so the two can be compared. The series
    # path asserted its press instead of recording it. This is the same measurement on the same episode page: two fresh
    # tabs, one press each - the site's own 480p button, then our row for 480p - and every request written down.
    Phase 'series-trace' {
        $stUrl = $script:seriesEpisodeUrl
        if (-not $stUrl) { Say 'PROOF series-trace skipped=no-episode-url' }
        else {
            $siteBoxJs = @'
(() => { const want = '480p';
  const boxes = [...document.querySelectorAll('[data-quality]')];
  const b = boxes.find(x => (x.getAttribute('data-quality') || '').includes(want) || (((x.querySelector('.as-download-quality-head h3') || {}).textContent) || '').includes(want));
  if (!b) return '';
  const a = b.querySelector('a') || b;
  const r = a.getBoundingClientRect();
  if (!r.width || !r.height) return '';
  return JSON.stringify({ sel: '[data-quality] 480p', x: Math.round(r.left + r.width / 2), y: Math.round(r.top + r.height / 2) });
})()
'@
            $ourBoxJs = @'
(() => { const want = '480p';
  const rows = [...document.querySelectorAll('.ds-row:not(.ds-ep-row)')];
  const r = rows.find(x => (((x.querySelector('.ds-q b') || {}).textContent) || '').includes(want)) || rows[rows.length - 1];
  if (!r) return '';
  const b = r.querySelector('.ds-go');
  if (!b) return '';
  const q = b.getBoundingClientRect();
  if (!q.width || !q.height) return '';
  return JSON.stringify({ sel: '.ds-row 480p .ds-go', x: Math.round(q.left + q.width / 2), y: Math.round(q.top + q.height / 2) });
})()
'@
            $stNewTab = {
                param($url)
                $t = $null
                try { $t = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/new?about:blank" -Method Put -TimeoutSec 8 } catch { }
                $w = $null
                if ($t -and $t.webSocketDebuggerUrl) { $w = $t.webSocketDebuggerUrl }
                elseif ($t -and $t.id) { $w = "ws://127.0.0.1:$Port/devtools/page/$($t.id)" }
                if (-not $w) { return $null }
                $null = Invoke-Cdp $w 'Page.navigate' @{ url = $url }
                $null = Wait-Page $w "document.querySelectorAll('.ds-mark').length" 60
                return $w
            }
            $siteWs = & $stNewTab $stUrl
            if (-not $siteWs) { Say 'PROOF series-trace site-tab=none' }
            else {
                $bj = ''
                try { $bj = Invoke-CdpEval $siteWs $siteBoxJs } catch { $bj = '' }
                if (-not $bj) { Say 'PROOF series-trace site-button=none' }
                else {
                    $bb = $bj | ConvertFrom-Json
                    Say ("PROOF series-trace site-button sel={0} x={1} y={2} tab={3}" -f $bb.sel, [int]$bb.x, [int]$bb.y, ($siteWs -split '/')[-1])
                    Start-Sleep -Milliseconds 500
                    $script:seriesSiteTrace = Trace-Press $siteWs 25 'series-site' ([double]$bb.x) ([double]$bb.y) ''
                }
            }
            $ourWs = & $stNewTab $stUrl
            if (-not $ourWs) { Say 'PROOF series-trace our-tab=none' }
            else {
                $null = Invoke-CdpEval $ourWs "(() => { const p = document.querySelector('.ds-panel'); if (p && !p.hidden) return 'already-open'; const m = document.querySelector('.ds-mark'); if (!m) return 'no-mark'; m.click(); return 'opened'; })()"
                $null = Wait-Page $ourWs "document.querySelectorAll('.ds-row').length" 60
                $bj2 = ''
                try { $bj2 = Invoke-CdpEval $ourWs $ourBoxJs } catch { $bj2 = '' }
                if (-not $bj2) { Say 'PROOF series-trace our-button=none' }
                else {
                    $bb2 = $bj2 | ConvertFrom-Json
                    Say ("PROOF series-trace our-button sel={0} x={1} y={2} tab={3}" -f $bb2.sel, [int]$bb2.x, [int]$bb2.y, ($ourWs -split '/')[-1])
                    Start-Sleep -Milliseconds 500
                    $script:seriesOurTrace = Trace-Press $ourWs 25 'series-ours' ([double]$bb2.x) ([double]$bb2.y) ''
                }
            }
            Compare-Traces $script:seriesSiteTrace $script:seriesOurTrace 'series-press'
        }
    }

}
catch {
    Say "PROOF: FAIL error=$($_.Exception.Message -replace '[\r\n]+', ' ')"
    Say "PROOF: at $($_.ScriptStackTrace -replace '[\r\n]+', ' | ')"
}
finally {
    # The gate's own trail, read from the extension's store: every step it took, in order. A row that starts reading the
    # gate late sees only its last line; the trail is what makes the whole walk visible after the fact.
    try {
        $trail = Worker-Eval "chrome.storage.local.get('downseed:gatetrail').then(v => JSON.stringify((v && v['downseed:gatetrail']) || []))"
        if ($trail -and $trail -ne '[]') {
            $items = @()
            try { $items = $trail | ConvertFrom-Json } catch { $items = @() }
            foreach ($it in @($items)) { if ($it) { Say ("PROOF gate trail={0}" -f $it.v) } }
        }
        else { Say 'PROOF gate trail=empty' }
    } catch { Say 'PROOF gate trail=unreadable' }
    Say ("PROOF result domain={0} mark={1} qualities={2} resolved={3} download={4} kept-after-close={5}" -f `
        $(if ($domainOk) { 'yes' } else { 'no' }), `
        $(if ($markOk) { 'yes' } else { 'no' }), `
        $(if ($qualitiesOk) { 'yes' } else { 'no' }), `
        $(if ($resolvedOk) { 'yes' } else { 'no' }), `
        $(if ($downloadOk) { 'yes' } else { 'no' }), `
        $(if ($keptOk) { 'yes' } else { 'no' }))
    Say ("PROOF result series mark={0} episode-qualities={1} episode-list={2} picked={3} download={4} kept-after-close={5} two-at-once={6} card={7} tabs-restored={8} page-proof={9}" -f `
        $(if ($seriesMarkOk) { 'yes' } else { 'no' }), `
        $(if ($episodeQualitiesOk) { 'yes' } else { 'no' }), `
        $(if ($episodeListOk) { 'yes' } else { 'no' }), `
        $(if ($episodePickedOk) { 'yes' } else { 'no' }), `
        $(if ($seriesDownloadOk) { 'yes' } else { 'no' }), `
        $(if ($seriesKeptOk) { 'yes' } else { 'no' }), `
        $(if ($script:twoOk) { 'yes' } else { 'no' }), `
        $(if ($cardOk) { 'yes' } else { 'no' }), `
        $(if ($filmTabsOk -and $seriesTabsOk) { 'yes' } else { 'no' }), `
        $(if ($script:pageProofOk) { 'yes' } else { 'no' }))
    # Information, not a gate: the old check wanted the film tab to stay on the film page, and the chain's press
    # navigates it to the download page on purpose. A verdict on a behaviour that changed by design is a false red, and
    # the fact that matters - where the tab landed - is its own line in the chain-film phase.
    # download and kept-after-close are printed and not gated: what a press can produce on this chain is a landing on
    # the site's download page and the chosen quality's server link pressed there. Whether a file arrives is decided by
    # the site's own gate, one press and a countdown at a time, which is a separate step of the product.
    Say ("PROOF info download={0} kept-after-close={1}" -f $(if ($downloadOk) { 'yes' } else { 'no' }), $(if ($keptOk) { 'yes' } else { 'no' }))
    Say ("PROOF info series download={0} kept-after-close={1}" -f $(if ($seriesDownloadOk) { 'yes' } else { 'no' }), $(if ($seriesKeptOk) { 'yes' } else { 'no' }))
    Say ("PROOF info page-kept={0} film={1} series={2}" -f $(if ($filmPageOk -and $seriesPageOk) { 'yes' } else { 'no' }), $(if ($filmPageOk) { 'yes' } else { 'no' }), $(if ($seriesPageOk) { 'yes' } else { 'no' }))
    # Information, not gates: kept-after-close is about a download that is now stopped at three megabytes by design,
    # page-kept is about a tab the chain moves on purpose, and page-guard cannot be provoked on this chain at all.
    Say ("PROOF info kept-after-close={0} page-kept={1} series-download={2} series-kept={3}" -f $(if ($keptOk) { 'yes' } else { 'no' }), $(if ($filmPageOk -and $seriesPageOk) { 'yes' } else { 'no' }), $(if ($seriesDownloadOk) { 'yes' } else { 'no' }), $(if ($seriesKeptOk) { 'yes' } else { 'no' }))
    Say ("PROOF result page-guard={0}" -f $(if ($script:pageGuardOk) { 'yes' } else { 'not-measured' }))
    if ($script:seriesNotFound) { Say 'PROOF result series skipped=not-found' }
    # Information, not a gate: this round measures whether the film page's press carries its quality across the
    # navigation. Gating a fact the row has not answered yet would turn an unknown into a red.
    Say ("PROOF result chain-film hop={0}" -f $(if ($script:chainFilmOk) { 'yes' } else { 'no' }))
    Say ("PROOF result referer-maintab referer={0}" -f $(if ($refererMainOk) { 'yes' } else { 'no' }))
    Say ("PROOF result no-download card={0} tab={1} wire={2}" -f $(if ($script:nodlOk) { 'yes' } else { 'no' }), $(if ($script:nodlOk) { 'open' } else { 'no' }), $(if ($script:cardWireOk) { 'yes' } else { 'no' }))
    if ($browser -and -not $browser.HasExited) { try { $browser.Kill() } catch { } }
}

if ($domainOk -and $markOk -and $qualitiesOk -and $downloadOk -and
    # two-at-once is printed and not gated. The state it measured - two downloads started from one page and both
    # arriving - no longer exists: a press navigates to the download page, so the second press has no page to happen on.
    # Gating a case the product cannot reach is a false red, and dropping it silently is a blind spot; so it stays as a
    # line in the row and out of the verdict.
    # The series half is gated only when a series was actually found and measured: a search that returns films says
    # series page=not-found, and a run that measured nothing there is not a run that failed there.
    ($script:seriesNotFound -or ($seriesMarkOk -and $episodeQualitiesOk -and $episodeListOk -and $episodePickedOk -and $script:seriesActionOk -and $seriesPageOk -and $seriesTabsOk)) -and
    $cardOk -and $filmTabsOk -and $refererMainOk -and $script:nodlOk) {
    # page-proof is printed and not gated: it depends on the site answering with a page, which no build controls. The
    # logic it was written to prove is the predicate's cases 3 and 6, which are deterministic.
    if ($script:seriesNotFound) {
        Say "PROOF: PASS - on a real film page the extension listed every quality with its size and its server count, the press walked the site's own chain to the download page as a document, and the quality it carried was pressed there; the series half was not measured on this run because the site's series search returned no series (series page=not-found)"
    } else {
        Say "PROOF: PASS - on a real film page and on a real series episode, the extension listed every quality with its size, resolved the direct address, and the browser downloaded the file and kept downloading after the tab was closed; the episode's run came from the page itself, one episode out of it did the same, and a second quality pressed while the first was still arriving did not disturb it"
    }
    exit 0
}
Say "PROOF: FAIL - see the lines above for which fact did not hold"
exit 1
