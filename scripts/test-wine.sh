#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
EXE="$ROOT/dist/win-x64/Blitzbild.exe"

if [ ! -f "$EXE" ]; then
  "$ROOT/scripts/build-win.sh"
fi

exec wine "$EXE" --software-render "$@"
