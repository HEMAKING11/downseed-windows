param(
    [string]$PublishDir = 'publish',
    [string]$OutDir = 'usability-out',
    [string]$LinkUrl = 'https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/',
    [switch]$Keyboard,
    [switch]$TicksOnly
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
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    public static void Click(int x, int y) { SetCursorPos(x, y); mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); mouse_event(0x0004, 0, 0, 0, IntPtr.Zero); }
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
$script:dumpDir = Join-Path $OutDir 'dumps'
New-Item -ItemType Directory -Force -Path $script:dumpDir | Out-Null
# Windows Error Reporting keeps a dump of a process that dies, and the .NET runtime writes one for a
# managed fault; between them a disappearing window leaves a file instead of a mystery.
try {
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\Downseed.exe'
    New-Item -Path $key -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpFolder -PropertyType ExpandString -Value $script:dumpDir -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpType -PropertyType DWord -Value 2 -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpCount -PropertyType DWord -Value 1 -Force | Out-Null
    Add-Content -Path $script:logPath -Value ('LocalDumps set for Downseed.exe -> ' + $script:dumpDir) -Encoding UTF8
} catch { Add-Content -Path $script:logPath -Value ('LocalDumps could not be set: ' + $_.Exception.Message) -Encoding UTF8 }
$env:DOTNET_DbgEnableMiniDump = '1'
$env:DOTNET_DbgMiniDumpType = '4'
$env:DOTNET_DbgMiniDumpName = (Join-Path $script:dumpDir 'dotnet-%p.dmp')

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

function Press($el, [string]$label) {
    if ($null -eq $el) { Ev 'click' $label 'element not found' $false; return $false }
    try {
        $p = $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $p.Invoke()
        $script:clicks++
        Ev 'click' $label ('invoked "' + $el.Current.Name + '"')
        Assert-Alive $label
        return $true
    } catch {
        if ($script:appDead) { throw }
        Assert-Alive $label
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
    $p = Start-Process -FilePath $exe -PassThru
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


function BtnRegex($root, [string]$pattern) {
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Button))) {
        try { if ($e.Current.Name -match $pattern) { return $e } } catch { }
    }
    return $null
}

function Get-FooterText($root, [string[]]$words) {
    foreach ($t in (Texts $root)) {
        foreach ($w in $words) { if ($t -like ('*' + $w + '*')) { return $t } }
    }
    return ''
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




    # ---- S1: a season link, pasted ---------------------------------------------------------------
    Begin-Task 'S1-open-the-season'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $paste = BtnLike $script:window @('لصق', 'Paste')
        [void](Press-And-Watch $script:window $paste 'paste the season link')
        Ev 'field' 'link box after paste' (Get-LinkBoxValue $script:window)
        $scan = BtnLike $script:window @('فحص الرابط', 'هات الجودات', 'Get qualities')
        [void](Press $scan 'press the scan button')
        $fetching = Wait-Text $script:window @('بيجيب حلقات الموسم', 'Fetching this season') 60
        Ev 'screen' 'while the season is being fetched' ($fetching + '')
        Save-Frame '01-fetching'
        $deadline = (Get-Date).AddSeconds(180)
        $checks = @()
        while ((Get-Date) -lt $deadline) {
            $checks = Find-All $script:window ([System.Windows.Automation.ControlType]::CheckBox)
            if ($checks.Count -gt 0) { break }
            Start-Sleep -Milliseconds 400
        }
        Save-Frame '02-episode-list'
        Ev 'screen' 'the dialog as it opens' ((Texts $script:window) -join ' ~ ')
        $bn = @()
        foreach ($b in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) { try { $bn += ($b.Current.Name + ' enabled=' + $b.Current.IsEnabled) } catch { } }
        Ev 'screen' 'buttons as the dialog opens' ($bn -join ' ~ ')
        $tickedAtOpen = 0
        foreach ($c in $checks) { try { if ($c.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On') { $tickedAtOpen++ } } catch { } }
        Ev 'state' 'episodes already ticked when the dialog opens' ($tickedAtOpen.ToString() + ' of ' + $checks.Count)
        End-Task 'pass' ($checks.Count.ToString() + ' rows, ' + $tickedAtOpen + ' already ticked')
    } catch { Save-Frame '01-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- S2: clear the whole list, the way someone who wants three episodes must -------------------
    Begin-Task 'S2-clear-all'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $clear = BtnLike $script:window @('اختار حلقات معينة', 'شيل الكل', 'Choose episodes', 'Clear')
        Ev 'state' 'the clear-all control' ($(if ($clear) { $clear.Current.Name } else { 'not found' }))
        [void](Press-And-Watch $script:window $clear 'clear every tick')
        Start-Sleep -Milliseconds 1200
        $checks = Find-All $script:window ([System.Windows.Automation.ControlType]::CheckBox)
        $on = 0
        foreach ($c in $checks) { try { if ($c.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On') { $on++ } } catch { } }
        $primary = BtnRegex $script:window '^نزّل( \d+)?$|^Download( \d+)?$'
        if ($null -ne $primary) { Ev 'state' 'the primary after clearing' ($primary.Current.Name + ' enabled=' + $primary.Current.IsEnabled) }
        Ev 'screen' 'the dialog after clearing' ((Texts $script:window) -join ' ~ ')
        Save-Frame '03-cleared'
        End-Task 'pass' ($on.ToString() + ' still ticked')
    } catch { Save-Frame '03-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- S3: tick three episodes -------------------------------------------------------------------
    Begin-Task 'S3-tick-three'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $checks = Find-All $script:window ([System.Windows.Automation.ControlType]::CheckBox)
        $n = [Math]::Min(4, $checks.Count)
        if ($Keyboard) {
            # The same two ticks, without UI Automation's click: focus the first row and use the keyboard.
            Ev 'state' 'input path' 'keyboard only: focus the first row, then Space and Tab'
            try { $checks[0].SetFocus(); $script:keys++ } catch { Ev 'click' 'focus the first row' $_.Exception.Message $false }
            Start-Sleep -Milliseconds 500
            for ($k = 0; $k -lt $n; $k++) {
                [System.Windows.Forms.SendKeys]::SendWait(' ')
                $script:keys++
                Ev 'click' ('space on row ' + ($k + 1)) 'sent a space to the focused row'
                Start-Sleep -Milliseconds 700
                Assert-Alive ('space on row ' + ($k + 1))
                Ev 'screen' ('the dialog after the space on row ' + ($k + 1)) ((Texts $script:window) -join ' ~ ')
                if ($k -eq 0) { Save-Frame '04-after-first-tick' }
                if ($k -lt $n - 1) { [System.Windows.Forms.SendKeys]::SendWait('{TAB}'); $script:keys++; Start-Sleep -Milliseconds 300 }
            }
            $primary = BtnRegex $script:window '^نزّل( \d+)?$|^Download( \d+)?$'
            if ($null -ne $primary) { Ev 'state' 'the primary after the keyboard ticks' ($primary.Current.Name + ' enabled=' + $primary.Current.IsEnabled) }
            Save-Frame '05-three-ticked'
            End-Task 'pass' ('keyboard ticks sent: ' + $n)
            return
        }
        for ($i = 0; $i -lt $n; $i++) {
            try { $checks[$i].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); $script:clicks++; Ev 'click' ('tick row ' + ($i + 1)) 'toggled' } catch { if (-not $script:appDead) { Ev 'click' ('tick row ' + ($i + 1)) $_.Exception.Message $false } }
            Assert-Alive ('ticking row ' + ($i + 1))
            Start-Sleep -Milliseconds 1200
            $alive = $false
            try { $null = $script:window.Current.NativeWindowHandle; $alive = $true } catch { }
            $proc = $null
            try { $proc = Get-Process -Id $script:app.Id -ErrorAction Stop } catch { }
            Ev 'state' ('after tick ' + ($i + 1) + ': window readable') $alive
            Ev 'state' ('after tick ' + ($i + 1) + ': process alive') ($null -ne $proc)
            if (-not $alive) { Ev 'screen' 'the window is gone; last frame before the tick is 04-after-first-tick' '' $false; break }
            Ev 'screen' ('the dialog after ticking ' + ($i + 1)) ((Texts $script:window) -join ' ~ ')
            if ($i -eq 0) { Save-Frame '04-after-first-tick' }
        }
        $primary = BtnRegex $script:window '^نزّل( \d+)?$|^Download( \d+)?$'
        if ($null -ne $primary) { Ev 'state' 'the primary after three ticks' ($primary.Current.Name + ' enabled=' + $primary.Current.IsEnabled) }
        Save-Frame '05-three-ticked'
        End-Task 'pass' ('ticked ' + $n + ' episodes, one at a time, checking the process after each')
    } catch { Save-Frame '05-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- S4: press the primary with no quality chosen ----------------------------------------------
    Begin-Task 'S4-primary-without-quality'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $primary = BtnRegex $script:window '^نزّل( \d+)?$|^Download( \d+)?$'
        if ($null -ne $primary) { Ev 'state' 'the primary before a quality is chosen' ($primary.Current.Name + ' enabled=' + $primary.Current.IsEnabled) }
        [void](Press-And-Watch $script:window $primary 'press the primary before choosing a quality')
        Save-Frame '06-primary-without-quality'
        End-Task 'pass' 'pressed it'
    } catch { Save-Frame '06-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- S5: one quality for the whole batch -------------------------------------------------------
    Begin-Task 'S5-choose-one-quality'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $qctl = $null
        foreach ($c in (Find-All $script:window ([System.Windows.Automation.ControlType]::ComboBox))) { try { if ($c.Current.Name -like '*الجودة*' -or $c.Current.Name -like '*Quality*') { $qctl = $c } } catch { } }
        if ($null -eq $qctl) { $qctl = BtnLike $script:window @('الجودة', 'Quality') }
        if ($null -eq $qctl) { End-Task 'fail' 'no quality control was on the dialog' }
        else {
            Ev 'state' 'the quality control' ($qctl.Current.Name + ' type=' + $qctl.Current.ControlType.ProgrammaticName + ' enabled=' + $qctl.Current.IsEnabled)
            $opened = $false
            try { $qctl.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); $opened = $true } catch { }
            if (-not $opened) { try { $qctl.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); $opened = $true } catch { } }
            Ev 'click' 'open the quality list' ('opened=' + $opened)
            Start-Sleep -Milliseconds 900
            Save-Frame '07-quality-open'
            $items = @()
            foreach ($t in @([System.Windows.Automation.ControlType]::ListItem, [System.Windows.Automation.ControlType]::MenuItem, [System.Windows.Automation.ControlType]::Text)) {
                foreach ($e in (Find-All ([System.Windows.Automation.AutomationElement]::RootElement) $t)) {
                    try { if ($e.Current.Name -match '^\d+p') { $items += $e } } catch { }
                }
            }
            $names = @(); foreach ($i2 in $items) { try { $names += $i2.Current.Name } catch { } }
            Ev 'screen' 'the qualities offered' ($names -join ' ~ ')
            $pick = $null
            if ($items.Count -gt 0) { $pick = $items[$items.Count - 1] }
            if ($null -ne $pick) {
                $chosen = $false
                try { $pick.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); $chosen = $true } catch { }
                if (-not $chosen) { try { $pick.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); $chosen = $true } catch { } }
                if (-not $chosen) {
                    $r = $pick.Current.BoundingRectangle
                    if ($r.Width -gt 0) { [DsWin]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); $chosen = $true; Ev 'click' 'choose the quality with the mouse' ('at ' + [int]($r.X + $r.Width / 2) + ',' + [int]($r.Y + $r.Height / 2)) }
                }
                if ($chosen) { $script:clicks++ } else { Ev 'click' 'choose one quality' 'no pattern and no rectangle' $false }
                Ev 'click' 'choose one quality for all three' $pick.Current.Name
            }
            Start-Sleep -Milliseconds 1500
            Ev 'screen' 'the dialog after choosing a quality' ((Texts $script:window) -join ' ~ ')
            $primary = BtnRegex $script:window '^نزّل( \d+)?$|^Download( \d+)?$'
            if ($null -ne $primary) { Ev 'state' 'the primary after choosing a quality' ($primary.Current.Name + ' enabled=' + $primary.Current.IsEnabled) }
            Save-Frame '08-quality-chosen'
            End-Task 'pass' 'chose a quality'
        }
    } catch { Save-Frame '08-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- S6: one press, three rows, and one of them cannot be saved ------------------------------
    Begin-Task 'S6-start-the-batch'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $primary = BtnRegex $script:window '^نزّل( \d+)?$|^Download( \d+)?$'
        if ($null -ne $primary) { Ev 'state' 'the primary at the press' ($primary.Current.Name + ' enabled=' + $primary.Current.IsEnabled) }
        [void](Press $primary 'press the primary to start the batch')
        $rows = @()
        $deadline = (Get-Date).AddSeconds(240)
        while ((Get-Date) -lt $deadline) {
            $rows = Get-RowItems $script:window
            if ($rows.Count -ge 1) { break }
            Start-Sleep -Milliseconds 400
        }
        Ev 'state' 'rows after the press' ($rows.Count.ToString())
        Ev 'screen' 'the downloads screen after the press' ((Texts $script:window) -join ' ~ ')
        Save-Frame '09-rows-starting'

        # One of the three is made unsaveable: a folder is created at the exact name its file will take,
        # so that transfer finishes its bytes and then cannot be moved into place, while the others can.
        $folder = $defaultFolder
        if (Test-Path $appSettings) { $f = (Get-Content $appSettings -Raw | ConvertFrom-Json).Folder; if ($f) { $folder = $f } }
        $victim = $null
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            $parts = @()
            if (Test-Path $folder) { $parts = @(Get-ChildItem $folder -Recurse -Filter '*.part' -File -ErrorAction SilentlyContinue) }
            if ($parts.Count -ge 1) { $victim = $parts[0]; break }
            Start-Sleep -Milliseconds 400
        }
        if ($null -ne $victim) {
            $finalName = $victim.Name.Substring(0, $victim.Name.Length - 5)
            $blocked = Join-Path $victim.DirectoryName $finalName
            New-Item -ItemType Directory -Force -Path $blocked | Out-Null
            Ev 'inject' 'one of the three cannot be saved' ('a folder now sits where this file must land: ' + $blocked)
        } else {
            Ev 'inject' 'nothing injected' 'no .part file appeared within 90 s' $false
        }
        End-Task 'pass' ('pressed once; ' + $rows.Count + ' row(s) appeared')
    } catch {
        Save-Frame '09-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }
    }

    # ---- S7: what the disk says, and what the rows say -------------------------------------------
    Begin-Task 'S7-judge-the-disk'
    & {
    if ($script:appDead) { End-Task 'skipped' 'the app died earlier in the walk'; return }
    if ($TicksOnly -and $script:cur -notmatch '^(S1|S2|S3)') { End-Task 'skipped' 'the walk stops after the ticks'; return }
    try {
        $folder = $defaultFolder
        if (Test-Path $appSettings) { $f = (Get-Content $appSettings -Raw | ConvertFrom-Json).Folder; if ($f) { $folder = $f } }
        $free0 = ''
        try { $free0 = [string](Get-PSDrive -PSProvider FileSystem | Where-Object { $folder.StartsWith($_.Root) } | Select-Object -First 1).Free } catch { }
        Ev 'state' 'free space when the audit starts' $free0

        $deadline = (Get-Date).AddSeconds(420)
        $done = 0; $bad = 0
        while ((Get-Date) -lt $deadline) {
            $t = Texts $script:window
            $done = 0; $bad = 0
            foreach ($x in $t) {
                if ($x -like '*اكتمل*' -or $x -like '*Download complete*') { $done++ }
                if ($x -like '*تعذّر*' -or $x -like '*فشل*' -or $x -like '*Stopped*' -or $x -like '*حاول*') { $bad++ }
            }
            if ($done -ge 2 -and $bad -ge 1) { break }
            Start-Sleep -Seconds 5
        }
        Save-Frame '10-end-state'
        Ev 'screen' 'the rows at the end' ((Texts $script:window) -join ' ~ ')

        $all = @()
        if (Test-Path $folder) { $all = @(Get-ChildItem $folder -Recurse -File -ErrorAction SilentlyContinue) }
        Ev 'disk' 'every file under the download folder' (($all | ForEach-Object { $_.FullName.Substring($folder.Length) + ' = ' + $_.Length }) -join ' ~ ')
        $dirs = @()
        if (Test-Path $folder) { $dirs = @(Get-ChildItem $folder -Recurse -Directory -ErrorAction SilentlyContinue) }
        Ev 'disk' 'folders under the download folder' (($dirs | ForEach-Object { $_.FullName.Substring($folder.Length) }) -join ' ~ ')
        $free1 = ''
        try { $free1 = [string](Get-PSDrive -PSProvider FileSystem | Where-Object { $folder.StartsWith($_.Root) } | Select-Object -First 1).Free } catch { }
        Ev 'state' 'free space at the end' $free1

        if (Test-Path $appQueue) { Copy-Item $appQueue (Join-Path $OutDir 'queue.json') -Force }
        if (Test-Path $appQueue) {
            try {
                $q = Get-Content $appQueue -Raw | ConvertFrom-Json
                $lines = @()
                foreach ($j in @($q.jobs)) { $lines += ('job ' + $j.title + ' state=' + $j.status + ' bytes=' + $j.bytes + ' total=' + $j.total + ' final=' + $j.finalPath) }
                foreach ($h in @($q.history)) { $lines += ('history ' + $h.title + ' status=' + $h.status + ' final=' + $h.finalPath) }
                Ev 'disk' 'the queue records' ($lines -join ' ~ ')
            } catch { Ev 'disk' 'the queue could not be read' $_.Exception.Message $false }
        }
        Save-Frame '11-final'
        End-Task 'pass' ('finished rows=' + $done + ' failing rows=' + $bad + ' files=' + $all.Count)
    } catch {
        Save-Frame '11-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }
    }
    Stop-App $script:app
    if (Test-Path $appLog) { Copy-Item $appLog (Join-Path $OutDir ('diag-' + $lang + '.log')) -Force }
    $dumps = @()
    if (Test-Path $script:dumpDir) { $dumps = @(Get-ChildItem $script:dumpDir -File -ErrorAction SilentlyContinue) }
    try {
        $evts = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-20) } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'Downseed' -or $_.ProviderName -match 'Application Error|Windows Error Reporting' } |
            Select-Object -First 8)
        $lines = @()
        foreach ($e in $evts) { $lines += ($e.TimeCreated.ToString('HH:mm:ss') + ' ' + $e.ProviderName + ': ' + (($e.Message -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 }) -join ' | ')) }
        Ev 'eventlog' 'the Windows application log around the death' ($lines -join '  ~~  ')
    } catch { Ev 'eventlog' 'the application log could not be read' $_.Exception.Message $false }
    Ev 'dump' 'dumps written for the run' (($dumps | ForEach-Object { $_.Name + ' = ' + $_.Length }) -join ' ~ ')
}

# ---- main -----------------------------------------------------------------------------------------

Log ('app under test: ' + $exe)
Log ('link under test: ' + $LinkUrl)
Invoke-Pass 'ar'

$summary = [ordered]@{
    generated_at = (Get-Date).ToString('s')
    app = $exe
    link = $LinkUrl
    passes = $script:tasks
    frames = $script:frames
    events = $script:events
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'usability-series.json') -Encoding UTF8
Log 'done'
