#!/usr/bin/env python3
"""Export the official Tiny models to FP32 ncnn (tested with Python 3.12).

Install paddlepaddle==3.3.1 paddle2onnx==2.1.0 onnx==1.17.0
onnxruntime==1.24.4 onnx-graphsurgeon packaging PyYAML in the active
virtual environment first. For --verify, also install ncnn==1.0.20260114.
"""

import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

import yaml


REVISIONS = {
    "det": "d3177d4e5551463292a61e27cfca2b53e7c3fe9d",
    "rec": "0736086f72f666350ebcdc0c3a504eeac89cdfad",
}
DEFAULT_OUTPUT = Path(__file__).resolve().parents[1] / "assets" / "ocr" / "ppocr-v6-tiny"


def download(url, destination):
    subprocess.run(["curl", "--fail", "--silent", "--show-error", "--location",
                    "--retry", "2", "--max-time", "120", "--output", str(destination), url], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--verify", action="store_true", help="compare ncnn and ONNX Runtime inference")
    parser.add_argument("--keep-onnx", action="store_true", help="also copy the intermediate ONNX models")
    args = parser.parse_args()
    exporter = shutil.which("paddle2onnx")
    if exporter is None:
        parser.error("paddle2onnx must be on PATH (activate the export environment)")

    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary)
        for kind, revision in REVISIONS.items():
            model = f"PP-OCRv6_tiny_{kind}"
            source = root / kind
            source.mkdir()
            for filename in ("inference.json", "inference.pdiparams", "inference.yml"):
                download(f"https://huggingface.co/PaddlePaddle/{model}/resolve/{revision}/{filename}", source / filename)
            subprocess.run([exporter, "--model_dir", str(source), "--model_filename", "inference.json",
                            "--params_filename", "inference.pdiparams", "--save_file", str(root / f"{kind}.onnx"),
                            "--opset_version", "13"], check=True)

        converter = Path(__file__).with_name("convert-ppocr-v6-tiny.py")
        command = [sys.executable, str(converter), "--onnx-dir", str(root), "--output", str(root)]
        if args.verify:
            command.append("--verify")
        subprocess.run(command, check=True)

        config = yaml.safe_load((root / "rec" / "inference.yml").read_text(encoding="utf-8"))["PostProcess"]
        (root / "characters.json").write_text(json.dumps(config["character_dict"], ensure_ascii=False), encoding="utf-8")
        download("https://www.apache.org/licenses/LICENSE-2.0.txt", root / "LICENSE")
        (root / "NOTICE").write_text("PaddlePaddle PP-OCRv6 Tiny (Apache-2.0), converted to FP32 ncnn via ONNX.\n" + "".join(
            f"https://huggingface.co/PaddlePaddle/PP-OCRv6_tiny_{kind}/tree/{revision}\n"
            for kind, revision in REVISIONS.items()), encoding="utf-8")
        args.output.mkdir(parents=True, exist_ok=True)
        filenames = ["det.param", "det.bin", "rec.param", "rec.bin", "characters.json", "LICENSE", "NOTICE"]
        if args.keep_onnx:
            filenames.extend(("det.onnx", "rec.onnx"))
        for filename in filenames:
            shutil.copyfile(root / filename, args.output / filename)


if __name__ == "__main__":
    main()
