"""OBS clip sorting: window detection, game matching, durable routing and CLI."""

from .config import (
    CONFIG_PATH,
    STATE_PATH,
    DEFAULT_CONFIG,
    ROMAN_NUMERALS,
    DESKTOP_PROCESS_NAMES,
)
from .common import (
    log,
    run_command,
    normalize_text,
    sanitize_folder_name,
)
from .context import (
    WindowContext,
    read_active_window_id,
    read_window_context,
    WindowWatcher,
)
from .games import (
    get_acf_value,
    parse_libraryfolders,
    discover_steam_library_roots,
    build_name_aliases,
    is_ignored_game,
    add_game,
    discover_steam_games,
    discover_local_games,
    GameMatcher,
    GameIndex,
    build_game_index,
)
from .film import (
    parse_window_geometry,
    window_is_on_current_desktop,
    detect_film_on_capture_monitor,
)
from .pending import (
    PendingClip,
    PendingStore,
)
from .routing import (
    pick_folder,
    unique_destination,
)
from .service import (
    ClipSorter,
)
from .cli import (
    load_config,
    parse_args,
    main,
)

__all__ = [
    'CONFIG_PATH',
    'STATE_PATH',
    'DEFAULT_CONFIG',
    'ROMAN_NUMERALS',
    'DESKTOP_PROCESS_NAMES',
    'log',
    'run_command',
    'normalize_text',
    'sanitize_folder_name',
    'WindowContext',
    'read_active_window_id',
    'read_window_context',
    'WindowWatcher',
    'get_acf_value',
    'parse_libraryfolders',
    'discover_steam_library_roots',
    'build_name_aliases',
    'is_ignored_game',
    'add_game',
    'discover_steam_games',
    'discover_local_games',
    'GameMatcher',
    'GameIndex',
    'build_game_index',
    'parse_window_geometry',
    'window_is_on_current_desktop',
    'detect_film_on_capture_monitor',
    'PendingClip',
    'PendingStore',
    'pick_folder',
    'unique_destination',
    'ClipSorter',
    'load_config',
    'parse_args',
    'main',
]
