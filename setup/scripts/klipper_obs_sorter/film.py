from __future__ import annotations

from .common import run_command


def parse_window_geometry(window_id: str) -> dict[str, int] | None:
    """xdotool getwindowgeometry --shell -> {'X':..,'Y':..,'WIDTH':..,'HEIGHT':..}

    Szandekosan xdotool-t hasznalunk es nem wmctrl-t: a wmctrl -lxG ezen a gepen
    hibas x koordinatakat ad (a jobb oldali monitor ablakaira 3840-et 1920 helyett).
    """
    output = run_command("xdotool", "getwindowgeometry", "--shell", window_id)
    if not output:
        return None

    values: dict[str, int] = {}
    for line in output.splitlines():
        key, sep, value = line.partition("=")
        if not sep:
            continue
        try:
            values[key.strip()] = int(value.strip())
        except ValueError:
            continue

    if not {"X", "Y", "WIDTH", "HEIGHT"} <= values.keys():
        return None
    return values


def window_is_on_current_desktop(window_id: str) -> bool:
    """Masik munkateruleten levo ablak nem szamit. Ha nem derul ki, elfogadjuk."""
    current = run_command("xdotool", "get_desktop")
    window_desktop = run_command("xdotool", "get_desktop_for_window", window_id)
    if not current or not window_desktop:
        return True
    try:
        # A -1 (illetve a 0xFFFFFFFF) a minden munkateruleten latszo ablak.
        if int(window_desktop) < 0:
            return True
        return int(window_desktop) == int(current)
    except ValueError:
        return True


def detect_film_on_capture_monitor(config: dict) -> bool:
    """Igaz, ha egy lejatszo-ablak kozeppontja a felvett monitoron van."""
    region = config.get("capture_monitor") or {}
    try:
        rx = int(region["x"])
        ry = int(region["y"])
        rw = int(region["width"])
        rh = int(region["height"])
    except (KeyError, TypeError, ValueError):
        return False

    for window_class in config.get("film_window_classes", []):
        found = run_command("xdotool", "search", "--onlyvisible", "--class", window_class)
        for window_id in found.split():
            geometry = parse_window_geometry(window_id)
            if not geometry:
                continue
            if not window_is_on_current_desktop(window_id):
                continue

            center_x = geometry["X"] + geometry["WIDTH"] // 2
            center_y = geometry["Y"] + geometry["HEIGHT"] // 2
            if rx <= center_x < rx + rw and ry <= center_y < ry + rh:
                return True

    return False
