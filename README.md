# WinPod

<img src="Assets/WinPod.png" width="72" alt="WinPod 涟漪图标">

**把 Windows 的声音送到 HomePod，用键盘音量键直接调节。** WinPod 通过局域网使用 AirPlay 2 播放系统音频，采用全新的 Fluent 2 无边框分层界面，支持零虚拟声卡直连与单套 VB-CABLE 逐程序十段均衡、多音箱立体声组合、全屏游戏自动低延迟以及网页视频音画同步。关闭主窗口后，托盘会继续在后台管理播放。

## 下载 Windows x64 版

[Releases 下载页面](https://github.com/aerheriusnovus-del/WinPod/releases) · [中文安装指南](INSTALL.zh-CN.md)

## 第一次连接

1. 准备一台接入同一局域网的 Windows 11 x64 电脑与 HomePod，安装 [Windows App Runtime 1.8 x64](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive)。
2. 声卡与采集模式二选一：
   - **零虚拟声卡直连（免装驱动）**：不安装虚拟声卡也可直接使用。WinPod 会保持当前默认输出、自动静音电脑本地扬声器并通过 WASAPI 回环将声音送往 HomePod，断开后自动恢复静音状态；也可以在「声音路由 → 默认输出切换」里手动选为「免虚拟声卡直连（静音本地扬声器）」。
   - **单套 [VB-CABLE](https://vb-audio.com/Cable/) 模式（推荐）**：只需安装 1 套基础版 VB-CABLE。连接时自动切到 `CABLE Input`，同时利用同一套驱动自带的 `CABLE In 16ch` 作为干声中转总线来提供逐程序十段均衡（不再需要额外安装 Hi-Fi Cable，亦向下兼容）。
3. 全部解压程序包后运行 `WinPod.exe`（移动程序时请一起复制整个文件夹）。
4. 在「设备」页选择局域网内发现的 HomePod（也支持手动输入 IPv4 与端口，或组合两台音箱为立体声对），点击连接；需要配对时按提示输入 PIN 即可开始播放。

## 主要功能

| 功能 | 在哪里操作与说明 |
| --- | --- |
| **直观播放控制** | 「播放」页左侧展示对应型号与配色的 HomePod 实拍图（可自定义名称与机身颜色）；右侧依次提供一键连接/断开（显示全局快捷键标签）、音量与静音，以及目标延迟控制。 |
| **场景延迟与游戏低延迟** | 提供 **游戏 120、观影 180、听歌 240、稳妥 300 ms** 四档预设，滑块与数字框支持 **0–2000 ms**。可在「设置」开启「全屏游戏自动低延迟」，进入全屏游戏时临时切至 `120 ms`、退出后无痕恢复原设置。 |
| **占用检测与自动避让** | 实时识别 HomePod 当前是否正在被其他设备（如 iPhone / Apple TV）播放占用，并在主窗口弹窗询问接管或避让，不强行打断他人播放。 |
| **音画同步校准与浏览器伴侣** | 内置连续双缓冲 `waveOut` 脉冲校准器，可实测无线延迟；配套的 [BrowserExtension](BrowserExtension/README.md)（Chrome / Edge）通过本机 `http://127.0.0.1:47891/status` 自动同步延迟，可将 YouTube、Bilibili（含 WebGL / Shadow DOM）等网页视频画面滞后对应毫秒以实现音画同步。 |
| **应用混音台与十段均衡** | 「声音路由」页支持为每个程序独立指定输出设备、音量和十段均衡曲线（简易三段低音/人声/高音或 ±12 dB 十段详细调节），支持「即时生效」与「点击应用」模式；单套 VB-CABLE（启用 `CABLE In 16ch`）即可完整运行。 |
| **自启、连回与定时断开** | 「设置」页支持开机静默自启、启动发现上次音箱后自动连回（若被占用自动避让），以及可自定义时间段（含跨午夜时段如 `23:00–07:00`）的连续静音自动断开。 |
| **快捷键与视觉定制** | 默认 **Ctrl + Alt + H** 切换连接（带托盘动画与可开关系统弹窗提示）、**Ctrl + Alt + W** 呼出主窗口；「个性化」页提供深色/浅色/跟随系统与 6 枚精选主题色板及自定义调色盘。 |
| **运行记录与遥测** | 显示实时 3 列传输遥测摘要（采集到发送 p95、网络反馈延迟、欠载/过期包）与近五分钟走势图；支持托盘或窗口一键「标记卡顿」和导出中文时间线日志。 |

## 从源码构建

需要 .NET 10 x64 SDK、Visual Studio 2022 的「使用 C++ 的桌面开发」工作负载、Windows SDK，以及稳定版 Rust MSVC x64 工具链。在项目根目录打开 **x64 Developer PowerShell** 执行：

```powershell
.\build.ps1
.\dist\WinPod.exe
```

构建脚本会依次编译原生混音/采集路由 DLL（`Native/build.cmd`）、Rust AirPlay 2 引擎（`Engine`）、托盘宿主（`Host`）和 WinUI 3 主窗口（`UI`），并把配套扩展同步至 `dist\BrowserExtension`。需要同步创建桌面快捷方式时可执行 `.\build.ps1 -DesktopShortcut`。用户设置与配对凭据保存在 `%LOCALAPPDATA%\WinPod`。

### 验证

```powershell
dotnet test Tests/WinPod.Tests.csproj -c Release
cargo test --locked --manifest-path Engine/Cargo.toml
.\Tests\smoke.ps1 -WithWindow
```

窗口冒烟测试在隔离临时配置下运行，验证延迟预设、手动设备、混音设备枚举、快捷键录制、Fluent 2 无边框窗口布局几何边界、实时主题切换以及进程关闭后托盘存活。[Windows 构建工作流](.github/workflows/windows.yml)

## 来源与许可

WinPod 的音频核心与 Rust 引擎源自 [AirFlash](https://github.com/Ding-Kyoma/AirFlash) v0.2.11 的 WindowsMaster 定制版本；逐程序进程回环采集参考微软 [Application Loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) 示例，Windows 输出策略接口参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)。

本项目采用 **GPL-3.0-or-later**。[许可证全文](LICENSE) · [上游许可说明](Licenses/LICENSE) · [第三方声明](Licenses/ThirdPartyNotices.txt) · [音箱图片版权说明](Licenses/HomePod-images.txt)

HomePod、HomePod mini 和 AirPlay 是 Apple Inc. 的商标。
