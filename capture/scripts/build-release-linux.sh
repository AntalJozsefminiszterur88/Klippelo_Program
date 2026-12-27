#!/usr/bin/env bash
# Release build of klipper-capture for Linux: links a bundled (BtbN, LGPL, shared)
# FFmpeg and stages a relocatable folder:
#
#   <out>/klipper-capture
#   <out>/klipper-kms-helper
#   <out>/lib/libav*.so.N, libsw*.so.N, FFMPEG-LICENSE.txt
#
# Run it inside an old-glibc container (the release workflow uses ubuntu:22.04) so
# the binary also starts on older distributions:
#
#   docker run --rm -e FFMPEG_URL=<url> -e KC_INSTALL_DEPS=1 -v "$PWD":/work -w /work \
#     ubuntu:22.04 bash capture/scripts/build-release-linux.sh dist/linux-x64/capture
#
# For a normal local build you do not need this script -- see capture/README.md.
set -euo pipefail

OUT_DIR="${1:?usage: build-release-linux.sh <output-dir>}"
: "${FFMPEG_URL:?FFMPEG_URL must point to a BtbN linux64 lgpl-shared .tar.xz}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
CAPTURE_DIR="$(dirname "$SCRIPT_DIR")"
WORK_DIR="${KC_WORK_DIR:-/tmp/klipper-capture-build}"

if [[ "${KC_INSTALL_DEPS:-0}" == "1" ]]; then
  export DEBIAN_FRONTEND=noninteractive
  apt-get update
  apt-get install -y --no-install-recommends \
    build-essential cmake pkg-config curl ca-certificates xz-utils \
    libdrm-dev libegl1-mesa-dev libgles2-mesa-dev libpulse-dev \
    libx11-dev libxext-dev libxrandr-dev libxfixes-dev libxi-dev
fi

rm -rf "$WORK_DIR"
mkdir -p "$WORK_DIR/ffmpeg"
echo "Downloading FFmpeg: $FFMPEG_URL"
curl -fL --retry 3 -o "$WORK_DIR/ffmpeg.tar.xz" "$FFMPEG_URL"
tar -xJf "$WORK_DIR/ffmpeg.tar.xz" -C "$WORK_DIR/ffmpeg" --strip-components=1

cmake -S "$CAPTURE_DIR" -B "$WORK_DIR/build" -DCMAKE_BUILD_TYPE=Release -DFFMPEG_ROOT="$WORK_DIR/ffmpeg"
cmake --build "$WORK_DIR/build" --parallel

mkdir -p "$OUT_DIR/lib"
install -m 755 "$WORK_DIR/build/klipper-capture" "$OUT_DIR/klipper-capture"
install -m 755 "$WORK_DIR/build/klipper-kms-helper" "$OUT_DIR/klipper-kms-helper"

# Ship each library once, under its SONAME (libavcodec.so.61): that is the name the
# binary asks for, and the package (a zip) cannot carry the usual symlink chain.
for lib in avcodec avformat avutil swresample swscale; do
  found=0
  for candidate in "$WORK_DIR/ffmpeg/lib/lib${lib}.so."*; do
    base="$(basename "$candidate")"
    if [[ "$base" =~ ^lib${lib}\.so\.[0-9]+$ ]]; then
      cp -L "$candidate" "$OUT_DIR/lib/$base"
      chmod 644 "$OUT_DIR/lib/$base"
      found=1
    fi
  done
  if [[ "$found" != "1" ]]; then
    echo "lib${lib}.so.N not found in the FFmpeg bundle" >&2
    exit 1
  fi
done

if [[ -f "$WORK_DIR/ffmpeg/LICENSE.txt" ]]; then
  cp "$WORK_DIR/ffmpeg/LICENSE.txt" "$OUT_DIR/lib/FFMPEG-LICENSE.txt"
fi

# Fail the build here rather than on a user's machine if a library is unresolved.
ldd_out="$(ldd "$OUT_DIR/klipper-capture")"
if grep -q "not found" <<<"$ldd_out"; then
  echo "$ldd_out" >&2
  echo "klipper-capture has unresolved libraries" >&2
  exit 1
fi

# Smoke test: the engine must start and answer "hello" without a display or GPU.
reply="$(printf '{"cmd":"hello","id":1}\n{"cmd":"quit","id":2}\n' | "$OUT_DIR/klipper-capture" 2>/dev/null || true)"
if ! grep -q '"protocol"' <<<"$reply"; then
  echo "klipper-capture did not answer the hello command:" >&2
  echo "$reply" >&2
  exit 1
fi

# Inside a container we run as root; hand the result back to the caller's user.
if [[ -n "${KC_CHOWN:-}" ]]; then
  chown -R "$KC_CHOWN" "$OUT_DIR"
fi

echo "Staged klipper-capture in $OUT_DIR"
