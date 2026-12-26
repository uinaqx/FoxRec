## FoxRec 0.5.0 正式版

现在可以把唯一的视频片段往后拖，留出片头。把鼠标放在预览画面上滚动，就能生成一条可编辑的缩放。点录制条的 **「…」→「练习拖动和运镜」** 即可在独立工程里试用。

### 选择 Windows 11 下载包

| 电脑 | 推荐安装版 | 免安装 Base | 免安装 Small |
| --- | --- | --- | --- |
| Intel / AMD | [x64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-x64-compact-Setup.exe) | [x64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-x64-compact.zip) | [x64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-x64.zip) |
| Windows on Arm | [ARM64 安装程序](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-arm64-compact-Setup.exe) | [ARM64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-arm64-compact.zip) | [ARM64 Small ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-arm64.zip) |

两个安装包都内置 Whisper Base。Small 便携包提供更大的多语言模型。便携版请完整解压到新目录，保留 Demo 文件夹。ARM64 编辑器、采集器和媒体工具原生运行，安装引导使用 x64 仿真。**本版未经 Authenticode 签名**，请核对同页的 [SHA-256 摘要](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/SHA256SUMS.txt)。

### 从 0.4 升级后

- 点**齿轮**或按 `Ctrl+,` 打开设置。关闭后回到原来的录制条，连续切换录制来源时浮条保持在原位。快捷菜单可以连续调整帧率、倒计时和运镜模式。
- 抓住**主视频中间**移动，松手后片段停在新位置。双击空白即可合拢。拖动时按住 `Ctrl` 临时取消吸附，`Alt+←/→` 可以逐帧微调。按住中键或用 `Shift+滚轮` 横向浏览。越过片尾浏览不会延长导出时长。
- 指向预览里要放大的位置，**向上滚动**，无需选中或切开视频。拖动画面重新取景，绿色缩放条可单独移动、调时长。右侧可直接切换倍率、时长或移除。按 `Z` 居中放大，连续滚动可以一次撤销。
- 拖动边缘修剪，按住 **Ctrl 拖右边缘**变速。按 `Shift+Z` 切换逐帧刻度，全片时间线最高放大 4096 倍。可分离主录屏的麦克风和系统声音，单独剪辑或重新关联。摄像头、麦克风支持独立的多点校时。

### 录制与交付

- 新装默认 60 FPS，升级保留原有选择。勾选「跟随源画面」按来源时间记录更新。兼容模式可合并静止帧。录制窗口时，可以只录目标应用的声音。
- 只交付 1080p 时，录 4K 桌面可选宽高减半。需要看清小字或后期放大时，建议保留原尺寸。录制详情可查看逐秒采样、写入和漏采时段，并可逐帧检查成片。
- 预览按窗口和 DPI 选择工作尺寸。改进逐帧检查、跳剪、静止画面和多图层导出。常规 MP4 保持固定帧率，可选「合并相同帧」减少完全相同的合成画面。
- 更新了 DogSC 工程导入、摄像头贴边与缩放联动、画框圆角、背景相册和工作区。按 `Ctrl+P` 查找命令。按 `F1` 重看引导。

### 测试与限制

[1080p 动态窗口测试](https://github.com/uinaqx/FoxRec/actions/runs/51617178079)中，跟随源画面模式在 x64 和 ARM64 上每秒分别录到 59.56 和 55.54 张不同画面。两份三分钟录屏均无相邻重复编号，仍有漏采。[同机对照](https://github.com/uinaqx/FoxRec/actions/runs/51892070242)中，教程预览中位耗时分别减少 53.51% 和 61.86%，教程导出分别减少 33.09% 和 42.91%。

[验收记录](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-Windows-QA.md)列出 Windows x64 和 ARM64 的操作测试、60 FPS 动态窗口对照、长录、预览和导出耗时。[QA 压缩包](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-QA.zip)包含随包实测结果、构建提交号和中英文界面截图。

不同画面能否达到每秒 60 张，取决于源窗口刷新、Windows 画面交付和编码负载。云端覆盖合成画面和虚拟音频。真实摄像头、蓝牙、显卡硬编码、HDR 和混合 DPI 多屏仍需按设备确认。

[中文手册](https://github.com/uinaqx/FoxRec/blob/windows-0.5.0/windows/README.md) · [English guide](https://github.com/uinaqx/FoxRec/blob/windows-0.5.0/windows/README.en.md) · [DogSC 功能对照](https://github.com/uinaqx/FoxRec/blob/windows-0.5.0/windows/PARITY.md) · [1080p 示例](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-demo.mp4) · [4K60 示例](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-demo-4K60.mp4) · [本版源码](https://github.com/uinaqx/FoxRec/releases/download/windows-0.5.0/FoxRec-source.zip)
