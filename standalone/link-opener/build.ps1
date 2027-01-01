# Builds the distributable: dist/downseed-link-opener-<version>.zip
#
# The zip is the whole product. A person unzips it, and the folder that falls out (the one holding manifest.json at
# its root) is the folder they point the browser at. So the zip holds the runtime files and nothing else: no design
# notes, no .gitignore, and no _metadata/ (the browser writes that itself the first time it loads the folder).
#
# The version comes from extension/manifest.json and from nowhere else. Bumping the extension means editing that one
# number; the zip's name, the folder inside it and the version the popup shows all follow.

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'extension'
$manifestPath = Join-Path $src 'manifest.json'
if (-not (Test-Path $manifestPath)) { throw "no manifest at $manifestPath" }

$manifest = Get-Content -Path $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$version = $manifest.version
if (-not $version) { throw 'extension/manifest.json has no version' }
if ($manifest.manifest_version -ne 3) { throw "manifest_version is $($manifest.manifest_version); this extension is MV3" }

# --- what has to be in the folder ---------------------------------------------------------------------------------
# Everything the manifest names, plus the pages and scripts those files load. A file named by the manifest and missing
# from the folder is a browser-level load failure with a generic message, so it is checked here by name instead.
$named = New-Object System.Collections.Generic.List[string]
$named.Add('manifest.json')
$named.Add('rules.json')
$named.Add($manifest.background.service_worker)
foreach ($cs in $manifest.content_scripts) {
    foreach ($j in $cs.js) { $named.Add($j) }
    foreach ($c in $cs.css) { $named.Add($c) }
}
$named.Add($manifest.action.default_popup)
foreach ($prop in $manifest.icons.PSObject.Properties) { $named.Add($prop.Value) }
foreach ($war in $manifest.web_accessible_resources) { foreach ($r in $war.resources) { $named.Add($r) } }
# Loaded by the files above, not named by the manifest.
foreach ($extra in @('handoff.html', 'handoff.js', 'help.html', 'page.css', 'popup.js')) { $named.Add($extra) }

$missing = @()
foreach ($n in ($named | Where-Object { $_ } | Sort-Object -Unique)) {
    if (-not (Test-Path (Join-Path $src $n))) { $missing += $n }
}
if ($missing.Count -gt 0) { throw ("the manifest and its pages name files that are not in extension/: " + ($missing -join ', ')) }

# --- no file may call a name it never defines ------------------------------------------------------------------------
# A missing definition is invisible until the browser runs it, and then the only symptom is that nothing appears: the mark
# never shows, the panel never opens, and every proof after that measures nothing. It cost four builds once. The check is
# a small node script in this folder; if node is missing the build stops instead of skipping the check.
$checker = Join-Path $root 'check-symbols.mjs'
if (Test-Path $checker) {
    $node = Get-Command node -ErrorAction SilentlyContinue
    if (-not $node) { throw 'node is not on PATH, so the symbol check cannot run and the zip is not built' }
    & $node.Source $checker (Join-Path $src 'content.js') (Join-Path $src 'background.js')
    if ($LASTEXITCODE -ne 0) { throw 'the symbol check failed: a called name is not defined in its file. The zip is not built.' }
    Write-Host 'symbol check: ok'
}

# --- the runtime files ----------------------------------------------------------------------------------------------
$files = Get-ChildItem -Path $src -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($src.Length + 1).Replace('\', '/')
    ($rel -notmatch '(^|/)_metadata/') -and
    ($_.Extension -ne '.md') -and
    ($_.Name -ne '.gitignore') -and
    ($_.Name -ne 'Thumbs.db') -and
    ($_.Name -ne '.DS_Store')
}
if ($files.Count -eq 0) { throw "no files to package under $src" }

$stage = Join-Path ([IO.Path]::GetTempPath()) ('link-opener-stage-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $stage | Out-Null
try {
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($src.Length + 1)
        $to = Join-Path $stage $rel
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
        Copy-Item -Path $f.FullName -Destination $to -Force
    }

    $dist = Join-Path $root 'dist'
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    $zip = Join-Path $dist ("downseed-link-opener-$version.zip")
    if (Test-Path $zip) { Remove-Item -Path $zip -Force }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

    # The install page travels next to the zip, so whoever hands the zip over hands the steps over with it.
    Copy-Item -Path (Join-Path $root 'install.html') -Destination (Join-Path $dist 'install.html') -Force
}
finally {
    Remove-Item -Path $stage -Recurse -Force -ErrorAction SilentlyContinue
}

# --- read the zip back ----------------------------------------------------------------------------------------------
# A build that only says it wrote a file is not a build. The zip is opened again and its entries are listed.
$entries = [IO.Compression.ZipFile]::OpenRead($zip).Entries | Where-Object { -not $_.FullName.EndsWith('/') } | Sort-Object FullName
$names = $entries | ForEach-Object { $_.FullName }
if ($names -notcontains 'manifest.json') { throw "manifest.json is not at the root of $zip - a person would point the browser at a folder with no manifest" }
$sha = (Get-FileHash -Algorithm SHA256 -Path $zip).Hash.ToLower()
$size = (Get-Item $zip).Length

Write-Host "BUILD version=$version zip=$zip"
Write-Host ("BUILD entries={0} bytes={1} sha256={2}" -f $entries.Count, $size, $sha)
Write-Host ("BUILD files={0}" -f ($names -join ', '))
Write-Host ("BUILD install-page={0}" -f (Join-Path $dist 'install.html'))
