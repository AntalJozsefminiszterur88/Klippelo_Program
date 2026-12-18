from __future__ import annotations

from pathlib import Path
from .common import sanitize_folder_name
from .context import WindowContext
from .games import GameIndex
from .subject_origin import origin_path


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
    if not path.exists() and not origin_path(path).exists():
        return path

    stem = path.stem
    suffix = path.suffix
    index = 1
    while True:
        candidate = path.with_name(f"{stem}_{index}{suffix}")
        if not candidate.exists() and not origin_path(candidate).exists():
            return candidate
        index += 1
