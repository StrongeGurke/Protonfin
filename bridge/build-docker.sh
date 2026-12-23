#!/usr/bin/env bash
# Same as build.sh, inside a throw away Bun container.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
exec docker run --rm --label protonfin-build -v "$here":/bridge -w /bridge oven/bun:1.4.5 \
    bash -c 'command -v git >/dev/null || (apt-get update -qq && apt-get install -y -qq git ca-certificates >/dev/null); git config --global --add safe.directory "*"; ./build.sh "$@"; chown -R '"$(id -u):$(id -g)"' dist .sdk' bash "$@"
