<p align="center">
  <img src="docs/images/foxrec-icon.png" width="92" alt="FoxRec">
</p>

<h1 align="center">FoxRec for Windows</h1>

<p align="center">
  录屏、剪辑、运镜、字幕与配音，在一个工程里完成<br>
  Windows 11 · x64 / ARM64 · 简体中文 / English · 0.4.0
</p>

<p align="center">
  <a href="https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact-Setup.exe"><strong>下载 x64 安装版</strong></a> ·
  <a href="https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact-Setup.exe"><strong>下载 ARM64 安装版</strong></a> ·
  <a href="https://github.com/uinaqx/FoxRec/releases/tag/windows-0.4.0">便携版、示例和校验值</a>
</p>

<p align="center"><img src="docs/images/foxrec-recorder.png" width="410" alt="显示器、麦克风、摄像头、系统声音与录制开关"></p>

![FoxRec 编辑器。左侧管理素材，中间预览成片，右侧调节当前片段，下方编辑字幕、画面、配音与运镜。](docs/images/foxrec-editor.png)

FoxRec 从神烦老狗的开源项目 [DogSC 0.3.1](https://github.com/laogou717/dogsc/tree/532241918aa390b93f94ccc7608ec8f4ce234999) 移植而来。Windows 端使用 WPF、C++/WinRT 和 SkiaSharp，保留了原版录制浮条、三栏编辑器、独立运镜轨和可编辑工程。录制完成后可以继续修改光标、镜头、摄像头位置和分轨声音。

## 先试一次剪辑

1. Intel 或 AMD 64 位电脑选 **x64**，Windows on ARM 电脑选 **ARM64**。安装版包含离线语音模型。免安装版请完整解压后运行 `FoxRec.exe`。
2. 在录制浮条的「…」中打开示例副本。按空格播放，按 `S` 分割，按 `F` 定格，按 `Ctrl+Z` 撤销。
3. 选中一条字幕修改文字，或在「运镜」中拖动焦点、调整倍率和曲线。`F11` 可全屏预览，`F1` 可重看操作引导。
4. 按 `Ctrl+E` 导出。第一次可以选 H.264、1080p 和 30 FPS。只需要一段时，先用 `I` 和 `O` 设置范围。

[使用手册](windows/README.md) · [English guide](windows/README.en.md) · [观看 1080p 示例](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo.mp4) · [4K 60 FPS 示例](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo-4K60.mp4) · [问题反馈](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

## 从录制到交付

| 工作 | Windows 功能 |
| --- | --- |
| 录制 | 显示器、窗口、区域、仅摄像头和已有投屏窗口。30/60 FPS，实时音量与磁盘余量，暂停、定时停止、标记、语音跟读提词器与独立备忘录。结束后可预览、保存或进入编辑。 |
| 主轨与叠加轨 | 多段合轨、拖放互移、波纹删除、变速、定格、框选和吸附。时间线可放大到 64 倍，打开「扫视」后可在指针处分割和修剪。切点支持合并与局部还原。 |
| 运镜 | 点击生成可编辑片段，跟随光标、手动定位、缓缓推进和 3D 透视。支持六种缓动、可拖动的曲线控制点和开场元素排序。 |
| 画面 | 自定义比例、锁定比例裁切、样机、动态背景、画中画、分层调色、贴图和关键帧。可将隐私遮罩固定在源画面上，让它跟随裁切和缩放。 |
| 声音 | 麦克风与系统声分轨，人声降噪、低切、去齿音、压缩、响度自适应、背景压低、声音分离和多点同步。17 种音效可分层叠加、左右定位和试听。 |
| 字幕与动效 | 本机识别、双语字幕、SRT / WebVTT、批量校对，10 个中英文 HTML 动效模板。可直接修改画布文字、配色和摄像头取景。 |
| 辅助剪辑 | 离线查找停顿和重复口播，支持本机指令、可选外部助手和 MCP。修改方案可以逐项审阅和撤销。覆盖 DogSC 的 36 个 MCP 工具名称，截图先预览再共享。 |
| 导出 | H.264 / HEVC、M4A、GIF、PNG 和原始素材工程。按标记分章导出时可同时生成独立 SRT 与章节清单。 |

<details>
<summary>查看深色工作区、贴图编辑与运镜设置</summary>

![深色编辑界面](docs/images/foxrec-dark.png)

![选中贴图后，在画布上直接调整入场方式与背景](docs/images/foxrec-sticker.png)

![运镜缓动与 3D 成片预览](docs/images/foxrec-motion.png)

</details>

## 性能和验证

[同机对照](https://github.com/uinaqx/FoxRec/actions/runs/51477257244)把新版和原主分支交替运行三次。将约 6.84 秒的示例导出为 1080p，耗时中位数在 x64 上从 13.30 秒降到 7.32 秒，在 ARM64 上从 13.79 秒降到 6.32 秒。两组均导出 205 帧，和旧版成片的 SSIM 约为 0.9954。

[1080p 动态窗口测试](https://github.com/uinaqx/FoxRec/actions/runs/51477252648)中，选择 60 FPS 后，新版每秒录到的不同画面从 38.77 增至 54.28 张（x64），从 36.38 增至 51.59 张（ARM64）。编码器可以补帧。实际表现取决于画面刷新、机器负载和编码器。完整条件见[验收记录](windows/验收记录.md)。

安装程序与可执行文件尚未进行 Authenticode 签名。请从本仓库的 Releases 下载并核对 SHA-256。手机和平板通过 Windows 上已有的投屏窗口或 USB 采集设备接入。不同显卡、外设和多屏缩放组合的覆盖范围见 [DogSC 功能对照](windows/PARITY.md)。

## 从源码构建

在 Windows 开发机安装 .NET 10 SDK、Visual Studio C++ 桌面开发工具与 Windows 11 SDK。从仓库根目录运行以下命令生成 x64 便携版。

```powershell
.\windows\build.ps1 -Arch x64 -Compact -Zip
```

输出目录为 `windows\dist`。ARM64、安装包、离线构建与命令行导出见[开发说明](windows/交接.md)。Windows 源码在 [windows](windows) 中，根目录的 Swift 实现保留作 macOS 参考。

FoxRec 和 DogSC 源码采用 [MIT 许可](LICENSE)。随附工具、模型和字体遵循各自的[第三方声明](windows/notices/THIRD-PARTY.md)。
