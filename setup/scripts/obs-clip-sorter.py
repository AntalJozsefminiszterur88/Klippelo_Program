#!/usr/bin/env python3
"""OBS klipp-szortirozo.

Figyeli az OBS replay-mappajat, es minden uj klippet a megfelelo mappaba tesz:
a felvetel pillanataban aktiv ablak alapjan jatek-mappaba, lejatszo eseten a
Film mappaba, egyebkent a tartalek mappaba.

Ket dolgot csinal maskepp, mint egy naiv figyelo, es mindketto szandekos:

1. SOHA nem all le hiba miatt. A klippet keszito OBS Lua szkript atnevezi, majd
   torli a nyers felvetelt, ezert a fajlok elteunhetnek a szortirozo labai alol.
   Korabban ez `FileNotFoundError`-ral megolte a folyamatot (egy honap alatt
   24-szer), es az ujrainditas utan az `Incoming`-ban rekedt klippek MAR SOHA
   nem lettek elrendezve.

2. A fuggoben levo klippeket lemezre menti (`STATE_PATH`), ezert egy ujrainditas
   nem felejti el, melyik klipphez milyen ablak-kontextus tartozott. Amirol
   megsincs allapot, azt egy ido utan akkor is elrendezi (orphan_adopt_seconds),
   hogy klipp semmikeppen ne maradhasson a mappaban.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import time
import traceback
import unicodedata
from dataclasses import dataclass, field
from pathlib import Path


CONFIG_PATH = Path.home() / ".config" / "obs-clip-sorter.json"
STATE_PATH = Path.home() / ".local" / "state" / "obs-clip-sorter" / "pending.json"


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
    # Az aktiv ablakot ennel surubben nincs ertelme lekerdezni: a klipp mar
    # elkeszult, mire a fajl megjelenik, igy a fel masodperces pontossag boven
    # eleg -- cserebe a folyamat nem kerdezi az X szervert masodpercenkent 20-szor.
    "context_poll_interval_seconds": 1.0,
    "quiet_seconds": 2.0,
    "recent_game_window_seconds": 8.0,
    # Indulaskor a mar ott levo fajlokat azonnal elrendezze-e. Ha False, akkor
    # is elrendezi oket, csak orphan_adopt_seconds mulva (lasd ott).
    "process_existing_on_start": False,
    # Vegso halo: az az `Incoming`-ban levo klipp, amirol semmilyen allapotunk
    # nincs, ennyi masodperc utan akkor is mappaba kerul. Igy klipp nem tud
    # orokre ottragadni. 0 vagy negativ ertek kikapcsolja.
    "orphan_adopt_seconds": 60.0,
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


def log(message: str) -> None:
    print(f"[obs-clip-sorter] {message}", flush=True)


def run_command(*args: str) -> str:
    try:
        result = subprocess.run(args, check=False, capture_output=True, text=True)
    except (FileNotFoundError, OSError):
        return ""
    return result.stdout.strip()


# --------------------------------------------------------------------------
# Szoveg-normalizalas
# --------------------------------------------------------------------------


def normalize_text(text: str) -> str:
    lowered = unicodedata.normalize("NFKD", text).encode("ascii", "ignore").decode()
    lowered = lowered.lower()
    lowered = re.sub(r"[^a-z0-9]+", " ", lowered)
    return re.sub(r"\s+", " ", lowered).strip()


def sanitize_folder_name(name: str) -> str:
    cleaned = re.sub(r'[<>:"/\\|?*]+', " ", name)
    cleaned = re.sub(r"\s+", " ", cleaned).strip()
    return cleaned or "Unknown"


# --------------------------------------------------------------------------
# Ablak-kontextus
# --------------------------------------------------------------------------


@dataclass
class WindowContext:
    process_name: str = ""
    window_class: str = ""
    window_title: str = ""

    @property
    def is_desktop(self) -> bool:
        process = normalize_text(self.process_name).replace(" ", "")
        return process in DESKTOP_PROCESS_NAMES

    def raw_haystack(self) -> str:
        return " | ".join(
            part
            for part in (self.process_name, self.window_class, self.window_title)
            if part
        )

    def match_haystack(self) -> str:
        parts = [self.process_name, self.window_class]
        if not self.is_desktop:
            parts.append(self.window_title)
        return " | ".join(part for part in parts if part)

    def to_json(self) -> dict:
        return {
            "process_name": self.process_name,
            "window_class": self.window_class,
            "window_title": self.window_title,
        }

    @classmethod
    def from_json(cls, data: object) -> "WindowContext":
        if not isinstance(data, dict):
            return cls()
        return cls(
            process_name=str(data.get("process_name", "")),
            window_class=str(data.get("window_class", "")),
            window_title=str(data.get("window_title", "")),
        )


def read_active_window_id() -> str:
    root = run_command("xprop", "-root", "_NET_ACTIVE_WINDOW")
    match = re.search(r"window id # (0x[0-9a-fA-F]+)", root)
    return match.group(1) if match else ""


def read_window_context(window_id: str) -> WindowContext:
    """Egyetlen xprop hivas harom tulajdonsagra -- xprop tobbet is elfogad."""
    output = run_command(
        "xprop", "-id", window_id, "_NET_WM_PID", "WM_CLASS", "_NET_WM_NAME"
    )
    if not output:
        return WindowContext()

    pid = ""
    wm_class = ""
    title = ""
    for line in output.splitlines():
        if line.startswith("_NET_WM_PID"):
            pid_match = re.search(r"= (\d+)", line)
            if pid_match:
                pid = pid_match.group(1)
        elif line.startswith("WM_CLASS"):
            wm_class = line.strip()
        elif line.startswith("_NET_WM_NAME"):
            title = line.strip()

    process_name = run_command("ps", "-p", pid, "-o", "comm=") if pid else ""

    return WindowContext(
        process_name=process_name.strip().strip('"'),
        window_class=wm_class,
        window_title=title,
    )


class WindowWatcher:
    """Az aktiv ablakot koveti, de csak akkor kerdezi ujra az X szervert, ha
    tenyleg valtozott az aktiv ablak azonositoja.

    A regi valtozat pollonkent negy alfolyamatot inditott (3x xprop + ps).
    A `poll_interval_seconds: 0.2` mellett ez masodpercenkent 20 alfolyamat volt,
    innen jott a szortirozo eltuno CPU-ideje. Az ablakazonosito lekerdezese
    egyetlen olcso xprop hivas, a tobbi csak ablakvaltaskor fut le.
    """

    def __init__(self, games: "GameIndex", sample_interval: float, recent_window: float):
        self.games = games
        self.sample_interval = max(0.0, sample_interval)
        self.recent_window = recent_window

        self.context = WindowContext()
        self.game_name: str | None = None

        self.last_game_context = WindowContext()
        self.last_game_name = ""
        self.last_game_time = 0.0

        self._last_sample = 0.0
        self._last_window_id = ""

    def sample(self, now: float, force: bool = False) -> None:
        if not force and now - self._last_sample < self.sample_interval:
            return
        self._last_sample = now

        window_id = read_active_window_id()
        if not window_id:
            self.context = WindowContext()
            self.game_name = None
            self._last_window_id = ""
            return

        if window_id != self._last_window_id:
            self._last_window_id = window_id
            self.context = read_window_context(window_id)
            self.game_name = self.games.match(self.context)
        elif self.game_name is None:
            # Ugyanaz az ablak, de a cime valtozhatott (pl. bongeszo-ful), es
            # abbol meg kijohet jatek-talalat. Ez viszont mar olcso: csak akkor
            # kerdezunk ujra, ha eddig nem volt talalat.
            self.context = read_window_context(window_id)
            self.game_name = self.games.match(self.context)

        if self.game_name:
            self.last_game_context = self.context
            self.last_game_name = self.game_name
            self.last_game_time = now

    def context_for_new_clip(self, now: float) -> WindowContext:
        """A klipp keszultekor ervenyes kontextus.

        Ha eppen egy fajlkezelo/asztal van elotérben, de nem sokkal korabban meg
        jatek ment, a jateke a nyero: a klippelest gyakran koveti egy Alt-Tab.
        """
        self.sample(now, force=True)

        if (
            self.context.is_desktop
            and self.last_game_name
            and now - self.last_game_time <= self.recent_window
        ):
            return self.last_game_context

        return self.context


# --------------------------------------------------------------------------
# Jatek-felismeres
# --------------------------------------------------------------------------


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
        roots.add(root.parent if root.name == "steamapps" else root)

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
            acronym = "".join(ROMAN_NUMERALS.get(word, word[0]) for word in words)
            if len(acronym) >= 3:
                aliases.add(acronym)

        if len(words) > 3:
            aliases.add(" ".join(words[-3:]))

    return aliases


def is_ignored_game(name: str, config: dict) -> bool:
    return any(
        re.search(pattern, name, flags=re.IGNORECASE)
        for pattern in config.get("ignored_name_patterns", [])
    )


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
            try:
                text = manifest.read_text(encoding="utf-8", errors="ignore")
            except OSError:
                continue

            name = get_acf_value(text, "name")
            install_dir = get_acf_value(text, "installdir")
            if not name or is_ignored_game(name, config):
                continue

            aliases = {name}
            aliases.update(
                build_name_aliases(name, install_dir)
                if install_dir
                else build_name_aliases(name)
            )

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
            try:
                text = variables.read_text(encoding="utf-8", errors="ignore")
            except OSError:
                continue

            steam_id = re.search(r"game_steam_id='([^']+)'", text)
            if steam_id and steam_id.group(1) in appid_to_name:
                name = appid_to_name[steam_id.group(1)]
                add_game(games, name, {name, variables.parent.name})

    return games


@dataclass
class GameMatcher:
    name: str
    aliases: list[str]
    patterns: list[re.Pattern]
    # Indulaskor forditjuk a mintakat; az ablakcimet talalatonkent egyszer
    # normalizaljuk. A nev mindket szelen teljes szohatar kell: II != III.
    alias_patterns: list[re.Pattern] = field(default_factory=list)

    def compile_aliases(self) -> None:
        prepared: list[re.Pattern] = []
        for alias in self.aliases:
            normalized = normalize_text(alias)
            if not normalized:
                continue
            compact_alias = normalized.replace(" ", "")
            # A rovidites onallo szo marad (VCD != AVC.DTS). A hosszabb
            # nevek szokoz nelkuli folyamatnevekre is illeszkedhetnek.
            body = (re.escape(normalized) if len(compact_alias) <= 3 else
                    r"\s*".join(re.escape(char) for char in compact_alias))
            prepared.append(re.compile(rf"(?<![a-z0-9]){body}(?![a-z0-9])"))
        self.alias_patterns = prepared


class GameIndex:
    def __init__(self, matchers: list[GameMatcher]):
        self.matchers = matchers

    def match(self, context: WindowContext) -> str | None:
        raw_haystack = context.match_haystack()
        if not raw_haystack:
            return None

        normalized = normalize_text(raw_haystack)

        for matcher in self.matchers:
            for pattern in matcher.alias_patterns:
                if pattern.search(normalized):
                    return matcher.name

            for pattern in matcher.patterns:
                if pattern.search(raw_haystack):
                    return matcher.name

        return None

    def describe(self) -> list[str]:
        return [
            f"{matcher.name}: {', '.join(matcher.aliases)}" for matcher in self.matchers
        ]


def build_game_index(config: dict) -> GameIndex:
    steam_games, appid_to_name = discover_steam_games(config)
    local_games = discover_local_games(config, appid_to_name)

    merged: dict[str, set[str]] = {}
    for source in (steam_games, local_games):
        for name, aliases in source.items():
            add_game(merged, name, aliases)

    for game in config.get("manual_games", []):
        add_game(merged, game.get("name", "").strip(), set(game.get("aliases", [])))

    matchers = [
        GameMatcher(
            name=name,
            aliases=sorted(aliases, key=lambda item: (-len(item), item.lower())),
            patterns=[],
        )
        for name, aliases in merged.items()
    ]

    for game in config.get("games", []):
        name = game.get("name", "").strip()
        if not name:
            continue
        compiled = []
        for pattern in game.get("patterns", []):
            try:
                compiled.append(re.compile(pattern, re.IGNORECASE))
            except re.error as error:
                log(f"Hibas minta a(z) {name!r} jateknal: {error}")
        matchers.append(
            GameMatcher(
                name=name,
                aliases=sorted(set(game.get("aliases", []))),
                patterns=compiled,
            )
        )

    matchers.sort(key=lambda matcher: matcher.name.lower())
    for matcher in matchers:
        matcher.compile_aliases()

    return GameIndex(matchers)


# --------------------------------------------------------------------------
# Film-felismeres (lejatszo a felvett monitoron)
# --------------------------------------------------------------------------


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


# --------------------------------------------------------------------------
# Fuggoben levo klippek allapota (ujrainditas-tallo)
# --------------------------------------------------------------------------


@dataclass
class PendingClip:
    size: int
    last_change: float
    context: WindowContext
    film: bool
    armed: bool
    first_seen: float
    # Igaz, ha indulaskor mar ott volt, es nem tudjuk, milyen ablak tartozott
    # hozza. Az ilyet orphan_adopt_seconds utan akkor is elrendezzuk.
    orphan: bool = False

    def to_json(self) -> dict:
        return {
            "size": self.size,
            "last_change": self.last_change,
            "context": self.context.to_json(),
            "film": self.film,
            "armed": self.armed,
            "first_seen": self.first_seen,
            "orphan": self.orphan,
        }

    @classmethod
    def from_json(cls, data: dict) -> "PendingClip":
        return cls(
            size=int(data.get("size", 0)),
            last_change=float(data.get("last_change", 0.0)),
            context=WindowContext.from_json(data.get("context")),
            film=bool(data.get("film", False)),
            armed=bool(data.get("armed", True)),
            first_seen=float(data.get("first_seen", 0.0)),
            orphan=bool(data.get("orphan", False)),
        )


class PendingStore:
    """A fuggoben levo klippeket lemezre menti.

    Ezert nem veszik el klipp, ha a folyamat barmi miatt ujraindul: az uj
    peldany ugyanazzal az ablak-kontextussal folytatja, amit a klipp
    megjelenesekor rogzitettunk.
    """

    def __init__(self, path: Path):
        self.path = path
        self.items: dict[str, PendingClip] = {}
        self._dirty = False

    def load(self) -> None:
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            return
        except (OSError, ValueError) as error:
            log(f"Az allapotfajl olvashatatlan, ujrakezdjuk: {error}")
            return

        for key, value in (raw.get("pending") or {}).items():
            if isinstance(value, dict):
                self.items[key] = PendingClip.from_json(value)

        if self.items:
            log(f"Allapot visszatoltve: {len(self.items)} fuggoben levo klipp")

    def save(self) -> None:
        if not self._dirty:
            return

        payload = {"pending": {key: item.to_json() for key, item in self.items.items()}}
        try:
            self.path.parent.mkdir(parents=True, exist_ok=True)
            temp = self.path.with_suffix(".tmp")
            temp.write_text(json.dumps(payload, indent=1), encoding="utf-8")
            temp.replace(self.path)
            self._dirty = False
        except OSError as error:
            log(f"Az allapot mentese nem sikerult: {error}")

    def get(self, key: str) -> PendingClip | None:
        return self.items.get(key)

    def put(self, key: str, item: PendingClip) -> None:
        self.items[key] = item
        self._dirty = True

    def drop(self, key: str) -> None:
        if self.items.pop(key, None) is not None:
            self._dirty = True

    def touch(self) -> None:
        self._dirty = True


# --------------------------------------------------------------------------
# Utvonal-valasztas
# --------------------------------------------------------------------------


def pick_folder(context: WindowContext, games: GameIndex, config: dict, is_film: bool) -> str:
    # A felvett monitoron felismert lejatszo az iranyado akkor is, ha az
    # aktiv ablak (akar a masik monitoron) jatekhoz is illeszkedik.
    if is_film:
        return sanitize_folder_name(config["film_folder_name"])

    game_name = games.match(context)
    if game_name:
        return sanitize_folder_name(game_name)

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


# --------------------------------------------------------------------------
# A szortirozo
# --------------------------------------------------------------------------


class ClipSorter:
    def __init__(self, config: dict, games: GameIndex):
        self.config = config
        self.games = games

        self.incoming_dir = Path(config["incoming_dir"]).expanduser()
        self.output_root = Path(config["output_root"]).expanduser()
        self.extensions = {str(ext).lower() for ext in config["extensions"]}
        self.poll_interval = float(config["poll_interval_seconds"])
        self.quiet_seconds = float(config["quiet_seconds"])
        self.orphan_adopt_seconds = float(config.get("orphan_adopt_seconds", 60.0))
        self.process_existing = bool(config["process_existing_on_start"])

        self.windows = WindowWatcher(
            games,
            sample_interval=float(config.get("context_poll_interval_seconds", 1.0)),
            recent_window=float(config["recent_game_window_seconds"]),
        )

        self.store = PendingStore(STATE_PATH)
        self.sound_path = self._resolve_sound_path()

    def _resolve_sound_path(self) -> Path | None:
        sound_file = self.config.get("sound_file")
        if not sound_file:
            return None

        candidate = Path(sound_file)
        if not candidate.is_absolute():
            candidate = self.incoming_dir / sound_file
        return candidate if candidate.exists() else None

    def play_sound(self) -> None:
        if self.sound_path is None:
            return
        try:
            subprocess.Popen(
                ["paplay", str(self.sound_path)],
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
        except OSError as error:
            log(f"A hang lejatszasa nem sikerult: {error}")

    # -- felderites -------------------------------------------------------

    def scan(self) -> dict[str, int]:
        """Fajlnev -> meret. Az os.scandir a meretet is visszaadja, igy a
        korabbi kulon path.stat() hivas -- amelyik az osszeomlasokat okozta --
        teljesen eltunt a forro utrol."""
        found: dict[str, int] = {}
        try:
            entries = list(os.scandir(self.incoming_dir))
        except FileNotFoundError:
            return found
        except OSError as error:
            log(f"Az Incoming mappa nem olvashato: {error}")
            return found

        for entry in entries:
            if Path(entry.name).suffix.lower() not in self.extensions:
                continue
            try:
                if not entry.is_file():
                    continue
                found[entry.name] = entry.stat().st_size
            except OSError:
                # A fajl kozben eltunt (az OBS Lua szkript atnevezte vagy
                # torolte). Ez normalis uzem, nem hiba.
                continue

        return found

    def adopt_startup_files(self, now: float) -> None:
        """Indulaskor: amirol van allapotunk, azt folytatjuk; amirol nincs,
        azt orphankent jeloljuk meg."""
        present = self.scan()
        restored = 0
        orphans = 0

        for name, size in present.items():
            known = self.store.get(name)
            if known is not None:
                # Az ujraindulas nem szamit valtozasnak: a kontextus megmarad,
                # a nyugalmi idot viszont ujra kimerjuk.
                known.size = size
                known.last_change = now
                known.armed = True
                self.store.touch()
                restored += 1
                continue

            self.store.put(
                name,
                PendingClip(
                    size=size,
                    last_change=now,
                    context=WindowContext(),
                    film=False,
                    armed=self.process_existing,
                    first_seen=now,
                    orphan=not self.process_existing,
                ),
            )
            orphans += 1

        # Ami az allapotban van, de a mappaban mar nincs, azt elfelejtjuk.
        for name in [key for key in self.store.items if key not in present]:
            self.store.drop(name)

        if restored:
            log(f"{restored} felbehagyott klipp folytatasa a mentett kontextussal")
        if orphans:
            if self.orphan_adopt_seconds > 0 and not self.process_existing:
                log(
                    f"{orphans} ismeretlen eredetu klipp az Incoming-ban; "
                    f"{self.orphan_adopt_seconds:.0f} mp mulva ezeket is elrendezem"
                )
            else:
                log(f"{orphans} mar ott levo klipp elrendezese")

        self.store.save()

    # -- egy kor ----------------------------------------------------------

    def observe(self, name: str, size: int, now: float) -> None:
        known = self.store.get(name)

        if known is None:
            context = self.windows.context_for_new_clip(now)
            self.store.put(
                name,
                PendingClip(
                    size=size,
                    last_change=now,
                    context=context,
                    # A film-allapotot a klipp megjelenesenek pillanataban
                    # rogzitjuk, ugyanugy mint az ablak-kontextust.
                    film=detect_film_on_capture_monitor(self.config),
                    armed=True,
                    first_seen=now,
                ),
            )
            return

        if size != known.size:
            known.size = size
            known.last_change = now
            self.store.touch()
            return

        if not known.armed and known.orphan and self.orphan_adopt_seconds > 0:
            if now - known.first_seen >= self.orphan_adopt_seconds:
                known.context = self.windows.context_for_new_clip(now)
                known.film = detect_film_on_capture_monitor(self.config)
                known.armed = True
                self.store.touch()
                log(f"{name}: ismeretlen eredetu, de nem hagyom itt -- elrendezem")

    def dispatch(self, name: str, now: float) -> None:
        known = self.store.get(name)
        if known is None or not known.armed:
            return
        if now - known.last_change < self.quiet_seconds:
            return

        source = self.incoming_dir / name
        folder_name = pick_folder(known.context, self.games, self.config, known.film)
        destination_dir = self.output_root / folder_name

        try:
            destination_dir.mkdir(parents=True, exist_ok=True)
            destination = unique_destination(destination_dir / name)
            shutil.move(str(source), str(destination))
        except FileNotFoundError:
            # Az OBS Lua szkript idokozben atnevezte vagy torolte. Ez a normalis
            # 15/30 mp-es vagas menete, nem hiba -- csak elfelejtjuk.
            self.store.drop(name)
            return
        except OSError as error:
            log(f"{name}: a mozgatas nem sikerult ({error}); kesobb ujraprobalom")
            known.last_change = now
            self.store.touch()
            return

        self.store.drop(name)
        self.play_sound()
        log(
            f"{name} -> {destination_dir.name} | "
            f"film={known.film} "
            f"process={known.context.process_name!r} "
            f"class={known.context.window_class!r} "
            f"title={known.context.window_title!r}"
        )

    def tick(self) -> None:
        now = time.time()
        self.windows.sample(now)

        present = self.scan()

        for name, size in present.items():
            self.observe(name, size, now)

        for name in list(self.store.items):
            if name not in present:
                self.store.drop(name)

        for name in list(self.store.items):
            self.dispatch(name, now)

        self.store.save()

    def run(self) -> int:
        self.incoming_dir.mkdir(parents=True, exist_ok=True)
        self.output_root.mkdir(parents=True, exist_ok=True)
        (self.output_root / sanitize_folder_name(self.config["fallback_folder_name"])).mkdir(
            parents=True, exist_ok=True
        )
        (self.output_root / sanitize_folder_name(self.config["film_folder_name"])).mkdir(
            parents=True, exist_ok=True
        )

        self.store.load()
        self.adopt_startup_files(time.time())

        log(f"Watching: {self.incoming_dir}")
        log(f"Output root: {self.output_root}")
        log(f"Loaded {len(self.games.matchers)} game matchers")

        while True:
            try:
                self.tick()
            except Exception:
                # A folyamat SOHA nem allhat le egy varatlan hiba miatt: az
                # ujrainditas ablakaban erkezo klipp korabban orokre az
                # Incoming-ban ragadt.
                log("Varatlan hiba a fo ciklusban, folytatom:")
                traceback.print_exc()

            time.sleep(self.poll_interval)


# --------------------------------------------------------------------------
# Belepesi pont
# --------------------------------------------------------------------------


def load_config() -> dict:
    if not CONFIG_PATH.exists():
        CONFIG_PATH.parent.mkdir(parents=True, exist_ok=True)
        CONFIG_PATH.write_text(
            json.dumps(DEFAULT_CONFIG, indent=2) + "\n", encoding="utf-8"
        )
        log(f"Created default config: {CONFIG_PATH}")

    with CONFIG_PATH.open(encoding="utf-8") as f:
        data = json.load(f)

    config = DEFAULT_CONFIG.copy()
    config.update(data)
    return config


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
    games = build_game_index(config)

    if args.dump_games:
        for line in games.describe():
            print(line)
        return 0

    return ClipSorter(config, games).run()


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        sys.exit(0)
