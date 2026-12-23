## FoxRec 0.4.0 正式版

录制后即可预览、剪辑和导出。原始视频、摄像头、麦克风、系统声音、光标和字幕可在同一个工程中继续编辑。

### 选择 Windows 11 下载包

| 电脑 | 推荐安装版 | 免安装 Base | 免安装 Small |
| --- | --- | --- | --- |
| Intel / AMD | [x64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact-Setup.exe) | [x64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact.zip) | [x64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64.zip) |
| Windows on Arm | [ARM64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact-Setup.exe) | [ARM64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact.zip) | [ARM64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64.zip) |

安装版内置 Whisper Base，可从 0.3.1 x64 预览版升级。Small 包使用更大的多语言模型。便携包请解压到新目录，保留 Demo 文件夹。ARM64 主程序、采集器和媒体工具原生运行，安装引导使用 x64 仿真。**本版未经 Authenticode 签名**，请核对同页的 [SHA-256 文件](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/SHA256SUMS.txt)。

### 新功能

- **录制**。录制浮条可看音量、帧率和磁盘余量，按有效时长定时停止。摄像头工作室可试调镜像、柔肤和提亮。提词器支持从光标读、手动翻行和本机语音跟读。完成卡可直接进入编辑或先保存。
- **剪辑**。可跨轨选择和移动素材，保留可编辑的声音、样式和关键帧。用鼠标点击生成运镜，拖动缓动曲线、裁切主画面、设置分层调色和隐私遮罩。
- **字幕与动效**。本机识别和配音、双语字幕、SRT / WebVTT、人工修订保护，另有 10 款可编辑的中英文 HTML 动效模板。外部助手和 MCP 可按需启用。
- **交付与恢复**。按 `I` / `O` 设置导出范围，按标记生成 MP4 或 M4A 章节、SRT 和章节清单。支持 PNG、GIF、工程版本恢复与最近项目搜索。

从「… → 打开示例副本」开始，按 `F1` 查看分步引导。试看片：[1080p 30 FPS](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo.mp4) · [4K 60 FPS](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-demo-4K60.mp4)。

### 运行速度与验证

[同机测试](https://github.com/uinaqx/FoxRec/actions/runs/51405855577)使用相同工具和示例，交替运行三次，取耗时中位数。1080p 示例导出在 x64 上从 13.35 秒降到 7.37 秒，在 ARM64 上从 13.53 秒降到 5.87 秒。两种架构各导出 205 帧，和原主分支对照的 SSIM 约为 0.9954。实际速度随素材和设备而变。

请查看[云端验收记录](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/验收记录.md)和[随包检查报告及中英文截图](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-QA.zip)。云端使用合成画面和音源，未覆盖所有显卡、真实摄像头、蓝牙和多屏缩放组合。手机和平板使用已有投屏窗口或 USB 视频采集设备。

[中文使用指南](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/README.md) · [English guide](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/README.en.md) · [DogSC 工作流对照](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/PARITY.md) · [报告问题](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

FoxRec 基于神烦老狗的 [DogSC](https://github.com/laogou717/dogsc)，遵循 [MIT 许可证](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/LICENSE)。随附工具和模型的许可详见[第三方声明](https://github.com/uinaqx/FoxRec/blob/windows-0.4.0/windows/notices/THIRD-PARTY.md)。
