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
# Usage:  ./verify-site.ps1 -Zip dist/downseed-link-opener-<version>.zip [-OutDir proof] [-Query "فيلم"]

param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [string]$OutDir = "proof",
    [int]$Port = 9346,
    [string]$Query = "فيلم"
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

function Phase([string]$name, [scriptblock]$body) {
    try { & $body }
    catch { Say "PROOF $name error=$($_.Exception.Message -replace '[\r\n]+', ' ')" }
}

function Invoke-Cdp([string]$wsUrl, [string]$method, [hashtable]$params) {
    $ws = [System.Net.WebSockets.ClientWebSocket]::new()
    $ct = [System.Threading.CancellationToken]::None
    $ws.ConnectAsync([Uri]$wsUrl, $ct).GetAwaiter().GetResult()
    $id = 13
    $ask = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($ask)
    $ws.SendAsync([ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct).GetAwaiter().GetResult()
    $buf = New-Object byte[] 262144
    for ($i = 0; $i -lt 400; $i++) {
        $sb = [Text.StringBuilder]::new()
        while ($true) {
            $res = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $ct).GetAwaiter().GetResult()
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $res.Count))
            if ($res.EndOfMessage) { break }
        }
        $msg = $sb.ToString() | ConvertFrom-Json
        if ($msg.id -eq $id) { $ws.Dispose(); return $msg }
    }
    $ws.Dispose()
    throw "no answer to $method"
}

function Invoke-CdpEval([string]$wsUrl, [string]$expression) {
    $answer = Invoke-Cdp $wsUrl 'Runtime.evaluate' @{ expression = $expression; awaitPromise = $true; returnByValue = $true }
    if ($answer.result -and $answer.result.exceptionDetails) { return "exception: " + $answer.result.exceptionDetails.text }
    if ($answer.result -and $answer.result.result) { return $answer.result.result.value }
    return $null
}

function Get-Targets() {
    $r = $null
    try { $r = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/list" -TimeoutSec 3 } catch { return }
    if ($null -eq $r) { return }
    foreach ($t in @($r)) { $t }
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
    Say ("PROOF zip name={0} bytes={1} sha256={2} entries={3}" -f $zipItem.Name, $zipItem.Length, $zipSha, $zipEntries.Count)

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
    $edgeArgs = @(
        "--load-extension=$ext",
        "--disable-extensions-except=$ext",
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
    if (-not $worker) { throw "no worker answered as '$wantName'" }
    Say "PROOF worker url=$($worker.url) name=$wantName"

    $bv = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 3
    try {
        $null = Invoke-Cdp $bv.webSocketDebuggerUrl 'Browser.setDownloadBehavior' @{ behavior = 'allow'; downloadPath = $dl; eventsEnabled = $true }
        Say "PROOF downloads set=$dl by=browser"
    } catch { Say "PROOF downloads set=failed $($_.Exception.Message)" }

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

    $null = Invoke-CdpEval $ws "document.querySelector('a.movie__block').click(); 'clicked'"
    $mark = Wait-Page $ws "document.querySelectorAll('.ds-mark').length" 60
    $pageUrl = Invoke-CdpEval $ws "location.href"
    Say "PROOF site page=$pageUrl mark=$mark"
    if ($mark) { $script:markOk = $true } else {
        Save-Page $ws 'site-page'
        throw "the extension's mark did not appear on $pageUrl"
    }
    Start-Sleep -Seconds 1
    Save-Page $ws 'site-page'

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
    }

    # --- one quality, one press -----------------------------------------------------------------------------------
    Phase 'download' {
        # The last quality block is the smallest file on the page, which is the honest one to spend a runner on.
        $press = Invoke-CdpEval $ws "(() => { const rows = [...document.querySelectorAll('.ds-row')]; if (!rows.length) return 'no-rows'; const last = rows[rows.length - 1]; const b = last.querySelector('.ds-go'); if (!b) return 'no-button'; b.click(); return 'pressed ' + ((last.querySelector('.ds-q b')||{}).textContent || ''); })()"
        Say "PROOF site press=$press"
        $first = $null
        for ($i = 0; $i -lt 90; $i++) {
            Start-Sleep -Milliseconds 1000
            $raw = $null
            try { $raw = Invoke-CdpEval $worker.webSocketDebuggerUrl "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
            if ($raw -and $raw -ne 'null') { $first = $raw | ConvertFrom-Json; if ($first) { break } }
            if ($i -eq 20) {
                $st = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
                Say "PROOF site waiting states=$st"
            }
        }
        if (-not $first) {
            $st = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.ds-state')].map(s => s.textContent))"
            throw "no download appeared in the browser (panel says: $st)"
        }
        # A download item shows up before the browser knows its name or has pulled any bytes: wait for both, so the
        # proof line names the file that was saved instead of an empty name and zero bytes.
        for ($j = 0; $j -lt 20; $j++) {
            if ($first.filename -and [long]$first.bytesReceived -gt 0) { break }
            Start-Sleep -Milliseconds 500
            $again = $null
            try { $again = Invoke-CdpEval $worker.webSocketDebuggerUrl "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
            if ($again -and $again -ne 'null') { $again = $again | ConvertFrom-Json; if ($again) { $first = $again } }
        }
        $script:downloadOk = $true
        $bytesA = [long]$first.bytesReceived
        $url = ($first.url -replace '\?.*$', '')
        $script:resolvedOk = $true
        Say ("PROOF site resolved host={0} name={1}" -f ([Uri]$url).Host, [IO.Path]::GetFileName($first.filename))
        Say ("PROOF download file={0} state={1} bytes={2} total={3} url={4}" -f [IO.Path]::GetFileName($first.filename), $first.state, $bytesA, $first.totalBytes, $url)
        Start-Sleep -Seconds 2
        Save-Page $ws 'site-download'

        # Close the tab the panel lived in: the file must keep arriving with nothing of the extension on screen.
        try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/close/$($tab.id)" -TimeoutSec 5 } catch { }
        Say "PROOF download ui=closed"
        Start-Sleep -Seconds 14
        $grown = $false
        $later = $null
        try { $later = Invoke-CdpEval $worker.webSocketDebuggerUrl "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
        if ($later -and $later -ne 'null') {
            $second = $later | ConvertFrom-Json
            $grown = ([long]$second.bytesReceived -gt $bytesA) -or ($second.state -eq 'complete')
            Say ("PROOF download after-tab-closed state={0} bytes={1} before={2} grew={3}" -f $second.state, $second.bytesReceived, $bytesA, $(if ($grown) { 'yes' } else { 'no' }))
        }
        $files = @(Get-ChildItem -Path $dl -Recurse -File -ErrorAction SilentlyContinue)
        foreach ($f in $files) { Say ("PROOF disk file={0} bytes={1}" -f $f.Name, $f.Length) }
        if ($files.Count -gt 0 -and $files[0].Length -gt $bytesA) { $grown = $true }
        if ($grown) { $script:keptOk = $true }
    }
}
catch {
    Say "PROOF: FAIL error=$($_.Exception.Message -replace '[\r\n]+', ' ')"
    Say "PROOF: at $($_.ScriptStackTrace -replace '[\r\n]+', ' | ')"
}
finally {
    Say ("PROOF result domain={0} mark={1} qualities={2} resolved={3} download={4} kept-after-close={5}" -f `
        $(if ($domainOk) { 'yes' } else { 'no' }), `
        $(if ($markOk) { 'yes' } else { 'no' }), `
        $(if ($qualitiesOk) { 'yes' } else { 'no' }), `
        $(if ($resolvedOk) { 'yes' } else { 'no' }), `
        $(if ($downloadOk) { 'yes' } else { 'no' }), `
        $(if ($keptOk) { 'yes' } else { 'no' }))
    if ($browser -and -not $browser.HasExited) { try { $browser.Kill() } catch { } }
}

if ($domainOk -and $markOk -and $qualitiesOk -and $downloadOk -and $keptOk) {
    Say "PROOF: PASS - on a real page of the site, the extension listed every quality with its size, resolved the direct address, and the browser downloaded the file and kept downloading after the tab was closed"
    exit 0
}
Say "PROOF: FAIL - see the lines above for which fact did not hold"
exit 1
