#!/bin/sh
# Build the OHOS NativeAOT shared library and drop it into the HAP libs dir.
# Prereq: community .NET 11 SDK at $RT with the OHOS NativeAOT toolchain.
set -eu

ROOT=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
RT="${DOTNET_ROOT:-$HOME/.dotnet_oh_11}"
PROJ="$ROOT/ohos/OpenRA.Ohos.Aot"
VER=11.0.0-rc.1.26425.128

export DOTNET_ROOT="$RT"
export TMPDIR="$HOME/.dotnet_tmp"
export DOTNET_EnableDiagnostics=0
mkdir -p "$TMPDIR"

# Host-side fixes (sentinel, shm symlink, RID list) — idempotent.
sh "$ROOT/ohos/setup_dotnet_env.sh"

# ILC finds the symbol stripper through PATH; keep the OHOS LLVM tools first.
OHOS_NATIVE_SDK="${OHOS_NATIVE_SDK:-/data/service/hnp/hmos-clt.org/hmos-clt_1.0.0/sdk/default/openharmony/native}"
export PATH="$OHOS_NATIVE_SDK/llvm/bin:$PATH"

# The ILC targets glob PrivateSdkAssemblies/FrameworkAssemblies at evaluation time from
# runtimes/<rid>/{native,lib} of the NativeAOT runtime pack, before the OHOS targets can
# repoint them. Populate the ohos-arm64 side so the default globs resolve.
PKG_ROOT="${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.netcore.app.runtime.nativeaot.linux-musl-arm64/$VER"
OHOS_RT="$PKG_ROOT/runtimes/ohos-arm64"
mkdir -p "$OHOS_RT/native"
for dll in System.Private.CoreLib.dll System.Private.Reflection.Execution.dll \
           System.Private.StackTraceMetadata.dll System.Private.TypeLoader.dll; do
    if [ -f "$RT/nativeaot/corelib/$dll" ]; then
        cp -f "$RT/nativeaot/corelib/$dll" "$OHOS_RT/native/"
    else
        cp -f "$PKG_ROOT/runtimes/linux-musl-arm64/native/$dll" "$OHOS_RT/native/"
    fi
done
if [ -d "$PKG_ROOT/runtimes/linux-musl-arm64/lib" ] && [ ! -e "$OHOS_RT/lib" ]; then
    ln -s ../linux-musl-arm64/lib "$OHOS_RT/lib"
fi

cd "$PROJ"
rm -rf bin obj
# The MSBuild server caches SDK evaluation; keep it off so SDK target edits take effect.
DOTNET_CLI_USE_MSBUILD_SERVER=0 MSBUILDDISABLENODEREUSE=1 "$RT/dotnet" publish -c Release -r ohos-arm64 "$@"

OUT="$PROJ/bin/Release/net11.0/ohos-arm64/publish/libOpenRA.Ohos.Aot.so"
LIBS="$ROOT/entry/libs/arm64-v8a"
mkdir -p "$LIBS"
cp -f "$OUT" "$LIBS/OpenRA.Ohos.Aot.so"
ls -l "$LIBS/OpenRA.Ohos.Aot.so"
echo "AOT lib ready"