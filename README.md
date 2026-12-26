<p align="center">
  <img src="docs/images/foxrec-icon.png" width="92" alt="FoxRec">
</p>

<h1 align="center">FoxRec for Windows</h1>

<p align="center">
  录下操作，剪掉多余片段，再加上运镜、字幕和旁白<br>
  Windows 11 · x64 / ARM64 · 简体中文 / English · 0.5.0
</p>

<p align="center">
  <a href="https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-x64-compact-Setup.exe"><strong>下载 x64 安装版</strong></a> ·
  <a href="https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-arm64-compact-Setup.exe"><strong>下载 ARM64 安装版</strong></a> ·
  <a href="https://github.com/uinaqx/FoxRec/releases/tag/windows-0.5.0">便携版、示例和校验值</a>
</p>

<p align="center"><img src="docs/images/foxrec-recorder.png" width="410" alt="显示器、麦克风、摄像头、系统声音与录制开关"></p>

![FoxRec 编辑器。左侧管理素材，中间预览成片，右侧调节当前片段，下方编辑字幕、画面、配音与运镜。](docs/images/foxrec-editor.png)

FoxRec 从神烦老狗的开源项目 [DogSC 0.3.1](https://github.com/laogou717/dogsc/tree/532241918aa390b93f94ccc7608ec8f4ce234999) 移植而来。Windows 端使用 WPF、C++/WinRT 和 SkiaSharp，保留了原版录制浮条、三栏编辑器、独立运镜轨和可编辑工程。录制完成后可以继续修改光标、镜头、摄像头位置和分轨声音。

## 从 0.4 升级后先试这三件事

在录制条选「…」→「练习拖动和运镜」，会新建一个只有一条视频的练习工程。

- **打开设置**，点录制条上的齿轮或按 `Ctrl+,`。切换帧率和运镜模式时，「…」快捷菜单会保持打开。
- **向后拖视频**，直接抓住主轨中间移动。可以留出片头、拖过片尾、双击合拢空白。按住中键拖动或用 `Shift+滚轮` 横向浏览。
- **放大细节**，指向画面向上滚动，自动生成独立缩放片段。拖动画面调整焦点，滚回 1× 移除。按 `Z` 可以居中放大。

![单条主视频右移半秒，运镜轨保留一条独立缩放，右侧可以直接调节倍率、时长或移除缩放。](docs/images/foxrec-wheel.png)

## 用 60 帧录一段教程

1. 在浮条的「…」中选 **60 FPS** 和 **跟随源画面**。新装默认 60 FPS，升级保留原设置。需要单独录应用声音时，在窗口模式选「所选窗口应用」。
2. 录 4K 桌面但只交付 1080p，可开启**录屏宽高减半**。它会保留整个区域，细节会永久减少。需要放大代码或小字时保留原尺寸。
3. 录完按 `Ctrl+P` 查「录制详情」，看每秒采样和写入的变化。点漏采时段直接回看。静止画面只需少量恢复帧，低写入率并不一定代表掉帧。
4. 用 `I` 和 `O` 选范围，按 `Ctrl+L` 循环检查剪口。按 `Ctrl+Shift+F` 查看预览统计，按 `Ctrl+Shift+C` 复制当前合成画面。
5. 用 `Ctrl+E` 导出。常规 MP4 保持固定帧率，也可以开启**合并相同帧**，保留完整时长以及光标、运镜、字幕和遮罩变化。播放器或剪辑器要求固定帧率时，请保持此选项关闭。

## 用内置示例练习

1. Intel 或 AMD 64 位电脑选 **x64**，Windows on ARM 电脑选 **ARM64**。安装版包含离线语音模型。免安装版请完整解压后运行 `FoxRec.exe`。
2. 在录制浮条的「…」中打开示例副本。按空格播放，按 `S` 分割，按 `F` 定格，按 `Ctrl+Z` 撤销。
3. 选中一条字幕修改文字，或在「运镜」中拖动焦点、调整倍率和曲线。`F11` 可全屏预览，`F1` 可重看操作引导。
4. 按 `Ctrl+E` 导出。第一次可以选 H.264、1080p 和 30 FPS。只需要一段时，先用 `I` 和 `O` 设置范围。

[使用手册](windows/README.md) · [English guide](windows/README.en.md) · [观看 1080p 示例](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-demo.mp4) · [4K 60 FPS 示例](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-demo-4K60.mp4) · [问题反馈](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

## 从录制到交付

| 工作 | Windows 功能 |
| --- | --- |
| 录制 | 显示器、窗口、区域、仅摄像头和投屏窗口。可输入选区尺寸、锁定比例、临时隐藏桌面图标和任务栏。支持 30/60 FPS、定时停止、标记、语音跟读提词器和独立备忘录。 |
| 主轨与叠加轨 | 自由拖放、波纹删除、定格、框选和吸附。`Ctrl` 拖右边缘变速，`Shift+Z` 切逐帧刻度。时间线最高 4096 倍，支持扫视、合并切点与局部还原。 |
| 运镜 | 点击生成可编辑片段，跟随光标、手动定位、缓缓推进和 3D 透视。缩放和屏幕 3D 可独立剪辑，还可以放大叠加视频。支持六种缓动、可拖动的曲线控制点和开场元素排序。 |
| 画面 | 自定义比例、锁定比例裁切、样机、动态背景、画中画、分层调色、贴图和关键帧。可将隐私遮罩固定在源画面上，让它跟随裁切和缩放。 |
| 摄像头 | 取景预览、黑边分析、面部柔肤和分屏预设。可以把摄像头布局与屏幕联动，或分开调整，在同步轨上添加多个校时点。 |
| 声音 | 麦克风与系统声分轨，人声降噪、低切、去齿音、压缩、响度自适应、背景压低、声音分离和多点同步。独立配音可合到主轨波形显示。17 种音效可分层叠加、左右定位和试听。 |
| 字幕与动效 | 本机识别、双语字幕、SRT / WebVTT、批量校对，10 个中英文 HTML 动效模板。可直接修改画布文字、配色和摄像头取景。 |
| 辅助剪辑 | 离线查找停顿和重复口播，支持本机指令、可选外部助手和 MCP。修改方案可以逐项审阅和撤销。覆盖 DogSC 的 36 个 MCP 工具名称，截图先预览再共享。 |
| 导出 | H.264 / HEVC、M4A、GIF、PNG 和原始素材工程。按标记分章导出时可同时生成独立 SRT 与章节清单。 |

<details>
<summary>查看样机、深色工作区、贴图与运镜设置</summary>

![样机工具栏、连续圆角和边框](docs/images/foxrec-frame.png)

![深色编辑界面](docs/images/foxrec-dark.png)

![选中贴图后，在画布上直接调整入场方式与背景](docs/images/foxrec-sticker.png)

![运镜缓动与 3D 成片预览](docs/images/foxrec-motion.png)

</details>

## 性能和验证

[三分钟动态窗口对照](https://github.com/uinaqx/FoxRec/actions/runs/51617178079)逐帧解码 1080p 测试窗的画面编号。目标 60 FPS 时，0.4.0 和 0.5.0 跟随源画面模式每秒获得的不同画面分别为 **54.18 → 59.56**（x64）和 **53.40 → 55.54**（ARM64）。两份跟随源画面录屏均无相邻重复编号，仍分别有 78 和 799 个源编号未采到。桌面刷新、窗口交付和编码负载都会影响结果。

[同机剪辑对照](https://github.com/uinaqx/FoxRec/actions/runs/51892070242)交替执行两个版本，各测三次。逐帧前后查看 24 次的中位耗时在 x64 和 ARM64 上分别减少 64.99% 和 68.06%，教程预览分别减少 53.51% 和 61.86%，教程导出分别减少 33.09% 和 42.91%。其他场景、未提速项目与测试条件见[验收记录](windows/验收记录.md)。

- [DogSC 功能对照](windows/PARITY.md)与[源码索引](windows/对照索引.md)按 97 组操作覆盖原项目 416 个 Swift 文件。Windows 控件、渲染、外设与系统权限存在平台差异。手机和平板需通过已有的投屏窗口或 USB 采集设备接入。
- [下载 0.5.0 测试报告和中英文界面截图](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-QA.zip)。安装程序和可执行文件没有 Authenticode 签名。请从本仓库下载，并核对 [SHA-256](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/SHA256SUMS.txt)。
- 使用「原片快速导出」前请确认整段原始素材都可以公开。该功能直接复制原始视频，**包含剪掉的片段，不应用隐私遮罩或其他编辑**。

## 从源码构建

在 Windows 开发机安装 .NET 10 SDK、Visual Studio C++ 桌面开发工具与 Windows 11 SDK。从仓库根目录运行以下命令生成 x64 便携版。

```powershell
.\windows\build.ps1 -Arch x64 -Compact -Zip
```

输出目录为 `windows\dist`。ARM64、安装包、离线构建与命令行导出见[开发说明](windows/交接.md)。Windows 源码在 [windows](windows) 中，根目录的 Swift 实现保留作 macOS 参考。

FoxRec 和 DogSC 源码采用 [MIT 许可](LICENSE)。随附工具、模型和字体遵循各自的[第三方声明](windows/notices/THIRD-PARTY.md)。
