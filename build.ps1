param(
    [switch]$Portable,
    [switch]$SkipNative,
    [switch]$SkipEngine,
    [switch]$ForceCleanOutput,
    [string]$DotNet,
    [string]$Output = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'

function Assert-SafeOutputDirectory {
    param(
        [Parameter(Mandatory)][string]$TargetPath,
        [Parameter(Mandatory)][string]$RepoRoot,
        [switch]$ForceClean
    )

    $normalize = {
        param([string]$p)
        $full = [IO.Path]::GetFullPath($p)
        $root = [IO.Path]::GetPathRoot($full)
        if ($full.TrimEnd('\') -eq $root.TrimEnd('\')) { return $root }
        return $full.TrimEnd('\')
    }

    $fullOut = & $normalize $TargetPath
    $fullRepo = & $normalize $RepoRoot
    $driveRoot = [IO.Path]::GetPathRoot($fullOut)

    if ($fullOut -eq $driveRoot) {
        throw "Refusing to clean unsafe -Output path (drive root): $fullOut"
    }

    if ($fullOut.Equals($fullRepo, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean unsafe -Output path (repository root): $fullOut"
    }

    $repoPrefix = $fullRepo + '\'
    $outPrefix = $fullOut + '\'
    if ($repoPrefix.StartsWith($outPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean unsafe -Output path (ancestor of repository): $fullOut"
    }

    $protectedRoots = @(
        $env:SystemRoot,
        $env:ProgramFiles,
        ${env:ProgramFiles(x86)},
        $env:USERPROFILE,
        $env:LOCALAPPDATA,
        $env:APPDATA,
        [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('MyDocuments'),
        [Environment]::GetFolderPath('Programs')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { & $normalize $_ }

    foreach ($protected in $protectedRoots) {
        if ($fullOut.Equals($protected, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean protected system/user directory as -Output: $fullOut"
        }
    }

    if (-not (Test-Path -LiteralPath $fullOut)) {
        return
    }

    $entries = @(Get-ChildItem -LiteralPath $fullOut -Force -ErrorAction SilentlyContinue)
    if ($entries.Count -eq 0) {
        return
    }

    # Never clean a directory that looks like a source tree, even with -ForceCleanOutput.
    $hasGit = Test-Path -LiteralPath (Join-Path $fullOut '.git')
    $hasProject = @(Get-ChildItem -LiteralPath $fullOut -Force -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -in '.sln', '.csproj' }).Count -gt 0
    if ($hasGit -or $hasProject) {
        throw "Refusing to clean directory that contains source project files (.git/.sln/.csproj): $fullOut"
    }

    # Never clean an installed AirToss/WinPod directory containing uninstaller artifacts.
    $hasUninstaller = (Test-Path -LiteralPath (Join-Path $fullOut 'unins000.exe')) -or
                      (Test-Path -LiteralPath (Join-Path $fullOut 'unins000.dat'))
    if ($hasUninstaller) {
        throw "Refusing to clean directory containing uninstaller files (unins000.exe/dat): $fullOut"
    }

    $allowedDedicated = @(
        (& $normalize (Join-Path $fullRepo 'dist')),
        (& $normalize (Join-Path $fullRepo 'Installer\staging')),
        (& $normalize (Join-Path $fullRepo 'dist-installer'))
    )
    $isDedicated = $allowedDedicated | Where-Object { $fullOut.Equals($_, [StringComparison]::OrdinalIgnoreCase) }
    $isPreviousOutput = (Test-Path -LiteralPath (Join-Path $fullOut 'AirToss.exe')) -or
                        (Test-Path -LiteralPath (Join-Path $fullOut 'WinPod.exe'))

    if (-not $isDedicated -and -not $isPreviousOutput -and -not $ForceClean) {
        throw "Refusing to recursively delete non-empty directory '$fullOut'. Pass an empty/dedicated build folder (dist, Installer\staging, dist-installer) or specify -ForceCleanOutput."
    }
}

Assert-SafeOutputDirectory -TargetPath $Output -RepoRoot $PSScriptRoot -ForceClean:$ForceCleanOutput

if (!$DotNet) {
    $local = @('AirToss.BuildTools/dotnet/dotnet.exe', 'WinPod.BuildTools/dotnet/dotnet.exe') |
        ForEach-Object { Join-Path $env:LOCALAPPDATA $_ } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    $DotNet = if ($local) { $local } else { 'dotnet' }
}

$cache = @('AirToss.BuildTools/nuget', 'WinPod.BuildTools/nuget') |
    ForEach-Object { Join-Path $env:LOCALAPPDATA $_ } |
    Where-Object { Test-Path $_ } |
    Select-Object -First 1
if (!$env:NUGET_PACKAGES -and $cache) {
    $env:NUGET_PACKAGES = (Resolve-Path $cache).Path
}

if (!$SkipNative) {
    $localVcVars = Join-Path $PSScriptRoot '..\build-tools\VS2022\VC\Auxiliary\Build\vcvars64.bat'
    if (!$env:AIRTOSS_VCVARS -and !$env:WINPOD_VCVARS -and (Test-Path -LiteralPath $localVcVars)) {
        $env:AIRTOSS_VCVARS = (Resolve-Path $localVcVars).Path
    }
    & (Join-Path $PSScriptRoot 'Native/build.cmd')
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

if (!$SkipEngine) {
    $localCargo = @('AirToss.BuildTools/cargo', 'WinPod.BuildTools/cargo') |
        ForEach-Object { Join-Path $env:LOCALAPPDATA $_ } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    $localRustup = @('AirToss.BuildTools/rustup', 'WinPod.BuildTools/rustup') |
        ForEach-Object { Join-Path $env:LOCALAPPDATA $_ } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    if ($localCargo -and !$env:CARGO_HOME) { $env:CARGO_HOME = (Resolve-Path $localCargo).Path }
    if ($localRustup -and !$env:RUSTUP_HOME) { $env:RUSTUP_HOME = (Resolve-Path $localRustup).Path }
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
        Copy-Item (Join-Path $metadata.target_directory 'release/airtoss-engine.exe') ./airtoss-engine.exe -Force
    } finally {
        Pop-Location
    }
}

$selfContained = if ($Portable) { 'true' } else { 'false' }

if (Test-Path -LiteralPath $Output) {
    Remove-Item -LiteralPath $Output -Recurse -Force
}

foreach ($project in 'Host/AirToss.csproj', 'UI/AirToss.Window.csproj') {
    $target = if ($project.StartsWith('UI')) { Join-Path $Output 'UI' } else { $Output }
    & $DotNet publish (Join-Path $PSScriptRoot $project) -c Release -o $target -p:Platform=x64 -p:SelfContained=$selfContained -p:WindowsAppSDKSelfContained=$selfContained
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}

$extensionSource = Join-Path $PSScriptRoot 'BrowserExtension'
if (Test-Path -LiteralPath $extensionSource) {
    Copy-Item -LiteralPath $extensionSource -Destination (Join-Path $Output 'BrowserExtension') -Recurse -Force
}

$release = Join-Path $PSScriptRoot 'dist'
if ((Get-Item -LiteralPath $Output).FullName.TrimEnd('\') -eq $release) {
    & (Join-Path $PSScriptRoot 'Sync-DesktopShortcut.ps1')
}
