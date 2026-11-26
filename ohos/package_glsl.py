#!/usr/bin/env python3
"""Rebuild the shader rawfile archive from the derived OpenRA tree."""
import os
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "ohos/derived/OpenRA/glsl")
OUT = os.path.join(ROOT, "entry/src/main/resources/rawfile/openra-glsl.zip")


def main():
    files = sorted(
        name for name in os.listdir(SRC)
        if os.path.isfile(os.path.join(SRC, name))
    )
    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name in files:
            z.write(os.path.join(SRC, name), "glsl/" + name)
    print(f"openra-glsl.zip: {len(files)} files, {os.path.getsize(OUT)} bytes on disk")


if __name__ == "__main__":
    main()