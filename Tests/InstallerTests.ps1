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

$issText = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Installer\AirToss.iss')
$issMatch = [regex]::Match($issText, '#define\s+AppVersion\s+"([^"]+)"')
Assert $issMatch.Success 'Could not parse AppVersion in Installer/AirToss.iss'
Assert ($issMatch.Groups[1].Value -eq $version) "AirToss.iss AppVersion ($($issMatch.Groups[1].Value)) != Directory.Build.props ($version)"
Write-Output "Version aligned at $version"

Write-Output '=== 2. Installer script lifecycle & legacy WinPod invariants ==='
$initUninst = [regex]::Match($issText, '(?s)function InitializeUninstall\(\): Boolean;.*?end;')
Assert $initUninst.Success 'InitializeUninstall not found in AirToss.iss'
Assert ($initUninst.Value -notmatch 'StopRunningAirToss') 'InitializeUninstall must not stop AirToss before user confirms uninstall'

$curUninst = [regex]::Match($issText, '(?s)procedure CurUninstallStepChanged\(.*?\r?\nbegin\r?\n.*?\r?\nend;')
Assert $curUninst.Success 'CurUninstallStepChanged not found in AirToss.iss'
Assert ($curUninst.Value -match 'usUninstall' -and $curUninst.Value -match 'StopRunningAirToss') 'CurUninstallStepChanged must stop AirToss during usUninstall'
Assert ($curUninst.Value -match 'AddBackslash\(ExpandConstant\(''\{app\}''\)\)') 'CurUninstallStepChanged must match trailing backslash on Run key cleanup'

$initSetup = [regex]::Match($issText, '(?s)function InitializeSetup\(\): Boolean;.*?begin.*?end;\s*\r?\n\s*procedure CheckUpdateButtonClick')
Assert $initSetup.Success 'InitializeSetup not found in AirToss.iss'
Assert ($initSetup.Value -match 'PendingUninstallExe') 'InitializeSetup must defer uninstall via PendingUninstallExe'
Assert ($initSetup.Value -match 'FindLegacyWinPodInstall') 'InitializeSetup must detect legacy WinPod installs'
Assert ($initSetup.Value -match 'PendingLegacyUninstallExe') 'InitializeSetup must defer legacy WinPod uninstall via PendingLegacyUninstallExe'
Assert ($initSetup.Value -match '旧名称版本 WinPod') 'InitializeSetup must clearly inform users that WinPod is the legacy name'
Assert ($initSetup.Value -notmatch 'Exec\(UninstExe' -and $initSetup.Value -notmatch 'Exec\(LegacyUninstExe') 'InitializeSetup must not execute uninstaller before user proceeds to install'

$prepareInstall = [regex]::Match($issText, '(?s)function PrepareToInstall\(.*?\): String;.*?begin.*?end;\s*\r?\n\s*function InitializeUninstall')
Assert $prepareInstall.Success 'PrepareToInstall not found in AirToss.iss'
Assert ($prepareInstall.Value -match 'StopRunningAirToss' -and $prepareInstall.Value -match 'PendingUninstallExe' -and $prepareInstall.Value -match 'PendingLegacyUninstallExe' -and $prepareInstall.Value -match '/KEEPDATA') 'PrepareToInstall must stop processes and run deferred/legacy uninstall with /KEEPDATA'

Assert ($issText -match 'LegacyWinPodAppKey') 'AirToss.iss must define LegacyWinPodAppKey for old-name detection'
Assert ($issText -match 'IsAllowedReleaseUrl' -and $issText -match 'SessionId') 'AirToss.iss must include release URL allowlist and SessionId process scoping'
Write-Output 'AirToss.iss lifecycle & legacy WinPod invariants passed'

if (-not [string]::IsNullOrWhiteSpace($StagingDir)) {
    $resolvedStaging = (Resolve-Path -LiteralPath $StagingDir).Path
    Write-Output "=== 3. Staging layout, binary versions, and isolated IPC exit ($resolvedStaging) ==="
    foreach ($rel in 'AirToss.exe', 'UI\AirToss.Window.exe', 'airtoss-engine.exe', 'AirToss.Audio.dll', 'BrowserExtension\manifest.json', 'Licenses\LICENSE') {
        $full = Join-Path $resolvedStaging $rel
        Assert (Test-Path -LiteralPath $full) "Missing staged artifact: $rel"
    }

    foreach ($exe in 'AirToss.exe', 'UI\AirToss.Window.exe') {
        $pv = (Get-Item -LiteralPath (Join-Path $resolvedStaging $exe)).VersionInfo.ProductVersion
        Assert ($pv -and $pv.StartsWith($version)) "Unexpected ProductVersion '$pv' for $exe (expected prefix '$version')"
    }

    $engineExe = Join-Path $resolvedStaging 'airtoss-engine.exe'
    $helloJson = '{"version":1,"id":"ver-check","session_id":"s1","command":"hello","params":{}}' | & $engineExe
    Assert ($LASTEXITCODE -eq 0) "airtoss-engine.exe hello exited with $LASTEXITCODE"
    $helloLine = ($helloJson | Select-Object -First 1) | ConvertFrom-Json
    Assert ($helloLine.event -eq 'hello' -and $helloLine.engine_version -eq $version) "airtoss-engine hello mismatch: $($helloLine | ConvertTo-Json -Compress)"

    $runId = [Guid]::NewGuid().ToString('N')
    $prevTestEnv = $env:AIRTOSS_TEST_INSTANCE
    $env:AIRTOSS_TEST_INSTANCE = $runId
    $pipeName = 'AirToss.v1.' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value + '.' + (Get-Process -Id $PID).SessionId + '.' + $runId
    $app = Start-Process -FilePath (Join-Path $resolvedStaging 'AirToss.exe') -ArgumentList '--tray' -PassThru -WindowStyle Hidden
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        $ready = $false
        while ([DateTime]::UtcNow -lt $deadline) {
            if ($app.HasExited) { throw "Staged AirToss.exe exited prematurely with $($app.ExitCode)" }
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
        Assert $ready 'Isolated staged AirToss.exe did not become ready on named pipe'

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

        Assert ($app.WaitForExit(8000)) 'Isolated staged AirToss.exe did not exit gracefully after immediate-disconnect exit command'
        Assert ($app.ExitCode -eq 0) "Isolated staged AirToss.exe exited with code $($app.ExitCode)"
        Write-Output 'Staged binary versions and isolated IPC shutdown verified'
    } finally {
        $env:AIRTOSS_TEST_INSTANCE = $prevTestEnv
        if ($app -and -not $app.HasExited) {
            Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Output '=== 4. Installer and portable package SHA256 verification ==='
$resolvedOut = (Resolve-Path -LiteralPath $OutputDir).Path
$setupExe = Join-Path $resolvedOut "AirToss-Setup-$version-x64.exe"
$setupSha = "$setupExe.sha256"
Assert (Test-Path -LiteralPath $setupExe) "Missing installer: $setupExe"
Assert (Test-Path -LiteralPath $setupSha) "Missing installer SHA256: $setupSha"

$actualExeHash = (Get-FileHash -LiteralPath $setupExe -Algorithm SHA256).Hash.ToLowerInvariant()
$recordedExeHash = (Get-Content -Raw -LiteralPath $setupSha).Trim().Split(' ', [StringSplitOptions]::RemoveEmptyEntries)[0].ToLowerInvariant()
Assert ($actualExeHash -eq $recordedExeHash) "Installer SHA256 mismatch: $actualExeHash vs $recordedExeHash"

$portableZip = Join-Path $resolvedOut "AirToss-Portable-$version-x64.zip"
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
        Assert ($entries -contains 'AirToss.exe') 'Portable zip missing AirToss.exe'
        Assert ($entries -contains 'UI/AirToss.Window.exe' -or $entries -contains 'UI\AirToss.Window.exe') 'Portable zip missing UI/AirToss.Window.exe'
        Assert ($entries -contains 'airtoss-engine.exe') 'Portable zip missing airtoss-engine.exe'
    } finally {
        $zip.Dispose()
    }
    Write-Output "Verified installer + portable zip SHA256 in $resolvedOut"
} else {
    Write-Output "Verified installer SHA256 in $resolvedOut"
}

if ($RunSandboxInstall) {
    Write-Output '=== 5. CI Sandbox silent install / upgrade / /KEEPDATA uninstall verification ==='
    $installDir = Join-Path $env:LOCALAPPDATA 'Programs\AirToss'
    $regKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7D3F9E4A-2C81-4B6E-9A15-5E8C3F2D7B10}_is1'
    $dataDir = Join-Path $env:LOCALAPPDATA 'AirToss'

    Assert (-not (Test-Path -LiteralPath $installDir)) "Refusing sandbox install: $installDir already exists"
    Assert (-not (Test-Path -LiteralPath $regKey)) 'Refusing sandbox install: Uninstall registry key already exists'

    $p1 = Start-Process -FilePath $setupExe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
    Assert ($p1.ExitCode -eq 0) "Silent install failed with exit code $($p1.ExitCode)"
    Assert (Test-Path -LiteralPath (Join-Path $installDir 'AirToss.exe')) 'Installed AirToss.exe missing'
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
