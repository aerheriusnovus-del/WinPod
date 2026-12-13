# WinPod 安装指南（Windows 11 x64）

首次使用前请先确认系统环境。已经装好运行库的电脑可以直接运行 WinPod。

1. **安装 Windows App Runtime 1.8 x64**：下载并运行微软的 [1.8 x64 安装程序](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive)（Windows App SDK 1.8 → 1.8.12 或更高 1.8.x Installer x64）。
2. **可选：安装虚拟声卡 VB-CABLE（推荐）**：
   - **直接免装试听**：不装任何虚拟声卡也可直接连接 HomePod。WinPod 会自动通过系统当前物理输出做回环采集并静音电脑本地扬声器，断开连接时自动恢复本地音量与静音状态。
   - **安装 1 套 [VB-CABLE Virtual Audio Device](https://vb-audio.com/Cable/)**：下载 Windows 驱动 ZIP 并解压，右键以管理员身份运行 x64 安装程序点击 `Install Driver` 并按提示重启。重启后只需这一套虚拟声卡（同时包含 `CABLE Input` 与 `CABLE In 16ch`）即可兼顾独立系统路由、电脑静音钥匙串音量控制以及逐程序十段均衡器（不再需要额外安装 Hi-Fi Cable）。
3. **解压并运行 WinPod**：从 [WinPod Releases](https://github.com/aerheriusnovus-del/WinPod/releases/latest) 下载 `win-x64` 压缩包，右键「全部解压」后双击 `WinPod.exe`（移动位置时请整体移动文件夹）。
4. **连接 HomePod**：确认电脑与 HomePod 在同一可互访的局域网，在「设备」页选好音箱（或组合两台组成立体声对）点击连接，按提示输入 PIN 即可播放。

## 进阶用法与伴侣扩展

- **常用快捷键**：`Ctrl + Alt + H` 快速连接或断开（带右下角可选通知提示），`Ctrl + Alt + W` 呼出主窗口；可在「设置」页点击快捷键按钮自由改键或清除。
- **浏览器网页音画同步**：解压缩目录内附带了 `BrowserExtension` 文件夹。如需观看 B 站、YouTube 等网页视频时消除无线传输延迟，可打开 Edge/Chrome 扩展页（`edge://extensions` / `chrome://extensions`）开启「开发人员模式」，点击「加载解压缩的扩展」并选中 `BrowserExtension` 文件夹（详见 [BrowserExtension/README.md](BrowserExtension/README.md)）。在 WinPod「设置 → 音画同步校准与浏览器扩展」里还能打开实测校准工具并一键定位扩展文件夹。
- **排障提示**：若启动提示缺少运行库，请核对安装的是 **Windows App Runtime 1.8 系列的 x64** 版本；若在「声音路由」打开逐程序均衡提示缺少虚拟通道，请在 Windows「系统 → 声音 → 更多声音设置」中确认 `CABLE In 16ch` 未被禁用，或保持未连接状态为本地扬声器单独使用。
