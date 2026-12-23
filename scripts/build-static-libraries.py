#!/usr/bin/env python3
"""Build pinned ZXing-C++, ncnn, and Linux x64 SQLite, SkiaSharp and HarfBuzzSharp archives."""

import argparse
import ast
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import tarfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parent.parent
BUILD = ROOT / "Native" / "build"
ZXING_VERSION = "2.3.0"
ZXING_SHA256 = "64e4139103fdbc57752698ee15b5f0b0f7af9a0331ecbdc492047e0772c417ba"
NCNN_VERSION = "20260113"
NCNN_SHA256 = "2fdc5c6e37f8552921a9daad498a1be54a6fa6edd32c1a9e3030b27fab253b47"
SKIA_REVISION = "bdd0c3a8eaba1afa7148f02bba3a07f94e682847"  # SkiaSharp v4.151.1
SKIA_SHA256 = "0e58036bbe8395e54c54456914840bf3906d5f4df30be1d74eb01d02903ab476"
SQLITE_VERSION = "3530300"  # SQLitePCLRaw 2.1.12 ships SQLite 3.53.3.
SQLITE_SHA256 = "646421e12aac110282ef8cc68f1a62d4bb15fc7b8f09da0b53e29ee690500431"
# SkiaSharp v4.148.0 scripts/VERSIONS.txt identifies HarfBuzzSharp 14.2.0.
# Its externals/skia (1a155bae3ac86db6d3efbd996f00e774b6a7b722) DEPS pins this source.
HARFBUZZ_REVISION = "b0ffab42d473eb380ad0fcf42730e0f1868cbc97"
HARFBUZZ_SHA256 = "f1b3ded79afb04296a328d1a2049484717321d786a138b56e301b75300b48c1a"
HARFBUZZ_BINDING_REVISION = "4e4ce7af7ea8702593af5aeb25d05c65ffb74e90"  # v4.148.0
HARFBUZZ_BINDING_SHA256 = "61b520c65bec04e3f5fca74b83261eeb2a4944374e0310810792bc5293a8aed3"


def run(*arguments, cwd=ROOT):
    subprocess.run(arguments, cwd=cwd, check=True)


def download(url, destination, digest=None):
    if not destination.exists():
        print(f"Downloading {url}", flush=True)
        temporary = destination.with_suffix(destination.suffix + ".partial")
        with urllib.request.urlopen(url, timeout=120) as response, temporary.open("wb") as output:
            shutil.copyfileobj(response, output)
        temporary.replace(destination)
    if digest and hashlib.sha256(destination.read_bytes()).hexdigest() != digest:
        raise RuntimeError(f"Checksum mismatch: {destination}; remove it and retry")


def extract_tar(archive, destination):
    destination.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive) as source:
        source.extractall(destination, filter="data")


def update_versions(values):
    destination = BUILD / "static-library-versions.json"
    versions = json.loads(destination.read_text()) if destination.exists() else {}
    versions.update(values)
    destination.write_text(json.dumps(versions, indent=2) + "\n")


def build_zxing(jobs):
    source = BUILD / f"zxing-cpp-{ZXING_VERSION}"
    archive = BUILD / f"{source.name}.tar.gz"
    download(f"https://codeload.github.com/zxing-cpp/zxing-cpp/tar.gz/refs/tags/v{ZXING_VERSION}",
             archive, ZXING_SHA256)
    if not source.exists():
        extract_tar(archive, BUILD)
    output = source / "out-hyprnetshell-static"
    prefix = BUILD / "zxing"
    stamp = prefix / "source-sha256"
    if (not stamp.exists() or stamp.read_text() != ZXING_SHA256
            or stamp.stat().st_mtime < Path(__file__).stat().st_mtime
            or not (prefix / "lib/libZXing.a").is_file()
            or not (prefix / "include/ZXing/ReadBarcode.h").is_file()):
        run("cmake", "-S", str(source), "-B", str(output), "-G", "Ninja",
            "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
            "-DCMAKE_CXX_VISIBILITY_PRESET=hidden", "-DCMAKE_VISIBILITY_INLINES_HIDDEN=ON",
            "-DBUILD_SHARED_LIBS=OFF", "-DZXING_WRITERS=OFF", "-DZXING_EXAMPLES=OFF",
            "-DZXING_DEPENDENCIES=LOCAL", "-DCMAKE_INSTALL_LIBDIR=lib",
            "-DCMAKE_INSTALL_INCLUDEDIR=include")
        run("cmake", "--build", str(output), "--parallel", str(jobs))
        run("cmake", "--install", str(output), "--prefix", str(prefix))
        stamp.write_text(ZXING_SHA256)
    licenses = BUILD / "static-licenses" / "zxing-cpp"
    licenses.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source / "LICENSE", licenses / "LICENSE")
    update_versions({"zxing-cpp": ZXING_VERSION, "zxingSourceSha256": ZXING_SHA256})


def build_ncnn(jobs):
    source = BUILD / f"ncnn-{NCNN_VERSION}"
    archive = BUILD / f"{source.name}.tar.gz"
    download(f"https://codeload.github.com/Tencent/ncnn/tar.gz/refs/tags/{NCNN_VERSION}",
             archive, NCNN_SHA256)
    if not source.exists():
        extract_tar(archive, BUILD)
    output = source / "out-hyprnetshell-static"
    prefix = BUILD / "ncnn"
    stamp = prefix / "source-sha256"
    if (not stamp.exists() or stamp.read_text() != NCNN_SHA256
            or stamp.stat().st_mtime < Path(__file__).stat().st_mtime
            or not (prefix / "lib/libncnn.a").is_file()
            or not (prefix / "include/ncnn/net.h").is_file()):
        run("cmake", "-S", str(source), "-B", str(output), "-G", "Ninja",
            "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_POSITION_INDEPENDENT_CODE=ON",
            "-DCMAKE_INSTALL_LIBDIR=lib", "-DCMAKE_INSTALL_INCLUDEDIR=include",
            "-DNCNN_SHARED_LIB=OFF", "-DNCNN_DISABLE_PIC=OFF", "-DNCNN_INSTALL_SDK=ON",
            "-DNCNN_OPENMP=OFF", "-DNCNN_SIMPLEOMP=OFF", "-DNCNN_VULKAN=OFF",
            "-DNCNN_BUILD_TOOLS=OFF", "-DNCNN_BUILD_TESTS=OFF", "-DNCNN_BUILD_EXAMPLES=OFF",
            "-DNCNN_BUILD_BENCHMARK=OFF", "-DNCNN_PYTHON=OFF")
        run("cmake", "--build", str(output), "--parallel", str(jobs))
        run("cmake", "--install", str(output), "--prefix", str(prefix))
        stamp.write_text(NCNN_SHA256)
    licenses = BUILD / "static-licenses" / "ncnn"
    licenses.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source / "LICENSE.txt", licenses / "LICENSE.txt")
    update_versions({"ncnn": NCNN_VERSION, "ncnnSourceSha256": NCNN_SHA256})


def build_harfbuzz(jobs):
    archive = BUILD / f"harfbuzz-{HARFBUZZ_REVISION}.tar.gz"
    download(f"https://codeload.github.com/harfbuzz/harfbuzz/tar.gz/{HARFBUZZ_REVISION}",
             archive, HARFBUZZ_SHA256)
    source = BUILD / f"harfbuzz-{HARFBUZZ_REVISION}"
    if not source.exists():
        extract_tar(archive, BUILD)
    binding = BUILD / f"HarfBuzzApi-{HARFBUZZ_BINDING_REVISION}.generated.cs"
    download(f"https://raw.githubusercontent.com/mono/SkiaSharp/{HARFBUZZ_BINDING_REVISION}"
             "/binding/HarfBuzzSharp/HarfBuzzApi.generated.cs", binding, HARFBUZZ_BINDING_SHA256)
    output = source / "out-hyprnetshell-static"
    # Built-in Unicode/OpenType support needs none of FreeType, ICU, GLib or fontconfig.
    # Keep deprecated APIs enabled: the managed binding still imports some of them.
    run("meson", "setup", *(["--reconfigure"] if (output / "meson-private/coredata.dat").exists() else []),
        str(output), str(source), "--wrap-mode=nodownload", "--buildtype=release",
        "-Ddefault_library=static", "-Db_staticpic=true", "-Dauto_features=disabled",
        "-Dsubset=disabled", "-Draster=disabled", "-Dvector=disabled", "-Dgpu=disabled",
        "-Dtests=disabled", "-Dutilities=disabled", "-Dwith_libstdcxx=false")
    run("meson", "compile", "-C", str(output), "-j", str(jobs), "harfbuzz")
    native_archive = output / "src/libharfbuzz.a"
    symbols = subprocess.check_output(["nm", "-g", "--defined-only", str(native_archive)], text=True)
    exports = set(re.findall(r"\b(hb_\w+)\s*$", symbols, re.MULTILINE))
    # Delegate lookups cover every import, including pointer returns with inline comments.
    required = set(re.findall(r'GetSymbol<[^>]+>\s*\("(hb_\w+)"\)', binding.read_text()))
    if not required or required - exports:
        raise RuntimeError(f"HarfBuzzSharp export mismatch: {sorted(required - exports)}; "
                           f"found {len(required)} managed imports")
    shutil.copy2(native_archive, BUILD / "libHarfBuzzSharp.a")
    licenses = BUILD / "static-licenses" / "harfbuzz"
    licenses.mkdir(parents=True, exist_ok=True)
    for notice in source.rglob("*"):
        if notice.is_file() and output not in notice.parents and notice.name.upper().startswith(("LICENSE", "COPYING", "NOTICE")):
            destination = licenses / notice.relative_to(source)
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(notice, destination)
    update_versions({"HarfBuzzSharp": "14.2.0", "HarfBuzz": "14.2.0",
                     "harfbuzzRevision": HARFBUZZ_REVISION, "harfbuzzSourceSha256": HARFBUZZ_SHA256,
                     "harfbuzzBindingRevision": HARFBUZZ_BINDING_REVISION,
                     "harfbuzzBindingSha256": HARFBUZZ_BINDING_SHA256,
                     "harfbuzzVerifiedExports": len(required)})
    print(f"Verified {len(required)} HarfBuzzSharp imports in libHarfBuzzSharp.a", flush=True)


def build_sqlite():
    archive = BUILD / "sqlite-source.zip"
    download(f"https://sqlite.org/2026/sqlite-amalgamation-{SQLITE_VERSION}.zip", archive, SQLITE_SHA256)
    source = BUILD / f"sqlite-amalgamation-{SQLITE_VERSION}"
    if not source.exists():
        with zipfile.ZipFile(archive) as zipped:
            zipped.extractall(BUILD)
    output = BUILD / "libe_sqlite3.a"
    licenses = BUILD / "static-licenses" / "sqlite"
    licenses.mkdir(parents=True, exist_ok=True)
    header = (source / "sqlite3.h").read_text().split("*************************************************************************", 1)[0]
    if "The author disclaims copyright" not in header:
        raise RuntimeError("SQLite public-domain notice changed; review the upstream header")
    (licenses / "LICENSE.txt").write_text(
        "SQLite is in the public domain.\nhttps://www.sqlite.org/copyright.html\n\n"
        + header + "*/\n")
    if output.exists() and output.stat().st_mtime >= max((source / "sqlite3.c").stat().st_mtime, Path(__file__).stat().st_mtime):
        return
    run(os.environ.get("CC", "cc"), "-O2", "-fPIC", "-ffunction-sections", "-fdata-sections",
        "-DSQLITE_THREADSAFE=1", "-DSQLITE_ENABLE_FTS5", "-DSQLITE_ENABLE_FTS4",
        "-DSQLITE_ENABLE_RTREE", "-DSQLITE_ENABLE_COLUMN_METADATA", "-DSQLITE_ENABLE_MATH_FUNCTIONS",
        "-DSQLITE_ENABLE_DBSTAT_VTAB",
        "-c", str(source / "sqlite3.c"), "-o", str(BUILD / "sqlite3.o"))
    run("ar", "rcs", str(output), str(BUILD / "sqlite3.o"))


def build_skia(jobs):
    archive = BUILD / "skia-source.tar.gz"
    download(f"https://codeload.github.com/mono/skia/tar.gz/{SKIA_REVISION}", archive, SKIA_SHA256)
    source = BUILD / f"skia-{SKIA_REVISION}"
    if not source.exists():
        extract_tar(archive, BUILD)
    # Include transitive source sets; GN still leaves other static archives separate.
    config = source / "gn" / "BUILDCONFIG.gn"
    text = config.read_text()
    original = 'target(_skiasharp_mode, target_name) {\n    forward_variables_from(invoker, "*")'
    replacement = original + '\n    if (is_static_skiasharp) {\n      complete_static_lib = true\n    }'
    if replacement not in text:
        if original not in text:
            raise RuntimeError("Upstream SkiaSharp static target changed")
        config.write_text(text.replace(original, replacement))
    # The pinned C bindings access incomplete Ganesh types in raster-only builds.
    image = source / "src/c/sk_image.cpp"
    original_image = image.read_text()
    patched = original_image
    for context in ("Recording", "Direct"):
        expression = f"context ? AsGr{context}Context(context)->asRecorder() : nullptr"
        guarded = f"SK_ONLY_GPU({expression}, nullptr)"
        if guarded not in patched:
            if patched.count(expression) != 1:
                raise RuntimeError(f"Upstream SkiaSharp {context} recorder binding changed")
            patched = patched.replace(expression, guarded)
    if patched != original_image:
        image.write_text(patched)

    # This pointer-returning wrapper omits the fallback argument for CPU builds.
    context_api = source / "src/c/gr_context.cpp"
    text = context_api.read_text()
    original = "SK_ONLY_GPU(ToGrDirectContext(GrAsDirectContext(AsGrRecordingContext(context))))"
    replacement = original[:-1] + ", nullptr)"
    if replacement not in text:
        if text.count(original) != 1:
            raise RuntimeError("Upstream SkiaSharp direct context binding changed")
        context_api.write_text(text.replace(original, replacement))

    # Only fetch dependencies used by our CPU image/SVG build, at upstream-pinned revisions.
    tree = ast.parse((source / "DEPS").read_text())
    dependencies = next(node.value for node in tree.body if isinstance(node, ast.Assign)
                        and any(isinstance(target, ast.Name) and target.id == "deps" for target in node.targets))
    required = {"brotli", "expat", "freetype", "libjpeg-turbo", "libpng", "libwebp", "wuffs", "zlib"}
    for key, value in zip(dependencies.keys, dependencies.values):
        if not isinstance(key, ast.Constant) or Path(key.value).name not in required:
            continue
        path = source / key.value
        if path.exists():
            continue
        repo, revision = ast.literal_eval(value).rsplit("@", 1)
        if repo.startswith("https://github.com/"):
            project = repo.removeprefix("https://github.com/").removesuffix(".git")
            url = f"https://codeload.github.com/{project}/tar.gz/{revision}"
        else:
            url = f"{repo}/+archive/{revision}.tar.gz"
        dependency_archive = BUILD / f"{path.name}-{revision}.tar.gz"
        download(url, dependency_archive)
        if repo.startswith("https://github.com/"):
            staging = BUILD / f"extract-{path.name}"
            extract_tar(dependency_archive, staging)
            path.parent.mkdir(parents=True, exist_ok=True)
            next(staging.iterdir()).rename(path)
            staging.rmdir()
        else:
            extract_tar(dependency_archive, path)
    gn = shutil.which("gn")
    if not gn:
        gn_archive = BUILD / "gn.zip"
        download("https://chrome-infra-packages.appspot.com/dl/gn/gn/linux-amd64/+/latest", gn_archive)
        gn_directory = BUILD / "gn-tool"
        if not (gn_directory / "gn").exists():
            with zipfile.ZipFile(gn_archive) as zipped:
                zipped.extractall(gn_directory)
        gn = str(gn_directory / "gn")
        Path(gn).chmod(0o755)
    arguments = ' '.join([
        'is_official_build=true', 'is_static_skiasharp=true', 'target_cpu="x64"',
        'cc="clang"', 'cxx="clang++"', 'skia_enable_ganesh=false', 'skia_enable_graphite=false',
        'skia_use_gl=false', 'skia_use_egl=false', 'skia_use_x11=false',
        'skia_use_vulkan=false', 'skia_use_harfbuzz=false', 'skia_use_icu=false',
        'skia_use_partition_alloc=false', 'skia_use_piex=false', 'skia_enable_skottie=true',
        'skia_use_system_expat=false', 'skia_use_system_freetype2=false',
        'skia_use_system_libjpeg_turbo=false', 'skia_use_system_libpng=false',
        'skia_use_system_libwebp=false', 'skia_use_system_zlib=false',
        'extra_cflags=["-fPIC", "-ffunction-sections", "-fdata-sections", "-DHAVE_SYSCALL_GETRANDOM", "-DXML_DEV_URANDOM", "-DSK_ENABLE_LEGACY_SHADERCONTEXT"]',
    ])
    run(gn, "gen", "out/hyprnetshell-raster", f"--args={arguments}", cwd=source)
    run("ninja", "-C", "out/hyprnetshell-raster", "-j", str(jobs), "SkiaSharp", cwd=source)
    # MRI ADDLIB merges archive members rather than nesting .a files. This includes
    # implementation targets that GN's complete_static_lib leaves as dependencies.
    output = source / "out/hyprnetshell-raster"
    combined = BUILD / "libSkiaSharp.a"
    temporary = BUILD / "libSkiaSharp-combined.a"
    instructions = [f"CREATE {temporary.name}"]
    instructions.extend(f"ADDLIB {archive.relative_to(BUILD)}" for archive in sorted(output.glob("*.a")))
    instructions.extend(["SAVE", "END", ""])
    subprocess.run(["ar", "-M"], input="\n".join(instructions), text=True, check=True, cwd=BUILD)
    temporary.replace(combined)
    licenses = BUILD / "static-licenses"
    for notice in source.rglob("*"):
        if notice.is_file() and notice.name.upper().startswith(("LICENSE", "COPYING", "NOTICE")):
            destination = licenses / "skia" / notice.relative_to(source)
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(notice, destination)
    update_versions({"SkiaSharp": "4.151.1", "skiaRevision": SKIA_REVISION, "SQLite": "3.53.3"})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--jobs", type=int, default=min(4, os.cpu_count() or 1))
    selection = parser.add_mutually_exclusive_group()
    selection.add_argument("--zxing-only", action="store_true")
    selection.add_argument("--ncnn-only", action="store_true")
    selection.add_argument("--sqlite-only", action="store_true")
    selection.add_argument("--harfbuzz-only", action="store_true")
    args = parser.parse_args()
    if args.jobs <= 0:
        parser.error("--jobs must be positive")
    BUILD.mkdir(parents=True, exist_ok=True)
    if args.zxing_only:
        build_zxing(args.jobs)
        return
    if args.ncnn_only:
        build_ncnn(args.jobs)
        return
    if not args.sqlite_only and not args.harfbuzz_only:
        build_zxing(args.jobs)
        build_ncnn(args.jobs)
    if not args.harfbuzz_only:
        build_sqlite()
    if not args.sqlite_only:
        if not args.harfbuzz_only:
            build_skia(args.jobs)
        build_harfbuzz(args.jobs)


if __name__ == "__main__":
    main()
