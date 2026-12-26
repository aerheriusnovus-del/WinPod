param(
    [string]$RepoRoot = $PSScriptRoot,
    [string]$OriginPath = 'A:\AirToss.git',
    [string]$BundlePath = 'H:\我的云端硬盘\AirToss-backup\AirToss.bundle'
)

$ErrorActionPreference = 'Stop'

$git = 'C:\Program Files\Git\cmd\git.exe'
if (!(Test-Path -LiteralPath $git)) {
    $cmd = Get-Command git -ErrorAction SilentlyContinue
    if (!$cmd) {
        throw 'Git is not installed.'
    }
    $git = $cmd.Source
}

Push-Location -LiteralPath $RepoRoot
try {
    if (Test-Path -LiteralPath $OriginPath) {
        & $git push origin --all
        if ($LASTEXITCODE -ne 0) { throw "git push --all failed ($LASTEXITCODE)" }
        & $git push origin --tags
        if ($LASTEXITCODE -ne 0) { throw "git push --tags failed ($LASTEXITCODE)" }
    } else {
        Write-Warning "Bare remote not found at $OriginPath; skipping remote push."
    }

    $bundleDir = Split-Path -Parent $BundlePath
    if (Test-Path -LiteralPath 'H:\') {
        if (!(Test-Path -LiteralPath $bundleDir)) {
            New-Item -ItemType Directory -Path $bundleDir -Force | Out-Null
        }
        $tmp = "$BundlePath.tmp"
        if (Test-Path -LiteralPath $tmp) {
            Remove-Item -LiteralPath $tmp -Force
        }
        & $git bundle create $tmp --all
        if ($LASTEXITCODE -ne 0) { throw "git bundle create failed ($LASTEXITCODE)" }
        & $git bundle verify $tmp | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git bundle verify failed ($LASTEXITCODE)" }
        Move-Item -LiteralPath $tmp -Destination $BundlePath -Force
        Write-Output "Synced Git backup -> Origin: $OriginPath | Bundle: $BundlePath"
    } else {
        Write-Warning "Google Drive H:\ not mounted; skipped bundle export."
    }
} finally {
    Pop-Location
}
