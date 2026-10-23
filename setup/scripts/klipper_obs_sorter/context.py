from __future__ import annotations

from dataclasses import dataclass
import re
from .config import DESKTOP_PROCESS_NAMES
from .common import normalize_text, run_command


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
