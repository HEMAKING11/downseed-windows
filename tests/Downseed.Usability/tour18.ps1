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


Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class DsMouse {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
    }
    public static void DoubleClick(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        for (int i = 0; i < 2; i++) {
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
            System.Threading.Thread.Sleep(40);
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
            System.Threading.Thread.Sleep(60);
        }
    }
}
"@

function Focus-Walk([int]$n, [string]$tag) {
    [void][DsWin]::SetForegroundWindow([IntPtr]$script:window.Current.NativeWindowHandle)
    Start-Sleep -Milliseconds 500
    $pid0 = $script:app.Id
    $last = $null
    for ($i = 1; $i -le $n; $i++) {
        [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
        $script:keys++
        Start-Sleep -Milliseconds 300
        $fe = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($null -eq $fe) { Ev 'focus' ($tag + ' tab ' + $i) 'nothing focused' $false; continue }
        try {
            $own = ($fe.Current.ProcessId -eq $pid0)
            Ev 'focus' ($tag + ' tab ' + $i) ('inApp=' + $own + ' type=' + $fe.Current.ControlType.ProgrammaticName + ' class=' + $fe.Current.ClassName + ' name="' + $fe.Current.Name + '" offscreen=' + $fe.Current.IsOffscreen)
            if ($own) { $last = $fe }
        } catch { Ev 'focus' ($tag + ' tab ' + $i) 'read failed' $false }
    }
    return $last
}

function Patterns($e) {
    $pats = @{
        'ExpandCollapse' = [System.Windows.Automation.ExpandCollapsePattern]::Pattern
        'Toggle' = [System.Windows.Automation.TogglePattern]::Pattern
        'Invoke' = [System.Windows.Automation.InvokePattern]::Pattern
        'Selection' = [System.Windows.Automation.SelectionPattern]::Pattern
        'RangeValue' = [System.Windows.Automation.RangeValuePattern]::Pattern
        'Value' = [System.Windows.Automation.ValuePattern]::Pattern
        'SelectionItem' = [System.Windows.Automation.SelectionItemPattern]::Pattern
    }
    $have = @()
    foreach ($k in $pats.Keys) { try { [void]$e.GetCurrentPattern($pats[$k]); $have += $k } catch { } }
    return $have
}

function ExpanderState($e) {
    try { $ec = $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern); return [string]$ec.Current.ExpandCollapseState } catch { return 'no-expand-pattern' }
}

function Describe($e, [string]$tag) {
    try {
        $name = $e.Current.Name
        $type = $e.Current.ControlType.ProgrammaticName
        $cls = $e.Current.ClassName
        $en = $e.Current.IsEnabled
        $extra = ' patterns=' + ((Patterns $e) -join ',')
        try { $ec = $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern); $extra += ' expand=' + $ec.Current.ExpandCollapseState } catch { }
        try { $tg = $e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern); $extra += ' toggle=' + $tg.Current.ToggleState } catch { }
        try { $rv = $e.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern); $extra += ' value=' + $rv.Current.Value + ' (' + $rv.Current.Minimum + '..' + $rv.Current.Maximum + ')' } catch { }
        try { $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern); $extra += ' text="' + $vp.Current.Value + '"' } catch { }
        try { $si = $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern); $extra += ' selected=' + $si.Current.IsSelected } catch { }
        Ev 'control' $tag ('type=' + $type + ' class=' + $cls + ' name="' + $name + '" enabled=' + $en + $extra)
        return $e
    } catch { Ev 'control' $tag 'read failed' $false; return $null }
}

function Screen([string]$tag) { Ev 'screen' $tag ((Texts $script:window) -join ' ~ ') }

function AllControls($root, [string]$tag) {
    $n = 0
    foreach ($t in @([System.Windows.Automation.ControlType]::Button, [System.Windows.Automation.ControlType]::CheckBox, [System.Windows.Automation.ControlType]::ComboBox, [System.Windows.Automation.ControlType]::Slider, [System.Windows.Automation.ControlType]::Edit, [System.Windows.Automation.ControlType]::RadioButton, [System.Windows.Automation.ControlType]::Spinner)) {
        foreach ($e in (Find-All $root $t)) { [void](Describe $e $tag); $n++ }
    }
    Ev 'state' ('controls on ' + $tag) ([string]$n)
}

function Find-Expander {
    foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
        try { if ($e.Current.ClassName -eq 'Microsoft.UI.Xaml.Controls.Expander') { return $e } } catch { }
    }
    foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
        try { if ($e.Current.Name -like '*متقدم*') { return $e } } catch { }
    }
    return $null
}

function SettingsFiles {
    $out = @()
    foreach ($f in @($appSettings, $appQueue)) {
        if (Test-Path $f) {
            try {
                $raw = Get-Content $f -Raw
                if ($raw.Length -gt 700) { $raw = $raw.Substring(0, 700) }
                $out += ([System.IO.Path]::GetFileName($f) + ': ' + ($raw -replace "`r?`n", ' '))
            } catch { $out += ([System.IO.Path]::GetFileName($f) + ': unreadable') }
        } else { $out += ([System.IO.Path]::GetFileName($f) + ': absent') }
    }
    return ($out -join ' || ')
}

function Find-Expander {
    foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
        try { if ($e.Current.ClassName -eq 'Microsoft.UI.Xaml.Controls.Expander') { return $e } } catch { }
    }
    return $null
}

function Open-Panel {
    $exp = Find-Expander
    if ($null -eq $exp) { throw 'no expander' }
    if ((ExpanderState $exp) -eq 'Expanded') { return $exp }
    [void][DsWin]::SetForegroundWindow([IntPtr]$script:window.Current.NativeWindowHandle)
    Start-Sleep -Milliseconds 400
    for ($i = 1; $i -le 10; $i++) {
        [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
        $script:keys++
        Start-Sleep -Milliseconds 260
        $fe = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($null -eq $fe) { continue }
        try { if ($fe.Current.ClassName -eq 'Microsoft.UI.Xaml.Controls.Expander') { break } } catch { }
    }
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $script:keys++
    Start-Sleep -Milliseconds 1200
    return $exp
}

function ConnBox($root) {
    foreach ($e in (Find-All $root ([System.Windows.Automation.ControlType]::Spinner))) {
        try { if ($e.Current.Name -like '*اتصالات*') { return $e } } catch { }
    }
    return $null
}

function RawName($e, [string]$tag) {
    if ($null -eq $e) { Ev 'raw' $tag 'not found' $false; return }
    try {
        Ev 'raw' $tag ('name=[' + $e.Current.Name + '] type=' + $e.Current.ControlType.ProgrammaticName + ' class=' + $e.Current.ClassName + ' id=[' + $e.Current.AutomationId + ']')
        $par = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($e)
        if ($null -ne $par) { Ev 'raw' ($tag + ' parent') ('name=[' + $par.Current.Name + '] type=' + $par.Current.ControlType.ProgrammaticName + ' class=' + $par.Current.ClassName + ' id=[' + $par.Current.AutomationId + ']') }
    } catch { Ev 'raw' $tag ('failed: ' + $_.Exception.Message) $false }
}

function ConnValue($box) {
    try { $rv = $box.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern); return [string]$rv.Current.Value } catch { return '?' }
}

function SearchBox {
    foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Edit))) {
        try { if ($e.Current.ClassName -eq 'TextBox' -and $e.Current.Name -like '*البحث*') { return $e } } catch { }
    }
    foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Edit))) {
        try { if ($e.Current.AutomationId -like '*Search*') { return $e } } catch { }
    }
    return $null
}

function BoxValue($box) {
    try { $vp = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern); return $vp.Current.Value } catch { return '?' }
}

function Type-Query($box, [string]$text) {
    try {
        $vp = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $vp.SetValue($text)
        Ev 'click' 'type into the search box' ('"' + $text + '"')
        return $true
    } catch { Ev 'click' 'type into the search box' ('failed: ' + $_.Exception.Message) $false; return $false }
}

function Press-Enter {
    [void][DsWin]::SetForegroundWindow([IntPtr]$script:window.Current.NativeWindowHandle)
    Start-Sleep -Milliseconds 250
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $script:keys++
}

function Hosts-Block([bool]$on) {
    $hp = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
    try {
        $lines = @()
        if (Test-Path $hp) { $lines = @(Get-Content $hp) }
        $kept = @($lines | Where-Object { $_ -notmatch 'myseed\.sbs' })
        if ($on) { $kept += '127.0.0.1 myseed.sbs'; $kept += '127.0.0.1 www.myseed.sbs'; $kept += '127.0.0.1 m.myseed.sbs' }
        Set-Content -Path $hp -Value $kept -Encoding ASCII
        ipconfig.exe /flushdns | Out-Null
        Ev 'state' 'the hosts file' ($(if ($on) { 'myseed.sbs pointed at localhost' } else { 'myseed.sbs restored' }))
    } catch { Ev 'state' 'the hosts file' ('could not be changed: ' + $_.Exception.Message) $false }
}

function RowButtons($root) {
    $out = New-Object System.Collections.ArrayList
    foreach ($item in (Get-RowItems $root)) {
        foreach ($e in (Find-All $item ([System.Windows.Automation.ControlType]::Button))) { [void]$out.Add($e) }
    }
    return $out
}

function AllButtons([string]$tag) {
    $n = 0
    foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $br = $e.Current.BoundingRectangle
            Ev 'screen' ('a button on ' + $tag) ('name="' + $e.Current.Name + '" at ' + [int]$br.Left + ',' + [int]$br.Top + ' ' + [int]$br.Width + 'x' + [int]$br.Height)
            $n++
        } catch { }
    }
    Ev 'state' ('buttons on ' + $tag) ([string]$n)
}

function TopWindows([string]$tag) {
    $w = @()
    foreach ($e in ([System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition))) {
        try { $w += ([string]$e.Current.ProcessId + ':' + $e.Current.ClassName + ':' + $e.Current.Name) } catch { }
    }
    Ev 'state' ('top level windows ' + $tag) ($w -join ' ~ ')
}

function Seed-Finished([int]$count) {
    $folder = $defaultFolder
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $hist = @()
    for ($k = 1; $k -le $count; $k++) {
        $file = Join-Path $folder ("finished $k - 1080p.mp4")
        $fs = [System.IO.File]::Create($file)
        $buf = New-Object byte[] 65536
        $left = [long](2097152 * $k)
        while ($left -gt 0) { $n = [Math]::Min([long]$buf.Length, $left); $fs.Write($buf, 0, $n); $left -= $n }
        $fs.Close()
        $len = [long](Get-Item $file).Length
        $hist += @{
            id = ('fin-' + $k); name = ('finished ' + $k); title = ('finished ' + $k); destDir = $folder;
            finalPath = $file; total = $len; bytes = $len; status = 'done'; quality = '1080p';
            url = 'http://127.0.0.1:18085/file'; mode = 'single'; sizeKnown = $true;
            completedAt = (Get-Date).ToUniversalTime().AddMinutes(-$k).ToString('o'); expectedSize = $len; groupKey = ''
        }
    }
    New-Item -ItemType Directory -Force -Path (Split-Path $appQueue) | Out-Null
    @{ version = 2; history = $hist } | ConvertTo-Json -Depth 8 | Set-Content -Path $appQueue -Encoding UTF8
    Ev 'state' 'seeded finished rows' ([string]$count)
}

function UndoWords($root) {
    $hits = @()
    foreach ($t in (Texts $root)) { if ($t -match 'تراجع|رجوع|استرجاع|إلغاء الحذف|Undo') { $hits += $t } }
    return $hits
}

function Invoke-Pass([string]$lang) {
    $script:pass = $lang
    Log ('######## PASS ' + $lang)
    Reset-State

    # ---- R1: a download that lands while the person is on the feed ---------------------------------
    Begin-Task 'R1-finish-while-browsing'
    & {
    try {
        $folder = $defaultFolder
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $port = 18086
        $job = Start-Job -ScriptBlock {
            param($port)
            $l = New-Object System.Net.HttpListener
            $l.Prefixes.Add(('http://127.0.0.1:' + $port + '/'))
            $l.Start()
            $chunk = New-Object byte[] 65536
            for ($i = 0; $i -lt $chunk.Length; $i++) { $chunk[$i] = 69 }
            $total = 12582912
            while ($l.IsListening) {
                $ctx = $l.GetContext()
                $resp = $ctx.Response
                $start = 0
                $hdr = $ctx.Request.Headers['Range']
                if ($hdr) { $m = [regex]::Match($hdr, 'bytes=(\d+)-'); if ($m.Success) { $start = [long]$m.Groups[1].Value } }
                $resp.ContentType = 'video/mp4'
                $resp.AddHeader('Accept-Ranges', 'bytes')
                if ($start -gt 0) {
                    $resp.StatusCode = 206
                    $resp.AddHeader('Content-Range', ('bytes ' + $start + '-' + ($total - 1) + '/' + $total))
                    $resp.ContentLength64 = $total - $start
                } else { $resp.ContentLength64 = $total }
                $sent = $start
                try { while ($sent -lt $total) { $resp.OutputStream.Write($chunk, 0, $chunk.Length); $sent += $chunk.Length; Start-Sleep -Milliseconds 20 } } catch { }
                try { $resp.Close() } catch { }
            }
        } -ArgumentList $port
        Start-Sleep -Seconds 2
        New-Item -ItemType Directory -Force -Path (Split-Path $appQueue) | Out-Null
        @{ version = 2; jobs = @(@{
            id = 'usab-browse-1'; name = 'browse film'; title = 'browse film'; destDir = $folder;
            url = ('http://127.0.0.1:' + $port + '/file'); quality = '1080p'; status = 'paused';
            bytes = 0; sizeKnown = $false; mode = 'segmented'; userPaused = $true; total = 12582912
        }) } | ConvertTo-Json -Depth 8 | Set-Content -Path $appQueue -Encoding UTF8
        $script:app = Start-App
        $script:window = Get-AppWindow $script:app.Id
        Start-Sleep -Seconds 2
        [void](Press (BtnByName $script:window 'التحميلات') 'open downloads')
        Start-Sleep -Seconds 3
        $resume = $null
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) { try { if ($e.Current.Name -eq 'أكمل') { $resume = $e; break } } catch { } }
        if ($null -eq $resume) { throw 'no resume button' }
        [void](Press $resume 'press resume')
        Start-Sleep -Seconds 2
        [void](Press (BtnByName $script:window 'الرئيسية') 'go to the feed while it downloads')
        Start-Sleep -Seconds 2
        Save-Frame 'h0-feed-while-downloading'
        Ev 'state' 'the feed while a download runs' ((Texts $script:window) -join ' ~ ')
        TopWindows 'on the feed while it downloads'
        $before = Get-Fingerprint $script:window
        for ($i = 1; $i -le 20; $i++) {
            Start-Sleep -Seconds 1
            $t = Texts $script:window
            $hits = @()
            foreach ($x in $t) { if ($x -match 'اكتمل|خلص|تم التنزيل|نزل') { $hits += $x } }
            if ($hits.Count -gt 0) { Ev 'state' ('t +' + $i + ' s') ('FINISHED SIGNAL: ' + ($hits -join ' | ')) ; break }
            if ($i % 5 -eq 0) { Ev 'state' ('t +' + $i + ' s') ('nothing about the download: ' + (($t | Select-Object -First 6) -join ' ~ ')) }
        }
        Save-Frame 'h1-feed-after-finish'
        Ev 'state' 'the feed after the download finished' ((Texts $script:window) -join ' ~ ')
        TopWindows 'after the download finished'
        Ev 'state' 'anything on the feed changed at all' ([string]($before -ne (Get-Fingerprint $script:window)))
        $files = @()
        if (Test-Path $folder) { $files = @(Get-ChildItem $folder -Recurse -File) }
        Ev 'state' 'files on disk' (($files | ForEach-Object { $_.Name + ' = ' + $_.Length }) -join ' ~ ')
        Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
        End-Task 'pass' 'watched a download finish from the feed'
    } catch { Save-Frame 'h0-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    # ---- R2: delete a row, and see whether anything offers a way back ------------------------------
    Begin-Task 'R2-undo'
    & {
    try {
        Stop-App $script:app
        Reset-State
        Seed-Finished 3
        $script:app = Start-App
        $script:window = Get-AppWindow $script:app.Id
        Start-Sleep -Seconds 2
        [void](Press (BtnByName $script:window 'التحميلات') 'open downloads')
        Start-Sleep -Seconds 3
        Save-Frame 'h2-three-finished'
        Ev 'state' 'the downloads screen with three finished rows' ((Texts $script:window) -join ' ~ ')
        $names = @()
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
            try {
                $br = $e.Current.BoundingRectangle
                $names += ('"' + $e.Current.Name + '@' + [int]$br.Left + ',' + [int]$br.Top + '"')
            } catch { }
        }
        Ev 'state' 'every button with three finished rows' ([string]$names.Count + ' :: ' + ($names -join ' '))
        $remove = $null
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) {
            try { if ($e.Current.Name -match 'مسح|إزالة|حذف|شيل') { $remove = $e; break } } catch { }
        }
        if ($null -eq $remove) { Ev 'state' 'a remove control on a row' 'none found by name' $false }
        else {
            [void](Press $remove ('remove one row with "' + $remove.Current.Name + '"'))
            Start-Sleep -Seconds 2
            Save-Frame 'h3-after-delete'
            Ev 'state' 'the screen two seconds after deleting a row' ((Texts $script:window) -join ' ~ ')
            Ev 'state' 'undo offered at 2 s' ((UndoWords $script:window) -join ' | ')
            Start-Sleep -Seconds 4
            Ev 'state' 'undo offered at 6 s' ((UndoWords $script:window) -join ' | ')
            Save-Frame 'h4-after-delete-6s'
            Start-Sleep -Seconds 6
            Ev 'state' 'undo offered at 12 s' ((UndoWords $script:window) -join ' | ')
            Save-Frame 'h5-after-delete-12s'
        }
        $clear = $null
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) { try { if ($e.Current.Name -eq 'مسح المنتهية') { $clear = $e; break } } catch { } }
        if ($null -ne $clear) {
            [void](Press $clear 'press clear finished')
            Start-Sleep -Seconds 2
            Save-Frame 'h6-after-clear'
            Ev 'state' 'the screen after clearing finished' ((Texts $script:window) -join ' ~ ')
            Ev 'state' 'undo after clearing' ((UndoWords $script:window) -join ' | ')
            Start-Sleep -Seconds 8
            Ev 'state' 'undo eight seconds after clearing' ((UndoWords $script:window) -join ' | ')
        }
        $files = @()
        if (Test-Path $defaultFolder) { $files = @(Get-ChildItem $defaultFolder -Recurse -File) }
        Ev 'state' 'files left on disk' (($files | ForEach-Object { $_.Name + ' = ' + $_.Length }) -join ' ~ ')
        if (Test-Path $appQueue) {
            $raw = Get-Content $appQueue -Raw
            if ($raw.Length -gt 600) { $raw = $raw.Substring(0, 600) }
            Ev 'state' 'the queue after deleting' ($raw -replace "`r?`n", ' ')
        }
        End-Task 'pass' 'deleted a row and cleared finished'
    } catch { Save-Frame 'h2-exception'; End-Task 'fail' ('threw: ' + $_.Exception.Message) }
    }

    Stop-App $script:app
    if (Test-Path $appLog) { Copy-Item $appLog (Join-Path $OutDir ('diag-' + $lang + '.log')) -Force }
}

Log ('app under test: ' + $exe)
Invoke-Pass 'ar'
$summary = [ordered]@{ generated_at = (Get-Date).ToString('s'); app = $exe; passes = $script:tasks; frames = $script:frames; events = $script:events }
$summary | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'tour18.json') -Encoding UTF8
Log 'done'
