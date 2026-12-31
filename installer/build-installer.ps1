# Builds DownseedSetup-<version>.exe from the published app folder.
#
# Called by .github/workflows/windows.yml from both Windows jobs that publish the app, so the installer is built
# one way. Needs `publish\` in the working directory (the self-contained publish output) and Inno Setup, which
# comes from the runner image's Chocolatey feed.
$ErrorActionPreference = 'Stop'

choco install innosetup --no-progress -y | Out-Host
$iscc = @('C:\Program Files (x86)\Inno Setup 6\ISCC.exe', 'C:\Program Files\Inno Setup 6\ISCC.exe') |
  Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'no ISCC.exe on the runner after installing Inno Setup' }

$proj = [xml](Get-Content src/Downseed.App/Downseed.App.csproj)
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'the app csproj has no Version' }
Write-Host "app version $version"

& $iscc "/DAppVersion=$version" "/DSourceDir=$((Resolve-Path publish).Path)" installer\downseed.iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

$setup = Get-Item "dist-installer\DownseedSetup-$version.exe"
$sha = (Get-FileHash -Algorithm SHA256 -Path $setup.FullName).Hash.ToLower()
Write-Host ("installer: {0}, {1:N1} MB, sha256 {2}" -f $setup.Name, ($setup.Length / 1MB), $sha)

# How many files the extension folder we are shipping actually holds, counted here from the source rather than asserted
# from memory in the verify step: when the standalone Link Opener replaces extension/, this number changes with it, and
# verify-install compares the installed folder against it instead of against a count somebody typed once (main,
# 2026-12-31: "do not lower the check to whatever the folder happens to contain").
$extCount = @(Get-ChildItem 'extension' -Recurse -File).Count
Write-Host ("extension: {0} files in the source folder" -f $extCount)

# Read by installer\verify-install.ps1, which runs in the next step of the same job.
"APPVERSION=$version" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
"EXPFILES=$extCount" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
"SETUP=$($setup.FullName)" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
"SETUPSHA256=$sha" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
