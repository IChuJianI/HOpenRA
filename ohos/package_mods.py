#!/usr/bin/env python3
"""Rebuild the rawfile mod archive from the derived OpenRA tree.

Ships the RA mod (rules, maps, mission scripts) and the shared content mods.
The zh-CN fluent overlay lives in zh-lang.zip and is unpacked on top.
"""
import os
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODS = os.path.join(ROOT, "ohos/derived/OpenRA/mods")
OUT = os.path.join(ROOT, "entry/src/main/resources/rawfile/openra-mods.zip")
ROOTS = ["common", "ra", "ra-content", "common-content"]
SKIP_DIRS = ("fluent/zh-CN",)


def main():
    count = 0
    total = 0
    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for root in ROOTS:
            base = os.path.join(MODS, root)
            for dirpath, dirnames, filenames in os.walk(base):
                dirnames.sort()
                rel_dir = os.path.relpath(dirpath, MODS)
                if any(part in rel_dir for part in SKIP_DIRS):
                    continue
                for name in sorted(filenames):
                    path = os.path.join(dirpath, name)
                    rel = os.path.relpath(path, MODS)
                    z.write(path, rel)
                    count += 1
                    total += os.path.getsize(path)
    print(f"openra-mods.zip: {count} files, {total} bytes uncompressed, "
          f"{os.path.getsize(OUT)} bytes on disk")


if __name__ == "__main__":
    main()