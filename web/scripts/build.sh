#!/usr/bin/env bash
# Sourced by web/start.sh; paths and runtime options belong to the entry point.

require_command() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "Hiányzó parancs: $1" >&2
    exit 1
  fi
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
