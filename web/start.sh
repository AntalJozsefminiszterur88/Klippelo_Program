#!/usr/bin/env bash
set -euo pipefail
# Biztosítjuk, hogy a helyi binárisok is az útvonalban legyenek (GUI indítás esetén fontos)
export PATH="$HOME/.local/bin:$HOME/.npm-global/bin:$PATH"

# A parancsikon terminál nélkül indít (Terminal=false), így nincs hová írni.
# Ilyenkor a teljes kimenet naplóba megy, és ha bármi elszáll, arról asztali
# értesítés szól -- különben a hiba nyomtalanul eltűnne.
KLIPPER_LOG_DIR="${XDG_STATE_HOME:-$HOME/.local/state}/klipper-pro"
KLIPPER_LOG_FILE="$KLIPPER_LOG_DIR/start.log"
NOTIFY_ON_FAILURE=0

if [[ ! -t 1 ]]; then
  mkdir -p "$KLIPPER_LOG_DIR"
  exec >>"$KLIPPER_LOG_FILE" 2>&1
  printf '\n===== %s =====\n' "$(date '+%Y-%m-%d %H:%M:%S')"
  NOTIFY_ON_FAILURE=1
fi

cleanup_and_report() {
  local exit_code=$?

  if [[ -n "${BROWSER_WAITER_PID:-}" ]]; then
    kill "$BROWSER_WAITER_PID" >/dev/null 2>&1 || true
  fi

  [[ $exit_code -eq 0 ]] && return 0
  if [[ "$NOTIFY_ON_FAILURE" == "1" ]] && command -v notify-send >/dev/null 2>&1; then
    notify-send -a "Klipper Pro" -u critical \
      "A Klipper Pro nem indult el" \
      "Kilépési kód: $exit_code
Napló: $KLIPPER_LOG_FILE"
  fi
  return 0
}
trap cleanup_and_report EXIT


# A projektet a /home/balazs/Projects szimbolikus linken és a fizikai
# /media/.../Projects útvonalon is el lehet érni. Az MSBuild ugyanahhoz a
# projekthez nem keverheti a két nevet, mert különböző obj/ref útvonalakat
# képezne belőlük. Mindig a fizikai, kanonikus útvonalról dolgozunk.
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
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

# --- Böngészőablak megnyitása a megfelelő monitoron ------------------------
#
# Az xdg-open a MEGLÉVŐ böngészőablakba tesz egy fület, vagyis oda, ahol a
# böngésző éppen áll -- tipikusan a második monitorra. Ezért a Klipper saját
# ablakot kap (--new-window), amit utána az elsődleges monitorra teszünk.
# Így a felhasználó többi füle érintetlen marad: nem az ő ablakát rángatjuk át.

default_browser_command() {
  local entry
  entry="$(xdg-settings get default-web-browser 2>/dev/null || true)"
  entry="${entry%.desktop}"
  [[ -n "$entry" ]] && command -v "$entry" >/dev/null 2>&1 && { echo "$entry"; return 0; }
  return 1
}

# Melyik böngésző nyissa meg a Klippert.
#
# Szándékosan NEM az alapértelmezett böngésző (az itt az Opera): a Klipper saját
# ablakot kap, hogy a felhasználó többi füle érintetlen maradjon, és hogy az
# ablak bezárása egyértelműen a program bezárását jelentse.
#
# Kimért különbség az ablak elhelyezésében:
#   - Chromium-félék (Chrome, Chromium, Brave): a --window-position kapcsolót
#     futó példány mellett is betartják, az ablak eleve a jó monitoron nyílik;
#   - Opera: figyelmen kívül hagyja a kapcsolót, mindig a legutóbbi ablaka
#     monitorán nyit, ezért az ablakot utólag kell áttenni (lásd
#     place_on_primary_monitor_if_needed, ~200 ms).
#   - Firefox: szintén nincs ilyen kapcsolója, viszont megjegyzi az utolsó
#     ablaka helyét.
#
# Az Opera az első választás, mert a klippek lejátszása benne a legjobb: a
# Firefox Linuxon gyengén birkózik meg a klippek H.264 videójával. Az ablak
# rossz monitorra nyílása kisebb baj, mint az akadozó lejátszás.
# Felülbírálható: KLIPPER_WEB_BROWSER=google-chrome ./start.sh
resolve_browser_command() {
  if [[ -n "${KLIPPER_WEB_BROWSER:-}" ]]; then
    if command -v "$KLIPPER_WEB_BROWSER" >/dev/null 2>&1; then
      echo "$KLIPPER_WEB_BROWSER"
      return 0
    fi
    echo "A kért böngésző nem található: $KLIPPER_WEB_BROWSER" >&2
  fi

  local candidate
  for candidate in opera google-chrome google-chrome-stable chromium chromium-browser brave-browser firefox; do
    if command -v "$candidate" >/dev/null 2>&1; then
      echo "$candidate"
      return 0
    fi
  done

  default_browser_command
}

# Igaz, ha a böngésző érti a Chromium-féle ablakpozíció-kapcsolókat.
browser_supports_window_flags() {
  case "$(basename "$1")" in
    google-chrome|google-chrome-stable|chromium|chromium-browser|brave-browser|vivaldi-stable|microsoft-edge*) return 0 ;;
    *) return 1 ;;
  esac
}

browser_window_ids() {
  local browser="$1"
  xdotool search --onlyvisible --class "$browser" 2>/dev/null | sort
}

primary_monitor_box() {
  # xrandr --listmonitors: " 0: +*DP-0 1920/598x1080/336+0+0  DP-0"
  # A csillag jelöli az elsődlegest. A /mm értékeket kivágjuk: 1920x1080+0+0
  xrandr --listmonitors 2>/dev/null \
    | awk '/\*/ {print $3; exit}' \
    | sed -E 's#/[0-9]+##g'
}

# Az elsődleges monitor HASZNÁLHATÓ területe: "szélesség magasság x y".
# A monitor nyers magassága nem jó, mert a panelek elvesznek belőle -- az ekkorára
# méretezett ablakban a böngésző tartalma levágva jelenik meg.
primary_work_area() {
  local box rest width height x y wa wa_y wa_h

  box="$(primary_monitor_box)"
  [[ -z "$box" ]] && return 1

  width="${box%%x*}"; rest="${box#*x}"
  height="${rest%%+*}"; rest="${rest#*+}"
  x="${rest%%+*}"; y="${rest#*+}"
  [[ -z "$width" || -z "$height" || -z "$x" || -z "$y" ]] && return 1

  # _NET_WORKAREA: "0, 0, 3840, 1033, ..." -- az összes monitorra közös doboz,
  # ezért csak a függőleges részét vesszük át.
  wa="$(xprop -root _NET_WORKAREA 2>/dev/null | sed 's/.*= //')"
  wa_y="$(printf '%s' "$wa" | cut -d, -f2 | tr -d ' ')"
  wa_h="$(printf '%s' "$wa" | cut -d, -f4 | tr -d ' ')"

  if [[ "$wa_y" =~ ^[0-9]+$ && "$wa_h" =~ ^[0-9]+$ ]]; then
    (( wa_y > y )) && y="$wa_y"
    (( wa_h < height )) && height="$wa_h"
  fi

  printf '%s %s %s %s\n' "$width" "$height" "$x" "$y"
}

# Csak akkor mozgat, ha az ablak közepe tényleg nem az elsődleges monitoron van.
# Chrome-mal ez sosem fut le érdemben; Operával igen.
place_on_primary_monitor_if_needed() {
  local window="$1"
  local area width height x y geo win_x win_y win_w win_h center_x

  area="$(primary_work_area)" || return 0
  read -r width height x y <<<"$area"

  geo="$(xdotool getwindowgeometry --shell "$window" 2>/dev/null || true)"
  [[ -z "$geo" ]] && return 0
  win_x="$(printf '%s' "$geo" | sed -n 's/^X=//p')"
  win_w="$(printf '%s' "$geo" | sed -n 's/^WIDTH=//p')"
  [[ -z "$win_x" || -z "$win_w" ]] && return 0

  center_x=$(( win_x + win_w / 2 ))
  if (( center_x >= x && center_x < x + width )); then
    return 0
  fi

  place_on_primary_monitor "$window"
}

place_on_primary_monitor() {
  local window="$1"
  local box rest x y hex has_wmctrl=0

  command -v xdotool >/dev/null 2>&1 || return 0
  box="$(primary_monitor_box)"
  [[ -z "$box" ]] && return 0

  rest="${box#*+}"          # 1920x1080+0+0 -> 0+0
  x="${rest%%+*}"
  y="${rest#*+}"
  [[ -z "$x" || -z "$y" ]] && return 0

  # A wmctrl HEXA ablakazonosítót vár, az xdotool viszont decimálisat ad.
  # Decimálissal a wmctrl 0-val tér vissza, de nem csinál semmit.
  hex="$(printf '0x%08x' "$window" 2>/dev/null || true)"
  if [[ -n "$hex" ]] && command -v wmctrl >/dev/null 2>&1; then
    has_wmctrl=1
  fi

  # A maximalizált ablakot előbb vissza kell állítani, különben a mozgatás
  # egyszerűen nem történik meg.
  # A szünetek szándékosan rövidek: az ablak láthatóan ugrik át a másik
  # monitorra, tehát minden ezredmásodperc számít. 0,05 s-mal háromból három
  # próbán helyesen landolt (X=0, 1920x1033).
  if [[ $has_wmctrl -eq 1 ]]; then
    wmctrl -i -r "$hex" -b remove,maximized_vert,maximized_horz >/dev/null 2>&1 || true
    sleep 0.05
  fi

  xdotool windowmove "$window" "$x" "$y" >/dev/null 2>&1 || true

  # Szándékosan NEM méretezünk kézzel a monitor nyers méretére: az nagyobb, mint
  # a valódi munkaterület (a panelek miatt), és az így túlméretezett ablakban a
  # böngésző tartalma levágva jelenik meg. A maximalizálást a WM végzi, az tudja
  # a helyes méretet. Ha nincs wmctrl, marad az ablak saját mérete.
  if [[ $has_wmctrl -eq 1 ]]; then
    sleep 0.05
    wmctrl -i -r "$hex" -b add,maximized_vert,maximized_horz >/dev/null 2>&1 || true
  fi

  xdotool windowactivate "$window" >/dev/null 2>&1 || true
}

open_in_own_window() {
  local url="$1"
  local browser before after new_window area width height x y

  command -v xdotool >/dev/null 2>&1 || return 1
  browser="$(resolve_browser_command)" || return 1

  if area="$(primary_work_area)"; then
    read -r width height x y <<<"$area"
  fi

  before="$(browser_window_ids "$browser")"

  if [[ -n "${width:-}" ]] && browser_supports_window_flags "$browser"; then
    # Ez a jó eset: az ablak eleve az elsődleges monitoron, jó méretben nyílik,
    # nem kell utólag odarángatni.
    "$browser" --new-window \
      --window-position="$x,$y" \
      --window-size="$width,$height" \
      "$url" >/dev/null 2>&1 &
  else
    "$browser" --new-window "$url" >/dev/null 2>&1 &
  fi

  # Megvárjuk, melyik ablakazonosító jelent meg újként -- ez a miénk, függetlenül
  # attól, mi a lap címe és hány ablak volt eddig.
  for _ in $(seq 1 120); do
    sleep 0.05
    after="$(browser_window_ids "$browser")"
    new_window="$(comm -13 <(printf '%s\n' "$before") <(printf '%s\n' "$after") 2>/dev/null | head -n 1)"
    if [[ -n "$new_window" ]]; then
      # Biztonsági háló: ha a böngésző mégis máshova nyitotta (pl. Opera, ami a
      # kapcsolókat figyelmen kívül hagyja), áttesszük.
      place_on_primary_monitor_if_needed "$new_window"
      return 0
    fi
  done

  return 0
}

open_url() {
  local url="$1"

  if [[ "$NO_BROWSER" == "1" ]]; then
    return 0
  fi

  if open_in_own_window "$url"; then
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
    "$FRONTEND_DIR/index.html" \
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

# A böngészőt MINDIG innen nyitjuk meg, sosem a backendből: csak itt tudjuk
# saját ablakba tenni és az elsődleges monitorra rakni. A backend beépített
# megnyitója xdg-open-t hívna, ami a meglévő ablakba tenne egy fület.
export WebUi__OpenBrowserOnStartup=false

echo "Klipper Web URL: $APP_URL"
echo "Klipper Web indul..."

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
