# AirToss 音画同步伴侣（Chrome / Edge 扩展 v1.4.0）

这个轻量 MV3 扩展会在 AirToss（原 WinPod）连接 HomePod 时，读取本机 `http://127.0.0.1:47891/status` 提供的连接状态与偏移（若已校准，优先使用实测校准值），将普通网页 HTML5 `<video>`（如 YouTube、Twitch、Bilibili）画面缓冲滞后 `0–2000 ms` 以配合无线音频；断开 HomePod 后自动恢复 `0 ms` 无延迟。

## 3 步加载安装（Chrome / Edge 通用）

1. 在浏览器地址栏打开：
   - **Edge**：`edge://extensions`
   - **Chrome**：`chrome://extensions`
2. 打开右上角的 **「开发人员模式」**。
3. 点击 **「加载解压缩的扩展」**，选中本文件夹即可（在 AirToss「设置 → 音画同步校准与浏览器伴侣 → 扩展目录」可以直接一键打开）。

> 更新 AirToss（或从旧名称 WinPod 升级）及修改扩展文件后，请在扩展管理页重新加载新目录的扩展，并刷新已打开的视频标签页。

## 使用说明与主要能力

- **角标显示**：建议固定到工具栏；连接 HomePod 播放视频时，角标显示当前画面延迟毫秒数。
- **延迟范围**：`0–2000 ms`（与桌面端目标延迟及校准器上限一致）；网页内可用 `Alt + [`（`-10 ms`）和 `Alt + ]`（`+10 ms`）微调。
- **WebGL Hook 按需启停（Bilibili）**：针对 Bilibili `<bwp-video>` Shadow DOM / WebGL 播放器，`bilibili-webgl-hook.js` 会根据同步开关、站点禁用状态与 AirToss 连接状态自动启用或还原 `HTMLCanvasElement.prototype.getContext`，并缓存关闭态以免下次页面加载提前注入。
- **帧缓存字节预算**：视频帧缓存受 `256 MiB` 页面总字节预算约束（多播放器按活跃数量均分，下限 `32 MiB`）。在较高延迟或高刷新率下会自动降低捕获分辨率并按字节上限淘汰旧帧，以控制浏览器内存占用。
- **已知限制**：Netflix、Disney+ 等启用硬件 DRM 版权保护的视频流不允许扩展读取画面帧，扩展会自动跳过并保留原样播放。
