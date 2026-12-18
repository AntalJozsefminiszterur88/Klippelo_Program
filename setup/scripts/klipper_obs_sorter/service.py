from __future__ import annotations

from pathlib import Path
import os
import shutil
import subprocess
import time
import traceback
from .config import STATE_PATH
from .common import log, sanitize_folder_name
from .context import WindowContext, WindowWatcher
from .games import GameIndex
from .film import detect_film_on_capture_monitor
from .pending import PendingClip, PendingStore
from .routing import pick_folder, unique_destination
from .subject_origin import window_key, write_origin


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
        if not known.film and not known.orphan:
            context = known.context
            key = window_key(context.process_name, context.window_class, context.is_desktop)
            if key:
                try:
                    write_origin(destination, key)
                except OSError as error:
                    log(f"{destination.name}: a jatekazonosito mentese nem sikerult: {error}")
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
