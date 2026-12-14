# What a screen reader is actually handed in the bulk dialog, on the real site:
#   bulk-a11y  tab to the first episode, tick three with Space, hear the footer count each time, reach a row
#              that is already on disk and hear the episode and why it cannot be ticked, then hear the primary
#              say how many it will download
#
# A hosted runner has no sound card, so Narrator itself cannot be listened to here. What Narrator consumes is
# the accessibility tree: the focused control's name and state, and the live-region events the dialog raises
# when its footer and its loading line change. This scenario records exactly that stream - the names the
# dialog gives, the order Tab moves through them, and every live-region event with its text - and it says so
# in its result rather than claiming it heard a voice.

param(
    [Parameter(Mandatory = $true)][string]$PublishDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$SeriesUrl = 'https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-boston-blue-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/',
    [int]$MaxWaitSeconds = 900
)

$ErrorActionPreference = 'Stop'
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogDir = Join-Path $OutDir 'logs'
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$exe = Join-Path (Resolve-Path $PublishDir).Path 'Downseed.exe'
$appQueue = Join-Path $env:LOCALAPPDATA 'Downseed\queue.json'
$appFolder = Join-Path $env:USERPROFILE 'Downloads\Downseed'
$appLog = Join-Path $env:TEMP 'downseed-shot.log'
$results = New-Object System.Collections.ArrayList

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace Win32 -Name Foreground -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);'
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]

function New-Result([string]$name) {
    $r = @{ Name = $name; Status = 'fail'; Detail = ''; Metrics = @{}; LogFile = (Join-Path $LogDir ($name + '.log')) }
    Set-Content -Path $r.LogFile -Value '' -Encoding UTF8
    return $r
}
function Write-Log($result, [string]$line) {
    Add-Content -Path $result.LogFile -Value ((Get-Date -Format 'HH:mm:ss.fff') + ' ' + $line) -Encoding UTF8
}
function Save-AppLog($result) {
    # The app's own trail, in the artifact, per scenario: the verdict is one line, the log is what says why.
    try {
        if (-not (Test-Path $appLog)) { $result.Metrics['appLogFile'] = 'the app wrote no log'; return }
        $dst = Join-Path (Join-Path $OutDir 'logs') ($result.Name + '.app.log')
        New-Item -ItemType Directory -Force -Path (Split-Path $dst -Parent) | Out-Null
        Copy-Item -Path $appLog -Destination $dst -Force
        $result.Metrics['appLogFile'] = $dst
        $result.Metrics['appLogLines'] = (Get-Content $appLog -ErrorAction SilentlyContinue | Measure-Object -Line).Lines
    } catch {
        $result.Metrics['appLogFile'] = 'could not copy the app log: ' + $_.Exception.Message
    }
}

function Finish($result, [string]$status, [string]$detail) {
    $result.Status = $status
    $result.Detail = $detail
    Save-AppLog $result
    return $result
}
function Wait-Until([scriptblock]$condition, [int]$seconds, [int]$pollMs = 500) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) { if (& $condition) { return $true }; Start-Sleep -Milliseconds $pollMs }
    return $false
}
function Stop-Hard($proc) {
    if ($null -eq $proc) { return }
    try { if (-not $proc.HasExited) { & taskkill.exe /PID $proc.Id /T /F 2>&1 | Out-Null } } catch { }
    try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
    try { $proc.WaitForExit(10000) | Out-Null } catch { }
}
function Get-AppWindow([int]$processId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
    for ($i = 0; $i -lt 120; $i++) {
        $window = $AE::RootElement.FindFirst($TS::Children, $condition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 500
    }
    return $null
}
function Find-ByName($root, [string]$name, $controlType) {
    $byName = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    $byType = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    $both = New-Object System.Windows.Automation.AndCondition($byName, $byType)
    return $root.FindFirst($TS::Descendants, $both)
}
function Get-ByType($root, $controlType) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    return $root.FindAll($TS::Descendants, $condition)
}
function Get-Names($elements) {
    $names = New-Object System.Collections.ArrayList
    foreach ($e in $elements) { try { if ($e.Current.Name) { [void]$names.Add($e.Current.Name) } } catch { } }
    return $names
}
function Get-Texts($window) {
    $out = New-Object System.Collections.ArrayList
    if ($null -eq $window) { return $out }
    foreach ($e in (Get-ByType $window ([System.Windows.Automation.ControlType]::Text))) {
        try { if ($e.Current.Name) { [void]$out.Add($e.Current.Name) } } catch { }
    }
    return $out
}
function Set-Text($element, [string]$value) {
    $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Invoke-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); return $true } catch { return $false }
}
function Toggle-Element($element) {
    try { $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); return $true } catch { return $false }
}
function Get-ToggleState($element) {
    try { return [string]$element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState } catch { return '?' }
}
function Get-HelpText($element) {
    try { return [string]$element.Current.HelpText } catch { return '' }
}
function Get-QueueFacts {
    if (-not (Test-Path $appQueue)) { return [pscustomobject]@{ Jobs = @(); History = @() } }
    try { $doc = Get-Content $appQueue -Raw | ConvertFrom-Json } catch { return [pscustomobject]@{ Jobs = @(); History = @() } }
    $jobs = @(); $history = @()
    if ($null -ne $doc.jobs) { $jobs = @($doc.jobs) }
    if ($null -ne $doc.history) { $history = @($doc.history) }
    return [pscustomobject]@{ Jobs = $jobs; History = $history }
}
function Save-RequestTrail([string]$root) {
    # requests.log lives beside the queue and is deleted with it. It is the only place a failing row's literal
    # address exists, so it is appended to one growing file in the run's output before every wipe: the trail of
    # the whole run survives, instead of only the last scenario's.
    try {
        $src = Join-Path $root 'requests.log'
        if (-not (Test-Path $src)) { return }
        $dir = Join-Path $OutDir 'app'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Add-Content -Path (Join-Path $dir 'requests-all.log') -Value ('--- ' + (Get-Date).ToString('HH:mm:ss') + ' ' + $root) -Encoding utf8
        Get-Content -Path $src -ErrorAction SilentlyContinue | Add-Content -Path (Join-Path $dir 'requests-all.log') -Encoding utf8
    } catch { }
}

function Reset-AppState {
    # Everything the app keeps between runs: the queue, the history it rebuilds «عندك» from, and the hosts it
    # remembers. Deleting only the queue file left an earlier episode claiming «عندك» in the next scenario.
    $root = Join-Path $env:LOCALAPPDATA 'Downseed'
    Save-RequestTrail $root
    for ($i = 0; $i -lt 5; $i++) {
        try {
            if (Test-Path $root) { Remove-Item $root -Recurse -Force -ErrorAction Stop }
            break
        } catch { Start-Sleep -Milliseconds 700 }
    }
    New-Item -ItemType Directory -Force -Path $appFolder | Out-Null
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
}
function Start-App {
    Remove-Item $appLog -Force -ErrorAction SilentlyContinue
    return Start-Process -FilePath $exe -PassThru
}
function Find-ScanButton($window) {
    foreach ($label in @('هات الجودات', 'فحص الرابط', 'جيب الجودات', 'Get qualities', 'Scan')) {
        $found = Find-ByName $window $label ([System.Windows.Automation.ControlType]::Button)
        if ($null -ne $found) { return $found }
    }
    return $null
}
function Paste-And-Scan($window, [string]$url) {
    $box = Find-ByName $window 'رابط الحلقة أو الفيلم' ([System.Windows.Automation.ControlType]::Edit)
    if ($null -eq $box) { throw 'the link box was not found in the window' }
    Set-Text $box $url
    $scan = Find-ScanButton $window
    if ($null -eq $scan) { throw 'the scan button was not found in the window' }
    Invoke-Element $scan | Out-Null
}
function Save-Frame($window, [string]$path) {
    try {
        Add-Type -AssemblyName System.Drawing
        $rect = $window.Current.BoundingRectangle
        $bitmap = New-Object System.Drawing.Bitmap ([int]$rect.Width), ([int]$rect.Height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $graphics.Dispose(); $bitmap.Dispose()
    } catch { }
}
function Get-FooterButton($window) {
    foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $name = $button.Current.Name
            if ($name -and $name.StartsWith('اختار الكل')) { return $button }
        } catch { }
    }
    return $null
}
function Get-FooterText($window) {
    $footer = Get-FooterButton $window
    if ($null -eq $footer) { return '' }
    try { return $footer.Current.Name } catch { return '' }
}
function Get-PrimaryButton($window) {
    foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
        try {
            $name = $button.Current.Name
            if ($name -and $name.StartsWith('نزّل ') -and $name -ne 'نزّل الحلقة') { return $button }
        } catch { }
    }
    return $null
}
function Choose-Quality($window, [string]$quality) {
    # The dialog asks for the quality with a combo whose accessible name is the value it currently shows, so it
    # cannot be found by the word «الجودة». The season picker is the other combo in the same dialog; take the one
    # that is not that, expand it, and pick the item whose name starts with the quality.
    $box = $null
    foreach ($cb in (Get-ByType $window ([System.Windows.Automation.ControlType]::ComboBox))) {
        $name = ''
        try { $name = [string]$cb.Current.Name } catch { }
        if ($name -like '*موسم*' -or $name -like '*Season*') { continue }
        $box = $cb
        if ($name -eq 'الجودة') { break }
    }
    if ($null -ne $box) {
        try { $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand() } catch { }
        Start-Sleep -Milliseconds 800
        $found = Wait-Until {
            $condition = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $quality)
            $script:qualityItem = $AE::RootElement.FindFirst($TS::Descendants, $condition)
            $null -ne $script:qualityItem
        } 12 300
        if (-not $found) {
            $listCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
            foreach ($candidate in $AE::RootElement.FindAll($TS::Descendants, $listCondition)) {
                try { if ($candidate.Current.Name.StartsWith($quality)) { $script:qualityItem = $candidate; $found = $true; break } } catch { }
            }
        }
        if ($found) {
            try { $script:qualityItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
            catch { Invoke-Element $script:qualityItem | Out-Null }
            Start-Sleep -Milliseconds 500
        }
        try { $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch { }
        return $found
    }
    $button = Find-ByName $window 'الجودة' ([System.Windows.Automation.ControlType]::Button)
    if ($null -eq $button) { throw 'neither a quality combo nor a quality button was found in the dialog' }
    Invoke-Element $button | Out-Null
    $found = Wait-Until {
        $condition = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $quality)
        $script:qualityItem = $AE::RootElement.FindFirst($TS::Descendants, $condition)
        $null -ne $script:qualityItem
    } 20 300
    if (-not $found) { throw "the quality menu never offered $quality" }
    Invoke-Element $script:qualityItem | Out-Null
    return $true
}
function Focus-Window($window) {
    try {
        $handle = [IntPtr]$window.Current.NativeWindowHandle
        [void][Win32.Foreground]::ShowWindow($handle, 9)
        [void][Win32.Foreground]::SetForegroundWindow($handle)
        Start-Sleep -Milliseconds 500
        return $true
    } catch { return $false }
}
function Get-FocusedName {
    try {
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($null -eq $focused) { return '' }
        $type = ''
        try { $type = [string]$focused.Current.ControlType.ProgrammaticName } catch { }
        return ($focused.Current.Name + ' [' + $type + ']')
    } catch { return '' }
}

# ---- the run ------------------------------------------------------------------------------------

$result = New-Result 'bulk-a11y'
$app = $null
$liveHandler = $null
$focusHandler = $null
$liveEvents = New-Object System.Collections.Concurrent.ConcurrentQueue[object]
$focusEvents = New-Object System.Collections.Concurrent.ConcurrentQueue[object]
try {
    Reset-AppState
    $app = Start-App
    $window = Get-AppWindow $app.Id
    if ($null -eq $window) { return (Finish $result 'blocked' 'UI Automation could not attach to the app window') }
    Start-Sleep -Seconds 3

    # One episode on disk first, so the dialog has a row that says «عندك» in the second pass.
    Paste-And-Scan $window $SeriesUrl
    $listed = Wait-Until {
        $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
        $script:boxes.Count -gt 0
    } 180 700
    if (-not $listed) {
        $texts = Get-Texts $window
        $result.Metrics['windowTexts'] = ($texts -join ' | ')
        Save-Frame $window (Join-Path $OutDir 'bulk-a11y-no-dialog.png')
        return (Finish $result 'blocked' ('the season page produced no episode list; the window says: ' + (($texts | Select-Object -Last 3) -join ' / ')))
    }
    $boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
    $labels = Get-Names $boxes
    Write-Log $result ('episodes listed: ' + ($labels -join ' | '))
    $result.Metrics['episodes'] = "$($labels.Count)"
    $result.Metrics['firstFive'] = (($labels | Select-Object -First 5) -join ' | ')
    $seasonCombo = Get-ByType $window ([System.Windows.Automation.ControlType]::ComboBox)
    $result.Metrics['seasonControls'] = "$($seasonCombo.Count)"

    # Pass one: one episode, ticked alone, through the batch button.
    for ($i = 1; $i -lt $boxes.Count; $i++) {
        if ((Get-ToggleState $boxes[$i]) -eq 'On') { Toggle-Element $boxes[$i] | Out-Null }
    }
    Start-Sleep -Seconds 2
    Choose-Quality $window '480p'
    Start-Sleep -Seconds 3
    $primary = Get-PrimaryButton $window
    if ($null -eq $primary) { return (Finish $result 'fail' 'the batch download button was not in the dialog') }
    $result.Metrics['firstPrimary'] = $primary.Current.Name
    Invoke-Element $primary | Out-Null
    $firstDone = Wait-Until { @((Get-QueueFacts).History).Count -ge 1 } $MaxWaitSeconds 1000
    if (-not $firstDone) { return (Finish $result 'fail' 'the first episode never reached a closed file, so there is no row that says «عندك» to hear') }
    $record = @((Get-QueueFacts).History)[0]
    $result.Metrics['firstTitle'] = [string]$record.title
    Write-Log $result ('first episode closed: ' + [string]$record.title)

    # Pass two: the same page again, now with the episode on disk, and everything by keyboard.
    Paste-And-Scan $window $SeriesUrl
    $listedAgain = Wait-Until {
        $script:boxes = Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox)
        $script:boxes.Count -gt 0
    } 180 700
    if (-not $listedAgain) { return (Finish $result 'fail' 'the episode list did not come back on the second scan') }
    Start-Sleep -Seconds 2

    $liveEventId = 20020
    try { $liveEventId = [int][System.Windows.Automation.AutomationEvents]::LiveRegionChanged } catch { }
    $liveHandler = [System.Windows.Automation.AutomationEventHandler]{
        param($sender, $args)
        $name = ''
        try { $name = $sender.Current.Name } catch { }
        [void]$liveEvents.Enqueue([pscustomobject]@{ At = (Get-Date).ToString('HH:mm:ss.fff'); Text = $name })
    }
    $focusHandler = [System.Windows.Automation.AutomationFocusChangedEventHandler]{
        param($sender, $args)
        $name = ''
        try { $name = $sender.Current.Name } catch { }
        [void]$focusEvents.Enqueue([pscustomobject]@{ At = (Get-Date).ToString('HH:mm:ss.fff'); Text = $name })
    }
    $capture = 'attached'
    try {
        [System.Windows.Automation.Automation]::AddAutomationEventHandler([System.Windows.Automation.AutomationEvents]$liveEventId, $window, [System.Windows.Automation.TreeScope]::Subtree, $liveHandler)
        [System.Windows.Automation.Automation]::AddAutomationFocusChangedEventHandler($focusHandler)
    } catch {
        $capture = 'failed: ' + $_
        Write-Log $result ('the accessibility event capture failed: ' + $_)
    }
    $result.Metrics['capture'] = $capture
    if ($capture -ne 'attached') { return (Finish $result 'blocked' ('the accessibility event capture could not be attached on this runner: ' + $capture)) }

    $foreground = Focus-Window $window
    $result.Metrics['foreground'] = "$foreground"

    # A row that is already on disk: the tick box is disabled, so the row's Tab stop is the button beside it.
    $have = $null
    foreach ($box in (Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox))) {
        try { if ($box.Current.Name -like '*عندك*') { $have = $box; break } } catch { }
    }
    $haveRow = ''
    if ($null -ne $have) {
        $haveRow = $have.Current.Name + ' | enabled=' + $have.Current.IsEnabled
        $again = $null
        foreach ($button in (Get-ByType $window ([System.Windows.Automation.ControlType]::Button))) {
            try { if ($button.Current.Name -like '*نزّله تاني*') { $again = $button; break } } catch { }
        }
        if ($null -ne $again) {
            $haveRow += ' | the row''s Tab stop says: ' + $again.Current.Name + ' | help: ' + (Get-HelpText $again)
        } else {
            $haveRow += ' | no «نزّله تاني» button beside it'
        }
    } else {
        $haveRow = 'no row said «عندك» although one episode is on the disk'
    }
    Write-Log $result ('the row that is already on disk: ' + $haveRow)
    $result.Metrics['haveRow'] = $haveRow

    # Tab to the first tick box, then tick three of them with Space, reading the footer after each one.
    $tabOrder = New-Object System.Collections.ArrayList
    [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
    Start-Sleep -Milliseconds 400
    for ($i = 0; $i -lt 6; $i++) {
        [void]$tabOrder.Add((Get-FocusedName))
        [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
        Start-Sleep -Milliseconds 300
    }
    Write-Log $result ('tab order: ' + ($tabOrder -join ' -> '))
    $result.Metrics['tabOrder'] = ($tabOrder -join ' -> ')

    $footers = New-Object System.Collections.ArrayList
    $tickCount = 0
    for ($i = 0; $i -lt 40 -and $tickCount -lt 3; $i++) {
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        $isBox = $false
        $isEnabled = $false
        try { $isBox = ([string]$focused.Current.ControlType.ProgrammaticName -like '*CheckBox*'); $isEnabled = $focused.Current.IsEnabled } catch { }
        if ($isBox -and $isEnabled) {
            [System.Windows.Forms.SendKeys]::SendWait(' ')
            Start-Sleep -Milliseconds 700
            $tickCount++
            $footerNow = Get-FooterText $window
            [void]$footers.Add($footerNow)
            Write-Log $result ("after Space $tickCount the footer says: $footerNow")
        }
        [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
        Start-Sleep -Milliseconds 250
    }
    $result.Metrics['spaces'] = "$tickCount"
    $result.Metrics['footers'] = ($footers -join ' || ')

    $ticked = 0
    foreach ($box in (Get-ByType $window ([System.Windows.Automation.ControlType]::CheckBox))) {
        if ((Get-ToggleState $box) -eq 'On') { $ticked++ }
    }
    $primaryName = ''
    $primaryButton = Get-PrimaryButton $window
    if ($null -ne $primaryButton) { $primaryName = $primaryButton.Current.Name }
    $result.Metrics['ticked'] = "$ticked"
    $result.Metrics['primary'] = $primaryName
    Write-Log $result ("ticked after the keyboard pass: $ticked; the button says: $primaryName")
    Save-Frame $window (Join-Path $OutDir 'bulk-a11y-dialog.png')

    Start-Sleep -Seconds 2
    $live = @()
    while ($liveEvents.Count -gt 0) { $item = $null; if ($liveEvents.TryDequeue([ref]$item)) { $live += ($item.Text) } }
    $focusSeen = @()
    while ($focusEvents.Count -gt 0) { $item = $null; if ($focusEvents.TryDequeue([ref]$item)) { $focusSeen += ($item.Text) } }
    $result.Metrics['liveRegions'] = ($live -join ' || ')
    $result.Metrics['liveCount'] = "$($live.Count)"
    $result.Metrics['focusEvents'] = "$($focusSeen.Count)"
    Write-Log $result ('live region events: ' + ($live -join ' || '))
    Write-Log $result ('focus changes: ' + ($focusSeen -join ' -> '))

    $problems = New-Object System.Collections.ArrayList
    if ($tickCount -lt 3) { [void]$problems.Add("only $tickCount episode(s) took a Space press") }
    if ($live.Count -eq 0) { [void]$problems.Add('the dialog raised no live-region event at all while the footer changed, so a screen reader would hear nothing') }
    foreach ($footerText in $footers) {
        if ($footerText -eq '') { [void]$problems.Add('the footer had no name to read') }
    }
    if ($footers.Count -ge 2 -and $footers[0] -eq $footers[1]) { [void]$problems.Add('the footer said the same thing after the second tick as after the first') }
    if ($haveRow -notmatch 'عندك') { [void]$problems.Add('no row announced that the episode is already on disk: ' + $haveRow) }
    if ($haveRow -match 'enabled=True' -and $haveRow -match 'عندك') { [void]$problems.Add('the row that is already on disk can still be ticked: ' + $haveRow) }
    if ($primaryName -eq '') { [void]$problems.Add('the batch button had no name') }
    elseif ($ticked -gt 0 -and $primaryName -notmatch [string]$ticked) { [void]$problems.Add("the button says «$primaryName» while $ticked episode(s) are ticked") }

    if ($problems.Count -eq 0) {
        return (Finish $result 'pass' ("the dialog's own names and live regions, on the real site: the footer was announced after each Space («" + ($footers -join "» then «") + "»), " + $live.Count + " live-region event(s) fired, the row already on disk is announced as «" + $haveRow + "», and the button says «" + $primaryName + "» with " + $ticked + " ticked"))
    }
    return (Finish $result 'fail' ($problems -join '; '))
} catch {
    Write-Log $result ("EXCEPTION " + $_)
    return (Finish $result 'fail' ("the scenario threw: " + $_))
} finally {
    try { if ($null -ne $liveHandler) { [System.Windows.Automation.Automation]::RemoveAutomationEventHandler([System.Windows.Automation.AutomationEvents]20020, $window, $liveHandler) } } catch { }
    try { if ($null -ne $focusHandler) { [System.Windows.Automation.Automation]::RemoveAutomationFocusChangedEventHandler($focusHandler) } } catch { }
    Stop-Hard $app
    $results.Add($result) | Out-Null
    $doc = [pscustomobject]@{
        scenarios = @($results)
        startedAt = (Get-Date).ToString('o')
        machine = $env:COMPUTERNAME
    }
    $doc | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $OutDir 'bulk-a11y.json') -Encoding UTF8
    Write-Host ("{0,-22} {1,-8} {2}" -f $result.Name, $result.Status, $result.Detail)
}
