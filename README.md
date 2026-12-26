# AirToss

<img src="Assets/AirToss.png" width="72" alt="AirToss">

> **更名说明**：本项目原名 **WinPod**，自 **`v0.5.0`** 起正式更名为 **AirToss**。历史安装包 `v0.1.0`–`v0.4.0`（`WinPod-*`）为旧名称归档版本；安装新版 `AirToss-Setup-0.5.0-x64.exe` 时会自动识别本机的旧名称 `WinPod` 并提示替换卸载，同时完整保留并自动迁移 `%LOCALAPPDATA%\WinPod` 中的个人配置、均衡器规则与 HomePod 配对凭据到 `%LOCALAPPDATA%\AirToss`。

AirToss 是一个面向 Windows 11 的开源工具，可以把系统音频或指定应用的音频通过局域网 AirPlay 2 发送到 HomePod，并支持 Windows 音量键、逐程序路由、均衡器、音画校准和浏览器视频同步。

部分功能依赖 Windows 内部版本、音频设备、虚拟声卡、浏览器和局域网环境。

**当前版本：`v0.5.0`** · **平台：Windows 11 x64** · **许可：GPL-3.0-or-later**

[下载 v0.5.0 一键安装版（x64）](https://github.com/aerheriusnovus-del/AirToss/releases/download/v0.5.0/AirToss-Setup-0.5.0-x64.exe) · [便携 ZIP 版](https://github.com/aerheriusnovus-del/AirToss/releases/download/v0.5.0/AirToss-Portable-0.5.0-x64.zip) · [全部 Releases](https://github.com/aerheriusnovus-del/AirToss/releases) · [中文安装指南](INSTALL.zh-CN.md) · [浏览器同步扩展](BrowserExtension/README.md)

| 功能 | 用户能得到什么 |
| --- | --- |
| 系统音频发送 | 把 Windows 声音发送到局域网 HomePod / HomePod mini 或立体声对 |
| 指定应用路由 | 为音乐、游戏、浏览器等程序分别选择输出设备 |
| 逐程序 EQ | 单独调整某个程序的低音、人声、高音或十段频点 |
| 音量键控制 | 用键盘音量键和任务栏音量条调节 HomePod 硬件音量与静音 |
| 音画校准 | 用节拍校准工具测量和记录偏移，并导出 PotPlayer / mpv 参数 |
| 浏览器扩展 | 在 Chrome / Edge 中延迟普通网页视频画面以配合无线音频 |
| 自动恢复 | 网络路径变化、设备拔插或短暂波动后尝试重连与恢复 |
| 托盘后台 | 关闭主窗口后继续保持连接与快捷操作 |
| 安装器与便携包 | 提供内置运行时的一键安装、卸载、覆盖升级与便携 ZIP |
| 运行诊断 | 查看采集、网络反馈、RTT、欠载与过期包趋势并导出文本 |

## 适合谁使用

- 想把 Windows 11 桌面声音（音乐、视频、日常提示音）发送到 HomePod 或 HomePod mini 的用户。
- 希望继续使用键盘音量键、任务栏音量条控制 HomePod 音量的用户。
- 需要给单个程序单独做输出路由或十段均衡器调整的进阶用户。
- 经常在浏览器看 Bilibili、YouTube 等视频，希望缓解无线音频滞后导致的音画不同步的用户。

## 主要功能

以下状态标记说明每项能力的实际落地与验证范围：`已实现`、`需要额外配置`、`依赖真实设备`、`仅在 CI 中验证`、`已知限制`、`尚未充分验证`。

### 系统音频发送

- **系统与指定应用音频发送**（`已实现` / `依赖真实设备`）：通过局域网 AirPlay 2 将 Windows 回环采集到的音频发送到 HomePod 或 HomePod mini（支持 `44.1 kHz` / `48 kHz`）。
- **设备发现与手动添加**（`已实现` / `依赖真实设备`）：通过 Windows DNS-SD（mDNS）自动发现 `_airplay._tcp.local` 与 `_raop._tcp.local` 服务，支持按冷却与退避策略解析并自动取消超时请求；也支持手动输入 IPv4 地址和端口（默认 `7000`）。
- **单音箱与立体声对**（`已实现` / `依赖真实设备` / `尚未充分验证`）：可识别 Apple 家庭已配对的立体声组，也支持把两台在线独立音箱组合为自定义立体声对（需要两台成员同时在线）。自 `v0.4.0` 起，拥有唯一主音箱（leader）的完整立体声组已解除 `windowsMaster` 音量/静音就绪拦截；该路径已通过单元测试，但真实双 HomePod 联调仍需实机验证。
- **连接、断开与恢复**（`已实现` / `依赖真实设备`）：断开时恢复本地输出和音量；遇到反馈超时或对端断开等故障时，跳过对已失效套接字的阻塞 `TEARDOWN`，更快进入重连流程。

### 声音路由与混音台

- **免虚拟声卡直连模式**（`已实现`）：无需安装虚拟声卡，保持 Windows 当前默认输出不变，直接回环采集当前物理输出设备并将本地扬声器静音；断开或退出后恢复原有音量和静音状态。
- **默认输出切换与本地回退**（`已实现` / `需要额外配置`）：若安装虚拟声卡并启用切换模式，连接时把 Windows 默认输出切换到虚拟声卡，断开或异常恢复后切回本地扬声器；目标设备拔出或禁用时尝试回退到可用扬声器。
- **逐程序路由与独立音量**（`已实现`）：在「混音台」为单个程序指定输出目标（跟随 Windows 默认输出、HomePod 断开时切换回扬声器、电脑扬声器或具体音频端点）和独立音量（`0–100`），支持即时生效或手动应用；当没有生效中的自定义路由/音量/EQ 规则时，后台自动停止 1.5 秒会话轮询。
- **同驱动虚拟声卡冲突防护**（`已实现` / `已知限制`）：自动识别 VB-Audio 系列驱动并避免同一套驱动同时承担「默认输出采集端」与「均衡器回环总线」，防止出现 WASAPI `0x8889000A`（设备正被占用）冲突。

### 逐程序均衡器

- **简易三段与十段均衡**（`已实现` / `需要额外配置`）：包含 6 组预设曲线（平直、低音增强、人声突出、明亮高音、柔和高音、低音收敛），支持在「简易（低音 / 人声 / 高音）」和「详细（前置增益 + `32 Hz` 至 `16 kHz` 十段 `±12 dB`）」间切换，并提供电平余量提示。
- **按需启用与 DSP 处理**（`已实现` / `仅在 CI 中验证`）：仅对已启用均衡且有实际增益变化的发声程序启动独立进程回环与滤波线程。Native C++ DSP 使用 4 点 Catmull-Rom 立方插值 `DriftBuffer` 处理跨时钟漂移，以及 192 帧（48 kHz 下约 4.0 ms）前瞻立体声峰值限制器（门限 `0.9885`，约 `-0.1 dBFS`）。
- **虚拟声卡条件与不可用表现**（`需要额外配置` / `已知限制`）：没有可用独立虚拟声卡端点时，界面会禁用均衡器并提示原因；当配置写盘失败时，`SetRule` 通过事务回滚同时恢复配置状态与已复用滤波器的增益系数（写盘失败路径通过单测验证，尚未做实机磁盘满注入测试）。

### 延迟、音质处理与音画校准

- **目标延迟调节**（`已实现`）：提供四档发送端缓冲目标预设——游戏 `120 ms`、观影 `180 ms`、听歌 `240 ms`（首次默认）、稳妥 `300 ms`，滑块/输入框/滚轮支持 `0–2000 ms`（延迟调节滚轮步进为 `1 ms`）。**注意**：这里设置的是发送端缓冲目标，实际声学延迟仍受无线网络、HomePod 内部缓冲、Windows 音频设备和虚拟声卡影响。
- **全屏游戏自动低延迟**（`已实现` / `依赖真实设备`）：通过 `SHQueryUserNotificationState` 检测全屏 Direct3D 游戏；若当前目标延迟高于 `120 ms`，会在内存中临时切换到 `120 ms`，退出全屏或断开后恢复原设定，不改写已保存配置。
- **音质链路处理**（`已实现`）：Rust 引擎采用 128-tap `SincFixedIn`（`f_cutoff = 0.945`、`oversampling_factor = 256`、`BlackmanHarris2` 窗）重采样、ITU 风格多声道（1–8 声道）下混立体声、`0.98` 以上 `C1` 平滑软限幅、非静音 1-LSB TPDF 抖动，以及欠载/恢复时的 32 帧淡入淡出。启动推流前仅裁剪超出目标水位的预热帧（`trim_to_target`），避免旧时间戳触发启动欠载误报。
- **音画校准与播放器参数导出**（`已实现`）：内置双缓冲 `winmm waveOut` 节拍校准弹窗，范围与宿主统一为 `0–2000 ms`（滚轮步进 `1 ms`），可一键复制 `PotPlayer` 偏移值（`-<ms> ms`）和 `mpv` 参数（`--audio-delay=-<秒>`）。

### 浏览器视频同步扩展

- **Chrome / Edge MV3 扩展（`v1.4.0`）**（`已实现` / `需要额外配置`）：面向 YouTube、Bilibili（含 `<bwp-video>` Shadow DOM 与 WebGL 播放器）和常规 HTML5 `<video>`，通过缓存帧滞后画面来配合无线音频。
- **统一范围与微调**（`已实现`）：延迟与徽标上限统一为 `0–2000 ms`（与桌面端及校准器一致），网页内支持 `Alt + [` / `Alt + ]` 按 `10 ms` 微调。
- **按需 WebGL Hook 与内存预算**（`已实现` / `尚未充分验证`）：Bilibili 的 `bilibili-webgl-hook.js` 会随同步开关、站点禁用和 AirToss 连接状态动态启用或还原 `HTMLCanvasElement.prototype.getContext`；视频帧队列受 `256 MiB` 页面总字节预算约束（多播放器按活跃数均分，单播放器下限 `32 MiB`），在较高延迟或高刷新率下自动降低捕获分辨率并按字节上限淘汰旧帧。真实浏览器下的 WebGL 帧率/显存占用仍需实机测量。
- **本地通信与 DRM 限制**（`已实现` / `已知限制`）：扩展仅访问 `http://127.0.0.1:47891/status`，宿主严格校验 `Host` 头与扩展 `Origin`（拒绝普通网页与通配 CORS `*`）。Netflix、Disney+ 等启用硬件 DRM 的视频无法读取帧数据，扩展会自动跳过。

### 后台自动化、托盘与快捷键

- **托盘常驻与关闭保护**（`已实现`）：关闭主窗口后托盘宿主继续运行，播放不中断；`v0.4.0` 引入 `PendingSaveCoalescer`，在关闭窗口前对防抖中的静音断开分钟数、常规/自动化设置与未提交延迟执行有界刷新（最多等待 `1.5 s`），降低关窗丢改动的风险。
- **自动化选项**（`已实现`）：支持开机静默启动到托盘（`--tray`）、发现上次音箱后自动连回、静音 `1–240` 分钟自动断开（支持每日时段及跨午夜，如 `23:00–07:00`）、音箱占用检测与自动避让（基于 mDNS `flags` 与 RTSP `/info`，本机断开 20 秒内重连不触发避让）。
- **路由变化自愈**（`已实现` / `需要额外配置`）：监听到目标音箱 IP 的本地源路径变化，在切换代理 TUN 或网络恢复后尝试重连；若代理规则接管了局域网或 mDNS 流量，请将局域网网段设为直连。
- **全局快捷键**（`已实现`）：默认 `Ctrl + Alt + H`（连接/断开）与 `Ctrl + Alt + W`（打开/前置主窗口），支持在设置页改键或清除。

### 运行记录与诊断

- **事件与指标采样**（`已实现`）：保留最近 160 条事件与 300 个 1 Hz 采样（本地采集到发送 `p95`、网络反馈 RTT、采集欠载与过期包计数）。
- **走势图选项**（`已实现`）：支持选择顶部指标（P95 / 实时 / 平均 / 抖动）、纵轴缩放（智能 / 对数 / 线性）、时间窗口（1 / 3 / 5 分钟）与曲线系列（全部 / 本地 / 网络），并绘制 P95 参考虚线。
- **卡顿标记与导出**（`已实现`）：支持一键添加「听到卡顿」时间标记，以及导出 `.txt` 诊断文本。

## 使用模式选择

| 使用模式 | 能做什么 | 需要什么 | 逐程序 EQ | 主要限制 |
| --- | --- | --- | --- | --- |
| 免虚拟声卡直连 | 系统音频发送到 HomePod，自动静音本地扬声器 | Windows 11、HomePod、同一局域网 | 不可用 | 无法在无虚拟声卡时启用逐程序 EQ |
| 单套 VB-CABLE + 直连模式 | 发送系统音频，同时把 VB-CABLE 专职作为 EQ 总线 | 1 套基础版 [VB-CABLE](https://vb-audio.com/Cable/)，音频设置保持直连 | 可用 | 若把系统默认输出也切到 `CABLE Input`，会触发同驱动占用冲突 |
| 双虚拟声卡 | 同时使用「切换默认输出」与「逐程序 EQ」 | 两套独立虚拟声卡驱动（如 VB-CABLE + Hi-Fi Cable） | 可用 | 需要额外安装和重启驱动，配置较复杂 |
| 浏览器同步扩展 | 延迟普通网页视频画面以配合 HomePod 音频 | Chrome 或 Edge，手动加载 `BrowserExtension/` | 不适用 | DRM 视频无法读取帧数据；高延迟/高刷会降分辨率控内存 |

## 快速开始

1. 从 [GitHub Releases](https://github.com/aerheriusnovus-del/AirToss/releases) 下载 `AirToss-Setup-0.5.0-x64.exe`（推荐）或便携包 `AirToss-Portable-0.5.0-x64.zip`。
2. 确认 Windows 电脑与 HomePod 位于**同一局域网**。
3. 启动 AirToss（若本机装有旧名称 `WinPod`，安装器会提示自动替换并保留配置）。
4. 在「播放」页选择自动发现的音箱，或通过「管理」手动填写 IPv4 地址和端口（默认 `7000`）。
5. 默认即可使用免虚拟声卡直连模式；如需逐程序 EQ，按需安装虚拟声卡并在「设置 → 音频」确认。
6. 点击「连接」，等待首次音量确认后即可使用键盘音量键或滑块控制音量。
7. 按需打开「混音台」、逐程序「均衡器」、音画「校准…」或加载浏览器同步扩展。

**首次使用常见排查点：**

- **搜不到 HomePod**：检查电脑和音箱是否在同一局域网/子网、路由器是否开启 AP 隔离，或手动输入 IPv4 地址添加。
- **开了代理 / TUN 后断连或搜不到设备**：检查代理软件是否劫持了 `192.168.0.0/16`、`10.0.0.0/8` 或 `224.0.0.251`（mDNS）流量，建议将其设为直连。
- **虚拟声卡端点找不到或 EQ 灰显**：在 Windows「声音 → 更多声音设置 → 播放」确认虚拟端点已启用；单套 VB-CABLE 不要同时承担默认输出切换和 EQ 总线。
- **Windows SmartScreen 蓝底提示**：个人开源构建暂未购买商业代码签名证书，点击 **「更多信息 → 仍要运行」**（详见 [INSTALL.zh-CN.md](INSTALL.zh-CN.md)）。
- **源码开发构建打不开界面**：普通 `build.ps1` 构建依赖本机已安装的 `.NET 10` 与 `Windows App Runtime 1.8`；分发或自包含运行请使用 `-Portable`。
- **防火墙拦截**：确保允许 `airtoss-engine.exe` 在局域网内进行 TCP/UDP 通信（含 RTP/RTSP 与 PTP 端口 `319` / `320`）。

## 系统要求

- **操作系统**：Windows 11 x64（逐程序进程回环采集 `PROCESS_LOOPBACK` 需要 Windows 内部版本 `20348` 及以上）。
- **网络**：与 HomePod / HomePod mini 位于同一局域网，UDP 端口 `319` / `320`（PTP）未被本机其他程序占用。
- **运行库**：一键安装版与便携 ZIP 版已内置 `.NET 10` 与 `Windows App SDK 1.8` 运行时；仅运行非自包含开发构建时需要本机安装对应运行时。
- **可选组件**：[VB-CABLE](https://vb-audio.com/Cable/) / Hi-Fi Cable（仅逐程序 EQ 或默认输出切换模式需要）；Chrome 或 Edge（仅网页视频同步需要）。

## 安装与卸载

- **一键安装版**：默认安装到当前用户目录 `%LOCALAPPDATA%\Programs\AirToss`，无需管理员权限，创建桌面与开始菜单快捷方式及标准卸载项。
- **便携 ZIP 版**：完整解压到任意目录后运行 `AirToss.exe`（移动位置时请保留整个文件夹）。
- **升级、重装与防误删**：
  - 安装器会识别注册表中的已有版本，提示同版本重装或高版本降级风险。
  - 若检测到旧名称 `WinPod`，会明确提示其为历史旧名称并在进入安装阶段后静默卸载（保留配置与配对记录）。
  - 若选择先卸载旧版再重装，旧版卸载会延迟到用户确认继续安装阶段才执行；中途取消不会丢失原安装。
  - 覆盖安装或 `/KEEPDATA` 卸载会保留 `%LOCALAPPDATA%\AirToss` 中的个人配置、混音规则与配对凭据；首次启动会自动从 `%LOCALAPPDATA%\WinPod` 无损迁移已有数据；交互式卸载末尾可自行选择是否删除个人数据。
- **在线更新检查与校验**：`UpdateChecker`（安装器欢迎页与「设置 → 常规 → 关于与更新」）仅查询 GitHub Releases 页面/API 并打开可信 HTTPS 发布页，不执行静默下载或自动安装。Release 同时提供 `.sha256` 文件与 `SHA256SUMS.txt` 校验。

## 快捷键与本地接口

| 入口 / 快捷键 | 作用 | 说明 |
| --- | --- | --- |
| `Ctrl + Alt + H` | 连接或断开 HomePod | 全局可用，可在「设置」修改或清除 |
| `Ctrl + Alt + W` | 打开或前置主窗口 | 全局可用，可在「设置」修改或清除 |
| 系统音量键 / 任务栏音量 | 调节 HomePod 硬件音量与静音 | 连接并首次确认音箱音量后生效 |
| 托盘左键 / 右键 | 左键打开主窗口，右键打开快捷控制面板 | 关闭主窗口后后台常驻 |
| 鼠标滚轮悬停滑块 | 音量步进 `2`、延迟/校准步进 `1 ms`、EQ 步进 `0.5 dB` | 支持主窗口、托盘弹窗和校准器 |
| `Alt + [` / `Alt + ]` | 网页视频画面延迟 `-10 ms` / `+10 ms` | 加载 `BrowserExtension` 后的网页内 |
| `http://127.0.0.1:47891/status` | 只读状态接口（供扩展同步） | 仅监听回环，校验 `Host` 与扩展 `Origin` |

## 延迟、稳定性与网络说明

- AirToss 中的「目标延迟」指**发送端缓冲目标**，实际声学延迟由发送缓冲、无线传输、HomePod 接收缓冲和系统音频管线共同决定，需通过校准工具或声学方式测量。
- 无线环境对稳定性影响显著：HomePod mini 采用单天线 Wi-Fi 4（802.11n），如果被路由器自动切到 2.4 GHz 或信号较弱，容易出现高 RTT 抖动、丢包甚至短暂失联。若出现偶发卡顿，可尝试将目标延迟调至 `300 ms`（稳妥），并优先让 HomePod 和电脑处于信号较好的 5 GHz 局域网。
- AirToss 默认关闭实验性的 Windows `qWAVE`（WMM DSCP 标记），避免部分家用路由器或网卡限流引发抖动；如需自行测试，可在启动前设置环境变量 `AIRTOSS_ENABLE_QWAVE=1`（兼容旧变量 `WINPOD_ENABLE_QWAVE=1`）。

## 已知限制

- 仅支持 **Windows 11 x64**，不提供 macOS / Linux 版本或 Windows 32 位构建。
- 逐程序回环采集依赖 Windows 内部版本 `20348` 及以上。
- 逐程序 EQ 必须使用独立的虚拟音频总线；单套 VB-CABLE 不能同时作为默认输出采集端与 EQ 总线（否则触发 `0x8889000A` 冲突）。
- 启用硬件 DRM 保护的网页视频（如 Netflix、Disney+）无法被浏览器扩展读取帧数据。
- 实际延迟与断流恢复高度依赖局域网质量、路由器无线策略及 HomePod 自身缓冲，软件无法保证所有无线环境都无波动。
- 真实 HomePod 配对、立体声组音量/静音实机联调、硬件热插拔和 WebGL 真实网页性能无法在无外设的 GitHub Actions CI 中验证。
- 代理或 TUN 网卡若拦截局域网网段或 mDNS，可能导致发现失败或自动重连受阻。
- 部分桌面程序只有在重新打开自身音频流后才会应用 Windows 新分配的输出设备。

## 架构

| 目录 | 技术 | 职责 |
| --- | --- | --- |
| `Engine/` | Rust | AirPlay 2 / HAP 认证、RTSP、PTP 时钟、ALAC 编码、重采样与 WASAPI 采集传输 |
| `Native/` | C++17 | `AirToss.Audio.dll`：默认输出策略切换、进程回环采集、漂移缓冲与十段 Biquad EQ |
| `Core/` | C# (.NET 10) | 会话控制、发现冷却策略、设置与保存合并器、图像缩放、遥测统计、音量同步与路由模型 |
| `Host/` | C# (WinForms) | 单实例守护、托盘面板、mDNS 发现、全局热键、路由监测、混音管理、IPC 与 HTTP 桥接 |
| `UI/` | C# (WinUI 3) | 按需启动的主窗口、混音台、运行记录走势图与音画校准弹窗 |
| `Shared/` | C# | 宿主与 UI 共享的命名管道 IPC 协议、混音数据结构与更新检查器 |
| `BrowserExtension/` | JavaScript (MV3) | Chrome / Edge 网页视频帧延迟同步扩展 |
| `Installer/` | Inno Setup 6 | 一键安装、卸载、升级与简体中文语言包 |
| `Verification/` | C++17 | Native EQ 与 `DriftBuffer` 独立离线验证程序 |
| `Tests/` | xUnit / PowerShell / Node.js | 托管单元测试、安装器验证、构建脚本防护、扩展逻辑测试与桌面冒烟脚本 |

## 从源码构建

前置工具：`.NET 10 x64 SDK`、Visual Studio 2022（「使用 C++ 的桌面开发」与 Windows SDK）、稳定版 `Rust MSVC x64` 工具链。打包安装器还需 `Inno Setup 6`。

```powershell
# 开发构建（输出到 dist\，依赖本机已安装的 .NET 10 与 Windows App Runtime 1.8）
pwsh -NoProfile -File .\build.ps1

# 自包含便携构建（内置 .NET 10 与 Windows App SDK 1.8 运行时）
pwsh -NoProfile -File .\build.ps1 -Portable

# 构建一键安装程序 + 便携 ZIP + SHA256（输出到 dist-installer\）
pwsh -NoProfile -File .\Build-Installer.ps1 -BuildPortableZip

# 输出到默认 dist\ 后如需手动同步桌面快捷方式
pwsh -NoProfile -File .\Sync-DesktopShortcut.ps1
```

`build.ps1` 支持 `-SkipNative`、`-SkipEngine`、`-Output <目录>` 与 `-ForceCleanOutput`。自 `v0.4.0` 起，清理已有 `-Output` 目录前会执行安全检查，拒绝盘符根目录、仓库根目录及祖先目录、系统/用户目录、含 `.git`/`.sln`/`.csproj` 的目录和含 `unins000.exe`/`.dat` 的已安装目录。

运行期配置、混音规则与配对凭据存放在 `%LOCALAPPDATA%\AirToss`（首次启动自动从旧目录 `%LOCALAPPDATA%\WinPod` 迁移）。

## 测试与验证状态

```powershell
# 1. Native C++ 构建与离线 DSP 验证
cmd /c Native\build.cmd
cl /nologo /std:c++17 /O2 /EHsc /MT /utf-8 Verification\equalizer_dsp.cpp /Fe:"$env:TEMP\airtoss-equalizer-dsp.exe"
& "$env:TEMP\airtoss-equalizer-dsp.exe"

# 2. Rust 引擎单测、集成测试与短时回环压测
cargo test --locked --manifest-path Engine\Cargo.toml
$env:AIRTOSS_SOAK_SECONDS = '3'
cargo test --locked --manifest-path Engine\Cargo.toml --test soak -- --ignored --nocapture

# 3. .NET 托管单元测试（Core、Session、DiscoveryPolicy、VolumeSync、BrowserBridge、LegacyMigration 等）
dotnet test Tests\AirToss.Tests.csproj -c Release

# 4. 构建脚本安全防护测试与浏览器扩展 Node 测试
pwsh -NoProfile -File .\Tests\BuildScriptTests.ps1
node Tests\BrowserExtensionTests.mjs

# 5. 安装包版本一致性、SHA256 与隔离 IPC 退出检查（CI 中追加 -RunSandboxInstall）
pwsh -NoProfile -File .\Tests\InstallerTests.ps1 -StagingDir Installer\staging -RequirePortableZip

# 6. 宿主管线与 WinUI 3 UI Automation 冒烟测试（需已登录的 Windows 桌面，不在 CI 中运行）
pwsh -NoProfile -File .\Tests\smoke.ps1 -WithWindow
```

- **已在 GitHub Actions CI（[.github/workflows/windows.yml](.github/workflows/windows.yml)）中覆盖**：Native C++ 编译与 `Verification/equalizer_dsp.cpp`、Rust 单元/集成/3 秒 soak 测试、.NET 单元测试、`BuildScriptTests.ps1`、`BrowserExtensionTests.mjs`、安装器与便携 ZIP 构建、SHA256 校验以及沙盒静默安装/升级/`/KEEPDATA` 卸载验证。
- **不在 CI 中运行、需本地或实机验证**：`Tests/smoke.ps1 -WithWindow`（UI Automation）、真实 HomePod / HomePod mini 配对与立体声组音量静音同步、真实声卡热插拔与双虚拟声卡 EQ、代理/TUN 切换重连、Bilibili/YouTube/Twitch 实际浏览器播放与 WebGL 性能。

## 版本历史

完整变更见 [GitHub Releases](https://github.com/aerheriusnovus-del/AirToss/releases)。

- **[v0.5.0](https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.5.0)**：项目正式由 **WinPod** 更名为 **AirToss**（含仓库、安装包、可执行文件、命名空间、管道与浏览器扩展 `v1.4.0`）；新增 `LegacyMigration` 自动无损迁移 `%LOCALAPPDATA%\WinPod` 个人配置与 HomePod DPAPI 配对凭据；安装器新增旧名称 `WinPod` 检测与明确提示，支持延迟静默卸载并保留数据；为全部历史 `WinPod` Release 添加旧名称归档提示。
- **[v0.4.0](https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.4.0)**（旧名称 WinPod）：修复 mDNS `Browse → Resolve` 风暴与线程/句柄泄漏、`StudioMixer` 空规则轮询、启动旧时间戳欠载误报及故障断连阻塞 `TEARDOWN`；升级重采样/软限幅/TPDF 抖动/Catmull-Rom 漂移缓冲与 `-0.1 dBFS` 峰值限制；改进运行记录多维图表、HomePod 图标抗摩尔纹缩放和 `1 ms` 延迟滚轮；完成 7 项审查修复（立体声主音量链路、统一 `2000 ms` 范围、关窗保存合并、EQ 写失败回滚、`build.ps1` 安全防护、WebGL hook 按需启停、扩展 `256 MiB` 字节预算）；重写产品导向 README。
- **[v0.3.1](https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.1)**（旧名称 WinPod）：全局调节条悬停滚轮微调、窄窗侧边栏对齐与选中态优化、设置页改为即时生效并移除保存栏、统一字族与 `Tabular` 数字对齐。
- **[v0.3.0](https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.3.0)**（旧名称 WinPod）：合并 `v0.2.1` 安装器与冲突修复并加固安装生命周期（延迟卸载与会话级进程退出）、中性深灰三段式桌面布局、WASAPI 同驱动冲突防护与热插拔恢复、`BrowserBridge` 安全收紧、MV3 扩展优化以及 `InstallerTests.ps1` / GitHub Actions CI。
- **[v0.2.0](https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.2.0)**（旧名称 WinPod）：新增免虚拟声卡直连与单线 EQ 路由、音画校准器与 `BrowserExtension`、定时静音断开与立体声对管理、桌面界面重构。
- **[v0.1.0](https://github.com/aerheriusnovus-del/AirToss/releases/tag/v0.1.0)**（旧名称 WinPod）：首个可用 Windows AirPlay 2 托盘宿主、基本音量控制与路由能力。

## 隐私与安全

- 本地浏览器桥接仅绑定 `127.0.0.1:47891/status`，校验 `Host` 头防 DNS 重绑定，仅允许浏览器扩展来源（`chrome-extension://`、`extension://`、`moz-extension://`）跨域读取，不暴露控制接口，并限制请求头大小、行数与并发数。
- HomePod 配对凭据通过 Windows DPAPI 保存在 `%LOCALAPPDATA%\AirToss\engine-profile` 中。
- 配置文件与恢复记录采用临时文件写入后原子替换；不含任何自动遥测上传。
- 更新检查仅在用户主动触发时查询 GitHub Releases，并限制打开的外部链接为可信 HTTPS 地址。

## 来源与许可证

AirToss 的音频核心与 Rust 引擎源于 [AirFlash](https://github.com/Ding-Kyoma/AirFlash) v0.2.11 的 WindowsMaster 定制分支；逐程序回环采集参考微软 [Application Loopback 示例](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)，输出设备策略接口参考 [EarTrumpet](https://github.com/File-New-Project/EarTrumpet)。

本项目基于 **GPL-3.0-or-later** 发布：[Licenses/LICENSE](Licenses/LICENSE) · [Licenses/LICENSE-GPLv3](Licenses/LICENSE-GPLv3) · [Licenses/ThirdPartyNotices.txt](Licenses/ThirdPartyNotices.txt) · [Licenses/HomePod-images.txt](Licenses/HomePod-images.txt)。HomePod、HomePod mini 与 AirPlay 是 Apple Inc. 的商标。
