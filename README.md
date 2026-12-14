<div align="center">

<img src="Assets/WinPod.png" width="88" alt="WinPod 涟漪图标">

# WinPod

**用 Windows 11 以低延迟 AirPlay 2 无线连接 HomePod，直接用键盘音量键与系统混音台掌控声音。**

[![Windows Build](https://github.com/aerheriusnovus-del/WinPod/actions/workflows/windows.yml/badge.svg)](https://github.com/aerheriusnovus-del/WinPod/actions/workflows/windows.yml)
[![Latest Release](https://img.shields.io/github/v/release/aerheriusnovus-del/WinPod?label=Release&color=2b5b84)](https://github.com/aerheriusnovus-del/WinPod/releases/latest)
[![License: GPL v3+](https://img.shields.io/badge/License-GPLv3%2B-blue.svg)](LICENSE)
[![Platform: Windows 11 x64](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078d4)](INSTALL.zh-CN.md)

[直接下载 v0.2.0 免安装版 ZIP](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.2.0/WinPod-0.2.0-win-x64.zip) · [全部 Releases](https://github.com/aerheriusnovus-del/WinPod/releases) · [中文安装指南](INSTALL.zh-CN.md) · [浏览器伴侣扩展说明](BrowserExtension/README.md)

</div>

---

WinPod 是一套为 Windows 桌面打造的高性能 AirPlay 2 音频桥接软件：底层以 **Rust 引擎** 负责 HAP/AirPlay 2 认证、ALAC 编码与 PTP 时钟同步，**C++ 原生组件** 负责 Windows 音频输出策略控制与十段 Biquad 逐程序滤波，**WinUI 3 主窗口** 与独立常驻托盘进程协同工作。即便关闭主窗口，后台托盘仍能以约 `15–17 MiB` 内存平稳管理音频播放、音量同步与自动重连。

## ✨ 核心特性全景

### 1. 零驱动直连 & 单套虚拟声卡（告别双声卡折腾）
WinPod 彻底打破过去必须同时安装 VB-CABLE + Hi-Fi Cable 两套驱动的限制，支持两种轻量方案按需切换：

| 使用模式 | 需安装的虚拟声卡 | 系统音量键控制 HomePod | 逐程序输出路由 | 逐程序 10 段均衡器 | 适用场景 |
| --- | --- | --- | --- | --- | --- |
| **免虚拟声卡直连** | **0 套（免装驱动）** | ✅ 支持 | ✅ 支持 | ❌ 需虚拟均衡通道 | 上手即听，不想安装任何虚拟声卡驱动 |
| **单套 VB-CABLE（推荐）** | **仅 1 套 VB-CABLE** | ✅ 支持 | ✅ 支持 | ✅ 复用 `CABLE In 16ch` | 一套驱动同时解决独立声卡路由 + 全程序十段均衡 |

- **免虚拟声卡直连**：未安装虚拟声卡或在「声音路由 → 默认输出切换」中选择 **「免虚拟声卡直连（静音本地扬声器）」** 时，WinPod 不会改动 Windows 默认输出设备，而是直接采集当前物理播放端点并安全静音电脑本地扬声器；断开或异常退出时自动还原原音量与静音状态。
- **单套 VB-CABLE 逐程序 EQ**：仅需 1 套基础版 [VB-CABLE](https://vb-audio.com/Cable/)，连接时以 `CABLE Input` 作为 HomePod 采集源，同时自动利用同一套驱动自带的第二个独立端点 **`CABLE In 16ch`** 作为干声处理总线（无需再额外装 Hi-Fi Cable；若系统装有 Hi-Fi Cable 仍会自动兼容回退）。

---

### 2. Fluent 2 全新分层界面与个性化体验
- **无边框原生融合外观**：启用 `ExtendsContentIntoTitleBar` 原生拖拽标题栏，系统控制按钮色彩随深浅主题实时同步，右侧工作区以圆角独立图层呈现。
- **「播放」主页一目了然**：左侧展示对应型号与配色的 **HomePod 实物写真**（支持 HomePod 1/2 代、HomePod mini 1/2 代及自定义名称与配色），右侧依次提供一键连接/断开（带全局快捷键徽标提示）、HomePod 硬件音量联动滑块与静音，以及目标延迟预设滑块。
- **6 枚精选主题色板**：在「个性化」页除跟随系统 / 浅色 / 深色与 Windows 强调色外，内置 **经典蓝、靛海蓝、鼠尾草绿、暖阳橙、珊瑚粉、优雅紫** 6 个圆角色块一键切换，也可通过调色盘自由取色。
- **低占用后台托盘菜单**：自绘高 DPI 托盘控制面板，右键一步查看设备、调节音量、静音、切换延迟档位与标记卡顿。

---

### 3. 智能防打扰、极速热键与游戏低延迟
- **AirPlay 2 音箱占用检测与礼貌避让**：连接前与流建立前实时解析音箱 mDNS `flags` 与 RTSP `/info` 状态位，发现 HomePod 正在播放其他设备（如 iPhone / Apple TV）音频时默认礼貌避让并弹出接管确认，不强行抢占他人播放（自身刚断开 20 秒内重连不会误判）。
- **快捷键即时反馈**：`Ctrl + Alt + H` 按下后托盘图标立即开始脉冲动画，配合可开关的右下角系统弹窗提示，连接或断开反馈立即可知。
- **场景化延迟预设 & 全屏游戏自动低延迟**：提供 **游戏 `120 ms` / 观影 `180 ms` / 听歌 `240 ms`（默认）/ 稳妥 `300 ms`** 四档一键切换，滑块/数字框支持 **0–2000 ms** 微调；在「设置」打开「全屏游戏自动低延迟」后，系统进入全屏游戏时自动无痕切至 `120 ms`，退出后恢复原有延迟配置。

---

### 4. 逐程序混音台与十段均衡器
- 在「声音路由」页顶部直接选择任意发声程序并切换 **「即时生效」** 或 **「点击应用」**。
- **独立输出目标**：单独将音乐播放器送往 HomePod，游戏语音继续走耳机或扬声器，支持跟随系统、HomePod（断开回落扬声器）及指定音频端点。
- **十段 Biquad 均衡器**：内置 **平直、低音增强、人声突出、明亮高音、柔和高音、低音收敛** 6 组曲线，支持直观的「低音 / 人声 / 高音」三段曲线拖拽与 **前置增益 + `32Hz–16kHz` 十段 ±12 dB** 精调，并提供电平防失真余量提示与一键降增益。仅当存在实际增益变化且程序发声时才运行滤波。

---

### 5. 音画同步校准与浏览器伴侣扩展
无线传输天然存在百毫秒级音频缓冲延迟，WinPod 通过两套工具链把它拉齐：

1. **内置声学节拍校准器**：在「播放」或「设置」点开 **音画校准**，通过连续双缓冲 `winmm` `waveOut` 音频流发出相位锁定的 44.1 kHz 节拍脉冲与视觉闪动方框对齐手感，实测得到精准偏移毫秒值；支持一键复制适配 **PotPlayer / mpv** 的延迟参数。
2. **本机桥接 + 浏览器伴侣扩展（Chrome / Edge MV3）**：WinPod 宿主自动开启只读本地状态接口 `http://127.0.0.1:47891/status`。安装安装包内自带的 [BrowserExtension](BrowserExtension/README.md) 扩展后，在连接 HomePod 观看 **YouTube、Bilibili（支持普通播放器与 `<bwp-video>` Shadow DOM / WebGL）、Twitch** 等 HTML5 网页视频时，扩展会自动读取校准值或当前延迟，动态缓冲画面帧以实现网页音画同步；网页内可随时按 `Alt + [` / `Alt + ]` 按 `10 ms` 微调偏移。
   > 注：受浏览器与版权保护机制限制，Netflix、Disney+ 等启用硬件 DRM 的加密视频流不允许扩展截取画面帧，扩展会自动跳过并保持原样播放。

---

### 6. 自动化管理、立体声对与传输诊断
- **开机自启、自动连回与定时静音断开**：支持登录 Windows 时后台静默启动、发现上次连接的音箱时自动静默连回（占用时自动避让），以及连续静音 `1–240` 分钟自动断开（支持全天候或自定义生效时段，含跨午夜时段如 `23:00–07:00`）。
- **多台 HomePod 立体声组合**：自动汇总 Apple「家庭」已配对立体声组，也支持在「设备」页手动将局域网任意两台独立音箱组合成立体声对并统一调度传输与音量。
- **实时遥测与路由自愈**：代理/TUN 网卡切换时自动探测新路径并无缝重连；「运行记录」页顶部展示 3 列实时遥测卡（采集到发送 p95、网络反馈 RTT、欠载/过期包计数）和近 5 分钟走势图，支持一键「标记卡顿」并导出中文运行日志。

---

## 🚀 快速上手

1. **下载免安装便携版**：前往 [v0.2.0 Release 页面](https://github.com/aerheriusnovus-del/WinPod/releases/tag/v0.2.0) 下载 **`WinPod-0.2.0-win-x64.zip`**。
   > `v0.2.0` 发布包已自包含 .NET 10 与 Windows App SDK 1.8 运行时，Windows 11 x64 系统**无需额外安装任何运行库**，右键「全部解压」即可运行。
2. **声卡准备（可选）**：
   - 想立刻试听：无需装任何驱动，直接运行，WinPod 会采用免虚拟声卡直连并自动静音电脑本地扬声器。
   - 想启用逐程序 10 段均衡器或系统声卡无缝切换：安装 1 套基础版 [VB-CABLE 驱动](https://vb-audio.com/Cable/) 并重启即可（详见 [中文安装指南](INSTALL.zh-CN.md)）。
3. **启动并连接**：双击 `WinPod.exe`，在「设备」页选好局域网内的 HomePod（或手动添加 IPv4 地址、组合立体声对）点击连接，首次使用按音箱提示输入 PIN 配对即可播放。
4. **加载浏览器同步扩展（可选）**：打开 Chrome/Edge 的扩展管理页，启用「开发人员模式」，点击「加载解压缩的扩展」并选择程序根目录下的 `BrowserExtension` 文件夹（可在 WinPod「设置 → 音画同步校准与浏览器伴侣 → 扩展目录」一键打开）。

---

## ⌨️ 快捷键与操作速查

| 快捷键 / 入口 | 功能 | 自定义方式 |
| --- | --- | --- |
| **`Ctrl + Alt + H`** | 全局一键连接 / 断开 HomePod | 「设置 → 快捷键与提示」点击录制，支持清除 |
| **`Ctrl + Alt + W`** | 全局呼出 / 聚焦 WinPod 主窗口 | 同上 |
| **系统音量键 / 托盘音量** | 实时调节 HomePod 硬件音量与静音 | 连接后自动同步接管 |
| **`Alt + [` / `Alt + ]`** | 网页观影时实时 `-10 ms` / `+10 ms` 微调画面延迟 | 已加载浏览器扩展的网页内有效 |
| **左键 / 右键托盘图标** | 左键打开主窗口；右键呼出快捷控制面板 | 关闭主窗口后托盘常驻，点「退出」彻底结束 |

---

## 🧱 项目架构

| 目录 | 技术栈 | 职责 |
| --- | --- | --- |
| `Engine/` | Rust | AirPlay 2 / HAP 配对与验证、RTSP 控制面、PTP 时钟、ALAC 实时编码、WASAPI 回环采集与多成员立体声调度 |
| `Native/` | C++17 (Win32 / COM / WASAPI) | `IPolicyConfig` 系统默认声卡与逐程序路由策略控制、`ProcessLoopback` 进程采集及十段 Biquad EQ 滤波（`WinPod.Audio.dll`） |
| `Core/` | C# (.NET 10) | 会话生命周期管理、设备模型、Windows 音量双向防冲突同步、本地化资源与单/免虚拟声卡纯路由决策逻辑 |
| `Host/` | C# (WinForms) | 单实例守护、全局热键、mDNS/DNS-SD 发现、网络路由监听、托盘高 DPI 浮层面板、只读 HTTP 桥接与 IPC 服务 |
| `UI/` | C# (WinUI 3 / Windows App SDK 1.8) | 按需拉起与回收的无边框 Fluent 2 界面进程、音画同步脉冲校准弹窗与主题色板管理 |
| `Shared/` | C# | 宿主与界面间共享的管道 IPC 协议与混音设置模型 |
| `BrowserExtension/` | JavaScript (MV3) | Chrome / Edge 浏览器画面帧滞后同步伴侣扩展 |
| `Tests/` | xUnit + PowerShell UI Automation | 托管单元测试、端到端宿主与 WinUI 窗口自动化冒烟校验 |

---

## 🛠️ 从源码构建与验证

环境要求：`.NET 10 x64 SDK`、Visual Studio 2022（「使用 C++ 的桌面开发」+ Windows SDK）、稳定版 `Rust MSVC x64` 工具链。

```powershell
# 标准开发构建（产物输出到 dist\，依赖本机已装的 Windows App Runtime 1.8）
pwsh -NoProfile -File .\build.ps1

# 打包完全自包含的免安装便携版（内置 .NET 与 Windows App SDK 运行时）
pwsh -NoProfile -File .\build.ps1 -Portable

# 同时创建桌面快捷方式（仅在输出到默认 dist\ 时生效）
pwsh -NoProfile -File .\build.ps1 -DesktopShortcut
```

`build.ps1` 还支持 `-SkipNative`（跳过 `WinPod.Audio.dll` 重编）、`-SkipEngine`（跳过 Rust 引擎重编）和 `-Output <路径>` 参数。用户运行配置、混音规则与独立 HAP 配对凭据默认存储在 `%LOCALAPPDATA%\WinPod`。

### 自动化测试

```powershell
# Rust 引擎单测与协议/重传契约测试（54 项通过，另 1 项 30 分钟长跑默认忽略）
cargo test --locked --manifest-path Engine\Cargo.toml

# .NET Core / 路由决策 / 音量同步等单元测试（113 项通过）
dotnet test Tests\WinPod.Tests.csproj -c Release

# WinUI 3 实机窗口 + 宿主管线隔离冒烟测试（需要桌面会话）
pwsh -NoProfile -File .\Tests\smoke.ps1 -WithWindow
```

详细自动化构建配置见 [.github/workflows/windows.yml](.github/workflows/windows.yml)。

---

## ❓ 常见问题（FAQ）

<details>
<summary><b>1. 我完全没装虚拟声卡，也能用 WinPod 吗？</b></summary>

可以。直接点击连接后，WinPod 会自动启用「免虚拟声卡直连」，在不修改 Windows 默认输出的前提下回环采集当前播放设备，并安全静音电脑本地扬声器；断开或退出时自动恢复原有静音与音量。
</details>

<details>
<summary><b>2. 为什么我只装了 VB-CABLE，在「声音路由」打开均衡器却提示缺少独立虚拟均衡通道？</b></summary>

WinPod 通过 `VB-Audio Virtual Cable` 自带的第二个端点 **`CABLE In 16ch`** 进行逐程序 EQ 处理。请检查 Windows「设置 → 系统 → 声音 → 更多声音设置 → 播放」，确认 **`CABLE In 16ch`** 没有被手动禁用。
</details>

<details>
<summary><b>3. 浏览 B 站 / YouTube 时如何正确体验伴侣扩展的音画同步？</b></summary>

确保 WinPod 正在连接 HomePod 播放音频、浏览器扩展图标开启了当前站点的开关，并在 WinPod「设置 → 音画同步校准」里先做一次主观校准（或按 `Alt + [` / `Alt + ]` 微调至口型对齐）。Netflix、Disney+ 等受硬件 DRM 保护的网页无法延迟帧，扩展会自动跳过。
</details>

<details>
<summary><b>4. 开梯子或切换代理 TUN 网卡会断连吗？</b></summary>

WinPod 内置 `RouteWatch` 网络路由监测；当你切换 TUN 或路由器路由变化后，只要新的局域网路径可以访问到音箱，WinPod 会自动尝试重建或恢复会话；若代理规则拦截了局域网地址，建议将音箱网段设为直连。
</details>

---

## 📜 来源与开源许可

- WinPod 的 AirPlay 2 协议栈与音频引擎源自 [AirFlash](https://github.com/Ding-Kyoma/AirFlash) v0.2.11 的 WindowsMaster 定制分支，并针对桌面端做了延迟控制、占用检测、路由自愈与并发流修复。
- 逐程序进程回环采集参考微软 [Application Loopback Audio Capture 示例](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)，Windows 音频输出策略控制参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)。
- 本项目以 **GPL-3.0-or-later** 协议开源：见 [许可证全文](LICENSE) · [上游许可说明](Licenses/LICENSE) · [第三方声明](Licenses/ThirdPartyNotices.txt) · [音箱图片版权说明](Licenses/HomePod-images.txt)。

HomePod、HomePod mini 和 AirPlay 是 Apple Inc. 的注册商标。
