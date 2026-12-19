param(
    [string]$StagingDir,
    [string]$OutputDir = (Join-Path $PSScriptRoot '..\dist-installer'),
    [switch]$RequirePortableZip,
    [switch]$RunSandboxInstall
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Assert($condition, [string]$message) {
    if (-not $condition) {
        throw "ASSERTION FAILED: $message"
    }
}

Write-Output '=== 1. Version consistency check ==='
[xml]$props = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version.Trim()
Assert (-not [string]::IsNullOrWhiteSpace($version)) 'Directory.Build.props Version is empty'

$cargoToml = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Engine\Cargo.toml')
$cargoMatch = [regex]::Match($cargoToml, '(?m)^version\s*=\s*"([^"]+)"')
Assert $cargoMatch.Success 'Could not parse version in Engine/Cargo.toml'
Assert ($cargoMatch.Groups[1].Value -eq $version) "Engine/Cargo.toml version ($($cargoMatch.Groups[1].Value)) != Directory.Build.props ($version)"

$issText = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Installer\WinPod.iss')
$issMatch = [regex]::Match($issText, '#define\s+AppVersion\s+"([^"]+)"')
Assert $issMatch.Success 'Could not parse AppVersion in Installer/WinPod.iss'
Assert ($issMatch.Groups[1].Value -eq $version) "WinPod.iss AppVersion ($($issMatch.Groups[1].Value)) != Directory.Build.props ($version)"
Write-Output "Version aligned at $version"

Write-Output '=== 2. Installer script lifecycle invariants ==='
$initUninst = [regex]::Match($issText, '(?s)function InitializeUninstall\(\): Boolean;.*?end;')
Assert $initUninst.Success 'InitializeUninstall not found in WinPod.iss'
Assert ($initUninst.Value -notmatch 'StopRunningWinPod') 'InitializeUninstall must not stop WinPod before user confirms uninstall'

$curUninst = [regex]::Match($issText, '(?s)procedure CurUninstallStepChanged\(.*?\r?\nbegin\r?\n.*?\r?\nend;')
Assert $curUninst.Success 'CurUninstallStepChanged not found in WinPod.iss'
Assert ($curUninst.Value -match 'usUninstall' -and $curUninst.Value -match 'StopRunningWinPod') 'CurUninstallStepChanged must stop WinPod during usUninstall'
Assert ($curUninst.Value -match 'AddBackslash\(ExpandConstant\(''\{app\}''\)\)') 'CurUninstallStepChanged must match trailing backslash on Run key cleanup'

$initSetup = [regex]::Match($issText, '(?s)function InitializeSetup\(\): Boolean;.*?begin.*?end;\s*\r?\n\s*procedure CheckUpdateButtonClick')
Assert $initSetup.Success 'InitializeSetup not found in WinPod.iss'
Assert ($initSetup.Value -match 'PendingUninstallExe') 'InitializeSetup must defer uninstall via PendingUninstallExe'
Assert ($initSetup.Value -notmatch 'Exec\(UninstExe') 'InitializeSetup must not execute uninstaller before user proceeds to install'

$prepareInstall = [regex]::Match($issText, '(?s)function PrepareToInstall\(.*?\): String;.*?begin.*?end;\s*\r?\n\s*function InitializeUninstall')
Assert $prepareInstall.Success 'PrepareToInstall not found in WinPod.iss'
Assert ($prepareInstall.Value -match 'StopRunningWinPod' -and $prepareInstall.Value -match 'PendingUninstallExe' -and $prepareInstall.Value -match '/KEEPDATA') 'PrepareToInstall must stop processes and run deferred uninstall with /KEEPDATA'

Assert ($issText -match 'IsAllowedReleaseUrl' -and $issText -match 'SessionId') 'WinPod.iss must include release URL allowlist and SessionId process scoping'
Write-Output 'WinPod.iss lifecycle invariants passed'

if (-not [string]::IsNullOrWhiteSpace($StagingDir)) {
    $resolvedStaging = (Resolve-Path -LiteralPath $StagingDir).Path
    Write-Output "=== 3. Staging layout, binary versions, and isolated IPC exit ($resolvedStaging) ==="
    foreach ($rel in 'WinPod.exe', 'UI\WinPod.Window.exe', 'winpod-engine.exe', 'WinPod.Audio.dll', 'BrowserExtension\manifest.json', 'Licenses\LICENSE') {
        $full = Join-Path $resolvedStaging $rel
        Assert (Test-Path -LiteralPath $full) "Missing staged artifact: $rel"
    }

    foreach ($exe in 'WinPod.exe', 'UI\WinPod.Window.exe') {
        $pv = (Get-Item -LiteralPath (Join-Path $resolvedStaging $exe)).VersionInfo.ProductVersion
        Assert ($pv -and $pv.StartsWith($version)) "Unexpected ProductVersion '$pv' for $exe (expected prefix '$version')"
    }

    $engineExe = Join-Path $resolvedStaging 'winpod-engine.exe'
    $helloJson = '{"version":1,"id":"ver-check","session_id":"s1","command":"hello","params":{}}' | & $engineExe
    Assert ($LASTEXITCODE -eq 0) "winpod-engine.exe hello exited with $LASTEXITCODE"
    $helloLine = ($helloJson | Select-Object -First 1) | ConvertFrom-Json
    Assert ($helloLine.event -eq 'hello' -and $helloLine.engine_version -eq $version) "winpod-engine hello mismatch: $($helloLine | ConvertTo-Json -Compress)"

    $runId = [Guid]::NewGuid().ToString('N')
    $prevTestEnv = $env:WINPOD_TEST_INSTANCE
    $env:WINPOD_TEST_INSTANCE = $runId
    $pipeName = 'WinPod.v1.' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value + '.' + (Get-Process -Id $PID).SessionId + '.' + $runId
    $app = Start-Process -FilePath (Join-Path $resolvedStaging 'WinPod.exe') -ArgumentList '--tray' -PassThru -WindowStyle Hidden
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        $ready = $false
        while ([DateTime]::UtcNow -lt $deadline) {
            if ($app.HasExited) { throw "Staged WinPod.exe exited prematurely with $($app.ExitCode)" }
            $probe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut)
            try {
                $probe.Connect(500)
                $w = [IO.StreamWriter]::new($probe, [Text.UTF8Encoding]::new($false), 1024, $true)
                $r = [IO.StreamReader]::new($probe, [Text.UTF8Encoding]::new($false), $false, 1024, $true)
                $w.WriteLine('{"Action":"state"}'); $w.Flush()
                $lineTask = $r.ReadLineAsync()
                if ($lineTask.Wait(3000) -and $lineTask.Result) {
                    $ready = $true
                    break
                }
            } catch {
            } finally {
                $probe.Dispose()
            }
            Start-Sleep -Milliseconds 150
        }
        Assert $ready 'Isolated staged WinPod.exe did not become ready on named pipe'

        # Verify that disconnecting immediately after sending exit still triggers clean shutdown.
        $exitPipe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut)
        try {
            $exitPipe.Connect(2000)
            $w = [IO.StreamWriter]::new($exitPipe, [Text.UTF8Encoding]::new($false), 1024, $true)
            $w.WriteLine('{"Action":"exit"}')
            $w.Flush()
        } finally {
            $exitPipe.Dispose()
        }

        Assert ($app.WaitForExit(8000)) 'Isolated staged WinPod.exe did not exit gracefully after immediate-disconnect exit command'
        Assert ($app.ExitCode -eq 0) "Isolated staged WinPod.exe exited with code $($app.ExitCode)"
        Write-Output 'Staged binary versions and isolated IPC shutdown verified'
    } finally {
        $env:WINPOD_TEST_INSTANCE = $prevTestEnv
        if ($app -and -not $app.HasExited) {
            Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Output '=== 4. Installer and portable package SHA256 verification ==='
$resolvedOut = (Resolve-Path -LiteralPath $OutputDir).Path
$setupExe = Join-Path $resolvedOut "WinPod-Setup-$version-x64.exe"
$setupSha = "$setupExe.sha256"
Assert (Test-Path -LiteralPath $setupExe) "Missing installer: $setupExe"
Assert (Test-Path -LiteralPath $setupSha) "Missing installer SHA256: $setupSha"

$actualExeHash = (Get-FileHash -LiteralPath $setupExe -Algorithm SHA256).Hash.ToLowerInvariant()
$recordedExeHash = (Get-Content -Raw -LiteralPath $setupSha).Trim().Split(' ', [StringSplitOptions]::RemoveEmptyEntries)[0].ToLowerInvariant()
Assert ($actualExeHash -eq $recordedExeHash) "Installer SHA256 mismatch: $actualExeHash vs $recordedExeHash"

$portableZip = Join-Path $resolvedOut "WinPod-Portable-$version-x64.zip"
$portableSha = "$portableZip.sha256"
if ($RequirePortableZip -or (Test-Path -LiteralPath $portableZip)) {
    Assert (Test-Path -LiteralPath $portableZip) "Missing portable zip: $portableZip"
    Assert (Test-Path -LiteralPath $portableSha) "Missing portable zip SHA256: $portableSha"
    $actualZipHash = (Get-FileHash -LiteralPath $portableZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $recordedZipHash = (Get-Content -Raw -LiteralPath $portableSha).Trim().Split(' ', [StringSplitOptions]::RemoveEmptyEntries)[0].ToLowerInvariant()
    Assert ($actualZipHash -eq $recordedZipHash) "Portable zip SHA256 mismatch: $actualZipHash vs $recordedZipHash"

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($portableZip)
    try {
        $entries = $zip.Entries.FullName
        Assert ($entries -contains 'WinPod.exe') 'Portable zip missing WinPod.exe'
        Assert ($entries -contains 'UI/WinPod.Window.exe' -or $entries -contains 'UI\WinPod.Window.exe') 'Portable zip missing UI/WinPod.Window.exe'
        Assert ($entries -contains 'winpod-engine.exe') 'Portable zip missing winpod-engine.exe'
    } finally {
        $zip.Dispose()
    }
    Write-Output "Verified installer + portable zip SHA256 in $resolvedOut"
} else {
    Write-Output "Verified installer SHA256 in $resolvedOut"
}

if ($RunSandboxInstall) {
    Write-Output '=== 5. CI Sandbox silent install / upgrade / /KEEPDATA uninstall verification ==='
    $installDir = Join-Path $env:LOCALAPPDATA 'Programs\WinPod'
    $regKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{B4E7A2D6-8F1C-4A3E-9C5B-6D2F8E1A7C40}_is1'
    $dataDir = Join-Path $env:LOCALAPPDATA 'WinPod'

    Assert (-not (Test-Path -LiteralPath $installDir)) "Refusing sandbox install: $installDir already exists"
    Assert (-not (Test-Path -LiteralPath $regKey)) 'Refusing sandbox install: Uninstall registry key already exists'

    $p1 = Start-Process -FilePath $setupExe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
    Assert ($p1.ExitCode -eq 0) "Silent install failed with exit code $($p1.ExitCode)"
    Assert (Test-Path -LiteralPath (Join-Path $installDir 'WinPod.exe')) 'Installed WinPod.exe missing'
    Assert (Test-Path -LiteralPath (Join-Path $installDir 'unins000.exe')) 'Installed unins000.exe missing'
    $regProps = Get-ItemProperty -LiteralPath $regKey
    Assert ($regProps.DisplayVersion -eq $version) "Registry DisplayVersion '$($regProps.DisplayVersion)' != '$version'"

    # Verify overwrite upgrade preserves user config data
    New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
    $cfgPath = Join-Path $dataDir 'config.json'
    '{"schema_version":2,"master_volume":77}' | Set-Content -LiteralPath $cfgPath -Encoding utf8
    $p2 = Start-Process -FilePath $setupExe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
    Assert ($p2.ExitCode -eq 0) "Silent overwrite upgrade failed with exit code $($p2.ExitCode)"
    Assert ((Get-Content -Raw -LiteralPath $cfgPath | ConvertFrom-Json).master_volume -eq 77) 'User config lost during upgrade'

    # Verify silent /KEEPDATA uninstall removes program files & registry while keeping user config
    $uninsExe = Join-Path $installDir 'unins000.exe'
    $p3 = Start-Process -FilePath $uninsExe -ArgumentList '/VERYSILENT /NORESTART /KEEPDATA' -Wait -PassThru
    Assert ($p3.ExitCode -eq 0) "Silent uninstall failed with exit code $($p3.ExitCode)"
    Assert (-not (Test-Path -LiteralPath $installDir)) "Install dir remained after uninstall: $installDir"
    Assert (-not (Test-Path -LiteralPath $regKey)) 'Uninstall registry key remained after uninstall'
    Assert (Test-Path -LiteralPath $cfgPath) 'User config was deleted despite /KEEPDATA'

    Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Output 'Sandbox silent install, upgrade, and /KEEPDATA uninstall verified'
}
