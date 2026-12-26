param([string]$DesktopDirectory = [Environment]::GetFolderPath('DesktopDirectory'))
$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot 'dist'
$target = (Get-Item -LiteralPath (Join-Path $release 'AirToss.exe')).FullName
$icon = (Get-Item -LiteralPath (Join-Path $release 'AirToss.ico')).FullName + ',0'
$path = Join-Path $DesktopDirectory 'AirToss.lnk'
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($path)

function Test-ReleaseShortcut($shortcut) {
    return ($shortcut.TargetPath -eq $target -and $shortcut.IconLocation -eq $icon -and
            $shortcut.WorkingDirectory -eq $release -and !$shortcut.Arguments)
}

if (Test-Path -LiteralPath $path) {
    if (Test-ReleaseShortcut $link) { return }
    $backups = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'backups'))
    $backup = 'AirToss-shortcut-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '.lnk'
    Copy-Item -LiteralPath $path -Destination (Join-Path $backups.FullName $backup)
} else {
    $link.Description = 'AirToss'
}
$link.TargetPath = $target
$link.WorkingDirectory = $release
$link.IconLocation = $icon
$link.Arguments = ''
$link.Save()
if (!(Test-ReleaseShortcut ($shell.CreateShortcut($path)))) {
    throw "Failed to verify shortcut: $path"
}
