#!/usr/bin/env bash
# Sourced by web/start.sh; paths and runtime options belong to the entry point.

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

  echo "Futó Klippelő Program leállítása (PID: $pid)..."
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

  echo "A futó Klippelő Program példány nem állt le időben." >&2
  exit 1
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
