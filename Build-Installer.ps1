param(
    [switch]$SkipNative,
    [switch]$SkipEngine,
    [string]$Version,
    [string]$OutputDir = (Join-Path $PSScriptRoot 'dist-installer'),
    [switch]$KeepStaging
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$props = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Directory.Build.props')
    $Version = $props.Project.PropertyGroup.Version.Trim()
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw 'Could not determine WinPod version from Directory.Build.props.'
}

$isccCandidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) not found. Install via: winget install --id JRSoftware.InnoSetup --exact'
}

$innoLang = Join-Path (Split-Path -Parent $iscc) 'Languages\ChineseSimplified.isl'
$repoLang = Join-Path $PSScriptRoot 'Installer\ChineseSimplified.isl'
$langFile = if (Test-Path -LiteralPath $innoLang) { $innoLang } else { $repoLang }
if (-not (Test-Path -LiteralPath $langFile)) {
    throw "ChineseSimplified language file not found at $langFile"
}

$stagingDir = Join-Path $PSScriptRoot 'Installer\staging'
$buildArgs = @{
    Portable = $true
    Output   = $stagingDir
}
if ($SkipNative) { $buildArgs.SkipNative = $true }
if ($SkipEngine) { $buildArgs.SkipEngine = $true }

Write-Output "Building portable WinPod $Version into staging directory..."
& (Join-Path $PSScriptRoot 'build.ps1') @buildArgs
if ($LASTEXITCODE) { exit $LASTEXITCODE }

if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}
$resolvedOut = (Resolve-Path -LiteralPath $OutputDir).Path

$issPath = Join-Path $PSScriptRoot 'Installer\WinPod.iss'
Write-Output "Compiling installer via $iscc ..."
& $iscc "/DAppVersion=$Version" "/DStagingDir=$stagingDir" "/DOutputDir=$resolvedOut" "/DLangFile=$langFile" $issPath
if ($LASTEXITCODE) { exit $LASTEXITCODE }

$setupExe = Join-Path $resolvedOut "WinPod-Setup-$Version-x64.exe"
if (-not (Test-Path -LiteralPath $setupExe)) {
    throw "Expected installer was not produced: $setupExe"
}

$hash = (Get-FileHash -LiteralPath $setupExe -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$setupExe.sha256" -Value "$hash  $(Split-Path -Leaf $setupExe)" -Encoding ascii

if (-not $KeepStaging -and (Test-Path -LiteralPath $stagingDir)) {
    Remove-Item -LiteralPath $stagingDir -Recurse -Force
}

$sizeMb = [Math]::Round((Get-Item -LiteralPath $setupExe).Length / 1MB, 1)
Write-Output "Installer created: $setupExe ($sizeMb MB, SHA256: $hash)"
