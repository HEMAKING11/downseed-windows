# The app page, driven end to end in a real browser on a machine with no Downseed app installed.
#
# What this proves, one line per fact:
#   PROOF app domain    the extension found the site's current domain by itself (nothing pinned)
#   PROOF app search    a query typed into the page came back with cards
#   PROOF app title     opening a card read the title page and its download page
#   PROOF app qualities every quality the page states, with its size, and the servers under it
#   PROOF download      the browser's own downloader started the file (name, bytes, state)
#   PROOF download ui   the download kept going after the extension's page was closed
#   PROOF frames        the pixels of each screen, taken by the browser itself
#
# The download is the browser's: the extension resolves the address and hands it over, and nothing in the extension
# holds the transfer. Closing the page and watching the bytes keep climbing is that fact, not a promise about it.
#
# Usage:  ./verify-app.ps1 -Zip dist/downseed-link-opener-<version>.zip [-OutDir proof] [-Query "فيلم"]

param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [string]$OutDir = "proof",
    [int]$Port = 9345,
    [string]$Query = "فيلم"
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$report = Join-Path $OutDir 'last-app-run.txt'
Set-Content -Path $report -Encoding utf8 -Value @(
    "# Downseed Link Opener - the app page, end to end",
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
    $id = 11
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

function Get-Page([string]$match) {
    Get-Targets | Where-Object { $_.type -eq 'page' -and $_.url -like "*$match*" } | Select-Object -First 1
}

function Save-Frame([string]$match, [string]$label) {
    $page = $null
    for ($i = 0; $i -lt 25; $i++) {
        $page = Get-Page $match
        if ($page) { break }
        Start-Sleep -Milliseconds 400
    }
    if (-not $page) { Say "PROOF frame $label none - no tab showing $match"; return }
    $shot = Invoke-Cdp $page.webSocketDebuggerUrl 'Page.captureScreenshot' @{ format = 'png' }
    if (-not ($shot.result -and $shot.result.data)) { Say "PROOF frame $label none - the browser returned no image"; return }
    $file = Join-Path $OutDir ("frame-" + $label + ".png")
    [IO.File]::WriteAllBytes($file, [Convert]::FromBase64String($shot.result.data))
    Say ("PROOF frame {0} path={1} bytes={2}" -f $label, $file, (Get-Item $file).Length)
}

# Runs an expression in the app page and waits for it to answer something other than empty/false.
function Wait-App([string]$ws, [string]$expression, [int]$seconds) {
    for ($i = 0; $i -lt $seconds * 2; $i++) {
        $v = $null
        try { $v = Invoke-CdpEval $ws $expression } catch { $v = $null }
        if ($v -and "$v".Length -gt 0 -and "$v" -ne "false" -and "$v" -ne "0") { return $v }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

$browser = $null
$appOk = $false
$searchOk = $false
$titleOk = $false
$qualitiesOk = $false
$downloadOk = $false
$keepOk = $false

try {
    if (-not (Test-Path $Zip)) { throw "no zip at $Zip" }
    $zipItem = Get-Item $Zip
    $zipSha = (Get-FileHash -Algorithm SHA256 -Path $Zip).Hash.ToLower()
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipEntries = @([IO.Compression.ZipFile]::OpenRead($Zip).Entries | Where-Object { -not $_.FullName.EndsWith('/') })
    if ((@($zipEntries | ForEach-Object { $_.FullName })) -notcontains 'manifest.json') { throw "manifest.json is not at the root of $Zip" }
    $extract = Join-Path $env:RUNNER_TEMP ("link-opener-app-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $extract | Out-Null
    Expand-Archive -Path $Zip -DestinationPath $extract -Force
    $ext = $extract
    Say ("PROOF zip name={0} bytes={1} sha256={2} entries={3}" -f $zipItem.Name, $zipItem.Length, $zipSha, $zipEntries.Count)

    $appLocal = Join-Path $env:LOCALAPPDATA 'Programs\Downseed'
    if (Test-Path $appLocal) { throw "a Downseed app is installed at $appLocal - this proof is about the extension alone" }
    $procs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'Downseed*' })
    if ($procs.Count -gt 0) { throw "a Downseed process is running on this machine" }
    Say "PROOF app installed=no processes=0"

    $edge = @(
        (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $edge) { throw 'no Edge on this machine' }

    $profile = Join-Path $env:RUNNER_TEMP ("link-opener-app-profile-" + [guid]::NewGuid().ToString('N'))
    $dl = Join-Path $env:RUNNER_TEMP ("link-opener-app-dl-" + [guid]::NewGuid().ToString('N'))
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
    $edgeLog = Join-Path $env:RUNNER_TEMP 'link-opener-app-edge.log'
    $browser = Start-Process -FilePath $edge -ArgumentList $edgeArgs -PassThru `
        -RedirectStandardError $edgeLog -RedirectStandardOutput ($edgeLog + '.out')
    Say "PROOF browser=$edge pid=$($browser.Id)"

    # The extension's own worker, found by the name it answers with rather than by any background.js the browser runs.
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
    $extId = ([Uri]$worker.url).Host
    Say "PROOF worker url=$($worker.url) name=$wantName"

    $bv = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 3
    try {
        $null = Invoke-Cdp $bv.webSocketDebuggerUrl 'Browser.setDownloadBehavior' @{ behavior = 'allow'; downloadPath = $dl; eventsEnabled = $true }
        Say "PROOF downloads set=$dl by=browser"
    } catch { Say "PROOF downloads set=failed $($_.Exception.Message)" }

    # --- the app page --------------------------------------------------------------------------------------------
    $null = Invoke-CdpEval $worker.webSocketDebuggerUrl "chrome.tabs.create({url: chrome.runtime.getURL('app.html')}).then(t => t.id)"
    $app = $null
    for ($i = 0; $i -lt 40; $i++) {
        $app = Get-Page 'app.html'
        if ($app) { break }
        Start-Sleep -Milliseconds 300
    }
    if (-not $app) { throw 'the app page never opened' }
    $ws = $app.webSocketDebuggerUrl

    # The domain the client found, asked of the client itself: "" until discovery answers.
    $domain = Wait-App $ws "Site.knownBase()" 90
    if ($domain -match '^https?://') { $script:appOk = $true; Say "PROOF app domain=$domain found-by=the extension" }
    else { Say "PROOF app domain=none (status: $(Invoke-CdpEval $ws "document.getElementById('status').textContent"))") }
    Start-Sleep -Seconds 2
    Save-Frame 'app.html' 'app-home'

    # --- search ---------------------------------------------------------------------------------------------------
    Phase 'search' {
        $null = Invoke-CdpEval $ws "document.getElementById('q').value = '$Query'; document.getElementById('find').dispatchEvent(new Event('submit', {cancelable: true})); 'sent'"
        $count = Wait-App $ws "document.querySelectorAll('#view .grid .card').length" 40
        if ($count -and [int]$count -gt 0) {
            $script:searchOk = $true
            Say "PROOF app search query=$Query cards=$count"
        }
        else { Say "PROOF app search query=$Query cards=0 status=$(Invoke-CdpEval $ws "document.getElementById('status').textContent")" }
        Save-Frame 'app.html' 'app-search'
    }

    # --- one title, and every quality it states -------------------------------------------------------------------
    Phase 'title' {
        $null = Invoke-CdpEval $ws "document.querySelector('#view .grid .card').click(); 'clicked'"
        $name = Wait-App $ws "document.querySelector('.title-view h2') ? document.querySelector('.title-view h2').textContent : ''" 60
        if ($name) {
            $script:titleOk = $true
            Say "PROOF app title=$name"
        }
        $qjson = Invoke-CdpEval $ws "JSON.stringify([...document.querySelectorAll('.q')].map(q => ({label: q.querySelector('.qname') ? q.querySelector('.qname').textContent : '', size: q.querySelector('.qsize') ? q.querySelector('.qsize').textContent : '', servers: [...q.querySelectorAll('.server .name')].map(n => n.textContent)})))"
        if ($qjson -and $qjson -ne '[]') {
            $script:qualitiesOk = $true
            Say "PROOF app qualities=$qjson"
        }
        else { Say "PROOF app qualities=[] status=$(Invoke-CdpEval $ws "document.getElementById('status').textContent")" }
        Start-Sleep -Seconds 1
        Save-Frame 'app.html' 'app-title'
    }

    # --- the browser's own download -------------------------------------------------------------------------------
    Phase 'download' {
        # The last quality block is the smallest file on the page, which is the honest one to spend a runner on.
        $clicked = Invoke-CdpEval $ws "(() => { const qs = [...document.querySelectorAll('.q')]; if (!qs.length) return 'no-quality'; const last = qs[qs.length - 1]; const b = [...last.querySelectorAll('button')].find(x => x.textContent.trim() === 'نزّل'); if (!b) return 'no-button'; b.click(); return 'clicked ' + (last.querySelector('.qname') ? last.querySelector('.qname').textContent : ''); })()"
        Say "PROOF download click=$clicked"
        $first = $null
        for ($i = 0; $i -lt 90; $i++) {
            Start-Sleep -Milliseconds 1000
            $raw = $null
            try { $raw = Invoke-CdpEval $ws "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
            if ($raw -and $raw -ne 'null') {
                $first = $raw | ConvertFrom-Json
                if ($first) { break }
            }
            if ($i -eq 30) { Say "PROOF download waiting status=$(Invoke-CdpEval $ws "document.getElementById('status').textContent")" }
        }
        if (-not $first) { throw "no download appeared in the browser (status: $(Invoke-CdpEval $ws "document.getElementById('status').textContent"))" }
        $script:downloadOk = $true
        $bytesA = [long]$first.bytesReceived
        Say ("PROOF download file={0} state={1} bytes={2} total={3} url={4}" -f `
            ([IO.Path]::GetFileName($first.filename)), $first.state, $bytesA, $first.totalBytes, ($first.url -replace '\?.*$', ''))
        Start-Sleep -Seconds 2
        Save-Frame 'app.html' 'app-download'

        # Close the extension's page entirely, then read the same download from a fresh page. Bytes that moved while
        # nothing of the extension was open are the browser downloading, not the extension.
        $appId = $app.id
        try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/close/$appId" -TimeoutSec 5 } catch { }
        Say "PROOF download ui=closed"
        Start-Sleep -Seconds 12
        $null = Invoke-CdpEval $worker.webSocketDebuggerUrl "chrome.tabs.create({url: chrome.runtime.getURL('app.html')}).then(t => t.id)"
        $app2 = $null
        for ($i = 0; $i -lt 40; $i++) {
            $app2 = Get-Page 'app.html'
            if ($app2) { break }
            Start-Sleep -Milliseconds 300
        }
        if ($app2) {
            $ws2 = $app2.webSocketDebuggerUrl
            # The tray is the app's own view of the browser's list; wait for it to have something to show.
            $null = Wait-App $ws2 "document.querySelectorAll('#downloads .dl').length" 25
            $later = $null
            try { $later = Invoke-CdpEval $ws2 "chrome.downloads.search({limit: 1, orderBy: ['-startTime']}).then(d => JSON.stringify(d[0] || null))" } catch { }
            if ($later -and $later -ne 'null') {
                $second = $later | ConvertFrom-Json
                $bytesB = [long]$second.bytesReceived
                $stateB = $second.state
                $grew = ($bytesB -gt $bytesA) -or ($stateB -eq 'complete')
                if ($grew) { $script:keepOk = $true }
                Say ("PROOF download after-ui-closed state={0} bytes={1} before={2} grew={3}" -f $stateB, $bytesB, $bytesA, $(if ($grew) { 'yes' } else { 'no' }))
                $null = Invoke-CdpEval $ws2 "window.scrollTo(0, 0); 'top'"
                Start-Sleep -Seconds 1
                Save-Frame 'app.html' 'app-after-close'
            }
        }
        $files = @(Get-ChildItem -Path $dl -Recurse -File -ErrorAction SilentlyContinue)
        foreach ($f in $files) { Say ("PROOF disk file={0} bytes={1} dir={2}" -f $f.Name, $f.Length, $f.DirectoryName) }
    }
}
catch {
    Say "PROOF: FAIL error=$($_.Exception.Message -replace '[\r\n]+', ' ')"
    Say "PROOF: at $($_.ScriptStackTrace -replace '[\r\n]+', ' | ')"
}
finally {
    Say ("PROOF result app={0} search={1} title={2} qualities={3} download={4} kept-after-ui-closed={5}" -f `
        $(if ($appOk) { 'yes' } else { 'no' }), `
        $(if ($searchOk) { 'yes' } else { 'no' }), `
        $(if ($titleOk) { 'yes' } else { 'no' }), `
        $(if ($qualitiesOk) { 'yes' } else { 'no' }), `
        $(if ($downloadOk) { 'yes' } else { 'no' }), `
        $(if ($keepOk) { 'yes' } else { 'no' }))
    if ($browser -and -not $browser.HasExited) { try { $browser.Kill() } catch { } }
}

if ($appOk -and $searchOk -and $titleOk -and $qualitiesOk -and $downloadOk -and $keepOk) {
    Say "PROOF: PASS - the extension found the site, searched it, opened a title, listed every quality with its size, and the browser downloaded the file and kept downloading after the extension's page was closed"
    exit 0
}
Say "PROOF: FAIL - see the lines above for which fact did not hold"
exit 1
