<p align="center">
  <img src="docs/images/foxrec-icon.png" width="94" alt="FoxRec">
</p>

<h1 align="center">FoxRec for Windows</h1>

<p align="center">
  录屏、剪辑、运镜与本地字幕<br>
  Windows 11 · x64 / ARM64 · 简体中文 / English · 0.3.1 Windows Preview
</p>

<p align="center">
  <a href="windows/README.md">开始使用</a> ·
  <a href="windows/交接.md">构建与架构</a> ·
  <a href="windows/验收记录.md">测试范围</a> ·
  <a href="https://github.com/uinaqx/FoxRec/releases">已公开的历史版本</a> ·
  <a href="https://github.com/uinaqx/FoxRec/issues">反馈</a>
</p>

<p align="center"><img src="docs/images/foxrec-recorder.png" width="410" alt="选择显示器、麦克风、摄像头和系统声音的录制浮条"></p>

![Windows 编辑器中的示例工程。左侧为素材，中间为预览，右侧为检查器，下方为多轨时间线。](docs/images/foxrec-editor.png)

FoxRec 延续了神烦老狗（laogou717）的开源项目 [DogSC](https://github.com/laogou717/dogsc/tree/5322419) 的录制浮条、剪辑布局与运镜交互。此预览版以 DogSC 0.3.1 为参考，保留 FoxRec 名称和旧版 Windows 工程兼容性。Windows 程序位于 [windows](windows)，根目录中的 Swift 代码和资源保留作原始实现参考。

## 先试一次剪辑

1. 在常见的 Intel 或 AMD 电脑上运行 x64 安装程序，或完整解压便携包后打开 `FoxRec-win-x64\FoxRec.exe`。Windows on ARM 请选择 `FoxRec-win-arm64\FoxRec.exe`。
2. 点击录制浮条的「…」→「打开示例副本」。程序会将示例复制到录制目录，保留原件。
3. 按空格预览。在时间线上点选片段，按 `S` 分割或 `F` 定格。试着更改背景、调整运镜或修改字幕。
4. 按 `Ctrl+E` 选择导出格式。第一次可以选 1080p、30 FPS、H.264 和「高质量」。

## 可以做什么

| 工作 | Windows 版功能 |
| --- | --- |
| 录制 | 显示器、窗口、区域、摄像头、已有投屏窗口。可选 30/60 FPS、倒计时、暂停、标记、提词器和手动聚焦。系统声音、麦克风与摄像头可分轨保存。 |
| 剪辑 | 合并录屏和视频，拖动排序、修剪、波纹删除、变速、定格、吸附、撤销与重做。支持独立画面、光标、摄像头和运镜效果。 |
| 画面 | 画布比例、裁切、样机、动态背景、贴图、摄像头蒙版、拖拽取景、多点同步、自动缩放、缓缓推进和 3D 运镜。 |
| 字幕与声音 | 本地转写、附加英语译文、双语 SRT、长停顿检测、配音与音效、音频分离、淡入淡出、压低配乐及响度调整。 |
| 动效与协作 | 可编辑参数的 HTML 动效、可选本机命令行助手和 MCP。先查看修改方案，再选择应用哪些操作。 |
| 工程与导出 | 打开 `.foxrec` 和 `.dogscwin`，转换部分 macOS `.dogscproject` 工程。导出 H.264 或 HEVC 视频、M4A 或可继续编辑的原始素材。 |

![运镜检查器与片段时间线](docs/images/foxrec-motion.png)

## 在 Windows 构建

安装 .NET 10 SDK、Visual Studio C++ 桌面开发工具和 Windows 11 SDK 10.0.26100 或更新版本。在仓库根目录打开 PowerShell。

```powershell
.\windows\build.ps1 -Compact -Zip
```

产物位于 `windows\dist`。构建脚本会准备 FFmpeg 和离线语音模型并核对 SHA-256。安装程序另需支持 amd64-unicode 的 NSIS。完整构建、依赖缓存、ARM64 与回归命令见[开发说明](windows/交接.md)。

## 平台差异和许可

- 手机或平板通过电脑上已有的投屏窗口或 USB 采集卡接入。macOS 系统资源、部分 HTML 编辑信息和外部助手能力有差异。导入重要工程前请保留原件。
- x64 的界面与兼容采集已在 Wine 测试桌面跑通。原生 Windows 的 WGC、摄像头、麦克风、混合 DPI 多屏和 ARM64 整机仍需实机验收。详见[验收记录](windows/验收记录.md)。
- FoxRec 与原始 DogSC 源码采用 [MIT 许可](LICENSE)。随包工具、模型和字体分别遵循各自的[第三方声明](windows/notices/THIRD-PARTY.md)。
