#!/bin/sh
set -eu

ROOT=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
RT="${DOTNET_ROOT:-$HOME/.dotnet_oh_11}"
VER=11.0.0-rc.1.26425.128
SDKVER=11.0.100-rc.1.26425.128

export DOTNET_ROOT="$RT"
export TMPDIR="$HOME/.dotnet_tmp"
export DOTNET_EnableDiagnostics=0
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export DOTNET_NOLOGO=1
mkdir -p "$TMPDIR"

WORK="$ROOT/ohos/build/runtime"
STAGE="$WORK/root"
FW="$RT/shared/Microsoft.NETCore.App/$VER"
rm -rf "$STAGE"
mkdir -p "$STAGE/app" "$STAGE/framework"

REF="$RT/packs/Microsoft.NETCore.App.Ref/$VER/ref/net11.0"
RSP="$WORK/refs.rsp"
: > "$RSP"
for f in "$REF"/*.dll; do
    printf -- "-r:%s\n" "$f" >> "$RSP"
done

echo "compiling Bootstrap.dll"
"$RT/dotnet" exec "$RT/sdk/$SDKVER/Roslyn/bincore/csc.dll" \
    -nologo -target:library -optimize+ \
    -out:"$STAGE/app/OpenRA.Ohos.dll" "@$RSP" "$ROOT/ohos/OpenRA.Ohos/Bootstrap.cs"

echo "staging managed framework"
cp "$FW"/*.dll "$STAGE/framework/"

echo "staging native libs for HAP"
LIBS="$ROOT/entry/libs/arm64-v8a"
rm -rf "$LIBS"
mkdir -p "$LIBS"
for name in \
    libcoreclr.so \
    libclrjit.so \
    libc++_shared.so \
    libSystem.Native.so \
    libSystem.Globalization.Native.so \
    libSystem.IO.Compression.Native.so \
    libSystem.Net.Security.Native.so \
    libSystem.Security.Cryptography.Native.OpenSsl.so; do
    cp "$FW/$name" "$LIBS/"
done

OUT="$ROOT/entry/src/main/resources/rawfile/dotnet.zip"
mkdir -p "$(dirname "$OUT")"
rm -f "$OUT"
(cd "$STAGE" && zip -qr "$OUT" app framework)
ls -l "$OUT"
du -sh "$LIBS"
echo "runtime zip ready"