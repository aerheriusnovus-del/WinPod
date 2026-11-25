param([switch]$DesktopShortcut, [string]$DotNet, [string]$Output = (Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference = 'Stop'
if (!$DotNet) {
    $local = Join-Path $env:LOCALAPPDATA 'WinPod.BuildTools/dotnet/dotnet.exe'
    $DotNet = if (Test-Path $local) { $local } else { 'dotnet' }
}
$cache = Join-Path $env:LOCALAPPDATA 'WinPod.BuildTools/nuget'
if (!$env:NUGET_PACKAGES -and (Test-Path $cache)) { $env:NUGET_PACKAGES = (Resolve-Path $cache).Path }
& (Join-Path $PSScriptRoot 'Native/build.cmd')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Push-Location (Join-Path $PSScriptRoot 'Engine')
try {
    & cargo build --release --locked
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $metadata = & cargo metadata --format-version 1 --no-deps | ConvertFrom-Json
    Copy-Item (Join-Path $metadata.target_directory 'release/winpod-engine.exe') ./winpod-engine.exe
} finally { Pop-Location }
foreach ($project in 'Host/WinPod.csproj','UI/WinPod.Window.csproj') {
    $target = if ($project.StartsWith('UI')) { Join-Path $Output 'UI' } else { $Output }
    & $DotNet publish (Join-Path $PSScriptRoot $project) -c Release -o $target -p:Platform=x64
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

$release = Join-Path $PSScriptRoot 'dist'
if ($DesktopShortcut -and (Get-Item -LiteralPath $Output).FullName.TrimEnd('\') -eq $release) {
    & (Join-Path $PSScriptRoot 'Sync-DesktopShortcut.ps1')
}
