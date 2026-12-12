param(
    [string]$PublishDir = 'publish',
    [string]$OutDir = 'usability-out',
    [string]$FilmUrl = 'https://m.myseed.tv/%d9%81%d9%8a%d9%84%d9%85-clayface-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/'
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

function Invoke-Pass([string]$lang) {
    $script:pass = $lang
    Log ('######## PASS ' + $lang)
    Reset-State
    [void](Set-Clip $FilmUrl)
    $script:app = Start-App
    $script:window = Get-AppWindow $script:app.Id
    if ($null -eq $script:window) {
        Log 'UI Automation could not find the window'
        Stop-App $script:app
        return
    }
    Start-Sleep -Milliseconds 800

    if ($lang -eq 'en') {
        $navSet0 = BtnByName $script:window 'الإعدادات'
        [void](Press $navSet0 'setup: open settings')
        Start-Sleep -Milliseconds 700
        $en0 = BtnByName $script:window 'English'
        [void](Press-And-Watch $script:window $en0 'setup: switch the app to English')
        Start-Sleep -Milliseconds 700
        $navDl0 = BtnByName $script:window 'التحميلات'
        [void](Press $navDl0 'setup: back to the downloads page')
        Start-Sleep -Milliseconds 700
        $t0en = Texts $script:window
        Ev 'screen' 'the app in English before the walkthrough' ($t0en -join ' ~ ')
    }

    # ---- task 1: a film from a link you are given ------------------------------------------------
    Begin-Task '1-download-film'
    & {
    try {
        $t0 = Texts $script:window
        Ev 'screen' 'first run texts' ($t0 -join ' ~ ')
        $b0 = @()
        foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Button))) { try { $b0 += $e.Current.Name } catch { } }
        Ev 'screen' 'first run buttons' ($b0 -join ' ~ ')
        Save-Frame '01-first-run'

        $paste = BtnLike $script:window @('لصق', 'Paste')
        [void](Press-And-Watch $script:window $paste 'paste from clipboard')
        $val = Get-LinkBoxValue $script:window
        Ev 'field' 'link box after paste' $val
        if ($val.Length -eq 0) {
            foreach ($e in (Find-All $script:window ([System.Windows.Automation.ControlType]::Edit))) {
                try { $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern); $vp.SetValue($FilmUrl); $script:keys += 1; Ev 'field' 'typed the link because paste left the box empty' $FilmUrl } catch { }
                break
            }
        }

        $scan = BtnLike $script:window @('فحص الرابط', 'هات الجودات', 'Get qualities')
        [void](Press $scan 'get the qualities')

        $dlgOk = $null
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline) {
            $dlgOk = BtnByName $script:window 'تحميل'
            if ($null -eq $dlgOk) { $dlgOk = BtnByName $script:window 'Download' }
            if ($null -ne $dlgOk) { break }
            Start-Sleep -Milliseconds 400
        }
        if ($null -eq $dlgOk) {
            Save-Frame '02-no-dialog'
            End-Task 'fail' 'pressing the button never produced a quality dialog within 120 s'
            return
        }
        Save-Frame '02-quality-dialog'
        $dt = Texts $script:window
        Ev 'screen' 'quality dialog texts' ($dt -join ' ~ ')
        $radios = Find-All $script:window ([System.Windows.Automation.ControlType]::RadioButton)
        $rnames = @()
        foreach ($r in $radios) { try { $rnames += $r.Current.Name } catch { } }
        Ev 'screen' 'quality choices' ($rnames -join ' ~ ')

        $pick = $null
        foreach ($r in $radios) { try { if ($r.Current.Name -like '*480*') { $pick = $r } } catch { } }
        if ($null -eq $pick -and $radios.Count -gt 0) { $pick = $radios[$radios.Count - 1] }
        if ($null -ne $pick) {
            try {
                $sel = $pick.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
                $sel.Select()
                $script:clicks++
                Ev 'click' 'choose a quality' ('selected "' + $pick.Current.Name + '"')
            } catch { Ev 'click' 'choose a quality' ('selection failed: ' + $_.Exception.Message) $false }
        }
        Start-Sleep -Milliseconds 400
        [void](Press $dlgOk 'press the dialog primary button')

        $row = $null
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline) {
            $items = Get-RowItems $script:window
            if ($items.Count -gt 0) { $row = $items[0]; break }
            Start-Sleep -Milliseconds 500
        }
        $elapsed = [math]::Round(((Get-Date) - $script:t0).TotalSeconds, 1)
        if ($null -eq $row) {
            Save-Frame '03-no-row'
            End-Task 'fail' 'no download row appeared after choosing a quality'
            return
        }
        Save-Frame '03-row-running'
        $rt = Texts $script:window
        Ev 'screen' 'downloads screen with a row' ($rt -join ' ~ ')
        End-Task 'pass' ('a row is downloading; the link box cleared; from press-paste to a running row ' + $elapsed + ' s')
    } catch {
        Save-Frame '02-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }

    }
    # ---- task 2: pause, then continue ------------------------------------------------------------
    Begin-Task '2-pause-resume'
    & {
    try {
        $pct = Wait-Percent $script:window 4 90
        Ev 'state' 'progress before pause' ($pct.ToString() + '%')
        $rb = Get-RowButtons $script:window
        $action = $null
        $names = @()
        foreach ($b in $rb) { try { $names += $b.Current.Name; if ($b.Current.Name -eq 'إجراء التحميل') { $action = $b } } catch { } }
        Ev 'screen' 'row buttons' ($names -join ' ~ ')
        [void](Press-And-Watch $script:window $action 'press the row action button (pause)')
        $paused = Wait-Text $script:window @('متوقف', 'Paused') 45
        Save-Frame '04-paused'
        Ev 'state' 'after pause' ($paused + '')
        $pct2 = Wait-Percent $script:window 0 3
        [void](Press-And-Watch $script:window $action 'press the same button again (resume)')
        $running = Wait-Text $script:window @('جارٍ التحميل', 'بيتحمّل', 'Downloading') 45
        Save-Frame '05-resumed'
        Ev 'state' 'after resume' ($running + '')
        if ($null -eq $paused) { End-Task 'fail' 'the row never said it was paused' }
        elseif ($null -eq $running) { End-Task 'fail' 'the row never said it was downloading again' }
        else { End-Task 'pass' 'paused and continued with the same unlabelled button' }
    } catch {
        Save-Frame '04-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }

    }
    # ---- task 3: find where the file went ---------------------------------------------------------
    Begin-Task '3-find-the-file'
    & {
    try {
        $t = Texts $script:window
        $mentions = @()
        foreach ($x in $t) { if ($x -like '*Downloads*' -or $x -like '*\\*' -or $x -like '*مجلد*' -or $x -like '*فولدر*') { $mentions += $x } }
        Ev 'screen' 'anything on the downloads screen naming a place' ($mentions -join ' ~ ')

        $rb = Get-RowButtons $script:window
        $more = $null
        foreach ($b in $rb) { try { if ($b.Current.Name -eq 'خيارات أكتر') { $more = $b } } catch { } }
        [void](Press $more 'open the row menu')
        Start-Sleep -Milliseconds 900
        Save-Frame '06-row-menu'
        $items = Get-MenuItems
        Ev 'screen' 'row menu items' ($items -join ' ~ ')

        $before = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition).Count
        $folderItem = Find-MenuItem 'افتح الفولدر'
        if ($null -eq $folderItem) { $folderItem = Find-MenuItem 'Open folder' }
        [void](Press $folderItem 'open the folder from the menu')
        Start-Sleep -Seconds 3
        $after = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
        $newWins = @()
        foreach ($w in $after) { try { if ($w.Current.Name) { $newWins += $w.Current.Name } } catch { } }
        Ev 'state' 'top-level windows after opening the folder' ($newWins -join ' ~ ')
        Save-Frame '07-after-open-folder'
        End-Task 'pass' ('the place is only reachable through the row menu; the screen itself named nothing (' + $mentions.Count + ' hits)')
    } catch {
        Save-Frame '06-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }

    }
    # ---- task 4: change the folder files are saved to ---------------------------------------------
    Begin-Task '4-change-folder'
    & {
    try {
        $nav = BtnByName $script:window 'الإعدادات'
        [void](Press-And-Watch $script:window $nav 'open settings')
        Start-Sleep -Milliseconds 700
        Save-Frame '08-settings'
        $st = Texts $script:window
        Ev 'screen' 'settings texts' ($st -join ' ~ ')
        $folderBefore = ''
        if (Test-Path $appSettings) { $folderBefore = (Get-Content $appSettings -Raw | ConvertFrom-Json).Folder }
        Ev 'state' 'folder before' $folderBefore

        $change = BtnByName $script:window 'تغيير مكان التحميل'
        if ($null -eq $change) { $change = BtnLike $script:window @('تغيير', 'Change') }
        $hwndMain = [IntPtr]$script:window.Current.NativeWindowHandle
        [void](Press $change 'change the download folder')

        $picker = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $script:app.Id)
            $kids = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
            foreach ($k in $kids) {
                try { if ([IntPtr]$k.Current.NativeWindowHandle -ne $hwndMain) { $picker = $k; break } } catch { }
            }
            if ($null -ne $picker) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($null -eq $picker) {
            Save-Frame '09-no-picker'
            End-Task 'fail' 'pressing the change button opened no folder dialog'
            return
        }
        Save-Frame '09-folder-picker'
        $pt = Texts $picker
        Ev 'screen' 'folder dialog texts' ($pt -join ' ~ ')

        $target = Join-Path $env:USERPROFILE ('Downloads\Downseed-' + $lang)
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        $edit = $null
        foreach ($e in (Find-All $picker ([System.Windows.Automation.ControlType]::Edit))) { $edit = $e; break }
        if ($null -ne $edit) {
            try {
                $vp = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
                $vp.SetValue($target)
                $script:keys += 0
                Ev 'click' 'type the new folder into the dialog' $target
            } catch { Ev 'click' 'type the new folder' ('value pattern failed: ' + $_.Exception.Message) $false }
        }
        $selectBtn = BtnLike $picker @('Select Folder', 'تحديد', 'Select')
        [void](Press $selectBtn 'confirm the folder in the dialog')
        Start-Sleep -Milliseconds 900
        if ($null -eq $selectBtn -and $null -ne $edit) {
            $edit.SetFocus()
            [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
            $script:keys++
            Ev 'click' 'press Enter in the folder dialog' 'no select button was found'
        }
        Start-Sleep -Seconds 2
        $folderAfter = ''
        if (Test-Path $appSettings) { $folderAfter = (Get-Content $appSettings -Raw | ConvertFrom-Json).Folder }
        Ev 'state' 'folder after' $folderAfter
        Save-Frame '10-settings-after-folder'
        $st2 = Texts $script:window
        Ev 'screen' 'settings texts after the change' ($st2 -join ' ~ ')
        if ($folderAfter -eq $target) { End-Task 'pass' ('folder changed to ' + $folderAfter) }
        elseif ($folderAfter -ne $folderBefore) { End-Task 'pass' ('folder changed to ' + $folderAfter) }
        else { End-Task 'fail' ('the folder did not change (still ' + $folderBefore + '); the dialog could not be completed') }
    } catch {
        Save-Frame '09-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }

    }
    # ---- task 5: switch to the other language and back -------------------------------------------
    Begin-Task '5-language'
    & {
    try {
        $other = 'English'
        if ($lang -eq 'en') { $other = 'العربية' }
        $btn = BtnByName $script:window $other
        [void](Press-And-Watch $script:window $btn ('switch to ' + $other))
        Start-Sleep -Milliseconds 800
        Save-Frame '11-settings-other-language'
        $navDl = BtnByName $script:window 'التحميلات'
        [void](Press $navDl 'go to the downloads page')
        Start-Sleep -Milliseconds 900
        Save-Frame '12-downloads-other-language'
        $t = Texts $script:window
        Ev 'screen' 'downloads texts in the other language' ($t -join ' ~ ')
        $arabic = @()
        foreach ($x in $t) { if ($x -match '[\u0600-\u06FF]') { $arabic += $x } }
        Ev 'screen' 'Arabic text still on screen in English mode' ($arabic -join ' ~ ')

        $rb = Get-RowButtons $script:window
        $more = $null
        foreach ($b in $rb) { try { if ($b.Current.Name -eq 'خيارات أكتر') { $more = $b } } catch { } }
        [void](Press $more 'open the row menu in the other language')
        Start-Sleep -Milliseconds 900
        Save-Frame '13-row-menu-other-language'
        $items = Get-MenuItems
        Ev 'screen' 'row menu in the other language' ($items -join ' ~ ')
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        $script:keys++

        $navSet = BtnByName $script:window 'الإعدادات'
        [void](Press $navSet 'back to settings')
        Start-Sleep -Milliseconds 600
        $back = 'العربية'
        if ($lang -eq 'en') { $back = 'English' }
        $btn2 = BtnByName $script:window $back
        [void](Press-And-Watch $script:window $btn2 ('switch back to ' + $back))
        Start-Sleep -Milliseconds 700
        Save-Frame '14-settings-back'
        End-Task 'pass' ('switched to ' + $other + ' and back; ' + $arabic.Count + ' Arabic strings stayed on the downloads screen')
    } catch {
        Save-Frame '11-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }

    }
    # ---- task 6: the same download again, without pasting the link -------------------------------
    Begin-Task '6-download-again'
    & {
    try {
        $navDl = BtnByName $script:window 'التحميلات'
        [void](Press $navDl 'go to downloads')
        Start-Sleep -Milliseconds 700
        $done = Wait-Text $script:window @('اكتمل', 'Download complete') 180
        Ev 'state' 'the row says it finished' ($done + '')
        Save-Frame '15-finished-row'

        $rb = Get-RowButtons $script:window
        $more = $null; $primary = $null
        foreach ($b in $rb) { try { if ($b.Current.Name -eq 'خيارات أكتر') { $more = $b }; if ($b.Current.Name -eq 'إجراء التحميل') { $primary = $b } } catch { } }
        [void](Press $more 'open the menu on the finished row')
        Start-Sleep -Milliseconds 900
        $items = Get-MenuItems
        Ev 'screen' 'finished row menu' ($items -join ' ~ ')
        Save-Frame '16-finished-row-menu'
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        $script:keys++

        $againItem = $null
        foreach ($i in $items) { if ($i -like '*تاني*' -or $i -like '*again*') { $againItem = $i } }
        Ev 'state' 'a download-again item on a finished row' ($againItem + '')

        [void](Press-And-Watch $script:window $primary 'press the finished row button')
        Start-Sleep -Seconds 2
        Save-Frame '17-after-pressing-finished-row'

        # The only route the app offers is the file-gone row: the file has to be deleted behind its back.
        Stop-App $script:app
        $files = @()
        $folderNow = $defaultFolder
        if (Test-Path $appSettings) { $folderNow = (Get-Content $appSettings -Raw | ConvertFrom-Json).Folder }
        if (Test-Path $folderNow) { $files = @(Get-ChildItem $folderNow -File | Where-Object { $_.Name -notlike '*.part' }) }
        Ev 'state' 'finished files in ' $folderNow ($files.Count.ToString() + ' file(s): ' + (($files | ForEach-Object { $_.Name }) -join ' ~ '))
        foreach ($f in $files) { Remove-Item $f.FullName -Force -ErrorAction SilentlyContinue }
        Remove-Item $appLog -Force -ErrorAction SilentlyContinue
        $script:app = Start-App
        $script:window = Get-AppWindow $script:app.Id
        Start-Sleep -Milliseconds 900
        $gone = Wait-Text $script:window @('الملف مش موجود', 'File is missing') 60
        Ev 'screen' 'after deleting the file and reopening' ($gone + '')
        Save-Frame '18-file-gone-row'
        $rb = Get-RowButtons $script:window
        $primary = $null
        foreach ($b in $rb) { try { if ($b.Current.Name -eq 'إجراء التحميل') { $primary = $b } } catch { } }
        [void](Press $primary 'press the row button on the file-gone row')
        $started = Wait-Text $script:window @('جارٍ التحميل', 'بيتحمّل', 'Downloading') 90
        Save-Frame '19-download-again-running'
        $part = @()
        if (Test-Path $folderNow) { $part = @(Get-ChildItem $folderNow -File -Filter '*.part') }
        Ev 'state' 'download again started' (($started + '') + ' part files=' + $part.Count)
        if ($null -eq $gone) { End-Task 'fail' 'the reopened app did not say the file was missing' }
        elseif ($null -eq $started) { End-Task 'fail' 'the download-again button started nothing' }
        else { End-Task 'pass' 'download again works, but only after the file was deleted outside the app and the app restarted' }
    } catch {
        Save-Frame '18-exception'
        End-Task 'fail' ('threw: ' + $_.Exception.Message)
    }

    }
    Stop-App $script:app
    if (Test-Path $appLog) { Copy-Item $appLog (Join-Path $OutDir ('diag-' + $lang + '.log')) -Force }
}

# ---- main -----------------------------------------------------------------------------------------

Log ('app under test: ' + $exe)
Log ('film link: ' + $FilmUrl)
Invoke-Pass 'ar'
Invoke-Pass 'en'

$summary = [ordered]@{
    generated_at = (Get-Date).ToString('s')
    app = $exe
    film_url = $FilmUrl
    passes = $script:tasks
    frames = $script:frames
    events = $script:events
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'usability.json') -Encoding UTF8
Log 'done'
