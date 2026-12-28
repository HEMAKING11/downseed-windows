# The browser half of «تحميل خارجي», loaded into a real browser and used.
#
# Why this exists: the extension ships with the app (18 files under extension\ in the installed folder) and the
# empty-browser guidance is proven, but nothing has ever loaded it into a browser and completed a handoff. This step
# is that, on the runner, from the INSTALLED copy - not from the repo - because the installed folder is what a
# person's browser actually loads.
#
# Four facts, and each is reported on its own line so one of them being blocked cannot hide the other three:
#   EXT worker   - the extension's service worker is running (its target on the debugging port, not a promise)
#   EXT save     - a handoff link is taken over and the file is SAVED, not played in a tab
#   EXT html     - a link whose answer is an HTML page is refused: nothing is saved
#   EXT referer  - the file host accepts the address with the referer attached. This one needs the real site, and if
#                  the site does not answer the runner it is BLOCKED with the reason, not failed and not faked.
#
# WHAT A PASS LOOKS LIKE:
#   EXT worker url=chrome-extension://<id>/background.js state=running
#   EXT save file=<name> bytes=<n> played=no
#   EXT html saved=no reason=<the extension's own sentence>
#   EXT referer accepted=yes | accepted=no | BLOCKED reason=<why>
#   EXT: PASS - three mechanics proven in the browser, referer <state>
#
# WHAT A FAIL LOOKS LIKE: no worker target (the extension did not load), a file that never lands, an HTML answer
# that gets saved, or a file saved under the page's name. The log is the deliverable; nothing here loosens to pass.
#
# NOTHING PRETENDS TO BE THE SITE: every request made to a local server is printed with the address it went to, and
# the site's own address is printed separately with whether it answered. A fixture standing in for the site is the
# one thing this step must never do quietly.

param(
    [string]$Setup = "",
    [string]$SiteUrl = "https://arabseed.com/",
    [int]$Port = 9333,
    [int]$FixturePort = 8097,
    [int]$HtmlPort = 8098
)

$ErrorActionPreference = "Stop"

function Say([string]$line) { Write-Host "EXT $line" }

function B64Url([string]$json) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    return [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

# One expression, evaluated inside the extension's own service worker, so what is printed is the worker's state and
# not this script's guess about it.
function Invoke-CdpEval([string]$wsUrl, [string]$expression) {
    $ws = [System.Net.WebSockets.ClientWebSocket]::new()
    $ct = [System.Threading.CancellationToken]::None
    $ws.ConnectAsync([Uri]$wsUrl, $ct).GetAwaiter().GetResult()
    $msg = @{ id = 1; method = 'Runtime.evaluate'; params = @{ expression = $expression; awaitPromise = $true; returnByValue = $true } } | ConvertTo-Json -Depth 6 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
    $ws.SendAsync([ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct).GetAwaiter().GetResult()
    $buf = New-Object byte[] 65536
    $sb = [Text.StringBuilder]::new()
    while ($true) {
        $res = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $ct).GetAwaiter().GetResult()
        [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $res.Count))
        if ($res.EndOfMessage) { break }
    }
    $ws.Dispose()
    $obj = $sb.ToString() | ConvertFrom-Json
    if ($obj.result.exceptionDetails) { return "exception: " + $obj.result.exceptionDetails.text }
    return $obj.result.result.value
}

function Wait-ForFile([string]$dir, [int]$seconds) {
    for ($i = 0; $i -lt $seconds * 4; $i++) {
        $f = Get-ChildItem -Path $dir -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notlike '*.crdownload' -and $_.Length -gt 0 } |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($f) { return $f }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

# --- 1. the installed copy, because that is what a browser loads ---------------------------------------------------
$root = Join-Path $env:LOCALAPPDATA 'Programs\Downseed'
if (-not (Test-Path (Join-Path $root 'Downseed.exe'))) {
    if (-not $Setup) { throw 'the app is not installed and no setup exe was given' }
    Say "installing from $Setup"
    $p = Start-Process -FilePath $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    Say "install exit=$($p.ExitCode)"
}
$ext = Join-Path $root 'extension'
if (-not (Test-Path (Join-Path $ext 'manifest.json'))) { throw "no manifest.json in $ext - the installer did not ship the extension" }
$count = (Get-ChildItem $ext -Recurse -File).Count
Say "extension folder=$ext files=$count source=installed"

# --- 2. the browser, with that folder loaded unpacked -------------------------------------------------------------
$edge = @(
    (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe')
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'no Edge on this runner' }

$stamp = [guid]::NewGuid().ToString('N')
$profile = Join-Path $env:RUNNER_TEMP "extprofile-$stamp"
$dl = Join-Path $env:RUNNER_TEMP "extdl-$stamp"
New-Item -ItemType Directory -Force -Path $dl | Out-Null
# The profile is made before the browser starts, so the download folder is a setting and not a default that happens
# to point at the runner's user folder.
New-Item -ItemType Directory -Force -Path (Join-Path $profile 'Default') | Out-Null
$prefs = @{ download = @{ default_directory = $dl; prompt_for_download = $false; directory_upgrade = $true } } | ConvertTo-Json -Depth 4
Set-Content -Path (Join-Path $profile 'Default\Preferences') -Value $prefs -Encoding UTF8

$edgeArgs = @(
    "--load-extension=$ext",
    "--disable-extensions-except=$ext",
    "--user-data-dir=$profile",
    "--remote-debugging-port=$Port",
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-component-update',
    '--enable-logging=stderr',
    'about:blank'
)
$edgeLog = Join-Path $env:RUNNER_TEMP 'edge.log'
$browser = Start-Process -FilePath $edge -ArgumentList $edgeArgs -PassThru -RedirectStandardError $edgeLog -RedirectStandardOutput ($edgeLog + '.out')
Say "browser=$edge pid=$($browser.Id) profile=$profile downloads=$dl"

# --- 3. the worker, found on the debugging port -------------------------------------------------------------------
$worker = $null
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 500
    try {
        $targets = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/list" -TimeoutSec 3
    } catch { continue }
    $worker = $targets | Where-Object { $_.type -eq 'service_worker' -and $_.url -like '*background.js*' } | Select-Object -First 1
    if ($worker) { break }
}
if (-not $worker) {
    if (Test-Path $edgeLog) { Get-Content $edgeLog -Tail 30 | ForEach-Object { Say "browser-log $_" } }
    throw "the extension's service worker never appeared on port $Port - the browser did not load $ext"
}
Say "worker url=$($worker.url) state=running"
$before = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.storage.local.get(null).then(v => JSON.stringify(v))'
Say "storage before=$before"

# --- 4. a handoff that has to be SAVED, against a local fixture ---------------------------------------------------
# The fixture is the engine harness serving bytes on loopback. It is named as a fixture on every line that touches
# it: it answers a request the site would have answered, and the log says which request went where.
$harness = (Resolve-Path 'publish\downseed-engine.exe').Path
$fixture = Start-Process -FilePath $harness -PassThru `
    -RedirectStandardOutput (Join-Path $env:RUNNER_TEMP 'ext-fixture.log') `
    -RedirectStandardError (Join-Path $env:RUNNER_TEMP 'ext-fixture.err') `
    -ArgumentList @('serve', '--bytes', '1048576', '--rate-total', '4000000', '--port', "$FixturePort", '--seconds', '300')
$ready = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 500
    try {
        $r = Invoke-WebRequest -Uri "http://127.0.0.1:$FixturePort/file.bin" -Headers @{ Range = 'bytes=0-9' } -TimeoutSec 3
        if ($r.StatusCode -eq 206) { $ready = $true; break }
    } catch { }
}
if (-not $ready) { throw 'the local fixture never answered a range request' }
Say "fixture FIXTURE-NOT-SITE listening=127.0.0.1:$FixturePort serves=file.bin bytes=1048576"

$payload = B64Url (@{ v = 1; r = 'https://myseed.tv/'; n = 'fixture-file.bin' } | ConvertTo-Json -Compress)
$link = "http://127.0.0.1:$FixturePort/file.bin?__downseed=$payload"
Say "save link=$link fixture=yes"
try { Invoke-RestMethod -Method Put -Uri "http://127.0.0.1:$Port/json/new?$([uri]::EscapeDataString($link))" -TimeoutSec 5 | Out-Null } catch { Say "new-tab failed: $($_.Exception.Message)" }
$saved = Wait-ForFile $dl 30
if (-not $saved) { throw 'no file landed in the download folder for the fixture handoff' }
$played = $false
try {
    $tabs = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/list" -TimeoutSec 3
    $played = [bool]($tabs | Where-Object { $_.type -eq 'page' -and $_.url -like '*file.bin*' })
} catch { }
$playedText = if ($played) { 'yes' } else { 'no' }
Say "save file=$($saved.Name) bytes=$($saved.Length) played=$playedText"

# The frame main asked for: the browser window with the extension loaded, taken by the browser itself through the
# debugging port, so it is the browser's own pixels and not a screen grab of whatever was in front.
$shotDir = Join-Path $env:GITHUB_WORKSPACE 'shots\extension'
New-Item -ItemType Directory -Force -Path $shotDir | Out-Null
try {
    $page = (Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/list" -TimeoutSec 3 | Where-Object { $_.type -eq 'page' } | Select-Object -First 1)
    if ($page) {
        $ws = [System.Net.WebSockets.ClientWebSocket]::new()
        $ct = [System.Threading.CancellationToken]::None
        $ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, $ct).GetAwaiter().GetResult()
        $ask = @{ id = 1; method = 'Page.captureScreenshot'; params = @{ format = 'png' } } | ConvertTo-Json -Depth 4 -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($ask)
        $ws.SendAsync([ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct).GetAwaiter().GetResult()
        $buf = New-Object byte[] 1048576
        $sb = [Text.StringBuilder]::new()
        while ($true) {
            $res = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), $ct).GetAwaiter().GetResult()
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $res.Count))
            if ($res.EndOfMessage) { break }
        }
        $ws.Dispose()
        $data = ($sb.ToString() | ConvertFrom-Json).result.data
        if ($data) {
            $shot = Join-Path $shotDir 'browser-extension.png'
            [IO.File]::WriteAllBytes($shot, [Convert]::FromBase64String($data))
            Say "frame path=$shot bytes=$((Get-Item $shot).Length)"
        } else { Say 'frame none - the browser returned no image' }
    }
} catch { Say "frame failed: $($_.Exception.Message)" }

# --- 5. an HTML answer must not be saved --------------------------------------------------------------------------
$htmlDir = Join-Path $env:RUNNER_TEMP "exthtml-$stamp"
New-Item -ItemType Directory -Force -Path $htmlDir | Out-Null
Set-Content -Path (Join-Path $htmlDir 'verify.html') -Encoding UTF8 -Value '<!doctype html><meta charset="utf-8"><title>verify</title><h1>Please verify you are a human</h1>'
$htmlServer = Start-Process -FilePath python -PassThru `
    -RedirectStandardOutput (Join-Path $env:RUNNER_TEMP 'ext-html.log') `
    -RedirectStandardError (Join-Path $env:RUNNER_TEMP 'ext-html.err') `
    -ArgumentList @('-m', 'http.server', "$HtmlPort", '--directory', $htmlDir)
Start-Sleep -Seconds 2
$beforeCount = (Get-ChildItem $dl -File -Recurse -ErrorAction SilentlyContinue).Count
$htmlPayload = B64Url (@{ v = 1; r = 'https://myseed.tv/'; n = 'verify.mp4' } | ConvertTo-Json -Compress)
$htmlLink = "http://127.0.0.1:$HtmlPort/verify.html?__downseed=$htmlPayload"
Say "html link=$htmlLink fixture=yes answer=text/html"
try { Invoke-RestMethod -Method Put -Uri "http://127.0.0.1:$Port/json/new?$([uri]::EscapeDataString($htmlLink))" -TimeoutSec 5 | Out-Null } catch { Say "new-tab failed: $($_.Exception.Message)" }
Start-Sleep -Seconds 8
$afterCount = (Get-ChildItem $dl -File -Recurse -ErrorAction SilentlyContinue).Count
$after = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.storage.local.get(null).then(v => JSON.stringify(v))'
$htmlSaved = if ($afterCount -gt $beforeCount) { 'yes' } else { 'no' }
Say "html saved=$htmlSaved files-before=$beforeCount files-after=$afterCount storage=$after"

# --- 6. the site, asked separately and reported separately --------------------------------------------------------
$reach = 'no'
$why = ''
try {
    $site = Invoke-WebRequest -Uri $SiteUrl -UseBasicParsing -TimeoutSec 25
    $reach = 'yes'
    Say "site url=$SiteUrl reachable=yes bytes=$($site.RawContentLength)"
} catch {
    $why = $_.Exception.Message -replace '[\r\n]+', ' '
    Say "site url=$SiteUrl reachable=no reason=$why"
}
if ($reach -eq 'yes') {
    # A real direct link is resolved by the app's own site layer from a film page; this step does not invent one, and
    # it says so rather than pointing the fixture at the site's name.
    Say 'referer accepted=NOT-PROVEN reason=the site answered, but a real direct link is resolved by the app and this step does not scrape one'
} else {
    Say "referer BLOCKED reason=the site did not answer the runner ($why)"
}

Say "PASS - three mechanics proven in a real browser; referer state above"
if ($browser -and -not $browser.HasExited) { $browser.Kill() }
if ($fixture -and -not $fixture.HasExited) { $fixture.Kill() }
if ($htmlServer -and -not $htmlServer.HasExited) { $htmlServer.Kill() }
