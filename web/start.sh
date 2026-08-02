#!/usr/bin/env bash
set -euo pipefail
# Biztosítjuk, hogy a helyi binárisok is az útvonalban legyenek (GUI indítás esetén fontos)
export PATH="$HOME/.local/bin:$HOME/.npm-global/bin:$PATH"


SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
FRONTEND_DIR="$SCRIPT_DIR/frontend"
BACKEND_PROJECT="$SCRIPT_DIR/backend/src/Klipper.Web.Api/Klipper.Web.Api.csproj"
BACKEND_DLL="$SCRIPT_DIR/backend/src/Klipper.Web.Api/bin/Debug/net8.0/Klipper.Web.Api.dll"
BACKEND_SOLUTION="$SCRIPT_DIR/Klipper.Web.sln"
SHARED_SRC_DIR="$SCRIPT_DIR/../src"
WWWROOT_DIR="$SCRIPT_DIR/backend/src/Klipper.Web.Api/wwwroot"
DEFAULT_HOST="${KLIPPER_WEB_HOST:-127.0.0.1}"
DEFAULT_PORT="${KLIPPER_WEB_PORT:-5188}"
MAX_PORT_SCAN="${KLIPPER_WEB_PORT_SCAN_LIMIT:-20}"

FORCE_BUILD=0
NO_BROWSER="${KLIPPER_WEB_NO_BROWSER:-0}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --rebuild)
      FORCE_BUILD=1
      shift
      ;;
    --no-browser)
      NO_BROWSER=1
      shift
      ;;
    *)
      echo "Ismeretlen paraméter: $1" >&2
      echo "Használat: ./start.sh [--rebuild] [--no-browser]" >&2
      exit 1
      ;;
  esac
done

require_command() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "Hiányzó parancs: $1" >&2
    exit 1
  fi
}

is_port_open() {
  local host="$1"
  local port="$2"
  (echo >"/dev/tcp/$host/$port") >/dev/null 2>&1
}

is_klipper_web_running() {
  local host="$1"
  local port="$2"
  curl --silent --fail --max-time 2 "http://$host:$port/api/system/health" \
    | grep -q '"status":"ok"'
}

get_listener_pid() {
  local port="$1"
  ss -ltnp "( sport = :$port )" 2>/dev/null \
    | sed -n 's/.*pid=\([0-9]\+\).*/\1/p' \
    | head -n 1
}

get_process_start_epoch() {
  local pid="$1"
  local elapsed

  elapsed="$(ps -p "$pid" -o etimes= 2>/dev/null | tr -d '[:space:]')"
  if [[ -z "$elapsed" ]]; then
    return 1
  fi

  echo $(( $(date +%s) - elapsed ))
}

stop_running_instance() {
  local port="$1"
  local pid

  pid="$(get_listener_pid "$port")"
  if [[ -z "$pid" ]]; then
    return 0
  fi

  echo "Futó Klipper Web leállítása (PID: $pid)..."
  kill "$pid" >/dev/null 2>&1 || true

  for _ in {1..20}; do
    if ! is_port_open "$DEFAULT_HOST" "$port"; then
      return 0
    fi

    sleep 0.25
  done

  kill -9 "$pid" >/dev/null 2>&1 || true

  for _ in {1..20}; do
    if ! is_port_open "$DEFAULT_HOST" "$port"; then
      return 0
    fi

    sleep 0.25
  done

  echo "A futó Klipper Web példány nem állt le időben." >&2
  exit 1
}

open_url() {
  local url="$1"

  if [[ "$NO_BROWSER" == "1" ]]; then
    return 0
  fi

  if command -v xdg-open >/dev/null 2>&1; then
    xdg-open "$url" >/dev/null 2>&1 &
    return 0
  fi

  if command -v open >/dev/null 2>&1; then
    open "$url" >/dev/null 2>&1 &
    return 0
  fi

  if command -v cmd.exe >/dev/null 2>&1; then
    cmd.exe /c start "" "$url" >/dev/null 2>&1
  fi
}

resolve_runtime_port() {
  local offset
  local port

  for ((offset = 0; offset <= MAX_PORT_SCAN; offset++)); do
    port=$((DEFAULT_PORT + offset))

    if ! is_port_open "$DEFAULT_HOST" "$port"; then
      echo "$port"
      return 0
    fi

    if is_klipper_web_running "$DEFAULT_HOST" "$port"; then
      echo "$port"
      return 10
    fi
  done

  return 1
}

frontend_build_required() {
  if [[ $FORCE_BUILD -eq 1 ]]; then
    return 0
  fi

  if [[ ! -f "$WWWROOT_DIR/index.html" ]]; then
    return 0
  fi

  if find \
    "$FRONTEND_DIR/src" \
    "$FRONTEND_DIR/public" \
    "$FRONTEND_DIR/package.json" \
    "$FRONTEND_DIR/package-lock.json" \
    "$FRONTEND_DIR/vite.config.ts" \
    -type f -newer "$WWWROOT_DIR/index.html" -print -quit | grep -q .; then
    return 0
  fi

  return 1
}

backend_build_required() {
  if [[ $FORCE_BUILD -eq 1 ]]; then
    return 0
  fi

  if [[ ! -f "$BACKEND_DLL" ]]; then
    return 0
  fi

  if find \
    "$SCRIPT_DIR/backend/src" \
    "$SHARED_SRC_DIR" \
    \( \
      -name '*.cs' -o \
      -name '*.csproj' -o \
      -name '*.props' -o \
      -name '*.targets' -o \
      -name '*.json' \
    \) \
    -type f -newer "$BACKEND_DLL" -print -quit | grep -q .; then
    return 0
  fi

  if [[ "$BACKEND_PROJECT" -nt "$BACKEND_DLL" || "$BACKEND_SOLUTION" -nt "$BACKEND_DLL" ]]; then
    return 0
  fi

  return 1
}

running_instance_requires_restart() {
  local port="$1"
  local pid
  local process_start
  local dll_mtime

  if [[ ! -f "$BACKEND_DLL" ]]; then
    return 0
  fi

  pid="$(get_listener_pid "$port")"
  if [[ -z "$pid" ]]; then
    return 1
  fi

  process_start="$(get_process_start_epoch "$pid")" || return 0
  dll_mtime="$(stat -c %Y "$BACKEND_DLL")"

  (( process_start < dll_mtime ))
}

require_command dotnet
require_command npm
require_command curl
require_command ss
require_command ps
require_command stat

cd "$SCRIPT_DIR"

if [[ ! -d "$FRONTEND_DIR/node_modules" ]]; then
  echo "Frontend csomagok telepítése..."
  npm install --prefix "$FRONTEND_DIR"
fi

if frontend_build_required; then
  echo "Frontend build fut..."
  npm run build --prefix "$FRONTEND_DIR"
fi

if backend_build_required; then
  echo "Backend build fut..."
  dotnet build "$BACKEND_SOLUTION"
fi

PORT_RESULT=""
set +e
PORT_RESULT="$(resolve_runtime_port)"
RESOLVE_EXIT_CODE=$?
set -e

if [[ $RESOLVE_EXIT_CODE -eq 1 ]]; then
  echo "Nem találtam szabad portot a ${DEFAULT_PORT}..$((DEFAULT_PORT + MAX_PORT_SCAN)) tartományban." >&2
  exit 1
fi

if [[ $RESOLVE_EXIT_CODE -eq 10 ]]; then
  APP_URL="http://$DEFAULT_HOST:$PORT_RESULT"

  if running_instance_requires_restart "$PORT_RESULT"; then
    echo "A futó backend régebbi a jelenlegi buildnél, újraindítás szükséges."
    stop_running_instance "$PORT_RESULT"
  else
    echo "A Klipper Web már fut itt: $APP_URL"
    open_url "$APP_URL"
    exit 0
  fi
fi

APP_URL="http://$DEFAULT_HOST:$PORT_RESULT"
export ASPNETCORE_URLS="$APP_URL"
export ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Development}"

if [[ "$NO_BROWSER" == "1" ]]; then
  export WebUi__OpenBrowserOnStartup=false
fi

echo "Klipper Web URL: $APP_URL"
echo "Klipper Web indul..."
exec dotnet run --no-build --no-launch-profile --project "$BACKEND_PROJECT"
