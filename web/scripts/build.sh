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

# A beépített rögzítő natív motorja (capture/). Opcionális: ha nincs cmake vagy
# hiányoznak a fejlesztői csomagok, a program többi része ugyanúgy elindul.
capture_build_required() {
  if [[ ! -f "$CAPTURE_SRC_DIR/CMakeLists.txt" ]]; then
    return 1
  fi

  if [[ $FORCE_BUILD -eq 1 || ! -f "$CAPTURE_STAMP" ]]; then
    return 0
  fi

  # A bélyegfájl a legutóbbi próbálkozást jelöli (a sikertelent is), hogy egy
  # hiányzó függőség miatt ne próbálkozzunk minden indításkor újra.
  if find "$CAPTURE_SRC_DIR" \
    -path "$CAPTURE_SRC_DIR/build" -prune -o \
    \( -name '*.cpp' -o -name '*.c' -o -name '*.h' -o -name 'CMakeLists.txt' \) \
    -type f -newer "$CAPTURE_STAMP" -print -quit | grep -q .; then
    return 0
  fi

  return 1
}

build_capture_engine() {
  if ! command -v cmake >/dev/null 2>&1; then
    echo "Megjegyzés: nincs cmake, ezért a beépített rögzítő (klipper-capture) nem fordul le. Az OBS és a Medal mód ettől függetlenül működik." >&2
    return 0
  fi

  echo "Beépített rögzítő (klipper-capture) build fut..."
  mkdir -p "$CAPTURE_SRC_DIR/build"
  if cmake -S "$CAPTURE_SRC_DIR" -B "$CAPTURE_SRC_DIR/build" -DCMAKE_BUILD_TYPE=Release >/dev/null \
    && cmake --build "$CAPTURE_SRC_DIR/build" --parallel; then
    echo "A beépített rögzítő elkészült. (A KMS segédprogram engedélyét újrafordítás után újra meg kell adni a felületen.)"
  else
    echo "Figyelem: a beépített rögzítő fordítása nem sikerült (a szükséges csomagok: capture/README.md). A program többi része elindul; újrapróbálás: ./start.sh --rebuild" >&2
  fi

  touch "$CAPTURE_STAMP"
  return 0
}
