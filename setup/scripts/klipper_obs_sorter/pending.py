from __future__ import annotations

from pathlib import Path
from dataclasses import dataclass
import json
from .common import log
from .context import WindowContext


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
