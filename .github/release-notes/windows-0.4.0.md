## FoxRec 0.4.0 正式版

录制后即可预览、剪辑和导出。原始视频、摄像头、麦克风、系统声音、光标和字幕可在同一个工程中继续编辑。

### 选择 Windows 11 下载包

| 电脑 | 推荐安装版 | 免安装 Base | 免安装 Small |
| --- | --- | --- | --- |
| Intel / AMD | [x64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact-Setup.exe) | [x64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact.zip) | [x64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64.zip) |
| Windows on Arm | [ARM64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact-Setup.exe) | [ARM64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact.zip) | [ARM64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64.zip) |

安装版内置 Whisper Base，可从 0.3.1 x64 预览版升级。Small 包使用更大的多语言模型。便携包请解压到新目录，保留 Demo 文件夹。ARM64 主程序、采集器和媒体工具原生运行，安装引导使用 x64 仿真。**本版未经 Authenticode 签名**，请核对同页的 [SHA-256 文件](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/SHA256SUMS.txt)。

### 从录制到剪辑

- **录制浮条**显示音量、帧率和可用空间。支持按有效时长定时停止和麦克风中断提示。录制窗口时，关闭目标窗口会自动结束并保存。录完可从预览卡进入编辑。改进慢启动音频设备的等待逻辑，减少开头静音。「录制详情」可查看首包等待时间与开头补齐量。提词器支持从光标读、手动翻行和本机语音跟读。
- **兼容录制**检测大范围刷新时的新旧画面交界，必要时重读所选区域。两种架构通过[快速换色检查](https://github.com/uinaqx/FoxRec/actions/runs/51477238603)，每份视频包含 1439 次画面切换。
- **相机工作室**可在录制前调节镜像、面部柔肤和亮度。录制后可以裁去黑边，调整画中画的位置、形状和音画同步。连续切点共用解码器，切到全屏时保留更多细节。
- **时间线扫视**在暂停时预览指针处的画面。按 `S` 分割，`Q` 或 `W` 修剪，悬停在接缝可合并片段或还原原始素材。可在播放头插入黑场或自选颜色的色卡。支持多轨选择、主轨和叠加轨互移，以及单独预览源素材。
- **画布编辑**支持透明贴图粘贴、分层调色、关键帧、隐私遮罩、开场排序、点击运镜和可拖动的缓动曲线。可在点阵工作区和宽播放栏之间切换。
- **立体声音效**可用 17 种本机声音分层制作。每一层可以单独调节时间、音量、音高和左右声像。试听后将组合一次性放到播放头。
- **字幕与动效**提供本机识别与配音、双语校对、SRT / WebVTT、人工修订保护和 10 款可编辑的中英文 HTML 动效模板。外部助手和 MCP 可按需开启。大型工程支持分批读取字幕。助手可提议调整字幕样式、制作动效或叠加音效。可以先复核再应用。共享光标位置需单独开启。
- **本机协作**覆盖 DogSC 的全部 36 个工具名称，另有 3 个 Windows 入口。可按口播词序制作字幕、定位动效，复核共享的画面和声音。截图先在本机预览，经确认才会写出。参数及确认方式见[工具说明](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/交接.md#本机-mcp)。
- **导出**支持 H.264、HEVC、M4A、GIF 和 PNG。用 `I` / `O` 设置范围，或按 `Alt+X` 导出选中的主片段范围。按标记分章时可同时生成各章字幕和清单。
- **最近项目**可搜索和置顶工程。项目历史版本与录制恢复入口可帮助找回上一次可用的编辑。

从「… → 打开示例副本」开始，按 `F1` 查看分步引导。可先观看 [1080p 30 FPS](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo.mp4) 或 [4K 60 FPS](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo-4K60.mp4) 示例。

### 运行速度与验证

[同机测试](https://github.com/uinaqx/FoxRec/actions/runs/51477257244)使用相同工具和示例，对原主分支和新版交替测量三次。1080p 示例导出耗时中位数在 x64 上从 13.30 秒降到 7.32 秒，在 ARM64 上从 13.79 秒降到 6.32 秒。两种架构各导出 205 帧，和原主分支对照的 SSIM 约为 0.9954。另一个 20 段相机测试的导出耗时分别降低了 47.67% 和 62.61%。

[动态窗口测试](https://github.com/uinaqx/FoxRec/actions/runs/51477252648)使用 1920×1080 的合成窗口。选择 60 FPS 后，x64 和 ARM64 每秒分别录到约 54.28 和 51.59 张不同的画面。视频中可能包含重复帧。实际速度随素材、设备和系统负载而变。

[一小时长录](https://github.com/uinaqx/FoxRec/actions/runs/51476566809)与[同时运行另一个编码器的测试](https://github.com/uinaqx/FoxRec/actions/runs/51476575436)均覆盖 x64、ARM64 上的标准和兼容模式。每组一小时文件解码 108001 帧，包含 59 次暂停与 719 次测试画面切换，均未发现暂停画面。另做[关窗与强制中断检查](https://github.com/uinaqx/FoxRec/actions/runs/51478521848)，32 份视频均可完整解码。

[双音轨长录](https://github.com/uinaqx/FoxRec/actions/runs/51476571284)在 Wine 11 的隔离桌面上运行 Windows x64 采集器，同时输入两路不同频率的测试音。一小时后两轨的采样帧数完全一致，逐秒检查均为 3600 / 3600 个窗口命中预期主频。

请查看[云端验收记录](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/验收记录.md)和[随包检查报告及中英文截图](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-QA.zip)。云端使用合成画面和音源，未覆盖所有显卡、真实摄像头、蓝牙和多屏缩放组合。手机和平板使用已有投屏窗口或 USB 视频采集设备。

[中文使用指南](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/README.md) · [English guide](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/README.en.md) · [DogSC 工作流对照](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/PARITY.md) · [报告问题](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

FoxRec 基于神烦老狗的 [DogSC](https://github.com/laogou717/dogsc)，遵循 [MIT 许可证](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/LICENSE)。随附工具和模型的许可详见[第三方声明](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/notices/THIRD-PARTY.md)。
