$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$buildScript = Join-Path $repoRoot 'build.ps1'

function Assert($condition, [string]$message) {
    if (-not $condition) {
        throw "ASSERTION FAILED: $message"
    }
}

function Expect-Refused([string[]]$extraArgs, [string]$label) {
    $threw = $false
    try {
        & $buildScript -SkipNative -SkipEngine @extraArgs | Out-Null
    } catch {
        $threw = $true
    }
    Assert $threw "Expected build.ps1 to refuse: $label"
}

$tempBase = Join-Path ([IO.Path]::GetTempPath()) ('airtoss-build-guard-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempBase -Force | Out-Null
try {
    # 1. Repository root must always be refused.
    Expect-Refused @('-Output', $repoRoot) 'repository root'
    Assert (Test-Path -LiteralPath (Join-Path $repoRoot 'build.ps1')) 'Repo root was modified'

    # 2. Non-empty arbitrary directory with user file must be refused without -ForceCleanOutput.
    $userDir = Join-Path $tempBase 'user-data'
    New-Item -ItemType Directory -Path $userDir -Force | Out-Null
    $keepFile = Join-Path $userDir 'keep.txt'
    'important' | Set-Content -LiteralPath $keepFile -Encoding utf8
    Expect-Refused @('-Output', $userDir) 'non-empty arbitrary dir'
    Assert (Test-Path -LiteralPath $keepFile) 'keep.txt was deleted'

    # 3. Installed-looking directory with unins000.exe must always be refused.
    $installedDir = Join-Path $tempBase 'installed-app'
    New-Item -ItemType Directory -Path $installedDir -Force | Out-Null
    'exe' | Set-Content -LiteralPath (Join-Path $installedDir 'AirToss.exe') -Encoding ascii
    'unins' | Set-Content -LiteralPath (Join-Path $installedDir 'unins000.exe') -Encoding ascii
    Expect-Refused @('-Output', $installedDir, '-ForceCleanOutput') 'installed dir with unins000.exe'
    Assert (Test-Path -LiteralPath (Join-Path $installedDir 'unins000.exe')) 'unins000.exe was deleted'

    # 4. Source directory containing .git must always be refused even with -ForceCleanOutput.
    $gitDir = Join-Path $tempBase 'fake-repo'
    New-Item -ItemType Directory -Path (Join-Path $gitDir '.git') -Force | Out-Null
    Expect-Refused @('-Output', $gitDir, '-ForceCleanOutput') 'directory containing .git'
    Assert (Test-Path -LiteralPath (Join-Path $gitDir '.git')) '.git was deleted'

    # 5. Protected system/user root must always be refused.
    Expect-Refused @('-Output', $env:USERPROFILE, '-ForceCleanOutput') 'USERPROFILE'

    # 6. Verify Assert-SafeOutputDirectory allows empty dir and previous AirToss/WinPod output (without uninstaller)
    $prevOut = Join-Path $tempBase 'prev-output'
    New-Item -ItemType Directory -Path $prevOut -Force | Out-Null
    'exe' | Set-Content -LiteralPath (Join-Path $prevOut 'AirToss.exe') -Encoding ascii
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($buildScript, [ref]$tokens, [ref]$errors)
    Assert ($errors.Count -eq 0) "build.ps1 parse errors: $($errors -join '; ')"
    $funcAst = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Assert-SafeOutputDirectory' }, $false)
    Assert ($null -ne $funcAst) 'Assert-SafeOutputDirectory function not found'
    . ([scriptblock]::Create($funcAst.Extent.Text))

    Assert-SafeOutputDirectory -TargetPath $prevOut -RepoRoot $repoRoot
    Assert-SafeOutputDirectory -TargetPath (Join-Path $tempBase 'brand-new-empty') -RepoRoot $repoRoot
    Assert-SafeOutputDirectory -TargetPath $userDir -RepoRoot $repoRoot -ForceClean

    Write-Output 'BuildScriptTests passed (6/6 assertions groups)'
} finally {
    if (Test-Path -LiteralPath $tempBase) {
        Remove-Item -LiteralPath $tempBase -Recurse -Force -ErrorAction SilentlyContinue
    }
}
