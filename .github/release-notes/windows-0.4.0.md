## FoxRec 0.4.0 正式版

录制后即可预览、剪辑和导出。原始视频、摄像头、麦克风、系统声音、光标和字幕可在同一个工程中继续编辑。

### 选择 Windows 11 下载包

| 电脑 | 推荐安装版 | 免安装 Base | 免安装 Small |
| --- | --- | --- | --- |
| Intel / AMD | [x64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact-Setup.exe) | [x64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact.zip) | [x64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64.zip) |
| Windows on Arm | [ARM64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact-Setup.exe) | [ARM64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact.zip) | [ARM64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64.zip) |

安装版内置 Whisper Base，可从 0.3.1 x64 预览版升级。Small 包使用更大的多语言模型。便携包请解压到新目录，保留 Demo 文件夹。ARM64 主程序、采集器和媒体工具原生运行，安装引导使用 x64 仿真。**本版未经 Authenticode 签名**，请核对同页的 [SHA-256 文件](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/SHA256SUMS.txt)。

### 从录制到剪辑

- **录制浮条**显示音量、帧率和可用空间。可按有效时长定时停止，收到麦克风中断提示，录完从预览卡进入编辑。提词器支持从光标读、手动翻行和本机语音跟读。
- **相机工作室**可在录制前调节镜像、面部柔肤和亮度。录制后可以裁去黑边，调整画中画的位置、形状和音画同步。连续切点共用解码器，切到全屏时保留更多细节。
- **时间线扫视**在暂停时预览指针处的画面。按 `S` 分割，`Q` 或 `W` 修剪，悬停在接缝可合并片段或还原原始素材。可在播放头插入黑场或自选颜色的色卡。支持多轨选择、主轨和叠加轨互移，以及单独预览源素材。
- **画布编辑**支持透明贴图粘贴、分层调色、关键帧、隐私遮罩、开场排序、点击运镜和可拖动的缓动曲线。可在点阵工作区和宽播放栏之间切换。
- **字幕与动效**提供本机识别与配音、双语校对、SRT / WebVTT、人工修订保护和 10 款可编辑的中英文 HTML 动效模板。外部助手和 MCP 可按需开启。大型工程支持分批读取字幕，助手修改可以逐项复核。
- **导出**支持 H.264、HEVC、M4A、GIF 和 PNG。用 `I` / `O` 设置范围，或按 `Alt+X` 导出选中的主片段范围。按标记分章时可同时生成各章字幕和清单。
- **最近项目**可搜索和置顶工程。项目历史版本与录制恢复入口可帮助找回上一次可用的编辑。

从「… → 打开示例副本」开始，按 `F1` 查看分步引导。可先观看 [1080p 30 FPS](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo.mp4) 或 [4K 60 FPS](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo-4K60.mp4) 示例。

### 运行速度与验证

[同机测试](https://github.com/uinaqx/FoxRec/actions/runs/51433263423)使用相同工具和示例，对原主分支和新版交替测量三次。1080p 示例导出耗时中位数在 x64 上从 13.76 秒降到 7.20 秒，在 ARM64 上从 14.00 秒降到 6.03 秒。两种架构各导出 205 帧，和原主分支对照的 SSIM 约为 0.9954。另一个 20 段相机测试的导出耗时分别降低了 48.45% 和 56.33%。

[动态窗口测试](https://github.com/uinaqx/FoxRec/actions/runs/51413510064)使用 1920×1080 的合成窗口。选择 60 FPS 后，x64 和 ARM64 每秒分别录到约 54.15 和 53.97 张不同的画面。视频中可能包含重复帧。实际速度随素材、设备和系统负载而变。

[一小时长录](https://github.com/uinaqx/FoxRec/actions/runs/51423401492)与[同时运行另一个编码器的测试](https://github.com/uinaqx/FoxRec/actions/runs/51434113562)均覆盖 x64、ARM64 上的标准和兼容模式。每组一小时文件解码 108001 帧，包含 59 次暂停与 719 次测试画面切换，均未发现暂停画面。

请查看[云端验收记录](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/验收记录.md)和[随包检查报告及中英文截图](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-QA.zip)。云端使用合成画面和音源，未覆盖所有显卡、真实摄像头、蓝牙和多屏缩放组合。手机和平板使用已有投屏窗口或 USB 视频采集设备。

[中文使用指南](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/README.md) · [English guide](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/README.en.md) · [DogSC 工作流对照](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/PARITY.md) · [报告问题](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

FoxRec 基于神烦老狗的 [DogSC](https://github.com/laogou717/dogsc)，遵循 [MIT 许可证](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/LICENSE)。随附工具和模型的许可详见[第三方声明](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/notices/THIRD-PARTY.md)。
