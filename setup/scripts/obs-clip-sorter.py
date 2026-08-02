#!/usr/bin/env python3

import argparse
import json
import re
import shutil
import subprocess
import time
import unicodedata
from dataclasses import dataclass
from pathlib import Path


CONFIG_PATH = Path.home() / ".config" / "obs-clip-sorter.json"


DEFAULT_CONFIG = {
    "incoming_dir": "/media/balazs/Felvételek/OBS klippek/Incoming",
    "output_root": "/media/balazs/Felvételek/OBS klippek",
    "desktop_folder_name": "Desktop",
    # Minden nem-jatek klipp ide megy (bongeszo, asztal, Discord, ...).
    "fallback_folder_name": "Discord",
    # Ha a lejatszo ablaka a felvett monitoron van, a klipp ide megy.
    "film_folder_name": "Film",
    "film_window_classes": ["vlc"],
    # Az a monitor, amit az OBS rogzit. Az OBS logja irja ki:
    # "xshm-input: Geometry 1920x1080 @ 0,0" -> DP-0, a bal oldali.
    "capture_monitor": {"x": 0, "y": 0, "width": 1920, "height": 1080},
    "extensions": [".mkv", ".mp4", ".mov", ".flv", ".ts", ".m4v", ".avi"],
    "poll_interval_seconds": 1.0,
    "quiet_seconds": 2.0,
    "recent_game_window_seconds": 8.0,
    "process_existing_on_start": False,
    "steam_library_hints": [
        "/home/balazs/.local/share/Steam",
        "/media/balazs/HDD(2TB)/SteamLibrary",
    ],
    "local_game_roots": [
        "/home/balazs/Games",
    ],
    "ignored_name_patterns": [
        "^Proton\\b",
        "^Steam Linux Runtime\\b",
        "^Steamworks Common Redistributables\\b",
    ],
    "manual_games": [
        {
            "name": "Factorio",
            "aliases": ["Factorio", "factorio", "factorio.exe"],
        }
    ],
    "sound_file": "save_sound.oga",
}


ROMAN_NUMERALS = {
    "i": "1",
    "ii": "2",
    "iii": "3",
    "iv": "4",
    "v": "5",
    "vi": "6",
    "vii": "7",
    "viii": "8",
    "ix": "9",
    "x": "10",
}


DESKTOP_PROCESS_NAMES = {
    "caja",
    "dolphin",
    "nautilus",
    "nemo",
    "nemo-desktop",
    "pcmanfm",
    "pcmanfm-qt",
    "thunar",
}


@dataclass
class WindowContext:
    process_name: str = ""
    window_class: str = ""
    window_title: str = ""

    def raw_haystack(self) -> str:
        return " | ".join(
            part for part in (self.process_name, self.window_class, self.window_title) if part
        )

    def match_haystack(self) -> str:
        parts = [self.process_name, self.window_class]
        if not is_desktop_context(self):
            parts.append(self.window_title)
        return " | ".join(part for part in parts if part)


def run_command(*args: str) -> str:
    try:
        result = subprocess.run(
            args,
            check=False,
            capture_output=True,
            text=True,
        )
    except FileNotFoundError:
        return ""
    return result.stdout.strip()


def play_sound(sound_path: Path) -> None:
    if not sound_path.exists():
        return

    try:
        subprocess.Popen(
            ["paplay", str(sound_path)],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
    except Exception as e:
        print(f"[obs-clip-sorter] Failed to play sound: {e}")


def load_config() -> dict:
    if not CONFIG_PATH.exists():
        CONFIG_PATH.write_text(
            json.dumps(DEFAULT_CONFIG, indent=2) + "\n",
            encoding="utf-8",
        )
        print(f"[obs-clip-sorter] Created default config: {CONFIG_PATH}")

    with CONFIG_PATH.open(encoding="utf-8") as f:
        data = json.load(f)

    config = DEFAULT_CONFIG.copy()
    config.update(data)
    return config


def ensure_dir(path: Path) -> None:
    path.mkdir(parents=True, exist_ok=True)


def normalize_text(text: str) -> str:
    lowered = unicodedata.normalize("NFKD", text).encode("ascii", "ignore").decode()
    lowered = lowered.lower()
    lowered = re.sub(r"[^a-z0-9]+", " ", lowered)
    return re.sub(r"\s+", " ", lowered).strip()


def sanitize_folder_name(name: str) -> str:
    cleaned = re.sub(r'[<>:"/\\\\|?*]+', " ", name)
    cleaned = re.sub(r"\s+", " ", cleaned).strip()
    return cleaned or "Unknown"


def is_desktop_context(context: WindowContext) -> bool:
    process = normalize_text(context.process_name).replace(" ", "")
    return process in DESKTOP_PROCESS_NAMES


def get_acf_value(text: str, key: str) -> str:
    match = re.search(rf'"{re.escape(key)}"\s+"([^"]+)"', text)
    return match.group(1).strip() if match else ""


def parse_libraryfolders(path: Path) -> set[Path]:
    roots: set[Path] = set()
    if not path.exists():
        return roots

    text = path.read_text(encoding="utf-8", errors="ignore")
    for match in re.finditer(r'"path"\s+"([^"]+)"', text):
        root = Path(match.group(1)).expanduser()
        if root.exists():
            roots.add(root)
    return roots


def discover_steam_library_roots(config: dict) -> list[Path]:
    roots: set[Path] = set()

    for hint in config.get("steam_library_hints", []):
        root = Path(hint).expanduser()
        if not root.exists():
            continue
        if root.name == "steamapps":
            roots.add(root.parent)
        else:
            roots.add(root)

    known_libraryfiles = [
        Path.home() / ".local/share/Steam/steamapps/libraryfolders.vdf",
        Path.home() / ".local/share/Steam/config/libraryfolders.vdf",
        Path.home() / ".steam/steam/steamapps/libraryfolders.vdf",
        Path.home() / ".steam/steam/config/libraryfolders.vdf",
    ]
    for libraryfile in known_libraryfiles:
        roots.update(parse_libraryfolders(libraryfile))

    return sorted(root for root in roots if (root / "steamapps").exists())


def build_name_aliases(*texts: str) -> set[str]:
    aliases: set[str] = set()

    for text in texts:
        if not text:
            continue

        aliases.add(text)

        normalized = normalize_text(text)
        if not normalized:
            continue

        words = normalized.split()
        if len(words) >= 2:
            acronym_parts = []
            for word in words:
                acronym_parts.append(ROMAN_NUMERALS.get(word, word[0]))
            acronym = "".join(acronym_parts)
            if len(acronym) >= 3:
                aliases.add(acronym)

        if len(words) > 3:
            aliases.add(" ".join(words[-3:]))

    return aliases


def is_ignored_game(name: str, config: dict) -> bool:
    for pattern in config.get("ignored_name_patterns", []):
        if re.search(pattern, name, flags=re.IGNORECASE):
            return True
    return False


def add_game(store: dict[str, set[str]], name: str, aliases: set[str]) -> None:
    if not name:
        return
    store.setdefault(name, set()).update(alias for alias in aliases if alias)


def discover_steam_games(config: dict) -> tuple[dict[str, set[str]], dict[str, str]]:
    games: dict[str, set[str]] = {}
    appid_to_name: dict[str, str] = {}

    for library_root in discover_steam_library_roots(config):
        manifest_dir = library_root / "steamapps"
        for manifest in sorted(manifest_dir.glob("appmanifest_*.acf")):
            text = manifest.read_text(encoding="utf-8", errors="ignore")
            name = get_acf_value(text, "name")
            install_dir = get_acf_value(text, "installdir")
            if not name or is_ignored_game(name, config):
                continue

            aliases = {name}
            if install_dir:
                aliases.update(build_name_aliases(name, install_dir))
            else:
                aliases.update(build_name_aliases(name))

            appid = manifest.stem.split("_", 1)[1]
            appid_to_name[appid] = name
            add_game(games, name, aliases)

    return games, appid_to_name


def discover_local_games(config: dict, appid_to_name: dict[str, str]) -> dict[str, set[str]]:
    games: dict[str, set[str]] = {}

    for root_text in config.get("local_game_roots", []):
        root = Path(root_text).expanduser()
        if not root.exists():
            continue

        for variables in root.rglob("variables.sh"):
            text = variables.read_text(encoding="utf-8", errors="ignore")
            steam_id = re.search(r"game_steam_id='([^']+)'", text)
            if steam_id and steam_id.group(1) in appid_to_name:
                name = appid_to_name[steam_id.group(1)]
                aliases = {name, variables.parent.name}
                add_game(games, name, aliases)

    return games


def build_game_matchers(config: dict) -> list[dict]:
    steam_games, appid_to_name = discover_steam_games(config)
    local_games = discover_local_games(config, appid_to_name)

    merged: dict[str, set[str]] = {}
    for source in (steam_games, local_games):
        for name, aliases in source.items():
            add_game(merged, name, aliases)

    for game in config.get("manual_games", []):
        name = game.get("name", "").strip()
        aliases = set(game.get("aliases", []))
        add_game(merged, name, aliases)

    legacy_games = []
    for game in config.get("games", []):
        name = game.get("name", "").strip()
        if not name:
            continue
        legacy_games.append(
            {
                "name": name,
                "aliases": sorted(set(game.get("aliases", []))),
                "patterns": list(game.get("patterns", [])),
            }
        )

    auto_games = [
        {
            "name": name,
            "aliases": sorted(aliases, key=lambda item: (-len(item), item.lower())),
            "patterns": [],
        }
        for name, aliases in merged.items()
    ]

    all_games = auto_games + legacy_games
    return sorted(all_games, key=lambda item: item["name"].lower())


def detect_active_window_context() -> WindowContext:
    root = run_command("xprop", "-root", "_NET_ACTIVE_WINDOW")
    match = re.search(r"window id # (0x[0-9a-fA-F]+)", root)
    if not match:
        return WindowContext()

    window_id = match.group(1)

    pid_text = run_command("xprop", "-id", window_id, "_NET_WM_PID")
    pid_match = re.search(r"= (\d+)", pid_text)
    pid = pid_match.group(1) if pid_match else ""

    wm_class = run_command("xprop", "-id", window_id, "WM_CLASS")
    title = run_command("xprop", "-id", window_id, "_NET_WM_NAME")

    process_name = ""
    if pid:
        process_name = run_command("ps", "-p", pid, "-o", "comm=")

    return WindowContext(
        process_name=process_name.strip().strip('"'),
        window_class=wm_class.strip(),
        window_title=title.strip(),
    )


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


def alias_matches(context: WindowContext, alias: str) -> bool:
    normalized_haystack = normalize_text(context.match_haystack())
    compact_haystack = normalized_haystack.replace(" ", "")
    normalized_alias = normalize_text(alias)
    compact_alias = normalized_alias.replace(" ", "")

    if not normalized_alias:
        return False
    if normalized_alias in normalized_haystack:
        return True
    if len(compact_alias) >= 3 and compact_alias in compact_haystack:
        return True
    return False


def match_game_name(context: WindowContext, games: list[dict]) -> str | None:
    raw_haystack = context.match_haystack()
    for game in games:
        for alias in game.get("aliases", []):
            if alias_matches(context, alias):
                return game["name"]

        for pattern in game.get("patterns", []):
            if re.search(pattern, raw_haystack, flags=re.IGNORECASE):
                return game["name"]

    return None


def pick_folder(context: WindowContext, games: list[dict], config: dict, is_film: bool) -> str:
    game_name = match_game_name(context, games)
    if game_name:
        return sanitize_folder_name(game_name)

    if is_film:
        return sanitize_folder_name(config["film_folder_name"])

    return sanitize_folder_name(config["fallback_folder_name"])


def unique_destination(path: Path) -> Path:
    if not path.exists():
        return path

    stem = path.stem
    suffix = path.suffix
    index = 1
    while True:
        candidate = path.with_name(f"{stem}_{index}{suffix}")
        if not candidate.exists():
            return candidate
        index += 1


def scan_candidates(incoming_dir: Path, extensions: set[str]) -> list[Path]:
    if not incoming_dir.exists():
        return []

    files = []
    for path in incoming_dir.iterdir():
        if not path.is_file():
            continue
        if path.suffix.lower() not in extensions:
            continue
        files.append(path)
    return files


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--dump-games",
        action="store_true",
        help="print auto-discovered game matchers and exit",
    )
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    config = load_config()
    games = build_game_matchers(config)

    if args.dump_games:
        for game in games:
            aliases = ", ".join(game.get("aliases", []))
            print(f"{game['name']}: {aliases}")
        return 0

    incoming_dir = Path(config["incoming_dir"]).expanduser()
    output_root = Path(config["output_root"]).expanduser()
    extensions = {ext.lower() for ext in config["extensions"]}
    poll_interval = float(config["poll_interval_seconds"])
    quiet_seconds = float(config["quiet_seconds"])
    recent_game_window_seconds = float(config["recent_game_window_seconds"])
    process_existing = bool(config["process_existing_on_start"])

    sound_file = config.get("sound_file")
    sound_path = None
    if sound_file:
        candidate = Path(sound_file)
        if not candidate.is_absolute():
            candidate = incoming_dir / sound_file
        if candidate.exists():
            sound_path = candidate

    ensure_dir(incoming_dir)
    ensure_dir(output_root)
    ensure_dir(output_root / sanitize_folder_name(config["fallback_folder_name"]))
    ensure_dir(output_root / sanitize_folder_name(config["film_folder_name"]))

    known: dict[Path, dict] = {}
    last_game_context = WindowContext()
    last_game_context_time = 0.0
    last_game_name = ""

    if not process_existing:
        for path in scan_candidates(incoming_dir, extensions):
            known[path] = {
                "size": path.stat().st_size,
                "last_change": time.time(),
                "context": WindowContext(),
                "armed": False,
            }

    print(f"[obs-clip-sorter] Watching: {incoming_dir}")
    print(f"[obs-clip-sorter] Output root: {output_root}")
    print(f"[obs-clip-sorter] Loaded {len(games)} game matchers")

    while True:
        current_context = detect_active_window_context()
        current_game_name = match_game_name(current_context, games)
        now = time.time()
        if current_game_name:
            last_game_context = current_context
            last_game_context_time = now
            last_game_name = current_game_name

        current_paths = set(scan_candidates(incoming_dir, extensions))

        for path in current_paths:
            stat = path.stat()
            size = stat.st_size
            now = time.time()

            if path not in known:
                context_to_store = current_context
                if (
                    is_desktop_context(current_context)
                    and last_game_name
                    and now - last_game_context_time <= recent_game_window_seconds
                ):
                    context_to_store = last_game_context

                known[path] = {
                    "size": size,
                    "last_change": now,
                    "context": context_to_store,
                    "armed": True,
                    # A film-allapotot a klipp megjelenesenek pillanataban rogzitjuk,
                    # ugyanugy mint az ablak-kontextust.
                    "film": detect_film_on_capture_monitor(config),
                }

                continue

            item = known[path]
            if size != item["size"]:
                item["size"] = size
                item["last_change"] = now
                continue

            if not item["armed"]:
                continue

            if now - item["last_change"] < quiet_seconds:
                continue

            folder_name = pick_folder(item["context"], games, config, item.get("film", False))
            destination_dir = output_root / folder_name
            ensure_dir(destination_dir)

            destination = unique_destination(destination_dir / path.name)
            shutil.move(str(path), str(destination))
            if sound_path:
                play_sound(sound_path)
            print(
                "[obs-clip-sorter] "
                f"{path.name} -> {destination_dir.name} | "
                f"film={item.get('film', False)} "
                f"process={item['context'].process_name!r} "
                f"class={item['context'].window_class!r} "
                f"title={item['context'].window_title!r}"
            )
            del known[path]

        for path in list(known):
            if path not in current_paths and not path.exists():
                del known[path]

        time.sleep(poll_interval)


if __name__ == "__main__":
    raise SystemExit(main())
