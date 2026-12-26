# AirToss 中文安装指南

> **更名提示**：**AirToss 原名 WinPod**。`v0.1.0`–`v0.3.1` 为旧名称 `WinPod` 历史安装包；安装新版 `AirToss-Setup-1.0.0-x64.exe` 时会自动检测旧名称 `WinPod` 并提示替换卸载，同时完整保留个人配置与 HomePod 配对凭据（首次启动 `AirToss` 时自动从 `%LOCALAPPDATA%\WinPod` 迁移到 `%LOCALAPPDATA%\AirToss`）。

本文介绍 AirToss 一键安装版（`AirToss-Setup-*-x64.exe`）的安装、更新检查、Windows SmartScreen 放行方法、虚拟声卡下载步骤及彻底卸载方法。

---

## 1. 一键安装版（推荐）

`AirToss-Setup-x64.exe` 基于自包含便携构建打包，已内置 **.NET 10** 与 **Windows App SDK 1.8** 运行时，双击即可安装并运行，无需再单独安装额外运行库。

- **发布页下载**：[GitHub Releases](https://github.com/aerheriusnovus-del/AirToss/releases)
- **安装目录**：默认安装到当前用户目录 `%LOCALAPPDATA%\Programs\AirToss`（无需管理员权限即可完成安装与桌面快捷方式创建）。
- **旧名称 WinPod 自动识别与迁移**：若本机装有旧名称 `WinPod`，安装向导会明确提示 `WinPod` 是历史旧名称，并在用户确认继续安装阶段后静默卸载旧版（附带 `/KEEPDATA`），保留 `%LOCALAPPDATA%\WinPod` 中的个人配置、均衡器规则与 HomePod 配对记录，首次启动 `AirToss` 时自动无损迁移到 `%LOCALAPPDATA%\AirToss`。
- **防重复安装与安全升级**：运行安装程序时会自动检查本机注册表。若已安装相同版本或更新版本，会提示阻止重复安装或误降级，并仅在用户确认重装并进入实际安装阶段后才执行旧版卸载，避免中途取消导致原软件丢失；若已安装旧版本，可选择「先卸载旧版再重装（保留配置）」或「直接覆盖升级」。
- **内置更新检查**：
  - 安装程序欢迎页提供 **「检查在线最新版本」** 按钮，可一键核对线上是否已有更新版本；
  - 安装完成后，在 AirToss **「设置 → 常规 → 关于与更新」** 也可随时点击 **「检查更新」**。
- **中国大陆网络提示**：如点击检查更新或下载安装包时访问 GitHub 较慢或超时，请开启系统代理或加速器后重试；也可以在确认版本号后直接继续安装当前安装包。

---

## 2. 遇到 Windows SmartScreen 蓝屏拦截怎么办？

由于个人开源发布尚未购买商业代码签名证书，首次运行刚下载的 `AirToss-Setup-*.exe` 或新版 `AirToss.exe` 时，Windows Defender SmartScreen 可能会弹出蓝色提示框 **「Windows 已保护你的电脑」**（Microsoft Defender SmartScreen 阻止了一个无法识别的应用启动）。

可按以下任意一种方式放行：

### 方法一：在拦截弹窗直接放行（最快）
1. 在蓝底弹窗中找到左侧文字链接 **「更多信息」**（More info）并点击；
2. 弹窗下方会出现 **「仍要运行」**（Run anyway）按钮，点击即可正常启动安装。

### 方法二：提前解除文件锁定（适合装给他人或反复运行）
1. 右键下载好的 `AirToss-Setup-*-x64.exe` → 选择 **「属性」**；
2. 在「常规」选项卡最下方「安全」一栏，勾选 **「解除锁定」**（Unblock）；
3. 点击 **「确定」** 保存后，再双击安装包就不会再被拦截。

---

## 3. 可选：下载与安装 VB-CABLE 虚拟声卡（国内网络指引）

AirToss 本身支持**免虚拟声卡直连**，不装任何驱动也能直接把 Windows 声音推送到 HomePod。

只有在需要使用 **「混音台 → 逐程序十段均衡器（EQ）」** 时，才需要准备虚拟声卡（若连接 HomePod 时同时切换系统默认输出并开启 EQ，主采集与均衡中转不能共用同一套虚拟声卡驱动，需安装 VB-CABLE + Hi-Fi Cable 两套驱动以避免 `0x8889000A` 占用冲突；若保持免虚拟声卡直连模式，仅安装 1 套基础版 VB-CABLE 即可支持 EQ）。由于 VB-Audio 官方许可限制，AirToss 安装包不直接内置其驱动文件。

### 下载链接
- **VB-CABLE 官方直链（约 1.3 MB，中国大陆通常可直接下载）**：  
  [https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip](https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip)
- **VB-Audio 官网下载页（含 VB-CABLE 与可选的 Hi-Fi Cable & ASIO Bridge）**：  
  [VB-CABLE 下载页](https://vb-audio.com/Cable/) · [Hi-Fi Cable 下载页](https://vb-audio.com/Cable/#DownloadASIOBridge)

> 在安装向导的「可选组件：VB-CABLE 虚拟声卡」页，或 AirToss「设置 → 音频」里点击 **「获取 VB-CABLE…」** 也可以直接打开上述页面。

### 安装步骤（务必按顺序操作）
1. **先完整解压**：右键下载得到的 `VBCABLE_Driver_Pack46.zip` →「全部解压缩」到一个普通文件夹。**切勿在压缩包预览窗口里直接双击 exe**，否则会找不到驱动文件报错。
2. **管理员运行**：在解压后的文件夹里找到 **`VBCABLE_Setup_x64.exe`**，右键选择 **「以管理员身份运行」**。
3. **安装驱动**：在弹窗中点击右下角 **`Install Driver`**，等待提示安装成功（期间系统声音可能会短暂切换）。如需双虚拟声卡，可按相同方式安装 `HiFiCableAsioBridgeSetup.exe`。
4. **重启电脑**：**必须重启一次 Windows** 让音频端点完全注册生效；重启后在 AirToss「设置 → 音频 → 默认输出切换」中按需切换即可立即生效。

---

## 4. 升级与彻底卸载

- **覆盖升级**：直接运行新版 `AirToss-Setup-*-x64.exe`，安装阶段前会自动向当前用户会话中的 `AirToss`（以及旧名称 `WinPod`）托盘进程发送优雅退出指令（确保先断开 AirPlay 会话并恢复系统默认输出与音量），再进行覆盖更新，个人音箱列表、快捷键、配对凭据与均衡器配置均会保留。
- **卸载程序**：可通过以下任意入口卸载：
  - Windows **「设置 → 应用 → 已安装的应用」** 中找到 **AirToss** 点击「卸载」；
  - 开始菜单 **「AirToss → 卸载 AirToss」**；
  - 安装目录下的 `unins000.exe`。
- 确认卸载后，卸载程序才会停止当前会话安装目录中正在运行的 AirToss 进程、移除对应路径的开机自启项、清理桌面与开始菜单快捷方式；非静默卸载最后一步会询问是否一并删除 `%LOCALAPPDATA%\AirToss` 中的个人配置，可按需选择保留或彻底清除。
