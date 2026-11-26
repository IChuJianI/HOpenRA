#!/bin/sh
# Host-side fixes so the community .NET 11 SDK can run NuGet + OHOS NativeAOT on this machine.
# All three are idempotent; run once per SDK install / after reinstall.
set -eu

RT="${DOTNET_ROOT:-$HOME/.dotnet_oh_11}"
SDKVER="${SDKVER:-11.0.100-rc.1.26425.128}"
SDK="$RT/sdk/$SDKVER"

# 1) Skip first-run NuGet migrations (they create a named mutex; see #2).
touch "$HOME/.dotnet/$SDKVER.dotnetFirstUseSentinel"

# 2) .NET named mutexes live in /tmp/.dotnet/shm, but this /tmp rejects POSIX file locks
#    (fcntl -> EACCES). Point the shm dir at $HOME, which supports them.
if [ ! -L /tmp/.dotnet/shm ]; then
    mkdir -p "$HOME/.dotnet_shm"
    if [ -d /tmp/.dotnet/shm ]; then
        mv /tmp/.dotnet/shm "/tmp/.dotnet/shm.bak.$(date +%Y%m%d%H%M%S)"
    fi
    mkdir -p /tmp/.dotnet
    ln -s "$HOME/.dotnet_shm" /tmp/.dotnet/shm
fi

# 3) The SDK patch lists ohos-arm64 as an exact runtime-pack RID, which short-circuits the
#    RID-graph fallback to linux-musl-arm64 and makes restore look for a nonexistent
#    Microsoft.NETCore.App.Runtime.ohos-arm64. Drop it so the graph fallback applies.
F="$SDK/Microsoft.NETCoreSdk.BundledVersions.props"
if grep -q 'RuntimePackRuntimeIdentifiers=.*ohos-arm64' "$F"; then
    [ -f "$F.ohosorig" ] || cp "$F" "$F.ohosorig"
    python3 - "$F" <<'EOF'
import sys
p = sys.argv[1]
lines = open(p).read().split('\n')
for i, l in enumerate(lines):
    if ('RuntimePackRuntimeIdentifiers=' in l or 'AppHostRuntimeIdentifiers=' in l) and 'ohos-arm64' in l:
        lines[i] = l.replace(';ohos-arm64', '')
open(p, 'w').write('\n'.join(lines))
EOF
fi

echo "dotnet OHOS env ready: $RT"