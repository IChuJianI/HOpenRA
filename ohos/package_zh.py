#!/usr/bin/env python3
"""Rebuild the zh-CN overlay archive from the derived OpenRA tree.

Contains the fluent translations for the four mods, the Noto Sans SC fonts,
the font license (OFL) and the translation attribution notice. The archive is
unpacked over mods/ at engine startup.
"""
import os
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODS = os.path.join(ROOT, "ohos/derived/OpenRA/mods")
OUT = os.path.join(ROOT, "entry/src/main/resources/rawfile/zh-lang.zip")
LANG_MODS = ["common", "ra", "common-content", "ra-content"]
FONT_FILES = ["NotoSansSC-Regular.ttf", "NotoSansSC-Bold.ttf", "OFL.txt"]


def add_dir(z, name):
    info = zipfile.ZipInfo(name.rstrip("/") + "/")
    info.external_attr = (0o40755 << 16) | 0x10
    z.writestr(info, b"")


def main():
    files = []
    for mod in LANG_MODS:
        lang_dir = os.path.join(MODS, mod, "fluent/zh-CN")
        if not os.path.isdir(lang_dir):
            raise SystemExit(f"missing translation dir: {lang_dir}")
        for name in sorted(os.listdir(lang_dir)):
            path = os.path.join(lang_dir, name)
            if os.path.isfile(path):
                files.append(path)

    for name in FONT_FILES:
        path = os.path.join(MODS, "common/fonts", name)
        if not os.path.isfile(path):
            raise SystemExit(f"missing font asset: {path}")
        files.append(path)

    dirs = set()
    for path in files:
        parts = os.path.relpath(path, MODS).split(os.sep)
        for i in range(1, len(parts)):
            dirs.add(os.path.join(*parts[:i]))

    total = 0
    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name in sorted(dirs):
            add_dir(z, name)
        for path in files:
            z.write(path, os.path.relpath(path, MODS))
            total += os.path.getsize(path)

    print(f"zh-lang.zip: {len(files)} files, {total} bytes uncompressed, "
          f"{os.path.getsize(OUT)} bytes on disk")


if __name__ == "__main__":
    main()