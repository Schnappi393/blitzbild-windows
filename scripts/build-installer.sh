#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="$ROOT/dist"
WIN_OUT_DIR="$DIST_DIR/win-x64"
ISS_FILE="$ROOT/packaging/Blitzbild.iss"
SETUP_EXE="$DIST_DIR/Blitzbild-Setup-win-x64.exe"
SUMS_PATH="$DIST_DIR/SHA256SUMS.txt"

INNO_VERSION="6.7.4"
INNO_URL="https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe"
INNO_DIR="${INNO_DIR:-$HOME/.local/share/inno-setup}"

NO_BUILD=false
APP_VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' "$ROOT/src/Blitzbild.App/Blitzbild.App.csproj" | head -n1)"
APP_VERSION="${APP_VERSION:-1.1.0}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-build)
      NO_BUILD=true
      shift
      ;;
    --version)
      APP_VERSION="${2:?--version benötigt eine Versionsnummer (z. B. 1.1.0)}"
      shift 2
      ;;
    --version=*)
      APP_VERSION="${1#--version=}"
      shift
      ;;
    *)
      echo "Unbekannte Option: $1" >&2
      echo "Verwendung: $0 [--no-build] [--version X.Y.Z]" >&2
      exit 1
      ;;
  esac
done

if [[ "$NO_BUILD" != true ]] || [[ ! -f "$WIN_OUT_DIR/Blitzbild.exe" ]]; then
  "$ROOT/scripts/build-win.sh"
fi

run_iscc() {
  local compiler="$1"
  local use_wine="$2"

  if [[ "$use_wine" == true ]]; then
    local win_iss
    win_iss="$(winepath -w "$ISS_FILE")"
    WINEDEBUG=-all wine "$compiler" "/DMyAppVersion=$APP_VERSION" "$win_iss"
  else
    "$compiler" "/DMyAppVersion=$APP_VERSION" "$ISS_FILE"
  fi
}

install_local_inno() {
  if ! command -v wine >/dev/null 2>&1 || ! command -v winepath >/dev/null 2>&1; then
    echo "Fehler: 'wine' und 'winepath' werden benötigt, um Inno Setup $INNO_VERSION unter Linux auszuführen." >&2
    exit 1
  fi

  local tmp_dir
  tmp_dir="$(mktemp -d /tmp/blitzbild-inno-XXXXXX)"
  trap 'rm -rf "$tmp_dir"' RETURN

  local installer_exe="$tmp_dir/innosetup-$INNO_VERSION.exe"
  echo "Lade Inno Setup $INNO_VERSION herunter..."
  curl -fsSL "$INNO_URL" -o "$installer_exe"

  mkdir -p "$INNO_DIR"
  export WINEPREFIX="$INNO_DIR/wineprefix"
  local win_inno_dir
  win_inno_dir="$(winepath -w "$INNO_DIR")"

  echo "Installiere Inno Setup lokal nach $INNO_DIR..."
  WINEDEBUG=-all wine "$installer_exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /SP- /NOICONS /TASKS="" /DIR="$win_inno_dir"
  WINEDEBUG=-all wineserver -w

  if [[ ! -f "$INNO_DIR/ISCC.exe" ]]; then
    echo "Fehler: Inno Setup Installation fehlgeschlagen ($INNO_DIR/ISCC.exe nicht gefunden)." >&2
    exit 1
  fi
}

if [[ -n "${INNO_ISCC:-}" ]]; then
  if [[ ! -f "$INNO_ISCC" ]]; then
    echo "Fehler: INNO_ISCC zeigt auf nicht vorhandene Datei: $INNO_ISCC" >&2
    exit 1
  fi
  if [[ "$INNO_ISCC" == *.exe ]] && command -v wine >/dev/null 2>&1; then
    if [[ -d "$INNO_DIR/wineprefix" ]] && [[ -z "${WINEPREFIX:-}" ]]; then
      export WINEPREFIX="$INNO_DIR/wineprefix"
    fi
    run_iscc "$INNO_ISCC" true
  else
    run_iscc "$INNO_ISCC" false
  fi
elif command -v iscc >/dev/null 2>&1; then
  run_iscc "$(command -v iscc)" false
else
  if [[ ! -f "$INNO_DIR/ISCC.exe" ]]; then
    install_local_inno
  fi
  if ! command -v wine >/dev/null 2>&1 || ! command -v winepath >/dev/null 2>&1; then
    echo "Fehler: 'wine' und 'winepath' werden für $INNO_DIR/ISCC.exe benötigt." >&2
    exit 1
  fi
  export WINEPREFIX="$INNO_DIR/wineprefix"
  run_iscc "$INNO_DIR/ISCC.exe" true
fi

if [[ ! -s "$SETUP_EXE" ]]; then
  echo "Fehler: Setup-Datei wurde nicht erzeugt oder ist leer: $SETUP_EXE" >&2
  exit 1
fi

(
  cd "$DIST_DIR"
  targets=("Blitzbild-Setup-win-x64.exe")
  if [[ -f "Blitzbild-win-x64.zip" ]]; then
    targets+=("Blitzbild-win-x64.zip")
  fi
  targets+=("win-x64/Blitzbild.exe")
  sha256sum "${targets[@]}" > "$SUMS_PATH"
)

echo "Setup erstellt: $SETUP_EXE"
echo "Prüfsummen:     $SUMS_PATH"
