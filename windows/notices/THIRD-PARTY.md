# FoxRec 第三方组件

Windows 版基于神烦老狗（laogou717）的 [DogSC](https://github.com/laogou717/dogsc/tree/5322419) 及 FoxRec 仓库的 Windows 实现。应用源代码的 MIT 声明见根目录 LICENSE。独立工具、模型与字体各自保留原有许可。各项版本与校验值以生成该包时的 FoxRec.csproj、prepare-tools.ps1 及 Tools.sha256 为准。

| 组件 | 版本、来源和随附文件 |
| --- | --- |
| .NET Windows Desktop 与 System.Speech | [.NET 10](https://github.com/dotnet/runtime) 与 [WPF](https://github.com/dotnet/wpf)。随包包含运行时许可与第三方声明。 |
| SkiaSharp | [2.88.9](https://github.com/mono/SkiaSharp/tree/v2.88.9)，用于绘制视频帧和预览。应用包同时复制可用的 NuGet 许可。 |
| FFmpeg 和 FFprobe | 通过子进程调用。默认分发 [FFmpeg-Builds n8.1.4-43-gfc652537fd](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-12-18-12-47) 的 win64 或 winarm64 GPL shared 构建，与同一构建的 DLL 一起使用。[FFmpeg 源码](https://github.com/FFmpeg/FFmpeg/tree/fc652537fd)及[构建配置与依赖](https://github.com/FFmpeg-Builds/FFmpeg-Builds)。许可见 FFmpeg-LICENSE.txt。自定义构建另见 Custom-FFmpeg 文件。 |
| sherpa-onnx | [v1.13.8](https://github.com/k2-fsa/sherpa-onnx/tree/v1.13.8) 与 [ONNX Runtime](https://github.com/microsoft/onnxruntime)，见 sherpa-onnx-LICENSE.txt 和 onnxruntime-LICENSE.txt。 |
| 摄像头局部柔肤 | [OpenCV YuNet 2023mar](https://github.com/opencv/opencv_zoo/tree/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_detection_yunet) 采用 MIT 许可证，见 YuNet-LICENSE.txt。将输入和输出形状调整为 320 像素推理，保持原有权重。使用 Microsoft.ML.OnnxRuntime.Managed 1.28.0 和随附 CPU 运行库。 |
| 语音识别与语音活动检测 | [sherpa-onnx ASR 发布页](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models) 的中文 Zipformer CTC small int8 2025-07-16、[OpenAI Whisper](https://github.com/openai/whisper) Base 或 Small 的 int8 模型、[Silero VAD v5](https://github.com/snakers4/silero-vad)。见 Apache 2.0、Whisper-LICENSE.txt、silero-vad-LICENSE.txt。 |
| 本机语音合成 | [MeloTTS Chinese](https://huggingface.co/myshell-ai/MeloTTS-Chinese) 的 [sherpa-onnx vits-melo-tts-zh_en](https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models) 模型、词表、词典和文本规则。见 MeloTTS-LICENSE.txt。 |
| HTML 动效 | [PuppeteerSharp 25.19.0](https://github.com/hardkoded/puppeteer-sharp) 及依赖。见 PuppeteerSharp、Microsoft.IO.RecyclableMemoryStream、ReactiveExtensionsSharp、WebDriverBiDi 的许可文件。浏览器使用系统已安装的软件。 |
| 字体 | 阿里巴巴普惠体 3.0。声明位于应用目录的 Fonts/LICENSE.txt。 |
| 安装程序 | [NSIS](https://nsis.sourceforge.io/) 3.11，见 NSIS-copyright.txt。 |

此目录的 Tools.sha256 对应当前包内 tools 文件夹。FFmpeg-arm64.sha256 与 Whisper-base.sha256 是构建时的差异清单，可能包含本包未采用的文件。
