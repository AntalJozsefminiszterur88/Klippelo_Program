from __future__ import annotations

import hashlib
import json
from pathlib import Path
import re
from uuid import uuid4


_NON_GAME_APPLICATION = re.compile(
    r"(?:^|[. ])(?:chrome|chromium|firefox|opera|vivaldi|edge|brave|"
    r"discord(?:canary|ptb)?|steam|steamwebhelper|vlc|mpv|obs)(?:$|[. -])"
)
_GENERIC_CLASSES = {
    "explorer.exe", "game", "java", "javaw.exe", "sdl app", "unitywndclass",
    "unrealwindow", "wine", "wine desktop", "wine x11 driver",
}
_GENERIC_PROCESSES = {
    "electron", "gamethread", "java", "javaw", "mainthread", "wine", "wine64", "wineserver",
}


def window_key(process_name: str, window_class: str, is_desktop: bool) -> str | None:
    if is_desktop:
        return None

    process = process_name.strip().casefold()
    classes = [item.strip().casefold() for item in re.findall(r'"([^"]+)"', window_class)]
    for name in classes:
        if re.fullmatch(r"steam_app_[0-9]+", name):
            return hashlib.sha256(name.encode()).hexdigest()

    if any(_NON_GAME_APPLICATION.search(name) for name in [process, *classes]):
        return None

    # Window titles can change within a game or describe a browser tab.
    identity = next((name for name in reversed(classes) if name and name not in _GENERIC_CLASSES), "")
    if not identity and classes and process not in _GENERIC_PROCESSES:
        identity = process
    return hashlib.sha256(identity.encode()).hexdigest() if identity else None


def origin_path(clip: Path) -> Path:
    return clip.with_name(f".{clip.name}.klipper-origin.json")


def write_origin(clip: Path, key: str) -> None:
    path = origin_path(clip)
    with path.open("x", encoding="utf-8") as file:
        json.dump({"windowKey": key, "clipId": str(uuid4())}, file)
