#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
ROOT_DIR="$(cd -- "$SCRIPT_DIR/.." && pwd -P)"
DEPLOY_DIR="${GATEWAY_DEPLOY_DIR:-$ROOT_DIR/deploy}"
APP_DIR="${GATEWAY_APP_DIR:-$DEPLOY_DIR/current}"
APP_DLL="$APP_DIR/Rostek.Gateway.Host.dll"
GATEWAY_HOME="${ROSTEK_GATEWAY_HOME:-$HOME/.gateway}"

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
    echo "[ERROR] .NET runtime was not found." >&2
    echo "Install the ASP.NET Core 10 runtime or set DOTNET_BIN=/path/to/dotnet." >&2
    exit 1
fi

if [[ ! -f "$APP_DLL" ]]; then
    echo "[ERROR] Published application was not found: $APP_DLL" >&2
    echo "Run first: bash $SCRIPT_DIR/build-server.sh" >&2
    exit 1
fi

umask 077
mkdir -p "$GATEWAY_HOME"
export ROSTEK_GATEWAY_HOME="$GATEWAY_HOME"
export ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Production}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

LOCK_FILE="$GATEWAY_HOME/gateway-process.lock"
exec 9>"$LOCK_FILE"
if command -v flock >/dev/null 2>&1 && ! flock -n 9; then
    echo "[ERROR] Another Gateway process is already using $GATEWAY_HOME." >&2
    exit 1
fi

echo "[INFO] Application : $APP_DLL"
echo "[INFO] Gateway home: $GATEWAY_HOME"
echo "[INFO] Environment : $ASPNETCORE_ENVIRONMENT"
echo "[INFO] Press Ctrl+C to stop."

cd "$APP_DIR"
exec "$DOTNET" "$APP_DLL" "$@"
