# FoxRec for Windows

FoxRec 是基于 [DogSC](https://github.com/laogou717/dogsc)（原作者：神烦老狗，MIT License）深度改造的 Windows 11 x64 原生录屏与运镜剪辑工具。

在 Windows 11 x64 上解压整个便携包，打开 `FoxRec-win-x64/FoxRec.exe`。程序内置 .NET 10 运行时、原生采集程序（`FoxRec.Capture.exe`）和 FFmpeg。首次运行可在录制浮条上点「… → 打开项目」选择随包的 `Demo/project.dogscwin` 体验剪辑。

## 录制与编辑

- 单击或滚动浮条左侧的来源，依次选择显示器、窗口或区域。按红色录制键后选择具体目标。系统声音、麦克风和摄像头可以分别在浮条或「设置 → 录制」中开关。在浮条「…」菜单或「设置 → 录制」中可切换**手动模式**：录制时不自动缩放，按快捷键（默认 `↑`，可自定义）即可开启镜头聚焦并平滑跟踪鼠标，再按一次取消聚焦。录制期间支持暂停/继续，点击「标记」或按 `Ctrl+Alt+M` 添加时间标记，悬浮提词器不会被录进画面。
- 「结束录制」后进入编辑器。原始素材、光标轨迹和项目清单（`.foxrec`，兼容打开旧版 `.dogscwin`）默认保存在用户「视频」文件夹下的 `FoxRec` 目录。移动项目时请复制整个项目文件夹。
- 拖动播放头，按 `S` 分割。主视频片段支持直接左右边缘裁切、拖动中部平滑重排（带悬浮阴影与相邻片段让位动画）、变速、删除与 `Ctrl+Z` / `Ctrl+Y` 撤销重做。
- 在效果轨空白处**双击**或**按住鼠标横向拖拽**即可新建独立效果片段，支持磁吸对齐播放头/片段边界/相邻同轨效果条边缘。相邻主片段或紧邻运镜效果片段之间手动设置不同缩放倍率/焦点位置时，会自动以非线性贝塞尔曲线平滑滑动过渡。
- 「导出」支持 MP4（H.264/AAC）、M4A 仅音频与原始素材打包，支持原始分辨率、1080p、1440p、4K 与 30/60 FPS。

## 源码构建

在带 C++ 桌面工作负载的 Visual Studio 2022、Windows SDK 10.0.26100 或更高版本、.NET 10 SDK 环境下运行以下命令：

```powershell
.\windows\build.ps1 -FFmpegBin 'C:\ffmpeg\bin' -Zip
```

可通过 `-Dotnet` 指定私有 SDK 的 `dotnet.exe`。输出位于 `windows/dist/FoxRec-win-x64/` 与 `windows/dist/FoxRec-Windows-x64.zip`。更多开发与验证明细见 [项目交接](交接.md)。
