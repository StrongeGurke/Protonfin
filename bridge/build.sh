#!/usr/bin/env bash
# Builds the Protonfin bridge against a pinned checkout of the official Proton Drive SDK.
# Needs git and Bun (see engines.bun in the SDK's cli/package.json). Without Bun, use build-docker.sh.
#
#   bridge/build.sh [bun-target ...]      e.g. bun-linux-x64-baseline bun-linux-arm64
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
SDK_REPO="https://github.com/ProtonDriveApps/sdk"
SDK_COMMIT="${SDK_COMMIT:-3b26083d5e174956e3ea5936c6d601513caa3162}"
VERSION="${PROTONFIN_VERSION:-0.5.0-beta}"
out="${OUT_DIR:-$here/dist}"
work="${SDK_DIR:-$here/.sdk}"

if [ ! -d "$work/.git" ]; then
    git init -q "$work"
    git -C "$work" remote add origin "$SDK_REPO"
fi
git -C "$work" fetch -q --depth 1 origin "$SDK_COMMIT"
git -C "$work" checkout -q -f "$SDK_COMMIT"

rm -rf "$work/cli/src/protonfin"
mkdir -p "$work/cli/src/protonfin" "$out"
cp "$here"/src/*.ts "$work/cli/src/protonfin/"

# The lockfiles point at Proton's package mirror, which not every network can reach. npmjs serves the
# same packages, and Bun still verifies each one against the checksum in Proton's lockfile.
PROTON_REGISTRY="https://pkg.protontech.ch/npm/npm-public/"
if ! bun -e 'await fetch(process.argv[1] + "ky", { signal: AbortSignal.timeout(10000) })' "$PROTON_REGISTRY" >/dev/null 2>&1; then
    echo "Proton's package mirror is not reachable, using registry.npmjs.org."
    find "$work" -name bun.lock -exec sed -i "s#$PROTON_REGISTRY#https://registry.npmjs.org/#g" {} +
    export BUN_CONFIG_REGISTRY="https://registry.npmjs.org/"
fi

(cd "$work/client/js" && bun install --frozen-lockfile)
(cd "$work/incubating/account/js" && bun install --frozen-lockfile)
cd "$work/cli"
bun install --frozen-lockfile

sdk_version="$(sed -n 's/^## js\/v\([^ ]*\).*/\1/p' "$work/client/js/CHANGELOG.md" | head -n1)"
targets=("$@")
[ ${#targets[@]} -gt 0 ] || targets=(bun)
for target in "${targets[@]}"; do
    suffix=""
    [ "$target" = bun ] || suffix="-${target#bun-}"
    bun build --compile --bytecode --format=esm --minify --target="$target" \
        --define "APP_VERSION=\"external-drive-protonfin@$VERSION\"" \
        --define "SDK_VERSION=\"js@$sdk_version\"" \
        --define 'SENTRY_DSN=undefined' \
        src/protonfin/main.ts --outfile="$out/protonfin-bridge$suffix"
done
cp "$work/LICENSE.md" "$out/LICENSE.proton-drive-sdk.md"
