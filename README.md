<p align="center">
  <img src="docs/images/foxrec-icon.png" width="128" alt="FoxRec">
</p>

<h1 align="center">FoxRec</h1>

<p align="center">
  <b>录得清楚，剪得丝滑，运镜自然。</b><br>
  面向 Windows 11 的原生录屏与非线性运镜剪辑工具（深度适配改造自 <a href="https://github.com/laogou717/dogsc">DogSC</a>）。
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-11%20x64-0078D4?style=flat-square" alt="Windows 11 x64">
  <img src="https://img.shields.io/badge/.NET%2010-WPF%20%2B%20WinRT%20WGC-512BD4?style=flat-square" alt=".NET 10 + WGC">
  <img src="https://img.shields.io/badge/简体中文%20%7C%20English-111111?style=flat-square" alt="简体中文 | English">
  <img src="https://img.shields.io/badge/license-MIT-5aaeff?style=flat-square" alt="MIT License">
</p>

<p align="center">
  <a href="https://github.com/uinaqx/FoxRec/releases/latest"><b>下载便携版</b></a>
  &nbsp;·&nbsp;
  <a href="#从源码构建">从源码构建</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/uinaqx/FoxRec/issues">反馈问题</a>
  &nbsp;·&nbsp;
  <a href="windows/README.md">详细使用说明</a>
</p>

<p align="center">
  <img src="docs/images/foxrec-editor.png" alt="FoxRec Windows 编辑器：画面预览、动效背景与多轨时间线">
</p>

## 致谢与原作者声明

> [!NOTE]
> **FoxRec** 是基于开源项目 **[DogSC](https://github.com/laogou717/dogsc)**（原作者：**神烦老狗 / laogou717**，[MIT License](LICENSE)）深度改造的 **Windows 11 x64 适配增强版**。
>
> 感谢原作者开源了极简克制的界面美学、运镜曲线与核心产品交互理念。本仓库完整保留原版 MIT 许可与版权声明，并在此基础上重写了 Windows 原生采集、高性能剪辑交互、非线性镜头衔接与导出工作流。

## 核心特性

<table>
  <tr>
    <td width="50%" valign="top">
      <b>Windows 原生多轨采集</b><br>
      基于 Windows Graphics Capture / D3D11、WASAPI 与异步 Media Foundation 摄像头管线；支持显示器、窗口、自定义区域录制，独立开关系统声音、麦克风与摄像头，支持<b>录制暂停/恢复</b>、时间标记（<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>M</kbd>）与不被录进画面的悬浮提词器。
    </td>
    <td width="50%" valign="top">
      <b>丝滑不卡顿的时间线剪辑</b><br>
      内置内存胶片与波形缓存，杜绝剪辑闪烁变白；支持 GPU 悬浮阴影拖拽重排与相邻片段平滑让位动画、边缘裁切、磁吸参考线、实时时间码浮标、空白效果轨横向拉选新建以及零 FFmpeg 实时拖拽预览。
    </td>
  </tr>
  <tr>
    <td valign="top">
      <b>非线性贝塞尔运镜与 3D 镜头</b><br>
      支持自动点击跟随、<b>手动快捷键聚焦跟随（手动模式下按 <kbd>↑</kbd> 一键开启/关闭镜头跟踪鼠标）</b>、手动焦点定位与屏幕 3D 倾斜/聚焦虚化；对齐 <code>CubicBezier(0.65, 0, 0.35, 1)</code> 曲线，不同片段之间平滑滑动。
    </td>
    <td valign="top">
      <b>画面包装、光标、画中画与导出</b><br>
      支持系统壁纸、纹理网格与动态背景、简洁窗框/深色样机外框、圆角/描边/阴影旋钮、光标样式与点击波纹、双通道混音推子，以及 1080p / 1440p / 4K、30/60 FPS MP4/M4A 与原始素材导出。
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/images/foxrec-motion.png" alt="FoxRec 运镜：缩放焦点图、对数曲线与非线性效果轨">
</p>

## 快速开始

1. 从 [Releases](https://github.com/uinaqx/FoxRec/releases/latest) 下载 `FoxRec-Windows-x64.zip` 并解压。
2. 直接运行 `FoxRec-win-x64/FoxRec.exe`（内置自包含 .NET 10 运行时、原生采集程序与 FFmpeg，无需额外安装依赖）。
3. 在底部浮动录制条选择录制模式（显示器 / 窗口 / 区域）及音视频输入，点击红色按钮开始录制；结束后自动进入编辑器剪辑并导出。
4. 支持打开 `.foxrec` 与旧版 `.dogscwin` 工程文件。

## 从源码构建

环境要求：
- Windows 11 x64
- Visual Studio 2022（含 C++ 桌面开发工作负载与 Windows SDK 10.0.26100+）
- .NET 10 SDK
- FFmpeg Windows x64（含 `ffmpeg.exe` 与 `ffprobe.exe`）

```powershell
git clone https://github.com/uinaqx/FoxRec.git
cd FoxRec

# 构建原生采集程序 + 自包含桌面端并生成便携压缩包
.\windows\build.ps1 -FFmpegBin "C:\ffmpeg\bin" -Zip
```

构建产物位于 `windows/dist/FoxRec-win-x64/FoxRec.exe` 与 `windows/dist/FoxRec-Windows-x64.zip`。更多构建与测试命令见 [windows/README.md](windows/README.md) 与 [windows/交接.md](windows/交接.md)。

## 开源许可

- 本项目源代码遵循 [MIT License](LICENSE)，原始版权归属 **神烦老狗**（[laogou717/dogsc](https://github.com/laogou717/dogsc)），Windows 适配与增强部分由 **uinaqx** 维护。
- 随附字体与第三方媒体依赖（FFmpeg、SkiaSharp、.NET Runtime）遵循各自开源许可，见 [Resources/Fonts/README.md](Resources/Fonts/README.md) 及发布包内附带的许可文件。
