# WinPod

<img src="Assets/WinPod.png" width="72" alt="WinPod 涟漪图标">

**把 Windows 的声音送到 HomePod，用键盘音量键直接调节。** WinPod 通过局域网使用 AirPlay 2 播放系统音频。你也可以只把音乐播放器送到 HomePod，让游戏继续走耳机。关闭主窗口后，托盘会继续管理播放。

## 下载 Windows x64 版

[下载免安装 ZIP](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.1.0/WinPod-0.1.0-win-x64.zip) · [中文安装指南](INSTALL.zh-CN.md)

## 第一次连接

1. 准备一台 Windows 11 x64 电脑，让电脑和 HomePod 接入可互访的局域网。安装 Windows App Runtime 1.8 x64 和 VB-CABLE 虚拟声卡。需要逐程序均衡时，再安装独立的 Hi-Fi Cable。[Windows App Runtime](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive) · [VB-Audio 驱动](https://vb-audio.com/Cable/)
2. 全部解压下载的程序包，运行 WinPod.exe。移动程序时请一起复制整个文件夹。
3. 在「声音路由」里确认用于投送的虚拟声卡和断开后使用的本地输出。进入「设备」，选择发现的 HomePod，点击连接。需要配对时按提示输入 PIN，也支持手动填写局域网 IPv4 地址和端口。
4. 播放一段音乐，试试键盘音量键。连接时 WinPod 会切到虚拟声卡，断开后会切回选定的本地输出。下次按 **Ctrl + Alt + H** 就能切换连接状态。

## 日常控制

| 想做什么 | 在哪里操作 |
| --- | --- |
| 调音量、静音、看连接状态 | 打开「播放」，或右键托盘图标。任务栏音量和键盘媒体键也能控制 HomePod。 |
| 调整目标延迟 | 可选 **120、180、240、300 ms**，首次默认 **240 ms**。滑块和数字框支持 **0–2000 ms**。实际出声时间还取决于网络和音箱缓冲。 |
| 只让音乐走 HomePod | 让播放器先发声，在「声音路由」刷新并选中它，再选 HomePod。其他程序可分别选择耳机、扬声器或跟随系统。部分应用在重新打开音频流后采用新输出。 |
| 单独调整某个程序的音量或音色 | 「声音路由」提供独立音量、音色预设、低音／人声／高音三项调节，以及带前置增益的十段均衡。可以边听边调，也可选「点击应用」后统一生效。 |
| 呼出窗口、改快捷键 | **Ctrl + Alt + W** 呼出主窗口。在「设置」里点选快捷键，直接按键录入，也可清除映射。 |
| 更改外观 | 「个性化」支持浅色、深色、跟随系统和自定义主题色。播放页的铅笔按钮可修改设备的展示名称和颜色。 |

播放时遇到卡顿，可以在托盘点 **「标记刚才的卡顿」**，再到「运行记录」按时间对照采集耗时、网络反馈和补发过期记录。最近 160 条事件和 300 个采样保存在内存中，可导出文本留存。切换代理 TUN 时，WinPod 会检查到音箱的路由，在当前路径仍可用时继续使用现有会话。

## 从源码构建

需要 .NET 10 x64 SDK、Visual Studio 2022 的「使用 C++ 的桌面开发」工作负载、Windows SDK，以及稳定版 Rust MSVC x64 工具链。在项目根目录打开 **x64 Developer PowerShell**，执行以下命令。

```powershell
.\build.ps1
.\dist\WinPod.exe
```

构建脚本会依次编译原生音频组件、Rust 引擎、托盘宿主和 WinUI 3 主窗口。需要桌面入口时，可用 `.\build.ps1 -DesktopShortcut` 构建。程序运行时的用户设置和配对资料保存在 `%LOCALAPPDATA%\WinPod`。

### 验证

```powershell
dotnet test Tests/WinPod.Tests.csproj -c Release
cargo test --locked --manifest-path Engine/Cargo.toml
.\Tests\smoke.ps1 -WithWindow
```

窗口测试需要已登录的 Windows 桌面，并使用独立的临时配置。项目开发期间已在单台 HomePod mini 上验证播放、系统音量调节，以及一次 TUN 开关切换期间的连续播放。公开源码副本已在 Windows x64 上完成本地构建、83 项 .NET 测试、Rust 默认测试和窗口冒烟测试。[Windows 构建工作流](.github/workflows/windows.yml)

## 来源与许可

WinPod 的音频核心与 Rust 引擎源自 AirFlash v0.2.11 的 WindowsMaster 定制版本。2026-11-26 整理的公开源码包含 WinPod 的 WinUI 3 界面、独立托盘、逐程序路由和均衡器等修改。逐程序采集参考微软的 Application Loopback 示例，Windows 输出策略实现参考 EarTrumpet。[AirFlash](https://github.com/Ding-Kyoma/AirFlash) · [Application Loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) · [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)

本项目采用 **GPL-3.0-or-later**。公开版的音箱展示图为自行绘制的示意图。HomePod 和 AirPlay 是 Apple 的商标。[许可证全文](LICENSE) · [上游许可说明](Licenses/LICENSE) · [第三方声明](Licenses/ThirdPartyNotices.txt)
