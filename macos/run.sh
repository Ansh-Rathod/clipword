#!/bin/bash
# Build Clipword.app and launch it.
#   ./run.sh           # release build
#   ./run.sh debug     # debug build
set -euo pipefail
cd "$(dirname "$0")"
scripts/build-app.sh "${1:-release}"
pkill -x Clipword 2>/dev/null || true
open build/Clipword.app
