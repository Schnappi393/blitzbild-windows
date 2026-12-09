#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET="${DOTNET_BIN:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
if [ ! -x "$DOTNET" ]; then
  echo "Fehler: .NET 10 SDK nicht gefunden. Bitte installieren oder DOTNET_BIN setzen." >&2
  exit 1
fi

OUT_DIR="$ROOT/dist/win-x64"
mkdir -p "$OUT_DIR"

DO_PACKAGE=false
DO_INSTALLER=false

for arg in "$@"; do
  case "$arg" in
    --package)
      DO_PACKAGE=true
      ;;
    --installer)
      DO_INSTALLER=true
      ;;
    --all)
      DO_PACKAGE=true
      DO_INSTALLER=true
      ;;
    *)
      echo "Unbekannte Option: $arg" >&2
      echo "Verwendung: $0 [--package] [--installer] [--all]" >&2
      exit 1
      ;;
  esac
done

"$DOTNET" publish "$ROOT/src/Blitzbild.App/Blitzbild.App.csproj" \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -o "$OUT_DIR"

echo "Fertig: $OUT_DIR/Blitzbild.exe"

if [[ "$DO_PACKAGE" == true ]]; then
  ZIP_PATH="$ROOT/dist/Blitzbild-win-x64.zip"
  SUMS_PATH="$ROOT/dist/SHA256SUMS.txt"
  rm -f "$ZIP_PATH"

  python3 - "$OUT_DIR" "$ZIP_PATH" <<'PYEOF'
import os, sys, zipfile
src_dir, zip_path = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
    for root, _, files in os.walk(src_dir):
        for fn in sorted(files):
            full = os.path.join(root, fn)
            rel = os.path.relpath(full, src_dir)
            zf.write(full, os.path.join("Blitzbild-win-x64", rel))
PYEOF

  (cd "$ROOT/dist" && sha256sum "Blitzbild-win-x64.zip" "win-x64/Blitzbild.exe" > "$SUMS_PATH")
  echo "Paket erstellt: $ZIP_PATH"
  echo "Prüfsummen:     $SUMS_PATH"
fi

if [[ "$DO_INSTALLER" == true ]]; then
  "$ROOT/scripts/build-installer.sh" --no-build
fi
