#!/bin/bash
# Build Clipword.exe and launch it.
#   ./run.sh                  # win-x64 release build
#   ./run.sh win-arm64        # ARM64
#   ./run.sh --test           # run the unit tests first
set -euo pipefail
cd "$(dirname "$0")"

usage() {
    echo "usage: ./run.sh [win-x64|win-arm64] [--test]"
}

rid=win-x64
run_tests=false
for arg in "$@"; do
    case "$arg" in
        win-x64|win-arm64)
            rid="$arg"
            ;;
        --test|-Test|-test)
            run_tests=true
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            usage >&2
            exit 2
            ;;
    esac
done

ps_args=(-NoProfile -ExecutionPolicy Bypass -File ./build.ps1 -Rid "$rid")
if [ "$run_tests" = true ]; then
    ps_args+=(-Test)
fi
powershell.exe "${ps_args[@]}"

exe="artifacts/$rid/Clipword.exe"
powershell.exe -NoProfile -Command "Start-Process -FilePath (Join-Path (Get-Location) \"$exe\")"
echo "Launched $exe"
