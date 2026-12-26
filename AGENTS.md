# AirToss 发布约定

桌面的「AirToss」是固定入口，目标为本项目的 `dist\AirToss.exe`。正式版更新到同一目录。通过暂存目录验证后手动部署时，在部署完成后运行 `Sync-DesktopShortcut.ps1` 校验入口。普通 `build.ps1` 正式发布会自动执行这一步。
