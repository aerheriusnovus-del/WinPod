# WinPod

<img src="Assets/WinPod.png" width="72" alt="WinPod">

把 Windows 11 的系统音频或单个应用的音频通过局域网 AirPlay 2 发送到 HomePod，并直接使用键盘音量键和任务栏调节音箱音量。

[下载 v0.2.0 免安装版（Windows x64）](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.2.0/WinPod-0.2.0-win-x64.zip) · [全部 Releases](https://github.com/aerheriusnovus-del/WinPod/releases) · [中文安装指南](INSTALL.zh-CN.md) · [浏览器同步扩展](BrowserExtension/README.md)

WinPod 由四个部分组成：Rust 音频引擎负责 HAP/AirPlay 2 配对认证、ALAC 编码、PTP 时钟同步与 WASAPI 回环采集；C++ 原生库负责系统输出设备切换、进程回环采集和十段 Biquad 滤波；WinForms 托盘宿主常驻后台管理会话与音量监听（空闲私有内存约 15–17 MiB）；WinUI 3 主窗口按需启动，关闭后不影响后台播放。

## 安装与运行环境

- **系统要求**：Windows 11 x64（逐程序进程回环采集需要 Windows 内部版本 20348 及以上）。
- **免安装便携包**：[v0.2.0 Release 压缩包](https://github.com/aerheriusnovus-del/WinPod/releases/tag/v0.2.0)使用 `build.ps1 -Portable` 构建，已包含 .NET 10 与 Windows App SDK 1.8 运行时。解压后直接运行 `WinPod.exe`（移动位置时请保留整个文件夹）。
- **声卡准备**：
  - **免虚拟声卡直连**：不安装任何虚拟声卡也能使用。连接时保持 Windows 当前默认输出不变，直接回环采集该物理输出设备，同时将电脑本地扬声器静音；断开或异常退出后恢复原有的音量与静音状态。该模式下系统里如果没有可用的虚拟声卡通道，无法开启逐程序均衡器。
  - **单套 VB-CABLE（完整功能推荐）**：安装一套基础版 [VB-CABLE](https://vb-audio.com/Cable/) 并重启即可。连接后自动切换系统默认输出到 `CABLE Input`，并用同一驱动自带的 `CABLE In 16ch` 端点承担逐程序均衡的干声中转，不需要额外安装 Hi-Fi Cable（如已安装 Hi-Fi Cable 仍保留兼容回退）。

## 主要功能

### 连接管理与智能避让

- **设备发现与立体声对**：通过 DNS-SD 自动发现局域网内的 HomePod、HomePod mini 及 Apple 家庭已配对立体声组，也支持手动输入 IPv4 地址和端口（默认 `7000`），或在「设备」页将任意两台在线音箱手动组合为立体声对（需要两台成员同时在线方可连接或配对）。
- **音箱占用检测**：建立流前检查音箱的 mDNS `flags` 与 RTSP `/info` 状态位。若检测到其他设备正在播放，开启「音箱占用自动避让」后会暂停连接并在主窗口询问是否接管，避免直接打断现有播放；本机主动断开后 20 秒内重连不触发该提示。
- **路由变化自愈**：开启「网络变化后自动重连」时，后台持续监测到目标音箱的本地源 IP 路径变化，切换代理 TUN 或路由器路由恢复后自动重连。

### 延迟控制与游戏场景

- **缓冲延迟调节**：内置四档预设——游戏 `120 ms`、观影 `180 ms`、听歌 `240 ms`（首次默认）和稳妥 `300 ms`，也支持通过滑块或数字框设定 `0–2000 ms`。需要注意，此处设定的是发送端缓冲目标，实际入耳延迟仍受无线网络与 HomePod 自身缓冲影响。
- **全屏游戏自动低延迟**：开启后通过系统通知状态（`SHQueryUserNotificationState`）监测全屏 Direct3D 游戏；若当前目标延迟高于 `120 ms`，会在内存中临时切至 `120 ms`，退出全屏或断开后恢复原设定，不改写已保存的延迟配置。

### 声音路由与逐程序十段均衡

- **应用混音台**：在「声音路由」页刷新并选中正在发声的程序，可单独为其指定输出目标（跟随 Windows 默认输出、HomePod 断开时切换回扬声器、电脑扬声器或具体音频端点）及独立音量百分比，支持修改后「即时生效」或「点击应用」。部分应用只在重新打开音频流后响应 Windows 路由策略。
- **逐程序均衡器**：支持仅对指定程序的声音做均衡处理，包含平直、低音增强、人声突出、明亮高音、柔和高音、低音收敛 6 组曲线，可在「简易（低音 / 人声 / 高音三段曲线）」与「详细（前置增益 + 32 Hz 至 16 kHz 十段 ±12 dB）」间切换，并提供电平余量提示与一键降前置增益。有实际增益调整的程序在发声时才运行滤波线程。

### 音画同步校准与浏览器扩展

- **声学脉冲校准器**：在「播放」或「设置」打开「校准…」，窗口通过连续双缓冲 `winmm` `waveOut`（44.1 kHz 立体声 PCM）输出与视觉方块同步的脉冲节拍，帮助对照音画差值并记录自定义偏移（`0–2000 ms`），同时支持一键复制对应的 PotPlayer 同步偏移值与 mpv `--audio-delay` 参数。
- **Chrome / Edge 伴侣扩展**：WinPod 宿主在 `http://127.0.0.1:47891/status` 提供只读的本地状态接口。按照 [BrowserExtension/README.md](BrowserExtension/README.md) 加载压缩包内的 `BrowserExtension` 文件夹后，连接 HomePod 播放 YouTube、Bilibili（包括 `<bwp-video>` Shadow DOM 与 WebGL 画面）或常规 HTML5 `<video>` 视频时，扩展会自动读取校准偏移（未校准时跟随目标延迟），通过帧缓冲滞后画面来对齐声音，网页内可用 `Alt + [` / `Alt + ]` 按 `10 ms` 微调。Netflix、Disney+ 等启用硬件 DRM 版权保护的视频无法读取帧数据，扩展会自动跳过。

### 后台自动化与界面控制

- **开机与休眠管理**：支持开机静默启动到托盘（`--tray`）、启动发现上次使用的音箱后自动连回（受占用避让规则约束），以及「定时静音自动断开」（连续无声 `1–240` 分钟后自动断开，可限定每日生效时段并支持跨午夜，如 `23:00–07:00`）。
- **主窗口与快捷键**：WinUI 3 界面采用无边框原生标题栏、侧边导航栏（宽度小于 `820 px` 时自动收起为图标栏）、HomePod 对应型号与配色的展示图，以及深浅色与 6 组预设主题色 / 自定义取色板。全局快捷键默认为 `Ctrl + Alt + H`（连接/断开，带托盘脉冲动画与可开关系统气泡提示）与 `Ctrl + Alt + W`（呼出主窗口），可在「设置」重新录制或清除。
- **运行记录**：保留最近 160 条中文事件与 300 个 1 Hz 采样（本地采集到发送 p95、网络反馈 RTT、采集欠载与重传过期计数），支持展示最近五分钟走势图、一键「标记卡顿」及导出 `.txt` 诊断文本。

## 快捷键与日常入口

| 操作 / 快捷键 | 说明 | 位置 |
| --- | --- | --- |
| `Ctrl + Alt + H` | 切换 HomePod 连接或断开 | 全局可用，「设置」可改键或清除 |
| `Ctrl + Alt + W` | 打开或前置主窗口 | 全局可用，「设置」可改键或清除 |
| 系统音量键 / 任务栏音量 | 调节 HomePod 硬件音量与静音 | 连接并首次确认音箱音量后生效 |
| 左键 / 右键托盘图标 | 左键打开主窗口，右键打开快捷控制面板 | 关闭主窗口后托盘常驻 |
| `Alt + [` / `Alt + ]` | 网页视频画面延迟 `-10 ms` / `+10 ms` | 加载 `BrowserExtension` 后的网页内 |

## 目录结构

| 目录 | 语言 / 框架 | 职责 |
| --- | --- | --- |
| `Engine/` | Rust | AirPlay 2 / HAP 认证、RTSP、PTP 时钟、ALAC 编码、WASAPI 采集与多成员传输 |
| `Native/` | C++17 | `WinPod.Audio.dll`：默认输出策略切换、进程回环采集与十段 Biquad EQ 滤波 |
| `Core/` | C# (.NET 10) | 会话控制、设备与设置模型、Windows 音量双向防冲突同步及路由决策 |
| `Host/` | C# (WinForms) | 单实例守护、热键、mDNS 发现、路由监测、自绘托盘面板、IPC 与 HTTP 桥接 |
| `UI/` | C# (WinUI 3) | 按需启动的桌面主界面与音画校准弹窗 |
| `Shared/` | C# | 宿主与 UI 共享的命名管道 IPC 协议及混音数据结构 |
| `BrowserExtension/` | JavaScript (MV3) | Chrome / Edge 网页视频帧同步扩展 |
| `Tests/` | xUnit / PowerShell | 托管单元测试与基于 UI Automation 的窗口冒烟脚本 |

## 从源码构建与验证

需要 `.NET 10 x64 SDK`、Visual Studio 2022（「使用 C++ 的桌面开发」与 Windows SDK）以及稳定版 `Rust MSVC x64` 工具链。在项目根目录运行：

```powershell
# 开发构建（产物位于 dist\，依赖本机已安装的 .NET 10 与 Windows App Runtime 1.8）
pwsh -NoProfile -File .\build.ps1

# 自包含便携构建（内置 .NET 10 与 Windows App SDK 运行时）
pwsh -NoProfile -File .\build.ps1 -Portable

# 同时同步桌面快捷方式（仅作用于默认 dist\ 输出目录）
pwsh -NoProfile -File .\build.ps1 -DesktopShortcut
```

`build.ps1` 还支持 `-SkipNative`、`-SkipEngine` 与 `-Output <目录>`。运行期配置、混音规则与配对资料保存在 `%LOCALAPPDATA%\WinPod`。

```powershell
# Rust 引擎测试（54 项通过，另 1 项 30 分钟本地长跑测试默认忽略）
cargo test --locked --manifest-path Engine\Cargo.toml

# 托管单元测试（113 项通过）
dotnet test Tests\WinPod.Tests.csproj -c Release

# 宿主管线与 WinUI 3 窗口隔离冒烟测试（需要已登录的 Windows 桌面）
pwsh -NoProfile -File .\Tests\smoke.ps1 -WithWindow
```

自动构建配置见 [.github/workflows/windows.yml](.github/workflows/windows.yml)。

## 常见问题

**1. 没装虚拟声卡时为什么打开「均衡器」是灰色的？**  
逐程序均衡需要一个独立的虚拟播放端点作为干声中转输入，避免与 HomePod 采集端点或本地扬声器混叠形成自激回环。如果只使用免虚拟声卡直连且电脑里没有 VB-CABLE，该功能会自动禁用；安装单套 VB-CABLE 后即可启用。

**2. 只装了 VB-CABLE，但仍提示缺少均衡通道怎么办？**  
WinPod 会优先复用 VB-CABLE 驱动自带的 `CABLE In 16ch` 端点。请在 Windows「设置 → 系统 → 声音 → 更多声音设置 → 播放」中检查 `CABLE In 16ch` 是否被手动禁用。

**3. 切换代理或 TUN 网卡后断连或无法重连怎么办？**  
WinPod 会监听本地到音箱 IP 的网络路径变化并尝试重连；若代理规则把局域网网段或 mDNS 流量接入隧道，请将局域网 IP 段设为直连。

## 来源与许可

WinPod 的音频核心与 Rust 引擎源于 [AirFlash](https://github.com/Ding-Kyoma/AirFlash) v0.2.11 的 WindowsMaster 定制分支；逐程序回环采集参考微软 [Application Loopback 示例](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)，输出设备策略接口参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)。

本项目基于 **GPL-3.0-or-later** 发布：[LICENSE](LICENSE) · [Licenses/LICENSE](Licenses/LICENSE) · [Licenses/ThirdPartyNotices.txt](Licenses/ThirdPartyNotices.txt) · [Licenses/HomePod-images.txt](Licenses/HomePod-images.txt)。HomePod、HomePod mini 与 AirPlay 是 Apple Inc. 的商标。
