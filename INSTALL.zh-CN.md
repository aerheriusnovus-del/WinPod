# WinPod 安装与使用指南（Windows 11 x64）

## 1. 下载与运行（免安装便携版）

从 [WinPod Releases](https://github.com/aerheriusnovus-del/WinPod/releases/latest) 页面下载 **`WinPod-0.2.0-win-x64.zip`**，右键「全部解压」到任意常用文件夹（以后需要移动位置时，请**整体复制整个文件夹**）。

- **`v0.2.0` 便携版已自包含 .NET 10 与 Windows App SDK 1.8 运行时**，常规 Windows 11 x64 电脑无需再单独安装额外运行库，解压后直接双击 **`WinPod.exe`** 即可启动。
- *(仅当你是通过源码自行运行未加 `-Portable` 参数构建的精简开发版时，才需要预先安装微软 [Windows App Runtime 1.8 x64](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive)。)*

## 2. 选择声卡模式（二选一）

### 方案 A：零虚拟声卡直连（免装驱动，开箱即听）
如果你只想快速体验把电脑声音无线送到 HomePod，**不需要安装任何虚拟声卡**：
1. 直接双击启动 `WinPod.exe`。
2. 在「设备」页选择你的 HomePod 点击连接（需要时按屏幕提示输入配对 PIN 码）。
3. WinPod 会自动开启直连模式，通过物理输出回环采集音频，同时静音电脑本地扬声器；断开或退出时自动恢复电脑原本音量与静音状态。

### 方案 B：安装单套 VB-CABLE 驱动（推荐，支持逐程序十段均衡）
如果你希望解锁 **逐程序十段均衡器（EQ）** 与独立的连接后系统声卡切换，安装 **1 套** VB-CABLE 即可（**不再需要额外安装 Hi-Fi Cable**）：
1. 前往 [VB-Audio 官网](https://vb-audio.com/Cable/) 下载 **VB-CABLE Virtual Audio Device** Windows 驱动 ZIP 并**全部解压**。
2. 在解压目录右键以**管理员身份运行** x64 安装程序（`VBCABLE_Setup_x64.exe`），点击 `Install Driver` 并按提示**重启电脑**。
3. 重启后确认 Windows「设置 → 系统 → 声音 → 更多声音设置 → 播放」里 **`CABLE Input`** 与 **`CABLE In 16ch`** 均处于启用状态（前者用于 HomePod 系统输出，后者由 WinPod 自动复用为逐程序均衡干声通道）。

## 3. 首次连接与常用功能

1. 确保电脑和 HomePod 位于同一可互访的局域网（如挂了代理 TUN 模式，建议将局域网 IP 段设为直连）。
2. 打开「设备」页等待扫描，选中你的 HomePod（或点「组合…」把两台独立音箱拼成立体声对，或「添加…」手动填局域网 IPv4 地址），点 **「连接」**。
3. 播放音乐后可直接用电脑键盘音量键或任务栏调节 HomePod 音量。
4. 常用快捷键：
   - **`Ctrl + Alt + H`**：一键连接 / 断开（带托盘闪烁提示与右下角可关闭气泡通知）。
   - **`Ctrl + Alt + W`**：随时呼出 / 聚焦主窗口。

## 4. 加载浏览器音画同步伴侣扩展（可选）

压缩包根目录自带 `BrowserExtension` 文件夹，可让 YouTube、Bilibili 等网页视频自动补偿蓝牙/AirPlay 无线延迟实现口型同步：
1. 在 WinPod「设置 → 音画同步校准与浏览器伴侣」可先点 **「校准…」** 实测并保存音箱延迟，再点 **「扩展目录」** 打开文件夹。
2. 在 Edge 打开 `edge://extensions`（Chrome 打开 `chrome://extensions`），开启右上角 **「开发人员模式」**。
3. 点击 **「加载解压缩的扩展」**，选中 `BrowserExtension` 文件夹即可。播放网页视频时建议将扩展固定到工具栏，可用 `Alt + [` / `Alt + ]` 按 `10 ms` 实时微调。

## 5. 常见问题排查

- **找不到设备或配对失败**：确认系统防火墙未拦截局域网 mDNS/UDP 通信，电脑未处在强隔离的公共 Wi-Fi，可尝试在「设备」页「添加…」输入音箱固定局域网 IPv4 与端口 `7000`。
- **打开均衡器提示缺少虚拟通道**：检查单套 VB-CABLE 安装后是否已重启电脑，以及 **`CABLE In 16ch`** 是否在 Windows 声音设备列表里被手动禁用。
- **找不到之前的便携目录配置**：所有用户设置、混音规则与 AirPlay 配对凭据均独立保存在 `%LOCALAPPDATA%\WinPod`，重装或移动程序文件夹不会丢失配对。
