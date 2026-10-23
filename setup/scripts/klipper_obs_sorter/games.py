from __future__ import annotations

from pathlib import Path
from dataclasses import dataclass
from dataclasses import field
import re
from .config import ROMAN_NUMERALS
from .common import log, normalize_text
from .context import WindowContext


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
