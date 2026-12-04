#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
ROOT_DIR="$(cd -- "$SCRIPT_DIR/.." && pwd -P)"
TEMPLATE="$ROOT_DIR/ops/systemd/rostek-gateway.service.template"
SERVICE_NAME="${GATEWAY_SERVICE_NAME:-rostek-gateway}"
SERVICE_USER="${GATEWAY_SERVICE_USER:-${SUDO_USER:-$USER}}"
SERVICE_GROUP="${GATEWAY_SERVICE_GROUP:-$(id -gn "$SERVICE_USER")}"
SERVICE_HOME="$(getent passwd "$SERVICE_USER" | cut -d: -f6)"
DEPLOY_DIR="${GATEWAY_DEPLOY_DIR:-$ROOT_DIR/deploy}"
APP_DIR="$DEPLOY_DIR/current"
APP_DLL="$APP_DIR/Rostek.Gateway.Host.dll"
GATEWAY_HOME="${ROSTEK_GATEWAY_HOME:-$SERVICE_HOME/.gateway}"

resolve_dotnet() {
    if [[ -n "${DOTNET_BIN:-}" && -x "$DOTNET_BIN" ]]; then
        printf '%s\n' "$DOTNET_BIN"
    elif [[ -n "${DOTNET_ROOT:-}" && -x "$DOTNET_ROOT/dotnet" ]]; then
        printf '%s\n' "$DOTNET_ROOT/dotnet"
    elif command -v dotnet >/dev/null 2>&1; then
        command -v dotnet
    elif [[ -x "$SERVICE_HOME/.dotnet/dotnet" ]]; then
        printf '%s\n' "$SERVICE_HOME/.dotnet/dotnet"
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

if [[ -z "$SERVICE_HOME" || ! -d "$SERVICE_HOME" ]]; then
    echo "[ERROR] Home directory for user '$SERVICE_USER' was not found." >&2
    exit 1
fi

if [[ ! -f "$TEMPLATE" ]]; then
    echo "[ERROR] systemd template was not found: $TEMPLATE" >&2
    exit 1
fi

if [[ ! -f "$APP_DLL" ]]; then
    echo "[ERROR] Published application was not found: $APP_DLL" >&2
    echo "Run first: bash $SCRIPT_DIR/build-server.sh" >&2
    exit 1
fi

TEMP_UNIT="$(mktemp)"
trap 'rm -f -- "$TEMP_UNIT"' EXIT

sed \
    -e "s|@SERVICE_USER@|$SERVICE_USER|g" \
    -e "s|@SERVICE_GROUP@|$SERVICE_GROUP|g" \
    -e "s|@SERVICE_HOME@|$SERVICE_HOME|g" \
    -e "s|@APP_DIR@|$APP_DIR|g" \
    -e "s|@APP_DLL@|$APP_DLL|g" \
    -e "s|@GATEWAY_HOME@|$GATEWAY_HOME|g" \
    -e "s|@DOTNET_BIN@|$DOTNET|g" \
    "$TEMPLATE" > "$TEMP_UNIT"

echo "[INFO] Installing $SERVICE_NAME.service"
echo "[INFO] Service user : $SERVICE_USER:$SERVICE_GROUP"
echo "[INFO] Application  : $APP_DLL"
echo "[INFO] Gateway home : $GATEWAY_HOME"

sudo install -m 0644 "$TEMP_UNIT" "/etc/systemd/system/$SERVICE_NAME.service"
sudo systemctl daemon-reload
sudo systemctl enable "$SERVICE_NAME.service"

echo "[OK] $SERVICE_NAME.service installed and enabled."
echo "[NEXT] Start it with: sudo systemctl start $SERVICE_NAME"
