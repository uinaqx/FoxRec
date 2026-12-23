# Local camera smoothing

The application embeds an adapted [OpenCV YuNet](https://github.com/opencv/opencv_zoo/tree/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_detection_yunet) detector under the [MIT license](../notices/YuNet-LICENSE.txt). The Windows build uses a 320 × 320 input and matching output dimensions. All learned weights and operators are unchanged. Positional data is processed in memory only.

To reproduce the model, download the original `face_detection_yunet_2023mar.onnx` from the linked revision or use a Git LFS checkout. Install `onnx==1.17.0` in a Python environment with `protobuf==5.29.5` and run the following in this directory.

```sh
python prepare_yunet.py /path/to/face_detection_yunet_2023mar.onnx
```

The script checks the source file against its published [Git LFS digest](https://github.com/opencv/opencv_zoo/blob/48b10fa505aeb51fbd127fc60a5c660040e823b7/models/face_detection_yunet/face_detection_yunet_2023mar.onnx). The expected SHA-256 of `yunet-320.onnx` is `d4914077f9b91524e9c52e34507abe9ea7fe274ad484038af8d16eede887803c`.

The build uses the managed [ONNX Runtime](https://github.com/microsoft/onnxruntime) binding and the native CPU runtime included with sherpa-onnx. No Python installation or model download is required to run FoxRec.
