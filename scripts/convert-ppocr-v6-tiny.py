#!/usr/bin/env python3
"""Convert the pinned PP-OCRv6 Tiny ONNX graphs to batch-one FP32 ncnn.

Requires numpy and onnx; verification also requires ncnn and onnxruntime.
"""

import argparse
from collections import Counter
from pathlib import Path

import numpy as np
import onnx
from onnx.helper import get_attribute_value
from onnx.numpy_helper import to_array


DEFAULT_MODELS = Path(__file__).resolve().parents[1] / "assets" / "ocr" / "ppocr-v6-tiny"


def require(condition, detail):
    if not condition:
        raise ValueError(f"Unsupported model graph: {detail}")


def convert(source, output):
    graph = onnx.load(source).graph
    constants = {item.name: to_array(item) for item in graph.initializer}
    aliases = {graph.input[0].name: "in0"}
    nodes = {}
    for node in graph.node:
        inputs = [aliases.get(name, name) for name in node.input]
        (top,) = node.output
        if node.op_type == "Identity":
            aliases[top] = inputs[0]
        else:
            nodes[top] = (node.op_type, inputs, {a.name: get_attribute_value(a) for a in node.attribute})

    layers = {"in0": ("Input", [], "", b"")}

    def emit(top, kind, inputs, params="", weights=b""):
        if isinstance(params, dict):
            # Older ncnn text parsers accept at most 15 characters per value.
            params = " ".join(f"{key}={value:.8e}" if isinstance(value, float) else f"{key}={value}"
                              for key, value in params.items())
        layers[top] = (kind, inputs, params, weights)

    def fp32(*arrays):
        return b"".join(np.asarray(a, dtype="<f4").tobytes() for a in arrays)

    def convolution(top, op, inputs, attrs, bias=None):
        x, kernel = inputs
        weight = constants[kernel]
        group = attrs["group"]
        kind = "Convolution" if group == 1 else "ConvolutionDepthWise"
        if op == "ConvTranspose":
            require(group == 1 and set(attrs) <= {"group", "pads", "kernel_shape", "dilations", "strides"}, op)
            kind = "Deconvolution"
            weight = weight.transpose(1, 0, 2, 3)
        kh, kw = attrs["kernel_shape"]
        dh, dw = attrs["dilations"]
        sh, sw = attrs["strides"]
        if attrs.get("auto_pad") == b"SAME_UPPER":
            pt = pl = pb = pr = -233
        else:
            pt, pl, pb, pr = attrs["pads"]
        params = {0: weight.shape[0], 1: kw, 11: kh, 2: dw, 12: dh, 3: sw, 13: sh,
                  4: pl, 14: pt, 15: pr, 16: pb, 5: int(bias is not None), 6: weight.size}
        if group != 1:
            params[7] = group
        weights = b"\0" * 4 + fp32(weight)
        if bias is not None:
            require(bias.size == weight.shape[0], top)
            weights += fp32(bias)
        emit(top, kind, [x], params, weights)

    def gelu(inputs, scale):
        # Match the exact Paddle export: 0.5 * (x * (1 + erf(x / sqrt(2)))).
        mul = nodes.get(inputs[0])
        if float(scale) != 0.5 or mul is None or mul[0] != "Mul":
            return None
        x, y = mul[1]
        add = nodes.get(y)
        if add is None or add[0] != "Add" or float(constants.get(add[1][1], 0)) != 1:
            return None
        erf = nodes.get(add[1][0])
        if erf is None or erf[0] != "Erf":
            return None
        div = nodes.get(erf[1][0])
        if (div is not None and div[0] == "Div" and div[1][0] == x
                and float(constants.get(div[1][1], 0)) == float(np.float32(np.sqrt(2)))):
            return x
        return None

    for top, (op, inputs, attrs) in nodes.items():
        x = inputs[0]
        if op in ("Conv", "ConvTranspose"):
            convolution(top, op, inputs, attrs)
        elif op in ("Add", "Mul", "Div"):
            c = constants.get(inputs[1])
            prev = nodes.get(x)
            gelu_input = gelu(inputs, c) if op == "Mul" and c is not None and c.ndim == 0 else None
            if gelu_input is not None:
                emit(top, "GELU", [gelu_input], {0: 0})
            elif c is None:
                emit(top, "BinaryOp", inputs, {0: {"Add": 0, "Mul": 2, "Div": 3}[op]})
            elif c.ndim == 0:
                emit(top, "BinaryOp", [x], {0: {"Add": 0, "Mul": 2, "Div": 3}[op], 1: 1, 2: float(c)})
            elif op == "Add" and prev is not None and prev[0] in ("Conv", "ConvTranspose"):
                require(c.shape == (1, c.size, 1, 1), top)
                convolution(top, *prev, bias=c)
            elif op == "Add" and prev is not None and prev[0] == "MatMul":
                row, kernel = prev[1]
                weight = constants[kernel]
                require(c.shape == (weight.shape[1],), top)
                emit(top, "InnerProduct", [row], {0: c.size, 1: 1, 2: weight.size},
                     b"\0" * 4 + fp32(weight.T, c))
            else:
                raise ValueError(f"Unexpected constant operand for {op}: {top}")
        elif op in ("Erf", "MatMul"):
            # These must disappear through GELU and biased InnerProduct fusion.
            continue
        elif op in ("Relu", "Sigmoid"):
            emit(top, {"Relu": "ReLU", "Sigmoid": "Sigmoid"}[op], inputs)
        elif op == "HardSigmoid":
            emit(top, op, inputs, {0: float(attrs["alpha"]), 1: float(attrs["beta"])})
        elif op in ("ReduceMean", "GlobalAveragePool"):
            require(op == "GlobalAveragePool" or attrs == {"axes": [2, 3], "keepdims": 1}, top)
            emit(top, "Reduction", inputs, "0=3 1=0 -23303=2,1,2 4=1 5=1")
        elif op in ("AveragePool", "MaxPool"):
            kh, kw = attrs["kernel_shape"]
            sh, sw = attrs["strides"]
            pt, pl, pb, pr = attrs.get("pads", [0, 0, 0, 0])
            require(attrs["ceil_mode"] == 0 and attrs.get("auto_pad") in (None, b"SAME_UPPER"), top)
            emit(top, "Pooling", inputs, {0: int(op == "AveragePool"), 1: kw, 11: kh, 2: sw, 12: sh,
                                          3: pl, 13: pt, 14: pr, 15: pb,
                                          5: 2 if "auto_pad" in attrs else 1,
                                          6: attrs.get("count_include_pad", 0)})
        elif op == "Resize":
            require(attrs == {"mode": b"nearest", "coordinate_transformation_mode": b"asymmetric",
                              "nearest_mode": b"floor"} and len(inputs) == 3, top)
            n, c, h, w = constants[inputs[2]]
            require(n == c == 1 and constants[inputs[1]].size == 0, top)
            emit(top, "Interp", [x], {0: 1, 1: float(h), 2: float(w)})
        elif op == "Concat":
            require(attrs["axis"] == 1, top)
            emit(top, op, inputs, {0: 0})
        elif op in ("Squeeze", "Unsqueeze"):
            require(constants[inputs[1]].tolist() in ([2], [-2]), top)
            if op == "Squeeze":
                emit(top, op, [x], {1: 1})
            else:
                emit(top, "ExpandDims", [x], "-23303=1,1")
        elif op == "Transpose":
            require(attrs["perm"] == [0, 2, 1], top)
            emit(top, "Permute", inputs, {0: 1})
        elif op == "BatchNormalization":
            slope, bias, mean, variance = (constants[v] for v in inputs[1:])
            emit(top, "BatchNorm", [x], {0: slope.size, 1: float(attrs["epsilon"])},
                 fp32(slope, mean, variance, bias))
        elif op == "Softmax":
            require(attrs["axis"] == 2, top)
            emit(top, op, inputs, {0: 1, 1: 1})
        else:
            raise ValueError(f"Unsupported operator {op}: {top}")

    final = graph.output[0].name
    if source.stem == "det":
        emit("out0", "Squeeze", [final], {2: 1})
    else:
        layers["out0"] = layers.pop(final)

    # Remove dead fusion inputs, and split live fan-outs for ncnn light mode.
    live = {"out0"}
    for top, (_, inputs, _, _) in reversed(layers.items()):
        if top in live:
            live.update(inputs)
    require(live <= layers.keys(), f"unfused blobs: {live - layers.keys()}")
    uses = Counter(v for top, (_, inputs, _, _) in layers.items() if top in live for v in inputs)
    names = {"in0": "in0", "out0": "out0"}
    splits = {}
    lines = []
    weights = bytearray()
    blob_count = 0

    def line(kind, inputs, outputs, params=""):
        nonlocal blob_count
        fields = [kind, f"layer{len(lines)}", str(len(inputs)), str(len(outputs)), *inputs, *outputs]
        lines.append(" ".join([*fields, params] if params else fields))
        blob_count += len(outputs)

    for top, (kind, inputs, params, data) in layers.items():
        if top not in live:
            continue
        name = names.setdefault(top, f"blob{blob_count}")
        bottoms = []
        for v in inputs:
            uses[v] -= 1
            bottoms.append(splits[v].pop() if v in splits else names[v])
        line(kind, bottoms, [name], params)
        weights.extend(data)
        if uses[top] > 1:
            outputs = [f"{name}_{i}" for i in range(uses[top])]
            line("Split", [name], outputs)
            splits[top] = outputs.copy()

    output.mkdir(parents=True, exist_ok=True)
    (output / f"{source.stem}.param").write_text(
        f"7767517\n{len(lines)} {blob_count}\n" + "\n".join(lines) + "\n", encoding="ascii")
    (output / f"{source.stem}.bin").write_bytes(weights)


def verify(source, output):
    import ncnn
    import onnxruntime as ort

    options = ort.SessionOptions()
    options.intra_op_num_threads = 2
    session = ort.InferenceSession(str(source), options, providers=["CPUExecutionProvider"])
    kind = source.stem
    shapes = ([(32, 32), (32, 96), (64, 32), (96, 160), (320, 320), (640, 960), (960, 640)]
              if kind == "det" else [(48, width) for width in (320, 321, 337, 640, 1279, 1600, 3199, 3200)])
    rng = np.random.default_rng(42)
    with ncnn.Net() as net:
        net.opt.num_threads = 2
        net.opt.use_fp16_packed = False
        net.opt.use_fp16_storage = False
        net.opt.use_fp16_arithmetic = False
        net.opt.use_bf16_storage = False
        net.opt.use_vulkan_compute = False
        if net.load_param(str(output / f"{kind}.param")) or net.load_model(str(output / f"{kind}.bin")):
            raise RuntimeError(f"Could not load {kind} in ncnn")
        for h, w in shapes:
            data = rng.uniform(-1, 1, (3, h, w)).astype(np.float32)
            (expected,) = session.run(None, {session.get_inputs()[0].name: data[None]})
            expected = expected[0, 0] if kind == "det" else expected[0]
            with net.create_extractor() as extractor:
                if extractor.input("in0", ncnn.Mat(data)):
                    raise RuntimeError(f"Could not set {kind} input")
                status, result = extractor.extract("out0")
                if status or result.dims != 2 or result.elempack != 1 or result.elemsize != 4:
                    raise RuntimeError(f"Unexpected {kind} output: status {status}, dimensions {result.dims}")
                actual = np.asarray(result)
                if actual.shape != expected.shape:
                    raise RuntimeError(f"Shape mismatch: {actual.shape} versus {expected.shape}")
                np.testing.assert_allclose(actual, expected, atol=3e-5, rtol=2e-4)
                error = np.abs(actual - expected)
                print(f"{kind} {h}x{w} -> {actual.shape}: max abs {error.max():.3g}, mean abs {error.mean():.3g}",
                      flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--onnx-dir", type=Path, default=DEFAULT_MODELS)
    parser.add_argument("--output", type=Path, default=DEFAULT_MODELS)
    parser.add_argument("--verify", action="store_true", help="compare generated models against ONNX Runtime")
    args = parser.parse_args()
    for kind in ("det", "rec"):
        source = args.onnx_dir / f"{kind}.onnx"
        convert(source, args.output)
        if args.verify:
            verify(source, args.output)


if __name__ == "__main__":
    main()
