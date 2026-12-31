# Loads the built zip into a real browser on this machine and proves the extension runs - with no Downseed app here.
#
# This is the difference between a standalone project and a folder that only works because an app installed it:
# nothing on this machine comes from an installer, a publish folder or the app's own tree. The only input is the zip.
#
# What it prints, one line per fact so one failure cannot hide the others:
#   PROOF app        the machine has no Downseed app installed (the folders, Program Files, running processes)
#   PROOF zip        the zip's name, size, sha256 and entry count, and where it was extracted to
#   PROOF worker     the extension's service worker target on the browser's debugging port, and its state
#   PROOF worker-eval what the worker answers when asked: its own manifest version, and its stored state
#   PROOF frame      the browser's own pixels of the extension's popup page, rendered from the extracted folder
#   PROOF fixture    a loopback server answering a range request, with the referer it received
#   PROOF save       a handoff link is taken over and the file lands on disk (not played in a tab)
#   PROOF html       a handoff whose answer is an HTML page saves nothing
#   PROOF result     the four facts that matter: loaded, frame, saved, refused
#
# Every phase is guarded: one that throws says so in its own line and the run carries on to the next. The report is
# written as it goes, so a failure still leaves the lines that held.
#
# Usage:  ./verify-load.ps1 -Zip dist/downseed-link-opener-2.0.0.zip [-OutDir proof]

param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [string]$OutDir = "proof",
    [int]$Port = 9344,
    [int]$FixturePort = 8099,
    # Which browser loads the zip. Same MV3 folder either way; Edge was the only one ever proven, and the person who
    # could not get it to load is on Chrome, so the proof has to be able to say which browser it ran in.
    # Not named $Browser: PowerShell is case-insensitive and this script already keeps the browser process in
    # $browser, so a parameter of that name makes `$browser = $null` fail its own ValidateSet before the try block -
    # which is exactly how the first version of this change failed in two seconds with only the report header written.
    [ValidateSet('edge', 'chrome')][string]$BrowserName = 'edge'
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$report = Join-Path $OutDir 'last-run.txt'
Set-Content -Path $report -Encoding utf8 -Value @(
    "# Downseed Link Opener - standalone load proof",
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

# --- one call to the browser's debugging protocol, and its answer ----------------------------------------------------
# The answer is matched by id: a target sends events of its own on the same socket, and taking the first message back
# means sometimes reading an event instead of the reply (which is how the first run's worker answers came back empty).
function Invoke-Cdp([string]$wsUrl, [string]$method, [hashtable]$params) {
    $ws = [System.Net.WebSockets.ClientWebSocket]::new()
    $ct = [System.Threading.CancellationToken]::None
    # `$null = ` because this runner's .NET hands back a Task<VoidTaskResult> whose result PowerShell would write to
    # the pipeline, making this function return [VoidTaskResult, socket] instead of a socket.
    $null = $ws.ConnectAsync([Uri]$wsUrl, $ct).GetAwaiter().GetResult()
    $id = 7
    $ask = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 8 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($ask)
    $null = $ws.SendAsync([ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct).GetAwaiter().GetResult()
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
    throw "no answer to $method on $wsUrl"
}

function Invoke-CdpEval([string]$wsUrl, [string]$expression) {
    $answer = Invoke-Cdp $wsUrl 'Runtime.evaluate' @{ expression = $expression; awaitPromise = $true; returnByValue = $true }
    if ($answer.result -and $answer.result.exceptionDetails) { return "exception: " + $answer.result.exceptionDetails.text }
    if ($answer.result -and $answer.result.result) { return $answer.result.result.value }
    return $null
}

# One target per item out of the function. Invoke-RestMethod hands back a JSON array as a single object, and returning
# that wrapped in @() sends the whole array down the pipe as one item - which is how a list of every extension in the
# browser once arrived where one worker was expected.
function Get-Targets() {
    $r = $null
    try { $r = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/list" -TimeoutSec 3 } catch { return }
    if ($null -eq $r) { return }
    foreach ($t in @($r)) { $t }
}

function Save-Frame([string]$match, [string]$label) {
    for ($i = 0; $i -lt 25; $i++) {
        $page = Get-Targets | Where-Object { $_.type -eq 'page' -and $_.url -like "*$match*" } | Select-Object -First 1
        if ($page) {
            $shot = Invoke-Cdp $page.webSocketDebuggerUrl 'Page.captureScreenshot' @{ format = 'png' }
            if ($shot.result -and $shot.result.data) {
                $file = Join-Path $OutDir ("frame-" + $label + ".png")
                [IO.File]::WriteAllBytes($file, [Convert]::FromBase64String($shot.result.data))
                Say ("PROOF frame {0} path={1} bytes={2} tab={3}" -f $label, $file, (Get-Item $file).Length, $page.url)
                return $file
            }
            Say "PROOF frame $label none - the browser returned no image"
            return $null
        }
        Start-Sleep -Milliseconds 400
    }
    Say "PROOF frame $label none - no tab showing $match"
    return $null
}

$browser = $null
$fixture = $null
$loadOk = $false
$frameOk = $false
$savedOk = $false
$htmlOk = $false
$foreignOk = $false

try {
    # --- the zip is the only input -------------------------------------------------------------------------------
    if (-not (Test-Path $Zip)) { throw "no zip at $Zip" }
    $zipItem = Get-Item $Zip
    $zipSha = (Get-FileHash -Algorithm SHA256 -Path $Zip).Hash.ToLower()
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipEntries = @([IO.Compression.ZipFile]::OpenRead($Zip).Entries | Where-Object { -not $_.FullName.EndsWith('/') })
    if ((@($zipEntries | ForEach-Object { $_.FullName })) -notcontains 'manifest.json') { throw "manifest.json is not at the root of $Zip" }
    $extract = Join-Path $env:RUNNER_TEMP ("link-opener-from-zip-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $extract | Out-Null
    Expand-Archive -Path $Zip -DestinationPath $extract -Force
    $ext = $extract
    if (-not (Test-Path (Join-Path $ext 'manifest.json'))) { throw "no manifest.json after extracting $Zip" }
    $extFiles = (Get-ChildItem $ext -Recurse -File).Count
    Say ("PROOF zip name={0} bytes={1} sha256={2} entries={3}" -f $zipItem.Name, $zipItem.Length, $zipSha, $zipEntries.Count)
    Say "PROOF zip extracted=$ext files=$extFiles source=zip"
    if ($ext.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw "the extracted folder is inside the project tree ($ext)" }

    # --- no app on this machine ----------------------------------------------------------------------------------
    $appLocal = Join-Path $env:LOCALAPPDATA 'Programs\Downseed'
    $appProgram = Join-Path $env:ProgramFiles 'Downseed'
    $appProgramX86 = Join-Path ${env:ProgramFiles(x86)} 'Downseed'
    $appFound = @()
    foreach ($p in @($appLocal, $appProgram, $appProgramX86)) { if (Test-Path $p) { $appFound += $p } }
    $appProcs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'Downseed*' })
    if ($appFound.Count -gt 0 -or $appProcs.Count -gt 0) {
        throw ("this machine has a Downseed app on it ({0} folders, {1} processes), so a pass here would not prove the zip stands alone" -f $appFound.Count, $appProcs.Count)
    }
    Say ("PROOF app installed=no checked={0};{1};{2} processes=0" -f $appLocal, $appProgram, $appProgramX86)

    # --- the browser ---------------------------------------------------------------------------------------------
    $exePaths = if ($BrowserName -eq 'chrome') {
        @(
            (Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'),
            (Join-Path ${env:ProgramFiles(x86)} 'Google\Chrome\Application\chrome.exe'),
            (Join-Path $env:LOCALAPPDATA 'Google\Chrome\Application\chrome.exe')
        )
    } else {
        @(
            (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),
            (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe')
        )
    }
    $edge = $exePaths | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $edge) { throw "no $BrowserName on this machine" }

    $profile = Join-Path $env:RUNNER_TEMP ("link-opener-profile-" + [guid]::NewGuid().ToString('N'))
    $dl = Join-Path $env:RUNNER_TEMP ("link-opener-dl-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $dl | Out-Null
    $defaultDownloads = Join-Path $env:USERPROFILE 'Downloads'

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
    if ($BrowserName -eq 'chrome') {
        # Chrome refuses both switches now, in its own words: "--disable-extensions-except is not allowed in Google
        # Chrome, ignoring". A switch a browser ignores is a log line that reads like the zip failed, so neither is
        # passed and the extension is loaded through the browser's protocol instead, just below. What Chrome needs
        # for that call is the debugging switch, not a load switch.
        $edgeArgs = @($edgeArgs | Where-Object { $_ -notlike '--load-extension=*' -and $_ -notlike '--disable-extensions-except=*' })
        $edgeArgs += @('--enable-unsafe-extension-debugging')
    }
    $edgeLog = Join-Path $env:RUNNER_TEMP 'link-opener-edge.log'
    $browser = Start-Process -FilePath $edge -ArgumentList $edgeArgs -PassThru `
        -RedirectStandardError $edgeLog -RedirectStandardOutput ($edgeLog + '.out')
    Say "PROOF browser=$edge pid=$($browser.Id) profile=$profile downloads=$dl"

    if ($BrowserName -eq 'chrome') {
        # The one route left: the browser target's own Extensions.loadUnpacked. Every answer is printed as it comes,
        # because an error here is a fact about the load and never about the zip - the worker assertion below is what
        # decides whether the extension actually runs.
        $loaded = $false
        for ($try = 1; $try -le 10 -and -not $loaded; $try++) {
            Start-Sleep -Milliseconds 500
            $bv = $null
            try { $bv = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 3 } catch { continue }
            if (-not $bv) { continue }
            try {
                $answer = Invoke-Cdp $bv.webSocketDebuggerUrl 'Extensions.loadUnpacked' @{ path = $ext }
                if ($answer.error) {
                    Say ("PROOF chrome loadUnpacked attempt={0} error={1}" -f $try, (($answer.error | ConvertTo-Json -Compress -Depth 6)))
                    continue
                }
                Say ("PROOF chrome loadUnpacked answer={0}" -f (($answer.result | ConvertTo-Json -Compress -Depth 6)))
                $loaded = $true
            }
            catch {
                Say ("PROOF chrome loadUnpacked attempt={0} threw={1}" -f $try, (($_.Exception.Message) -replace '[\r\n]+', ' '))
            }
        }
        if (-not $loaded) { Say 'PROOF chrome loadUnpacked=no-answer (the worker assertion below decides)' }
    }

    # --- the worker ----------------------------------------------------------------------------------------------
    # A browser carries extensions of its own, so "a background.js worker is running" is not a fact about this zip.
    # The worker is the one that answers with this extension's own name when asked; nothing else is accepted.
    $wantName = (Get-Content -Path (Join-Path $ext 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json).name
    $worker = $null
    $seen = @()
    for ($i = 0; $i -lt 60 -and -not $worker; $i++) {
        Start-Sleep -Milliseconds 500
        $cands = @(Get-Targets | Where-Object { $_.type -eq 'service_worker' -and $_.url -like '*background.js*' })
        $seen = @($cands | ForEach-Object { $_.url })
        foreach ($c in $cands) {
            $who = $null
            try { $who = Invoke-CdpEval $c.webSocketDebuggerUrl 'chrome.runtime.getManifest().name' } catch { continue }
            if ($who -eq $wantName) { $worker = $c; break }
        }
    }
    if (-not $worker) {
        Say ("PROOF worker candidates={0} wanted={1}" -f ($seen -join ', '), $wantName)
        if (Test-Path $edgeLog) { Get-Content $edgeLog -Encoding UTF8 -Tail 30 | ForEach-Object { Say "browser-log $_" } }
        throw "no service worker in the browser answered as '$wantName' on port $Port - the zip's extension did not load"
    }
    Say "PROOF worker url=$($worker.url) state=running name=$wantName"
    $loadOk = $true
    $extId = ([Uri]$worker.url).Host

    Phase 'worker-eval' {
        $version = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.runtime.getManifest().version'
        $name = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.runtime.getManifest().name'
        $storage = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.storage.local.get(null).then(v => JSON.stringify(v))'
        # The manifest the browser itself hands back for the loaded extension: bytes and version, read from inside.
        $loaded = Invoke-CdpEval $worker.webSocketDebuggerUrl "fetch(chrome.runtime.getURL('manifest.json')).then(r => r.text()).then(t => t.length + ' bytes, version ' + JSON.parse(t).version)"
        Say "PROOF worker-eval id=$extId manifest-name=$name manifest-version=$version loaded-manifest=$loaded storage=$storage"
    }

    # The frame: the extension's own page, opened by the extension itself, captured by the browser.
    Phase 'frame' {
        $popupTab = Invoke-CdpEval $worker.webSocketDebuggerUrl "chrome.tabs.create({url: chrome.runtime.getURL('popup.html')}).then(t => t.id)"
        Say "PROOF frame opened popup tab=$popupTab by=the extension itself"
        $frame = Save-Frame 'popup.html' 'load'
        if ($frame) { $script:frameOk = $true }
    }

    # Downloads are pointed at a folder we watch, through the browser itself.
    Phase 'downloads' {
        $browserVersion = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 3
        $null = Invoke-Cdp $browserVersion.webSocketDebuggerUrl 'Browser.setDownloadBehavior' @{ behavior = 'allow'; downloadPath = $dl; eventsEnabled = $true }
        Say "PROOF downloads set=$dl by=browser"
    }

    # --- a loopback host, so the save path is exercised without the app or the site -------------------------------
    $fixtureLog = Join-Path $env:RUNNER_TEMP 'link-opener-fixture.log'
    Set-Content -Path $fixtureLog -Value '' -Encoding utf8
    $fixture = Start-Job -ArgumentList @($FixturePort, $fixtureLog) -ScriptBlock {
        param($port, $log)
        $total = 1048576
        $body = New-Object byte[] $total
        for ($i = 0; $i -lt $total; $i++) { $body[$i] = [byte](65 + ($i % 26)) }
        $html = [Text.Encoding]::UTF8.GetBytes('<!doctype html><html><head><meta charset="utf-8"><title>verify</title></head><body><h1>Please verify you are a human</h1></body></html>')
        # A page shaped like the site's own download block, where every server of the quality belongs to somebody else
        # (no as-recommended-server, no host of the site's). The site does not produce such a quality tonight - ten
        # films checked, every quality had the site's own server - so the only honest way to exercise that path is a
        # page shaped like the real one.
        $foreign = @"
<!doctype html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>fixture</title></head><body>
<h1>fixture</h1>
<div class="download__box"><div class="tab__inner" data-quality="1080">
<div class="as-download-quality-head"><h3>تحميل 1080p</h3><div class="as-download-quality-meta"><span>1.20 GB</span><span>2 سيرفرات</span></div></div>
<a class="download__item" href="http://127.0.0.1:$port/foreign-one"><h4>frdl</h4></a>
<a class="download__item" href="http://127.0.0.1:$port/foreign-two"><h4>usersdrive</h4></a>
</div></div>
</body></html>
"@
        $foreignHtml = [Text.Encoding]::UTF8.GetBytes($foreign)
        $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $port)
        $listener.Start()
        Add-Content -Path $log -Value "FIXTURE-NOT-SITE listening 127.0.0.1:$port"
        while ($true) {
            $client = $listener.AcceptTcpClient()
            # A browser opens sockets it does not always use (a preconnect is a connection with no request on it). This
            # server answers one client at a time, so a silent socket with no read timeout blocked every request behind
            # it - including the download the proof was waiting for, which is a failure of this instrument and not of
            # the extension. Four seconds and the socket is dropped, with a line in the log saying so.
            $client.ReceiveTimeout = 4000
            try {
                $stream = $client.GetStream()
                $stream.ReadTimeout = 4000
                $buf = New-Object byte[] 8192
                $sb = New-Object System.Text.StringBuilder
                while ($true) {
                    $n = $stream.Read($buf, 0, $buf.Length)
                    if ($n -le 0) { break }
                    [void]$sb.Append([Text.Encoding]::ASCII.GetString($buf, 0, $n))
                    if ($sb.ToString().Contains("`r`n`r`n")) { break }
                }
                $lines = $sb.ToString() -split "`r`n"
                $parts = $lines[0] -split ' '
                $path = if ($parts.Count -ge 2) { $parts[1] } else { '/' }
                $clean = ($path -split '\?')[0]
                $range = 'none'
                $referer = 'none'
                foreach ($l in $lines) {
                    if ($l -imatch '^range:\s*(.+)$') { $range = $Matches[1].Trim() }
                    if ($l -imatch '^referer:\s*(.+)$') { $referer = $Matches[1].Trim() }
                }
                if ($clean -eq '/dl-fixture.html') {
                    $head = "HTTP/1.1 200 OK`r`nContent-Type: text/html; charset=utf-8`r`nContent-Length: $($foreignHtml.Length)`r`nConnection: close`r`n`r`n"
                    $hb = [Text.Encoding]::ASCII.GetBytes($head)
                    $stream.Write($hb, 0, $hb.Length)
                    $stream.Write($foreignHtml, 0, $foreignHtml.Length)
                    Add-Content -Path $log -Value "GET $clean range=$range referer=$referer -> 200 text/html $($foreignHtml.Length) bytes"
                }
                elseif ($clean -eq '/verify.html') {
                    $head = "HTTP/1.1 200 OK`r`nContent-Type: text/html; charset=utf-8`r`nContent-Length: $($html.Length)`r`nConnection: close`r`n`r`n"
                    $hb = [Text.Encoding]::ASCII.GetBytes($head)
                    $stream.Write($hb, 0, $hb.Length)
                    $stream.Write($html, 0, $html.Length)
                    Add-Content -Path $log -Value "GET $clean range=$range referer=$referer -> 200 text/html $($html.Length) bytes"
                }
                else {
                    $start = 0
                    $end = $total - 1
                    $status = '200 OK'
                    $extra = ''
                    if ($range -ne 'none' -and $range -match 'bytes=(\d+)-(\d*)') {
                        $start = [int]$Matches[1]
                        if ($Matches[2] -ne '') { $end = [int]$Matches[2] }
                        $status = '206 Partial Content'
                        $extra = "Content-Range: bytes $start-$end/$total`r`n"
                    }
                    $len = $end - $start + 1
                    $head = "HTTP/1.1 $status`r`nContent-Type: video/mp4`r`nContent-Disposition: attachment; filename=`"fixture-file.mp4`"`r`nAccept-Ranges: bytes`r`n$extra" +
                            "Content-Length: $len`r`nConnection: close`r`n`r`n"
                    $hb = [Text.Encoding]::ASCII.GetBytes($head)
                    $stream.Write($hb, 0, $hb.Length)
                    $stream.Write($body, $start, $len)
                    Add-Content -Path $log -Value "GET $clean range=$range referer=$referer -> $status video/mp4 $len bytes"
                }
                $stream.Flush()
                $client.Close()
            }
            catch {
                $why = $_.Exception.Message
                if ($why -match 'timed out|timeout|Timeout|did not properly respond') { Add-Content -Path $log -Value "FIXTURE idle-connection dropped (no request on it)" }
                else { Add-Content -Path $log -Value "FIXTURE error $why" }
                try { $client.Close() } catch { }
            }
        }
    }

    $ready = $false
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 500
        try {
            $probe = Invoke-WebRequest -Uri "http://127.0.0.1:$FixturePort/file.mp4" -Headers @{ Range = 'bytes=0-9' } -TimeoutSec 3
            if ($probe.StatusCode -eq 206) { $ready = $true; break }
        } catch { }
    }
    if (-not $ready) {
        Get-Content $fixtureLog -Encoding UTF8 | ForEach-Object { Say "fixture-log $_" }
        throw 'the loopback fixture never answered a range request'
    }
    Say "PROOF fixture listening=127.0.0.1:$FixturePort serves=file.mp4 1048576 bytes and verify.html as text/html"

    function B64Url([string]$json) {
        $bytes = [Text.Encoding]::UTF8.GetBytes($json)
        return [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    }

    function Get-SavedFiles() {
        $all = @()
        foreach ($dir in @($dl, $defaultDownloads)) {
            if (Test-Path $dir) {
                $all += @(Get-ChildItem -Path $dir -File -Recurse -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -notlike '*.crdownload' -and $_.Name -notlike '*.tmp' -and $_.Length -gt 0 })
            }
        }
        return $all
    }

    # --- the handoff that has to be saved ------------------------------------------------------------------------
    # Three times, not once. A single save on a machine this busy cannot tell a working handoff from one that saves
    # nine times in ten, and a flake in the instrument then reads as a defect in the extension - which is exactly the
    # wrong lesson to learn from a red run.
    Phase 'save' {
        $script:saveResults = @()
        for ($n = 1; $n -le 3; $n++) {
            $payload = B64Url '{"v":1,"r":"https://myseed.tv/","n":"fixture-file.mp4"}'
            $link = "http://127.0.0.1:$FixturePort/file.mp4?__downseed=$payload"
            $before = (Get-SavedFiles).Count
            Say "PROOF save attempt=$n link=$link"
            try { $null = Invoke-RestMethod -Method Put -Uri "http://127.0.0.1:$Port/json/new?$([uri]::EscapeDataString($link))" -TimeoutSec 5 } catch { Say "new-tab failed: $($_.Exception.Message)" }
            $saved = $null
            for ($i = 0; $i -lt 160 -and -not $saved; $i++) {
                $now = @(Get-SavedFiles)
                if ($now.Count -gt $before) { $saved = $now | Sort-Object LastWriteTime -Descending | Select-Object -First 1 }
                if (-not $saved) { Start-Sleep -Milliseconds 250 }
            }
            if ($saved) {
                $played = $false
                try { $played = [bool](Get-Targets | Where-Object { $_.type -eq 'page' -and $_.url -like '*file.mp4*' }) } catch { }
                $script:saveResults += 'saved'
                Say ("PROOF save attempt={0} result=saved file={1} bytes={2} played={3} dir={4}" -f $n, $saved.Name, $saved.Length, $(if ($played) { 'yes' } else { 'no' }), $saved.DirectoryName)
            }
            else {
                $after = $null
                try { $after = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.storage.local.get(null).then(v => JSON.stringify(v))' } catch { }
                $script:saveResults += 'none'
                Say "PROOF save attempt=$n result=none storage=$after"
                if (Test-Path $edgeLog) { Get-Content $edgeLog -Encoding UTF8 -Tail 15 | ForEach-Object { Say "browser-log $_" } }
            }
        }
        $savedCount = @($script:saveResults | Where-Object { $_ -eq 'saved' }).Count
        Say ("PROOF save attempts={0} of 3" -f $savedCount)
        if ($savedCount -eq 3) { $script:savedOk = $true }
        Get-Content $fixtureLog -Encoding UTF8 | ForEach-Object { Say "PROOF fixture $_" }
        # The page is captured once the worker has heard the download finish, so the frame shows the state a person
        # actually ends on (saved, with the file's size) rather than a bar a moment before the end.
        Start-Sleep -Seconds 3
        $null = Save-Frame 'handoff.html' 'handoff'
    }

    # --- an HTML answer must save nothing -------------------------------------------------------------------------
    Phase 'html' {
        $beforeCount = (Get-ChildItem $dl -File -Recurse -ErrorAction SilentlyContinue).Count
        $htmlPayload = B64Url '{"v":1,"r":"https://myseed.tv/","n":"verify.mp4"}'
        $htmlLink = "http://127.0.0.1:$FixturePort/verify.html?__downseed=$htmlPayload"
        Say "PROOF html link=$htmlLink answer=text/html"
        try { $null = Invoke-RestMethod -Method Put -Uri "http://127.0.0.1:$Port/json/new?$([uri]::EscapeDataString($htmlLink))" -TimeoutSec 5 } catch { Say "new-tab failed: $($_.Exception.Message)" }
        Start-Sleep -Seconds 10
        $afterCount = (Get-ChildItem $dl -File -Recurse -ErrorAction SilentlyContinue).Count
        $script:htmlOk = ($afterCount -eq $beforeCount)
        $state = $null
        try { $state = Invoke-CdpEval $worker.webSocketDebuggerUrl 'chrome.storage.local.get(null).then(v => JSON.stringify(v))' } catch { }
        Say ("PROOF html saved={0} files-before={1} files-after={2} storage={3}" -f $(if ($htmlOk) { 'no' } else { 'yes' }), $beforeCount, $afterCount, $state)
    }

    # --- a quality with no server of the site's own -----------------------------------------------------------------
    Phase 'foreign' {
        $fixtureUrl = "http://127.0.0.1:$FixturePort/dl-fixture.html"
        $ftab = Invoke-RestMethod -Method Put -Uri "http://127.0.0.1:$Port/json/new?$([uri]::EscapeDataString($fixtureUrl))" -TimeoutSec 5
        $fws = $ftab.webSocketDebuggerUrl
        $fmark = $null
        for ($i = 0; $i -lt 80 -and -not $fmark; $i++) {
            try { $v = Invoke-CdpEval $fws "document.querySelectorAll('.ds-mark').length"; if ($v -and "$v" -ne '0') { $fmark = $v } } catch { }
            if (-not $fmark) { Start-Sleep -Milliseconds 500 }
        }
        Say "PROOF foreign page=$fixtureUrl mark=$fmark"
        if ($fmark) {
            $null = Invoke-CdpEval $fws "document.querySelector('.ds-mark').click(); 'opened'"
            $frows = $null
            for ($i = 0; $i -lt 80 -and -not $frows; $i++) {
                try { $v = Invoke-CdpEval $fws "document.querySelectorAll('.ds-row').length"; if ($v -and "$v" -ne '0') { $frows = $v } } catch { }
                if (-not $frows) { Start-Sleep -Milliseconds 500 }
            }
            $fwhere = Invoke-CdpEval $fws "((document.querySelector('.ds-where') || {}).textContent || '')"
            $flist = Invoke-CdpEval $fws "JSON.stringify([...document.querySelectorAll('.ds-row')].map(r => ({q: (r.querySelector('.ds-q b') || {}).textContent, size: (r.querySelector('.ds-q span') || {}).textContent})))"
            Say "PROOF foreign where=$fwhere qualities=$flist"
            $fpress = Invoke-CdpEval $fws "(() => { const b = document.querySelector('.ds-row .ds-go'); if (!b) return 'no-button'; b.click(); return 'pressed'; })()"
            Start-Sleep -Seconds 2
            $fmsg = Invoke-CdpEval $fws "((document.querySelector('.ds-state') || {}).textContent || '')"
            $flabel = Invoke-CdpEval $fws "((document.querySelector('.ds-row .ds-go') || {}).textContent || '')"
            Say "PROOF foreign press=$fpress label=$flabel message=$fmsg"
            if ($fmsg -match 'مفيش سيرفر مباشر' -and $flabel -match 'افتح') { $script:foreignOk = $true }
            $null = Save-Frame 'dl-fixture.html' 'foreign'
        }
    }
}
catch {
    Say "PROOF: FAIL error=$($_.Exception.Message -replace '[\r\n]+', ' ')"
    Say "PROOF: at $($_.ScriptStackTrace -replace '[\r\n]+', ' | ')"
}
finally {
    Say ("PROOF result loaded={0} frame={1} saved={2}/3 html-refused={3} foreign={4}" -f `
        $(if ($loadOk) { 'yes' } else { 'no' }), `
        $(if ($frameOk) { 'yes' } else { 'no' }), `
        $(if ($savedOk) { '3' } else { (@($script:saveResults | Where-Object { $_ -eq 'saved' }).Count) }), `
        $(if ($htmlOk) { 'yes' } else { 'no' }), `
        $(if ($foreignOk) { 'yes' } else { 'no' }))
    if ($fixture) { try { Stop-Job $fixture -ErrorAction SilentlyContinue; Remove-Job $fixture -Force -ErrorAction SilentlyContinue } catch { } }
    if ($browser -and -not $browser.HasExited) { try { $browser.Kill() } catch { } }
}

if ($loadOk -and $frameOk -and $savedOk -and $htmlOk -and $foreignOk) {
    Say "PROOF: PASS - the zip loaded in a real browser with no Downseed app on the machine, its worker ran, a handoff saved three times, an HTML answer saved nothing, and a quality with no server of the site's own offered the server instead of a dead end"
    exit 0
}
Say "PROOF: FAIL - see the lines above for which fact did not hold"
exit 1
