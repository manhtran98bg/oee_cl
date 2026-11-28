#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
ROOT_DIR="$(cd -- "$SCRIPT_DIR/.." && pwd -P)"
SOLUTION="$ROOT_DIR/Rostek.Gateway.sln"
HOST_PROJECT="$ROOT_DIR/src/Rostek.Gateway.Host/Rostek.Gateway.Host.csproj"
DEPLOY_DIR="${GATEWAY_DEPLOY_DIR:-$ROOT_DIR/deploy}"
RELEASES_DIR="$DEPLOY_DIR/releases"
CURRENT_LINK="$DEPLOY_DIR/current"
RELEASE_ID="$(date -u +%Y%m%d%H%M%S)"
RELEASE_DIR="$RELEASES_DIR/$RELEASE_ID"

resolve_dotnet() {
    if [[ -n "${DOTNET_BIN:-}" && -x "$DOTNET_BIN" ]]; then
        printf '%s\n' "$DOTNET_BIN"
    elif [[ -n "${DOTNET_ROOT:-}" && -x "$DOTNET_ROOT/dotnet" ]]; then
        printf '%s\n' "$DOTNET_ROOT/dotnet"
    elif command -v dotnet >/dev/null 2>&1; then
        command -v dotnet
    elif [[ -x "$HOME/.dotnet/dotnet" ]]; then
        printf '%s\n' "$HOME/.dotnet/dotnet"
    else
        return 1
    fi
}

DOTNET="$(resolve_dotnet || true)"
if [[ -z "$DOTNET" ]]; then
    echo "[ERROR] .NET SDK was not found." >&2
    echo "Install the .NET 10 SDK or set DOTNET_BIN=/path/to/dotnet." >&2
    exit 1
fi

cd "$ROOT_DIR"

SDK_VERSION="$($DOTNET --version)"
SDK_MAJOR="${SDK_VERSION%%.*}"
if [[ ! "$SDK_MAJOR" =~ ^[0-9]+$ || "$SDK_MAJOR" -lt 10 ]]; then
    echo "[ERROR] .NET 10 SDK or newer is required. Found: $SDK_VERSION" >&2
    exit 1
fi

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

mkdir -p "$RELEASES_DIR"
if [[ -e "$RELEASE_DIR" ]]; then
    RELEASE_ID="${RELEASE_ID}-$$"
    RELEASE_DIR="$RELEASES_DIR/$RELEASE_ID"
fi

echo "[INFO] Repository : $ROOT_DIR"
echo "[INFO] .NET SDK   : $SDK_VERSION"
echo "[INFO] Release    : $RELEASE_DIR"

"$DOTNET" restore "$SOLUTION"
"$DOTNET" build "$SOLUTION" \
    --configuration Release \
    --no-restore \
    /p:UseAppHost=false

if [[ "${RUN_TESTS:-1}" == "1" ]]; then
    "$DOTNET" test "$SOLUTION" \
        --configuration Release \
        --no-build
else
    echo "[WARN] Tests were skipped because RUN_TESTS=$RUN_TESTS."
fi

"$DOTNET" publish "$HOST_PROJECT" \
    --configuration Release \
    --no-restore \
    /p:UseAppHost=false \
    --output "$RELEASE_DIR"

TEMP_LINK="${CURRENT_LINK}.new.$$"
trap 'rm -f -- "$TEMP_LINK"' EXIT
ln -s "$RELEASE_DIR" "$TEMP_LINK"
mv -Tf "$TEMP_LINK" "$CURRENT_LINK"
trap - EXIT

echo "[OK] Gateway published successfully."
echo "[OK] Current release: $(readlink -f "$CURRENT_LINK")"
printf '[NEXT] Run: bash %s\n' "$SCRIPT_DIR/run-server.sh"
