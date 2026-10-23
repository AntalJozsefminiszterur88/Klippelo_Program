from __future__ import annotations

import argparse
import json
from .config import CONFIG_PATH, DEFAULT_CONFIG
from .common import log
from .games import build_game_index
from .service import ClipSorter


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
