# WinPod 安装指南（Windows 11 x64）

首次使用需要安装下面两项依赖。已装好的电脑可以直接进行第 3 步。

1. 安装 Windows App Runtime 1.8 x64。下载并运行微软的 [1.8.12 x64 安装程序](https://aka.ms/windowsappsdk/1.8/1.8.260921001/windowsappruntimeinstall-x64.exe)，等待它完成。也可以在[微软归档页](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive)找到 Windows App SDK 1.8 → 1.8.12 → Installer (x64)。
2. 安装 VB-CABLE。在 [VB-Audio 官网](https://vb-audio.com/Cable/) 的「VB-CABLE Virtual Audio Device」区域下载 Windows 驱动 ZIP。全部解压，在解压目录中右键适用于 x64 的安装程序，选择「以管理员身份运行」，点击 Install Driver。保存工作并按厂商说明重启电脑。在 Windows「设置 → 系统 → 声音 → 输出」中看到 CABLE Input 即表示播放端点已就绪。
3. 在 [WinPod Releases](https://github.com/aerheriusnovus-del/WinPod/releases/latest) 的 Assets 中下载文件名带 win-x64 的 ZIP。右键「全部解压」，打开解压后的 WinPod 文件夹，双击 WinPod.exe。以后移动程序时请移动整个文件夹。
4. 电脑与音箱接入可互访的局域网。在 WinPod「声音路由」中选择 CABLE Input 作为虚拟声卡，并选好断开后使用的扬声器或耳机。在「设备」页选中 HomePod，点击连接，按提示配对，再播放一段音乐。

日常使用可按 Ctrl + Alt + H 连接或断开，按 Ctrl + Alt + W 呼出窗口。逐程序均衡器额外需要同一 VB-Audio 官网页面上的 Hi-Fi CABLE & ASIO Bridge；首次测试系统音频时只需普通 VB-CABLE。

如果软件提示缺少运行库，请核对安装的是 1.8 系列的 x64 版本。如果程序能打开但找不到虚拟声卡，请确认已解压驱动、使用管理员权限安装并重启。
