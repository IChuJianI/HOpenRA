#!/bin/sh
# Cross-compile Lua 5.1.5 as liblua51.so for OpenHarmony arm64.
# Eluant P/Invokes "lua51"; the HAP ships the result under libs/arm64-v8a.
set -eu

ROOT=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
SDK="${OHOS_NATIVE_SDK:-/data/service/hnp/hmos-clt.org/hmos-clt_1.0.0/sdk/default/openharmony/native}"
SRC="$ROOT/ohos/third_party/lua-5.1.5/src"
OUT="$ROOT/entry/libs/arm64-v8a/liblua51.so"

CC="$SDK/llvm/bin/clang"
CFLAGS="--target=aarch64-linux-ohos --sysroot=$SDK/sysroot -O2 -fPIC -DLUA_USE_POSIX -Wall"

cd "$SRC"
rm -f *.o
mkdir -p "$ROOT/entry/libs/arm64-v8a"
for f in lapi lcode ldebug ldo ldump lfunc lgc llex lmem lobject lopcodes \
         lparser lstate lstring ltable ltm lundump lvm lzio \
         lauxlib lbaselib ldblib liolib lmathlib loslib ltablib lstrlib loadlib linit; do
    "$CC" $CFLAGS -c "$f.c" -o "$f.o"
done

"$CC" --target=aarch64-linux-ohos --sysroot="$SDK/sysroot" -shared \
    -Wl,-soname,liblua51.so -Wl,-z,defs -o "$OUT" *.o
rm -f *.o

mkdir -p "$ROOT/entry/libs/arm64-v8a"
ls -l "$OUT"
"$SDK/llvm/bin/llvm-readelf" -d "$OUT" | grep NEEDED || true
"$SDK/llvm/bin/llvm-nm" -D "$OUT" | grep -E " (T|W) lua(L)?_newstate| (T|W) luaL_openlibs" || true
echo "lua51 ready"