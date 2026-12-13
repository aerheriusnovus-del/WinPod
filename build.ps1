param(
    [switch]$Portable,
    [switch]$SkipNative,
    [switch]$SkipEngine,
    [switch]$DesktopShortcut,
    [string]$DotNet,
    [string]$Output = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'

if (!$DotNet) {
    $local = Join-Path $env:LOCALAPPDATA 'WinPod.BuildTools/dotnet/dotnet.exe'
    $DotNet = if (Test-Path $local) { $local } else { 'dotnet' }
}

$cache = Join-Path $env:LOCALAPPDATA 'WinPod.BuildTools/nuget'
if (!$env:NUGET_PACKAGES -and (Test-Path $cache)) {
    $env:NUGET_PACKAGES = (Resolve-Path $cache).Path
}

if (!$SkipNative) {
    $localVcVars = Join-Path $PSScriptRoot '..\build-tools\VS2022\VC\Auxiliary\Build\vcvars64.bat'
    if (!$env:WINPOD_VCVARS -and (Test-Path -LiteralPath $localVcVars)) {
        $env:WINPOD_VCVARS = (Resolve-Path $localVcVars).Path
    }
    & (Join-Path $PSScriptRoot 'Native/build.cmd')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

if (!$SkipEngine) {
    $localCargo = Join-Path $env:LOCALAPPDATA 'WinPod.BuildTools/cargo'
    $localRustup = Join-Path $env:LOCALAPPDATA 'WinPod.BuildTools/rustup'
    if ((Test-Path $localCargo) -and !$env:CARGO_HOME) { $env:CARGO_HOME = (Resolve-Path $localCargo).Path }
    if ((Test-Path $localRustup) -and !$env:RUSTUP_HOME) { $env:RUSTUP_HOME = (Resolve-Path $localRustup).Path }
    $cargoExe = if ($env:CARGO_HOME -and (Test-Path (Join-Path $env:CARGO_HOME 'bin/cargo.exe'))) {
        Join-Path $env:CARGO_HOME 'bin/cargo.exe'
    } else {
        'cargo'
    }
    Push-Location (Join-Path $PSScriptRoot 'Engine')
    try {
        & $cargoExe build --release --locked
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        $metadata = & $cargoExe metadata --format-version 1 --no-deps | ConvertFrom-Json
        Copy-Item (Join-Path $metadata.target_directory 'release/winpod-engine.exe') ./winpod-engine.exe -Force
    } finally {
        Pop-Location
    }
}

$selfContained = if ($Portable) { 'true' } else { 'false' }

if (Test-Path -LiteralPath $Output) {
    Remove-Item -LiteralPath $Output -Recurse -Force
}

foreach ($project in 'Host/WinPod.csproj', 'UI/WinPod.Window.csproj') {
    $target = if ($project.StartsWith('UI')) { Join-Path $Output 'UI' } else { $Output }
    & $DotNet publish (Join-Path $PSScriptRoot $project) -c Release -o $target -p:Platform=x64 -p:SelfContained=$selfContained -p:WindowsAppSDKSelfContained=$selfContained
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

$extensionSource = Join-Path $PSScriptRoot 'BrowserExtension'
if (Test-Path -LiteralPath $extensionSource) {
    Copy-Item -LiteralPath $extensionSource -Destination (Join-Path $Output 'BrowserExtension') -Recurse -Force
}

$release = Join-Path $PSScriptRoot 'dist'
if ($DesktopShortcut -and (Get-Item -LiteralPath $Output).FullName.TrimEnd('\') -eq $release) {
    & (Join-Path $PSScriptRoot 'Sync-DesktopShortcut.ps1')
}
