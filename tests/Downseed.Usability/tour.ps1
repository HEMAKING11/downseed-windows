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



    # ---- T0: what a first-time user sees ----------------------------------------------------------
    Begin-Task 'T0-first-screen'
    & {
    try {
        $t = Texts $script:window
        Ev 'screen' 'the first screen' ($t -join ' ~ ')
        $b = @()
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) { try { $b += ($e.Current.Name + ($(if ($e.Current.IsEnabled) { '' } else { ' [disabled]' }))) } catch { } }
        Ev 'screen' 'buttons on the first screen' ($b -join ' ~ ')
        $ed = @()
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Edit))) { try { $ed += ($e.Current.Name + '="' + $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value + '"') } catch { } }
        Ev 'screen' 'fields on the first screen' ($ed -join ' ~ ')
        Save-Frame '01-first-screen'
        End-Task 'pass' ('the first screen says: ' + (($t | Select-Object -First 6) -join ' / '))
    } catch { Save-Frame '01-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- T1: every place the sidebar offers, one press each ----------------------------------------
    Begin-Task 'T1-the-sections'
    & {
    try {
        $places = @('الرئيسية', 'أفلام', 'مسلسلات', 'المكتبة', 'التحميلات', 'الإعدادات')
        $i = 0
        foreach ($place in $places) {
            $i++
            $btn = BtnByName $script:window $place
            if ($null -eq $btn) { Ev 'screen' ('section ' + $place) 'no such button on the shell' $false; continue }
            [void](Press $btn ('open ' + $place))
            Start-Sleep -Milliseconds 1200
            $t = (Texts $script:window)
            Ev 'screen' ('section ' + $place) (($t | Select-Object -First 10) -join ' ~ ')
            Save-Frame ('02-section-' + $i)
        }
        End-Task 'pass' 'visited every section'
    } catch { Save-Frame '02-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- T2: a film from a pasted link -------------------------------------------------------------
    Begin-Task 'T2-download-a-film'
    & {
    try {
        $dl = BtnByName $script:window 'التحميلات'
        if ($null -ne $dl) { [void](Press $dl 'go to downloads'); Start-Sleep -Milliseconds 800 }
        $paste = BtnLike $script:window @('لصق', 'Paste')
        [void](Press-And-Watch $script:window $paste 'paste the link')
        Ev 'field' 'the link box after paste' (Get-LinkBoxValue $script:window)
        $scan = BtnLike $script:window @('هات الجودات', 'فحص الرابط', 'Get qualities')
        [void](Press $scan 'get the qualities')
        $dlgOk = $null
        $deadline = (Get-Date).AddSeconds(240)
        while ((Get-Date) -lt $deadline) {
            $dlgOk = BtnByName $script:window 'تحميل'
            if ($null -eq $dlgOk) { $dlgOk = BtnByName $script:window 'Download' }
            if ($null -ne $dlgOk) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($null -eq $dlgOk) { Save-Frame '03-no-dialog'; End-Task 'fail' 'no quality dialog within 240 s'; }
        else {
            Save-Frame '03-quality-dialog'
            Ev 'screen' 'the quality dialog' ((Texts $script:window) -join ' ~ ')
            $radios = Find-All $script:window ([System.Windows.Automation.ControlType]::RadioButton)
            $rn = @(); foreach ($r in $radios) { try { $rn += $r.Current.Name } catch { } }
            Ev 'screen' 'the qualities offered' ($rn -join ' ~ ')
            $pick = $null
            foreach ($r in $radios) { try { if ($r.Current.Name -like '*480*') { $pick = $r } } catch { } }
            if ($null -eq $pick -and $radios.Count -gt 0) { $pick = $radios[$radios.Count - 1] }
            if ($null -ne $pick) { try { $pick.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); $script:clicks++; Ev 'click' 'choose a quality' $pick.Current.Name } catch { Ev 'click' 'choose a quality' $_.Exception.Message $false } }
            Start-Sleep -Milliseconds 500
            [void](Press $dlgOk 'press the dialog primary button')
            $rows = @()
            $deadline = (Get-Date).AddSeconds(180)
            while ((Get-Date) -lt $deadline) {
                $rows = Get-RowItems $script:window
                if ($rows.Count -ge 1) { break }
                Start-Sleep -Milliseconds 500
            }
            Save-Frame '04-row-started'
            Ev 'screen' 'the downloads screen with a row' ((Texts $script:window) -join ' ~ ')
            if ($rows.Count -ge 1) { End-Task 'pass' ('a row appeared; ' + $rows.Count + ' row(s)') } else { End-Task 'fail' 'no row appeared after the press' }
        }
    } catch { Save-Frame '04-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- T3: pause it, continue it ---------------------------------------------------------------
    Begin-Task 'T3-pause-and-continue'
    & {
    try {
        $pct = Wait-Percent $script:window 4 90
        Ev 'state' 'progress before pause' ($pct.ToString() + '%')
        $rb = Get-RowButtons $script:window
        $names = @(); $action = $null
        foreach ($b in $rb) { try { $names += $b.Current.Name; if ($b.Current.Name -match 'إجراء|Pause|Resume|إيقاف|أكمل') { $action = $b } } catch { } }
        Ev 'screen' 'the row buttons' ($names -join ' ~ ')
        [void](Press-And-Watch $script:window $action 'press the row action (pause)')
        $paused = Wait-Text $script:window @('متوقف', 'Paused') 45
        Save-Frame '05-paused'
        Ev 'state' 'after pause' ($paused + '')
        [void](Press-And-Watch $script:window $action 'press the same button again (resume)')
        $running = Wait-Text $script:window @('جارٍ التحميل', 'بيتحمّل', 'Downloading') 45
        Save-Frame '06-resumed'
        Ev 'state' 'after resume' ($running + '')
        if ($null -eq $paused) { End-Task 'fail' 'the row never said it was paused' } elseif ($null -eq $running) { End-Task 'fail' 'the row never said it was downloading again' } else { End-Task 'pass' 'paused and continued' }
    } catch { Save-Frame '05-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- T4: where did the file go ----------------------------------------------------------------
    Begin-Task 'T4-find-the-file'
    & {
    try {
        $t = Texts $script:window
        $mentions = @(); foreach ($x in $t) { if ($x -like '*Downloads*' -or $x -like '*\\*' -or $x -like '*مجلد*' -or $x -like '*فولدر*' -or $x -like '*مكتبة*') { $mentions += $x } }
        Ev 'screen' 'anything on the screen naming a place' ($mentions -join ' ~ ')
        $rb = Get-RowButtons $script:window
        $more = $null
        foreach ($b in $rb) { try { if ($b.Current.Name -match 'خيارات|More|المزيد') { $more = $b } } catch { } }
        [void](Press $more 'open the row menu')
        Start-Sleep -Milliseconds 900
        Save-Frame '07-row-menu'
        Ev 'screen' 'the row menu' ((Get-MenuItems) -join ' ~ ')
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); $script:keys++
        End-Task 'pass' ('the screen named ' + $mentions.Count + ' places')
    } catch { Save-Frame '07-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- T5: settings, and the other language -----------------------------------------------------
    Begin-Task 'T5-settings-and-language'
    & {
    try {
        $set = BtnByName $script:window 'الإعدادات'
        [void](Press-And-Watch $script:window $set 'open settings')
        Start-Sleep -Milliseconds 900
        Save-Frame '08-settings'
        Ev 'screen' 'the settings screen' ((Texts $script:window) -join ' ~ ')
        $en = BtnByName $script:window 'English'
        if ($null -eq $en) { $en = BtnLike $script:window @('English') }
        [void](Press-And-Watch $script:window $en 'switch to English')
        Start-Sleep -Milliseconds 1200
        Save-Frame '09-settings-english'
        $t = Texts $script:window
        Ev 'screen' 'settings in English' ($t -join ' ~ ')
        $arabic = @(); foreach ($x in $t) { if ($x -match '[\u0600-\u06FF]') { $arabic += $x } }
        Ev 'screen' 'Arabic still on screen in English mode' ($arabic -join ' ~ ')
        $dl = BtnByName $script:window 'التحميلات'
        if ($null -eq $dl) { $dl = BtnByName $script:window 'Downloads' }
        if ($null -ne $dl) { [void](Press $dl 'go to downloads in English'); Start-Sleep -Milliseconds 900 }
        Save-Frame '10-downloads-english'
        Ev 'screen' 'the downloads screen in English' ((Texts $script:window) -join ' ~ ')
        $ar = BtnByName $script:window 'العربية'
        if ($null -ne $ar) { [void](Press $ar 'switch back to Arabic') } else { $s2 = BtnByName $script:window 'الإعدادات'; if ($null -ne $s2) { [void](Press $s2 'back to settings'); Start-Sleep -Milliseconds 600; $ar = BtnByName $script:window 'العربية'; if ($null -ne $ar) { [void](Press $ar 'switch back to Arabic') } } }
        Start-Sleep -Milliseconds 1000
        Save-Frame '11-back-to-arabic'
        End-Task 'pass' ('switched language; ' + $arabic.Count + ' Arabic strings stayed in English mode')
    } catch { Save-Frame '08-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }
    Stop-App $script:app
    if (Test-Path $appLog) { Copy-Item $appLog (Join-Path $OutDir ('diag-' + $lang + '.log')) -Force }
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
$summary | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'tour.json') -Encoding UTF8
Log 'done'
