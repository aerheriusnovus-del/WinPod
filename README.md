# WinPod

<img src="Assets/WinPod.png" width="72" alt="WinPod">

把 Windows 11 的系统音频或单个应用的音频通过局域网 AirPlay 2 发送到 HomePod，并直接使用键盘音量键和任务栏调节音箱音量。

[下载 v0.3.1 一键安装版（Windows x64）](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.3.1/WinPod-Setup-0.3.1-x64.exe) · [便携 ZIP 版](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.3.1/WinPod-Portable-0.3.1-x64.zip) · [全部 Releases](https://github.com/aerheriusnovus-del/WinPod/releases) · [中文安装指南](INSTALL.zh-CN.md) · [浏览器同步扩展](BrowserExtension/README.md)

WinPod 由四个部分组成：Rust 音频引擎负责 HAP/AirPlay 2 配对认证、ALAC 编码、PTP 时钟同步与 WASAPI 回环采集；C++ 原生库负责系统输出设备切换、进程回环采集和十段 Biquad 滤波；WinForms 托盘宿主常驻后台管理会话与音量监听（空闲私有内存约 16 MiB）；WinUI 3 主窗口按需启动，关闭后不影响后台播放。

## v0.3.1 更新内容

- **全局调节条支持鼠标滚轮**：主窗口音量（步进 `2`）、目标延迟（步进 `10 ms`）、程序音量（步进 `2`）、简易/详细均衡器（步进 `0.5 dB`）、音画校准偏移滑块（步进 `5 ms`）及托盘弹窗音量条（步进 `2`）均支持悬停滚轮微调，并阻止外层页面误滚动。
- **窄窗口侧边栏对齐与选中态优化**：修复窄窗（`64 px` 图标栏）模式下 Logo、导航图标、分割线与状态指示点未居中的问题；重新设计 `ListViewItem` 圆角高亮背景、细边框与左侧指示条，图标与文字随悬停/选中联动提亮，宽窄窗口均完整无裁切。
- **设置页即时生效**：移除底部「保存设置」栏与音频页「保存默认输出」按钮，所有常规、音频、场景开关与下拉选项切换后立即应用并同步宿主状态（含请求合并、轮询保护及失败自动回滚）。
- **全局字体与字号体系统一**：统一使用 `Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI` 字族与协调的字号层级，移除界面标签与图表坐标轴中的混用等宽字体，数值读数统一采用 `Tabular` 等宽数字对齐。

### v0.3.0 重点更新

- **一键安装版与生命周期加固**：内置 `.NET 10` 与 `Windows App SDK 1.8` 运行时与专用下载图标，支持标准卸载、同版本防重复安装、高版本防降级提醒与欢迎页在线更新检查；卸载旧版延迟到用户确认继续安装后才执行，中途取消不再丢失原安装，退出进程时限定当前用户会话与安装目录并优先通过 IPC 优雅断开恢复音量。
- **Windows 11 界面与布局焕新**：采用中性深灰三段式桌面布局（播放 / 混音台 / 运行记录），微间距卡片与紧凑音量滑块，侧边栏随窗口宽度自适应折叠，支持深浅主题切换。
- **WASAPI 冲突防护与热插拔恢复**：自动识别并规避同驱动 VB-Audio 虚拟声卡的 `0x8889000A` 回环占用冲突；支持播放设备拔出/禁用后的音量与默认输出回退恢复；Rust 音频引擎补充采集格式边界校验、取消联动与超时防卡死处理，消除编译警告。
- **浏览器桥接安全与扩展升级**：本地状态接口 `127.0.0.1:47891/status` 严格校验 `Host` 与扩展 Origin（移除通配 CORS `*`），增加请求头大小/行数与并发上限；Chrome / Edge MV3 扩展（`v1.2.0`）修复休眠唤醒回跳 `0 ms`，优化高频弹幕/评论场景下的 DOM 监听与每帧渲染性能。
- **更新检查与自动化测试体系**：`UpdateChecker` 支持完整 SemVer 2.0 预发布版本排序、HEAD 失败回退 API、限流/草稿提示与可信 URL 校验；新增 `BrowserBridgeTests`、`InstallerTests.ps1` 及 GitHub Actions CI 工作流（含 Native C++ DSP、Rust 短时压测、.NET 单测、安装包与便携包构建及 SHA256 校验）。

## 安装与运行环境

- **系统要求**：Windows 11 x64（逐程序进程回环采集需要 Windows 内部版本 20348 及以上）。
- **一键安装版（推荐）**：下载 [WinPod-Setup-0.3.1-x64.exe](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.3.1/WinPod-Setup-0.3.1-x64.exe)（同页提供 `.sha256` 与 `SHA256SUMS.txt` 校验），已内置 `.NET 10` 与 `Windows App SDK 1.8` 运行时与专用下载图标，自带标准系统卸载程序；安装前会自动检测已有版本并保留个人配置。首次运行若遇 Windows SmartScreen 提示「Windows 已保护你的电脑」，点击 **「更多信息 → 仍要运行」**（详细步骤见 [INSTALL.zh-CN.md](INSTALL.zh-CN.md)）。
- **免安装便携包**：下载 [WinPod-Portable-0.3.1-x64.zip](https://github.com/aerheriusnovus-del/WinPod/releases/download/v0.3.1/WinPod-Portable-0.3.1-x64.zip)（使用 `Build-Installer.ps1 -BuildPortableZip` 构建，同样包含完整运行时），完整解压后运行 `WinPod.exe`（移动位置时请保留整个文件夹）。
- **声卡准备**：
  - **免虚拟声卡直连**：不安装任何虚拟声卡也能使用。连接时保持 Windows 当前默认输出不变，直接回环采集该物理输出设备，同时将电脑本地扬声器静音；断开或异常退出后恢复原有的音量与静音状态。
  - **单套 VB-CABLE + 直连模式（开启逐程序 EQ）**：安装 1 套基础版 [VB-CABLE](https://vb-audio.com/Cable/) 并在「设置 → 音频」保持直连模式（不将默认输出切给 `CABLE Input`），即可把 VB-CABLE 作为独立干声中转启用逐程序十段均衡器。
  - **双虚拟声卡（默认输出切换 + 逐程序 EQ）**：若希望连接时自动把 Windows 默认输出切到虚拟声卡（如 `CABLE Input`）并同时启用逐程序均衡器，主采集与均衡中转需要两套不同的虚拟声卡驱动（例如 **VB-CABLE + Hi-Fi Cable**），以避免同驱动端口下出现 WASAPI 回环占用冲突（`0x8889000A`）。

## 主要功能

### 连接管理与智能避让

- **设备发现与立体声对**：通过 DNS-SD 自动发现局域网内的 HomePod、HomePod mini 及 Apple 家庭已配对立体声组，也支持通过「播放」页工具栏的「管理」菜单手动添加 IPv4 设备（默认端口 `7000`）或将任意两台在线音箱组合为立体声对（需要两台成员同时在线方可连接或配对）。
- **音箱占用检测**：建立流前检查音箱的 mDNS `flags` 与 RTSP `/info` 状态位。若检测到其他设备正在播放，开启「音箱占用自动避让」后会暂停连接并在主窗口询问是否接管，避免直接打断现有播放；本机主动断开后 20 秒内重连不触发该提示。
- **路由变化自愈**：开启「网络变化后自动重连」时，后台持续监测到目标音箱的本地源 IP 路径变化，切换代理 TUN 或路由器路由恢复后自动重连。

### 延迟控制与游戏场景

- **缓冲延迟调节**：内置四档预设——游戏 `120 ms`、观影 `180 ms`、听歌 `240 ms`（首次默认）和稳妥 `300 ms`，也支持通过滑块或数字框设定 `0–2000 ms`。需要注意，此处设定的是发送端缓冲目标，实际入耳延迟仍受无线网络与 HomePod 自身缓冲影响。
- **全屏游戏自动低延迟**：开启后通过系统通知状态（`SHQueryUserNotificationState`）监测全屏 Direct3D 游戏；若当前目标延迟高于 `120 ms`，会在内存中临时切至 `120 ms`，退出全屏或断开后恢复原设定，不改写已保存的延迟配置。

### 声音路由与逐程序十段均衡

- **应用混音台**：在「混音台」页刷新并选中正在发声的程序，可单独为其指定输出目标（跟随 Windows 默认输出、HomePod 断开时切换回扬声器、电脑扬声器或具体音频端点）及独立音量百分比，支持修改后「即时生效」或「点击应用」。部分应用只在重新打开音频流后响应 Windows 路由策略。
- **逐程序均衡器**：支持仅对指定程序的声音做均衡处理，包含平直、低音增强、人声突出、明亮高音、柔和高音、低音收敛 6 组曲线，可在「简易（低音 / 人声 / 高音三段曲线）」与「详细（前置增益 + 32 Hz 至 16 kHz 十段 ±12 dB）」间切换，并提供电平余量提示与一键降前置增益。有实际增益调整的程序在发声时才运行滤波线程。

### 音画同步校准与浏览器扩展

- **声学脉冲校准器**：在「播放」或「设置」打开「校准…」，窗口通过连续双缓冲 `winmm` `waveOut`（44.1 kHz 立体声 PCM）输出与视觉方块同步的脉冲节拍，帮助对照音画差值并记录自定义偏移（`0–2000 ms`），同时支持一键复制对应的 PotPlayer 同步偏移值与 mpv `--audio-delay` 参数。
- **Chrome / Edge 伴侣扩展**：WinPod 宿主仅在 `127.0.0.1:47891/status` 提供只读的本地状态接口（严格限制 `Host` 头防 DNS 重绑定，仅向浏览器扩展来源 `chrome-extension://` / `extension://` / `moz-extension://` 开放跨域读取，拒绝普通网站访问）。按照 [BrowserExtension/README.md](BrowserExtension/README.md) 加载压缩包内的 `BrowserExtension` 文件夹后，连接 HomePod 播放 YouTube、Bilibili（包括 `<bwp-video>` Shadow DOM 与 WebGL 画面）或常规 HTML5 `<video>` 视频时，扩展会自动读取校准偏移（未校准时跟随目标延迟），通过帧缓冲滞后画面来对齐声音，网页内可用 `Alt + [` / `Alt + ]` 按 `10 ms` 微调。Netflix、Disney+ 等启用硬件 DRM 版权保护的视频无法读取帧数据，扩展会自动跳过。

### 后台自动化与界面控制

- **开机与休眠管理**：支持开机静默启动到托盘（`--tray`）、启动发现上次使用的音箱后自动连回（受占用避让规则约束），以及「定时静音自动断开」（连续无声 `1–240` 分钟后自动断开，可限定每日生效时段并支持跨午夜，如 `23:00–07:00`）。
- **主窗口、更新与快捷键**：WinUI 3 界面采用无边框原生标题栏与 4 页式结构（播放 / 混音台 / 运行记录 / 设置），侧边栏在窄窗口下自动收起为图标栏，展示对应型号配色的 HomePod 实拍图并支持深浅主题切换；「设置 → 常规 → 关于与更新」支持随时检查 GitHub 最新版本。全局快捷键默认为 `Ctrl + Alt + H`（连接/断开，带托盘脉冲动画与可开关系统气泡提示）与 `Ctrl + Alt + W`（呼出主窗口），可在「设置」重新录制或清除。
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
| `Installer/` | Inno Setup 6 | 一键安装 / 卸载脚本及简体中文语言包 |
| `Tests/` | xUnit / PowerShell | 托管单元测试与基于 UI Automation 的窗口冒烟脚本 |

## 从源码构建与验证

需要 `.NET 10 x64 SDK`、Visual Studio 2022（「使用 C++ 的桌面开发」与 Windows SDK）以及稳定版 `Rust MSVC x64` 工具链。在项目根目录运行：

```powershell
# 开发构建（产物位于 dist\，依赖本机已安装的 .NET 10 与 Windows App Runtime 1.8）
pwsh -NoProfile -File .\build.ps1

# 自包含便携构建（内置 .NET 10 与 Windows App SDK 运行时）
pwsh -NoProfile -File .\build.ps1 -Portable

# 生成一键安装程序与便携 ZIP + SHA256（产物位于 dist-installer\）
pwsh -NoProfile -File .\Build-Installer.ps1 -BuildPortableZip

# 若通过自定义目录部署后需手动同步桌面「WinPod.lnk」快捷方式
pwsh -NoProfile -File .\Sync-DesktopShortcut.ps1
```

`build.ps1` 还支持 `-SkipNative`、`-SkipEngine` 与 `-Output <目录>`（输出到默认 `dist\` 目录时会自动执行 `Sync-DesktopShortcut.ps1` 校验桌面快捷方式）。运行期配置、混音规则与配对资料保存在 `%LOCALAPPDATA%\WinPod`。

```powershell
# Rust 引擎单测与契约测试
cargo test --locked --manifest-path Engine\Cargo.toml

# Rust 本地回环长跑压测（默认 30 分钟；可用 WINPOD_SOAK_SECONDS 指定短时压测秒数）
$env:WINPOD_SOAK_SECONDS = '5'
cargo test --locked --manifest-path Engine\Cargo.toml --test soak -- --ignored --nocapture

# 托管单元测试（Core、UpdateChecker、BrowserBridge、StudioRouting 等）
dotnet test Tests\WinPod.Tests.csproj -c Release

# 安装包版本一致性、SHA256、脚本静态检查与隔离 IPC 退出校验（CI 中可追加 -RunSandboxInstall）
pwsh -NoProfile -File .\Tests\InstallerTests.ps1 -StagingDir Installer\staging -RequirePortableZip

# 宿主管线与 WinUI 3 窗口隔离冒烟测试（需要已登录的 Windows 桌面）
pwsh -NoProfile -File .\Tests\smoke.ps1 -WithWindow
```

自动构建配置见 [.github/workflows/windows.yml](.github/workflows/windows.yml)。

## 真机与 HomePod 实机验证清单

以下项目依赖真实 Windows 11 音频硬件、用户交互桌面或局域网 HomePod 实体设备，无法在无外设的 CI 环境中完全覆盖，建议发布前在实机完成一次核验：

1. **真机安装与升级生命周期**：首次双击 `WinPod-Setup-*-x64.exe` 安装、已安装同版本重装提示、取消安装不误删旧版、后台正在串流时触发覆盖升级或卸载（确认安全恢复系统输出与音量）、勾选/取消清理 `%LOCALAPPDATA%\WinPod`。
2. **HomePod 配对与 AirPlay 2 播放**：PIN 码配对、立体声对双成员同步、设备占用避让与强制接管、断开/异常退出后本地扬声器音量与静音恢复。
3. **WASAPI 与逐程序 EQ**：拔插/禁用当前播放设备、切换 Windows 默认输出、单套 VB-CABLE 直连 EQ、VB-CABLE + Hi-Fi Cable 双虚拟声卡切换无 `0x8889000A` 冲突。
4. **网络与浏览器扩展**：切换代理 / TUN 网卡后自动重连、Chrome/Edge 加载 `BrowserExtension` 后在 YouTube / Bilibili / Twitch 验证音画同步与 `Alt + [` / `Alt + ]` 微调及休眠唤醒恢复。

## 常见问题

**1. 没装虚拟声卡时为什么打开「均衡器」是灰色的？**  
逐程序均衡需要一个独立的虚拟播放端点作为干声中转输入，避免与 HomePod 采集端点或本地扬声器混叠形成自激回环。如果只使用免虚拟声卡直连且电脑里没有 VB-CABLE，该功能会自动禁用；安装单套 VB-CABLE 后即可启用。

**2. 只装了一套 VB-CABLE，为什么均衡器有时仍提示缺少独立通道或出现冲突？**  
在 Windows WASAPI 下，同一个虚拟声卡驱动的多个端点不能同时一边作为「连接后默认输出采集端」、一边作为「逐程序均衡器回环总线」，否则会引发 `0x8889000A`（设备正被占用）冲突。如需同时使用「切换默认输出」和「逐程序 EQ」，请加装一套独立虚拟声卡（如 VB-CABLE + Hi-Fi Cable）；若只装了一套 VB-CABLE，可在「设置 → 音频」把连接后默认输出改回直连，让 VB-CABLE 专职负责逐程序均衡中转。同时请在 Windows「设置 → 系统 → 声音 → 更多声音设置 → 播放」中确认相关虚拟端点未被禁用。

**3. 切换代理或 TUN 网卡后断连或无法重连怎么办？**  
WinPod 会监听本地到音箱 IP 的网络路径变化并尝试重连；若代理规则把局域网网段或 mDNS 流量接入隧道，请将局域网 IP 段设为直连。

## 来源与许可

WinPod 的音频核心与 Rust 引擎源于 [AirFlash](https://github.com/Ding-Kyoma/AirFlash) v0.2.11 的 WindowsMaster 定制分支；逐程序回环采集参考微软 [Application Loopback 示例](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)，输出设备策略接口参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)。

本项目基于 **GPL-3.0-or-later** 发布：[Licenses/LICENSE](Licenses/LICENSE) · [Licenses/LICENSE-GPLv3](Licenses/LICENSE-GPLv3) · [Licenses/ThirdPartyNotices.txt](Licenses/ThirdPartyNotices.txt) · [Licenses/HomePod-images.txt](Licenses/HomePod-images.txt)。HomePod、HomePod mini 与 AirPlay 是 Apple Inc. 的商标。
