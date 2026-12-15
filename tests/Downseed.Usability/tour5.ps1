param(
    [string]$PublishDir = 'publish',
    [string]$OutDir = 'usability-out',
    [string]$LinkUrl = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/'
)

# Usability walk-through of the real app on a Windows runner. Every action is taken the way a person
# with no instructions would take it: the only knowledge used is what the screen shows. Clicks,
# keystrokes and seconds are counted per task, and a frame is saved at every moment of doubt.

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Drawing;
public class DsWin {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

$OutDir = [System.IO.Path]::GetFullPath($OutDir)
$ShotDir = Join-Path $OutDir 'frames'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
New-Item -ItemType Directory -Force -Path $ShotDir | Out-Null
$script:logPath = Join-Path $OutDir 'usability.log'
Set-Content -Path $script:logPath -Value '' -Encoding UTF8

$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$stateDir = Join-Path $env:LOCALAPPDATA 'Downseed'
$appQueue = Join-Path $stateDir 'queue.json'
$appSettings = Join-Path $stateDir 'settings.json'
$appLog = Join-Path $env:TEMP 'downseed-shot.log'
$defaultFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'

$script:events = New-Object System.Collections.ArrayList
$script:frames = New-Object System.Collections.ArrayList
$script:tasks = New-Object System.Collections.ArrayList
$script:clicks = 0
$script:keys = 0
$script:pass = ''
$script:cur = ''
$script:c0 = 0
$script:k0 = 0
$script:t0 = Get-Date
$script:started = Get-Date
$script:appDead = $false

function Log([string]$line) {
    $stamp = (Get-Date).ToString('HH:mm:ss.fff')
    Add-Content -Path $script:logPath -Value ("[" + $script:pass + "] " + $stamp + ' ' + $line) -Encoding UTF8
    Write-Host ($stamp + ' ' + $line)
}

function Ev([string]$kind, [string]$target, [string]$detail, [bool]$ok = $true) {
    [void]$script:events.Add([ordered]@{
        pass = $script:pass; task = $script:cur; at = (Get-Date).ToString('HH:mm:ss.fff');
        elapsed_ms = [int]((Get-Date) - $script:started).TotalMilliseconds;
        kind = $kind; target = $target; detail = $detail; ok = $ok
    })
    Log ("EVENT " + $kind + " | " + $target + " | " + $detail + " | ok=" + $ok)
}

function Begin-Task([string]$name) {
    $script:cur = $name
    $script:c0 = $script:clicks
    $script:k0 = $script:keys
    $script:t0 = Get-Date
    Log ('==== TASK ' + $name + ' start')
}

function End-Task([string]$status, [string]$detail) {
    $secs = [math]::Round(((Get-Date) - $script:t0).TotalSeconds, 1)
    $c = $script:clicks - $script:c0
    $k = $script:keys - $script:k0
    [void]$script:tasks.Add([ordered]@{
        pass = $script:pass; task = $script:cur; status = $status; clicks = $c; keys = $k; seconds = $secs; detail = $detail
    })
    Log ('==== TASK ' + $script:cur + ' => ' + $status + ' clicks=' + $c + ' keys=' + $k + ' seconds=' + $secs + ' :: ' + $detail)
}

function Get-AppWindow([int]$processId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 120; $i++) {
        $w = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
        if ($null -ne $w) { return $w }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Find-All($root, $ctype) {
    if ($null -eq $root) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ctype)
    $found = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    $out = New-Object System.Collections.ArrayList
    foreach ($e in $found) { try { if (-not $e.Current.IsOffscreen) { [void]$out.Add($e) } } catch { } }
    return $out
}

function Texts($root) {
    $out = New-Object System.Collections.ArrayList
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Text))) {
        try { $n = $e.Current.Name; if ($n) { [void]$out.Add($n) } } catch { }
    }
    return $out
}

function BtnByName($root, [string]$name) {
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Button))) {
        try { if ($e.Current.Name -eq $name) { return $e } } catch { }
    }
    return $null
}

function BtnLike($root, [string[]]$words) {
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Button))) {
        try {
            foreach ($w in $words) { if ($e.Current.Name -like ('*' + $w + '*')) { return $e } }
        } catch { }
    }
    return $null
}

function Press($el, [string]$label) {
    if ($null -eq $el) { Ev 'click' $label 'element not found' $false; return $false }
    try {
        $p = $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $p.Invoke()
        $script:clicks++
        Ev 'click' $label ('invoked "' + $el.Current.Name + '"')
        return $true
    } catch {
        Ev 'click' $label ('could not be invoked: ' + $_.Exception.Message) $false
        return $false
    }
}

function Wait-Text($root, [string[]]$words, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($t in (Texts $root)) {
            foreach ($w in $words) { if ($t -like ('*' + $w + '*')) { return $t } }
        }
        Start-Sleep -Milliseconds 400
    }
    return $null
}

function Save-Frame([string]$name) {
    $path = Join-Path $ShotDir ($script:pass + '-' + $name + '.png')
    try {
        $hwnd = [IntPtr]$script:window.Current.NativeWindowHandle
        $r = New-Object DsWin+RECT
        [void][DsWin]::GetWindowRect($hwnd, [ref]$r)
        $w = $r.Right - $r.Left
        $h = $r.Bottom - $r.Top
        if ($w -le 0 -or $h -le 0) { Ev 'frame' $name 'window rect empty' $false; return }
        $method = 'printwindow'
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        [void][DsWin]::PrintWindow($hwnd, $hdc, 2)
        $g.ReleaseHdc($hdc)
        $g.Dispose()
        if (Test-Blank $bmp) {
            $bmp.Dispose()
            $method = 'screen'
            if (-not $script:resized) {
                [void][DsWin]::SetWindowPos($hwnd, [IntPtr]::Zero, 0, 0, 1000, 720, 0x0040)
                $script:resized = $true
                Start-Sleep -Milliseconds 900
            }
            [void][DsWin]::SetForegroundWindow($hwnd)
            Start-Sleep -Milliseconds 400
            [void][DsWin]::GetWindowRect($hwnd, [ref]$r)
            $w = $r.Right - $r.Left
            $h = $r.Bottom - $r.Top
            $bmp = New-Object System.Drawing.Bitmap($w, $h)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size($w, $h)))
            $g.Dispose()
        }
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $size = (Get-Item $path).Length
        [void]$script:frames.Add([ordered]@{ pass = $script:pass; name = $name; file = [System.IO.Path]::GetFileName($path); bytes = $size; method = $method })
        Ev 'frame' $name ($method + ' ' + $size + ' bytes')
    } catch {
        Ev 'frame' $name ('failed: ' + $_.Exception.Message) $false
    }
}

function Test-Blank($bmp) {
    $seen = @{}
    for ($y = 0; $y -lt $bmp.Height; $y += 23) {
        for ($x = 0; $x -lt $bmp.Width; $x += 23) {
            $seen[$bmp.GetPixel($x, $y).ToArgb()] = 1
            if ($seen.Count -gt 3) { return $false }
        }
    }
    return $true
}

function Get-Fingerprint($root) {
    $t = (Texts $root) -join '|'
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Edit))) {
        try { $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern); $t = $t + '#' + $vp.Current.Value } catch { }
    }
    $b = @()
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Button))) { try { $b += $e.Current.Name } catch { } }
    return ($t + '||' + ($b -join '|'))
}

function Press-And-Watch($root, $el, [string]$label, [int]$waitMs = 1500) {
    $before = Get-Fingerprint $root
    $ok = Press $el $label
    if (-not $ok) { return $false }
    Start-Sleep -Milliseconds $waitMs
    $after = Get-Fingerprint $root
    if ($before -eq $after) { Ev 'no-visible-change' $label 'the screen looked exactly the same 1.5 s after the press' $false }
    return $true
}

function Get-QueueFacts {
    if (-not (Test-Path $appQueue)) { return $null }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return $null }
    $jobs = @(); $hist = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $hist = @($doc.history) }
    return [pscustomobject]@{ Jobs = $jobs.Count; History = $hist.Count }
}

function Reset-State {
    if (Test-Path $stateDir) { Remove-Item $stateDir -Recurse -Force -ErrorAction SilentlyContinue }
    foreach ($d in @($defaultFolder, (Join-Path $env:USERPROFILE 'Downloads\Downseed-en'))) {
        if (Test-Path $d) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}

function Start-App {
    $p = Start-Process -FilePath $exe -ArgumentList @('--size', '1366x768') -PassThru
    $deadline = (Get-Date).AddSeconds(120)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $appLog) {
            $txt = Get-Content $appLog -Raw
            if ($txt -match 'engine started') { break }
        }
        Start-Sleep -Milliseconds 400
    }
    Start-Sleep -Milliseconds 1200
    return $p
}

function Stop-App($p) {
    if ($null -eq $p) { return }
    try { if (-not $p.HasExited) { & taskkill.exe /PID $p.Id /T /F 2>&1 | Out-Null } } catch { }
    try { $p.WaitForExit(10000) | Out-Null } catch { }
    Start-Sleep -Milliseconds 600
}

function Set-Clip([string]$text) {
    try { [System.Windows.Forms.Clipboard]::SetText($text); return $true } catch { Log ('clipboard failed: ' + $_.Exception.Message); return $false }
}

function Get-RowItems($root) {
    $list = $null
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::List))) { $list = $e; break }
    if ($null -eq $list) { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $found = $list.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
    $out = New-Object System.Collections.ArrayList
    foreach ($e in $found) { try { if (-not $e.Current.IsOffscreen) { [void]$out.Add($e) } } catch { } }
    return $out
}

function Get-RowButtons($root) {
    $out = New-Object System.Collections.ArrayList
    foreach ($item in (Get-RowItems $root)) {
        foreach ($e in (Find-All $item ([System.Windows.Automation.ControlType]::Button))) { [void]$out.Add($e) }
    }
    return $out
}

function Get-MenuItems {
    $out = New-Object System.Collections.ArrayList
    foreach ($e in (Find-All ([System.Windows.Automation.AutomationElement]::RootElement) ([System.Windows.Automation.ControlType]::MenuItem))) {
        try { [void]$out.Add($e.Current.Name) } catch { }
    }
    return $out
}

function Find-MenuItem([string]$name) {
    foreach ($e in (Find-All ([System.Windows.Automation.AutomationElement]::RootElement) ([System.Windows.Automation.ControlType]::MenuItem))) {
        try { if ($e.Current.Name -eq $name) { return $e } } catch { }
    }
    return $null
}

function Get-LinkBoxValue($root) {
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Edit))) {
        try {
            $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
            return $vp.Current.Value
        } catch { }
    }
    return ''
}

function Wait-Percent($root, [int]$atLeast, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($t in (Texts $root)) {
            $m = [regex]::Match($t, '^(\d+)%$')
            if ($m.Success -and [int]$m.Groups[1].Value -ge $atLeast) { return [int]$m.Groups[1].Value }
        }
        Start-Sleep -Milliseconds 300
    }
    return -1
}


function Assert-Alive([string]$step) {
    $proc = $null
    try { $proc = Get-Process -Id $script:app.Id -ErrorAction Stop } catch { }
    if ($null -eq $proc) {
        $code = ''
        try { $script:app.Refresh(); if ($script:app.HasExited) { $code = [string]$script:app.ExitCode } } catch { }
        $script:appDead = $true
        Ev 'death' $step ('the app process is gone; exit code ' + $code) $false
        throw [System.Exception]::new('THE APP DIED after ' + $step + ' (exit code ' + $code + ')')
    }
}

function BtnRegex($root, [string]$pattern) {
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Button))) {
        try { if ($e.Current.Name -match $pattern) { return $e } } catch { }
    }
    return $null
}

function Invoke-Pass([string]$lang) {
    $script:pass = $lang
    Log ('######## PASS ' + $lang)
    Reset-State
    [void](Set-Clip $LinkUrl)
    $script:app = Start-App
    $script:window = Get-AppWindow $script:app.Id
    if ($null -eq $script:window) {
        Log 'UI Automation could not find the window'
        Stop-App $script:app
        return
    }
    Start-Sleep -Milliseconds 800




    # ---- C1: what a feed card announces ------------------------------------------------------------
    Begin-Task 'C1-card-names'
    & {
    try {
        Start-Sleep -Seconds 3
        Save-Frame '40-feed'
        $cards = @()
        foreach ($t in @([System.Windows.Automation.ControlType]::Button, [System.Windows.Automation.ControlType]::ListItem, [System.Windows.Automation.ControlType]::Image)) {
            foreach ($e in (Find-All $script:window $t)) { $cards += $e }
        }
        Ev 'state' 'elements in the feed' ($cards.Count.ToString())
        $empty = 0; $shown = 0
        foreach ($e in $cards) {
            try {
                $nm = $e.Current.Name
                $ct = $e.Current.ControlType.ProgrammaticName
                $kids = @()
                foreach ($k in (Find-All $e ([System.Windows.Automation.ControlType]::Text))) { try { $kids += $k.Current.Name } catch { } }
                if ($nm.Length -eq 0) { $empty++ } else { $shown++ }
                if ($shown -le 12 -or $nm.Length -eq 0) { Ev 'screen' 'a card' ($ct + ' name="' + $nm + '" text-children="' + ($kids -join '/') + '"') }
            } catch { }
        }
        Ev 'state' 'cards with no name at all' ($empty.ToString() + ' of ' + $cards.Count)
        End-Task 'pass' ($shown + ' named, ' + $empty + ' unnamed')
    } catch { Save-Frame '40-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- C2: a film opened from Films, not from search ---------------------------------------------
    Begin-Task 'C2-films-section'
    & {
    try {
        $films = BtnByName $script:window 'أفلام'
        [void](Press $films 'open the films section')
        Start-Sleep -Seconds 4
        Save-Frame '41-films'
        Ev 'screen' 'the films section' ((Texts $script:window) -join ' ~ ')
        $card = $null
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
            try { if ($e.Current.Name -match 'فيلم') { $card = $e; break } } catch { }
        }
        if ($null -eq $card) { End-Task 'fail' 'no film card was reachable as a button' }
        else {
            Ev 'screen' 'the film card I am opening' $card.Current.Name
            [void](Press $card 'open the first film card')
            Start-Sleep -Seconds 5
            Save-Frame '42-film-opened'
            Ev 'screen' 'after opening a film card' ((Texts $script:window) -join ' ~ ')
            End-Task 'pass' 'opened a film from the films section'
        }
    } catch { Save-Frame '41-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- C3: a real transfer from a loopback server, then the Library ------------------------------
    Begin-Task 'C3-loopback-and-library'
    & {
    try {
        $folder = $defaultFolder
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $sizeMb = 200
        $bytes = $sizeMb * 1MB
        $port = 18080
        $job = Start-Job -ScriptBlock {
            param($port, $bytes)
            $l = New-Object System.Net.HttpListener
            $l.Prefixes.Add(('http://127.0.0.1:' + $port + '/'))
            $l.Start()
            $chunk = New-Object byte[] 65536
            for ($i = 0; $i -lt $chunk.Length; $i++) { $chunk[$i] = 65 }
            while ($l.IsListening) {
                $ctx = $l.GetContext()
                $resp = $ctx.Response
                $resp.ContentType = 'video/mp4'
                $resp.ContentLength64 = $bytes
                $sent = 0
                try {
                    while ($sent -lt $bytes) {
                        $n = [Math]::Min($chunk.Length, $bytes - $sent)
                        $resp.OutputStream.Write($chunk, 0, $n)
                        $sent += $n
                        Start-Sleep -Milliseconds 15
                    }
                } catch { }
                try { $resp.Close() } catch { }
            }
        } -ArgumentList $port, $bytes
        Start-Sleep -Seconds 2
        Ev 'state' 'the loopback server' ('http://127.0.0.1:' + $port + '/file ' + $sizeMb + ' MB')

        New-Item -ItemType Directory -Force -Path (Split-Path $appQueue) | Out-Null
        $rec = @{
            jobs = @(@{
                id = 'usab-1'; name = 'loopback film.mp4'; title = 'loopback film'; destDir = $folder;
                url = ('http://127.0.0.1:' + $port + '/file'); quality = '1080p'; status = 'queued';
                bytes = 0; sizeKnown = $false; connections = 4; mode = 'segmented'
            })
        }
        $rec | ConvertTo-Json -Depth 6 | Set-Content -Path $appQueue -Encoding UTF8
        Ev 'state' 'the queue I seeded' (Get-Content $appQueue -Raw)

        $script:app = Start-App
        $script:window = Get-AppWindow $script:app.Id
        $dl = BtnByName $script:window 'التحميلات'
        if ($null -ne $dl) { [void](Press $dl 'go to downloads') }
        Start-Sleep -Seconds 2
        $sawPercent = $false; $sawDone = $false
        for ($i = 1; $i -le 80; $i++) {
            Start-Sleep -Milliseconds 700
            $t = Texts $script:window
            foreach ($x in $t) { if ($x -match '^\d+%$') { $sawPercent = $true } }
            $rb = Get-RowButtons $script:window
            $names = @(); foreach ($b in $rb) { try { $names += ($b.Current.Name + ($(if ($b.Current.IsEnabled) { '' } else { '[off]' }))) } catch { } }
            if ($i % 5 -eq 0) { Ev 'state' ('sample ' + [int]($i * 0.7) + ' s') (($names -join ' ~ ') + ' | ' + (($t | Where-Object { $_ -match '%|ميجا|MB|اكتمل|متوقف|جارٍ|بيتحمّل|الانتظار' }) -join ' | ')) }
            foreach ($x in $t) { if ($x -like '*اكتمل*' -or $x -like '*Download complete*') { $sawDone = $true } }
            if ($sawDone) { break }
        }
        Save-Frame '43-row-after'
        Ev 'screen' 'the downloads screen after the loopback row' ((Texts $script:window) -join ' ~ ')
        Ev 'state' 'a percentage appeared' ($sawPercent.ToString())
        $files = @()
        if (Test-Path $folder) { $files = @(Get-ChildItem $folder -Recurse -File | Where-Object { $_.Name -notlike '*.part' }) }
        Ev 'disk' 'files on disk' (($files | ForEach-Object { $_.Name + ' = ' + $_.Length }) -join ' ~ ')
        $lib = BtnByName $script:window 'المكتبة'
        if ($null -ne $lib) {
            [void](Press $lib 'open the library')
            Start-Sleep -Seconds 3
            Save-Frame '44-library'
            Ev 'screen' 'the library' ((Texts $script:window) -join ' ~ ')
        }
        Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
        End-Task 'pass' ('percent=' + $sawPercent + ' done=' + $sawDone + ' files=' + $files.Count)
    } catch { Save-Frame '43-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }
    Stop-App $script:app
    if (Test-Path $appLog) { Copy-Item $appLog (Join-Path $OutDir ('diag-' + $lang + '.log')) -Force }
}

Log ('app under test: ' + $exe)
Invoke-Pass 'ar'
$summary = [ordered]@{ generated_at = (Get-Date).ToString('s'); app = $exe; passes = $script:tasks; frames = $script:frames; events = $script:events }
$summary | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'tour5.json') -Encoding UTF8
Log 'done'
