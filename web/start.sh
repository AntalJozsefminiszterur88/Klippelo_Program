#!/usr/bin/env bash
set -euo pipefail
# Biztosítjuk, hogy a helyi binárisok is az útvonalban legyenek (GUI indítás esetén fontos)
export PATH="$HOME/.local/bin:$HOME/.npm-global/bin:$PATH"

# Ha a projekt szimbolikus linken és a fizikai útvonalon is elérhető, az MSBuild
# ugyanahhoz a projekthez nem keverheti a két nevet, mert különböző obj/ref
# útvonalakat képezne belőlük. Mindig a fizikai, kanonikus útvonalról dolgozunk.
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
FRONTEND_DIR="$SCRIPT_DIR/frontend"
BACKEND_PROJECT="$SCRIPT_DIR/backend/src/Klipper.Web.Api/Klipper.Web.Api.csproj"
BACKEND_DLL="$SCRIPT_DIR/backend/src/Klipper.Web.Api/bin/Debug/net8.0/Klipper.Web.Api.dll"
BACKEND_SOLUTION="$SCRIPT_DIR/Klipper.Web.sln"
SHARED_SRC_DIR="$SCRIPT_DIR/../src"
WWWROOT_DIR="$SCRIPT_DIR/backend/src/Klipper.Web.Api/wwwroot"
CAPTURE_SRC_DIR="$SCRIPT_DIR/../capture"
CAPTURE_STAMP="$CAPTURE_SRC_DIR/build/.klipper-build-attempt"
DEFAULT_HOST="${KLIPPER_WEB_HOST:-127.0.0.1}"
DEFAULT_PORT="${KLIPPER_WEB_PORT:-5188}"
MAX_PORT_SCAN="${KLIPPER_WEB_PORT_SCAN_LIMIT:-20}"

FORCE_BUILD=0
NO_BROWSER="${KLIPPER_WEB_NO_BROWSER:-0}"

# Keep the desktop entry point stable; helper modules own separate startup tasks.
source "$SCRIPT_DIR/scripts/logging.sh"
source "$SCRIPT_DIR/scripts/build.sh"
source "$SCRIPT_DIR/scripts/server.sh"
source "$SCRIPT_DIR/scripts/browser.sh"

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

if capture_build_required; then
  build_capture_engine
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
    echo "A Klippelő Program már fut itt: $APP_URL"
    open_url "$APP_URL"
    exit 0
  fi
fi

APP_URL="http://$DEFAULT_HOST:$PORT_RESULT"
export ASPNETCORE_URLS="$APP_URL"
export ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Development}"

# A böngészőt MINDIG innen nyitjuk meg, sosem a backendből: csak itt tudjuk
# saját ablakba tenni és az elsődleges monitorra rakni. A backend beépített
# megnyitója xdg-open-t hívna, ami a meglévő ablakba tenne egy fület.
export WebUi__OpenBrowserOnStartup=false

echo "Klippelő Program URL: $APP_URL"
echo "Klippelő Program indul..."

# Szándékosan nincs exec: így életben marad a cleanup_and_report csapda, és a
# backend összeomlásáról is szól az értesítés, nem csak az indítási hibákról.
dotnet run --no-build --no-launch-profile --project "$BACKEND_PROJECT" &
BACKEND_PID=$!

if [[ "$NO_BROWSER" != "1" ]]; then
  (
    for _ in $(seq 1 120); do
      if is_klipper_web_running "$DEFAULT_HOST" "$PORT_RESULT"; then
        open_url "$APP_URL"
        exit 0
      fi
      sleep 0.5
    done
  ) &
  BROWSER_WAITER_PID=$!
fi

wait "$BACKEND_PID"
