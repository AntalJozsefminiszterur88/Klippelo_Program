from __future__ import annotations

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
