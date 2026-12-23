"""Recreate FoxRec's CPU-sized YuNet from OpenCV Zoo. Needs onnx 1.17.0.

Only shape metadata changes. All learned weights and operators are retained.
"""
from hashlib import sha256
from pathlib import Path
import sys

import onnx


def prepare(source):
    data = source.read_bytes()
    if sha256(data).hexdigest() != "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4":
        raise ValueError("Expected the OpenCV Zoo face_detection_yunet_2023mar.onnx model")
    model = onnx.load_from_string(data)
    side = 320
    for dimension in model.graph.input[0].type.tensor_type.shape.dim[2:]:
        dimension.dim_value = side
    for output in model.graph.output:
        stride = int(output.name.split("_")[-1])
        output.type.tensor_type.shape.dim[1].dim_value = (side // stride) ** 2
    # The optional intermediate dimensions still refer to the old 640px grid.
    del model.graph.value_info[:]
    onnx.checker.check_model(model, full_check=True)
    result = model.SerializeToString(deterministic=True)
    target = Path(__file__).with_name("yunet-320.onnx")
    target.write_bytes(result)
    print(sha256(result).hexdigest(), target.name)


if __name__ == "__main__":
    prepare(Path(sys.argv[1]))
