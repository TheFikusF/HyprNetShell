#!/usr/bin/env python3
"""Vendor Lucide core and Lab SVGs from a tagged upstream release."""

import argparse
import io
import json
import re
import tarfile
from pathlib import Path
from urllib.request import urlopen

REPO = "lucide-icons/lucide"
ROOT = Path(__file__).resolve().parents[1]
DESTINATION = ROOT / "assets/icons/lucide"


def download(url):
    with urlopen(url, timeout=60) as response:
        return response.read()


def read_release(version):
    url = f"https://codeload.github.com/{REPO}/tar.gz/refs/tags/{version}"
    files = {}
    with tarfile.open(fileobj=io.BytesIO(download(url)), mode="r:gz") as archive:
        for member in archive:
            parts = member.name.split("/")[1:]
            if parts == ["LICENSE"]:
                output = Path("LICENSE")
            elif len(parts) == 2 and parts[0] in ("icons", "lab") and re.fullmatch(r"[a-z0-9-]+\.svg", parts[1]):
                output = Path(parts[1]) if parts[0] == "icons" else Path(*parts)
            else:
                continue
            if member.isfile():
                files[output] = archive.extractfile(member).read()
    if Path("LICENSE") not in files or not all(
        any(path.suffix == ".svg" and path.parent == directory for path in files)
        for directory in (Path("."), Path("lab"))
    ):
        raise ValueError("Release archive is missing core icons, Lab icons, or the license")
    return files


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("version", nargs="?", help="Release tag (defaults to the latest stable release)")
    args = parser.parse_args()
    version = args.version or json.loads(download(f"https://api.github.com/repos/{REPO}/releases/latest"))["tag_name"]
    if not re.fullmatch(r"v?\d+\.\d+\.\d+", version):
        parser.error(f"Unsupported release tag: {version}")

    files = read_release(version)
    references = {
        Path(name)
        for source in (ROOT / "Core/Assets").glob("*.cs")
        for name in re.findall(r'assets/icons/lucide/([^"\s]+\.svg)', source.read_text(encoding="utf-8"))
    }
    missing = references - files.keys()
    if missing:
        parser.exit(1, "Release is missing referenced icons; no files changed: "
                    + ", ".join(map(str, sorted(missing))) + "\n")

    files[Path("VERSION")] = f"{version}\n".encode()
    for relative, data in sorted(files.items()):
        target = DESTINATION / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        if not target.is_file() or target.read_bytes() != data:
            target.write_bytes(data)
    for directory in (DESTINATION, DESTINATION / "lab"):
        for stale in directory.glob("*.svg"):
            if stale.relative_to(DESTINATION) not in files:
                stale.unlink()

    embedded_license = ROOT / "assets/licenses/icons/lucide-LICENSE"
    license_data = files[Path("LICENSE")]
    if not embedded_license.is_file() or embedded_license.read_bytes() != license_data:
        embedded_license.write_bytes(license_data)

    counts = [sum(path.parent == directory and path.suffix == ".svg" for path in files)
              for directory in (Path("."), Path("lab"))]
    print(f"Vendored Lucide {version}: {counts[0]} core icons and {counts[1]} Lab icons")


if __name__ == "__main__":
    main()
