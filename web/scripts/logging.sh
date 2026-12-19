#!/usr/bin/env bash
# Sourced by web/start.sh; paths and runtime options belong to the entry point.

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
    notify-send -a "Klippelő Program" -u critical \
      "A Klippelő Program nem indult el" \
      "Kilépési kód: $exit_code
Napló: $KLIPPER_LOG_FILE"
  fi
  return 0
}
trap cleanup_and_report EXIT
