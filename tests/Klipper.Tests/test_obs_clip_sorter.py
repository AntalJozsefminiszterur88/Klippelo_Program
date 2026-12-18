"""Run: python3 -m unittest discover -s tests/Klipper.Tests -p test_obs_clip_sorter.py -v"""

import importlib.util
import json
from pathlib import Path
import sys
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[2] / "setup/scripts/obs-clip-sorter.py"
SPEC = importlib.util.spec_from_file_location("obs_clip_sorter", SCRIPT)
sorter = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = sorter
SPEC.loader.exec_module(sorter)


class ClipRoutingTests(unittest.TestCase):
    def setUp(self):
        matcher = sorter.GameMatcher("Viscera Cleanup Detail", ["Viscera", "vcd"], [])
        matcher.compile_aliases()
        self.games = sorter.GameIndex([matcher])
        self.config = dict(sorter.DEFAULT_CONFIG)
        self.vlc = sorter.WindowContext(
            "vlc", 'WM_CLASS(STRING) = "vlc", "vlc"',
            '_NET_WM_NAME(UTF8_STRING) = "Naked.Gun.33.1.3.1080p.Remux.'
            'AVC.DTS.MA.5.1.HUN-CRW.mkv - VLC media player"',
        )

    def test_codec_in_real_vlc_title_is_not_a_game(self):
        self.assertIsNone(self.games.match(self.vlc))

    def test_short_alias_does_not_match_inside_word_or_across_punctuation(self):
        for title in ("avcdts", "AVC.DTS", "prefixVCDsuffix"):
            with self.subTest(title=title):
                self.assertIsNone(self.games.match(sorter.WindowContext(window_title=title)))

    def test_standalone_short_alias_still_matches(self):
        for title in ("VCD", "VCD.exe", "Playing: VCD (64 bit)"):
            with self.subTest(title=title):
                self.assertEqual(self.games.match(sorter.WindowContext(window_title=title)),
                                 "Viscera Cleanup Detail")

    def test_film_wins_over_game_context(self):
        context = sorter.WindowContext(process_name="Viscera.exe")
        self.assertEqual(sorter.pick_folder(context, self.games, self.config, True), "Film")

    def test_real_vlc_clip_routes_to_film(self):
        self.assertEqual(sorter.pick_folder(self.vlc, self.games, self.config, True), "Film")

    def test_game_without_film_still_routes_to_game(self):
        context = sorter.WindowContext(process_name="Viscera.exe")
        self.assertEqual(sorter.pick_folder(context, self.games, self.config, False),
                         "Viscera Cleanup Detail")

    def test_unknown_context_uses_fallback(self):
        self.assertEqual(sorter.pick_folder(sorter.WindowContext(), self.games,
                                            self.config, False), "Discord")

    def test_configured_film_folder_is_sanitized(self):
        self.config["film_folder_name"] = "Movies: VLC"
        self.assertEqual(sorter.pick_folder(self.vlc, self.games, self.config, True),
                         "Movies VLC")

    def test_dispatch_uses_saved_film_context_after_restart(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            incoming = root / "Incoming"
            incoming.mkdir()
            name = "Replay 2026-10-18_22-59-03_15s.mp4"
            payload = b"regression test clip"
            (incoming / name).write_bytes(payload)
            self.config.update(incoming_dir=str(incoming), output_root=str(root), sound_file="")
            service = sorter.ClipSorter(self.config, self.games)
            service.store = sorter.PendingStore(root / "pending.json")
            pending = sorter.PendingClip(len(payload), 0, self.vlc, True, True, 0)
            service.store.put(name, pending)
            service.store.save()
            service.store = sorter.PendingStore(root / "pending.json")
            service.store.load()
            service.dispatch(name, 10)
            self.assertEqual((root / "Film" / name).read_bytes(), payload)
            self.assertFalse((incoming / name).exists())
            self.assertIsNone(service.store.get(name))


    def test_dispatch_preserves_distinct_steam_origins_in_shared_fallback_folder(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            incoming = root / "Incoming"
            incoming.mkdir()
            self.config.update(incoming_dir=str(incoming), output_root=str(root), sound_file="")
            service = sorter.ClipSorter(self.config, self.games)
            origins = []

            for index, app_id in enumerate((2397300, 2397300, 700330)):
                name = f"clip{index}.mp4"
                (incoming / name).write_bytes(b"video")
                context = sorter.WindowContext("GameThread", f'WM_CLASS(STRING) = "steam_app_{app_id}"')
                service.store.put(name, sorter.PendingClip(5, 0, context, False, True, 0))
                service.dispatch(name, 10)
                origin = root / "Discord" / f".{name}.klipper-origin.json"
                origins.append(json.loads(origin.read_text()))

            self.assertEqual(origins[0]["windowKey"], origins[1]["windowKey"])
            self.assertNotEqual(origins[0]["windowKey"], origins[2]["windowKey"])
            self.assertEqual(len({origin["clipId"] for origin in origins}), 3)


class SequelRecognitionTests(unittest.TestCase):
    def setUp(self):
        matchers = []
        for name in ("Crusader Kings II", "Crusader Kings III"):
            matcher = sorter.GameMatcher(name, sorted(sorter.build_name_aliases(name)), [])
            matcher.compile_aliases()
            matchers.append(matcher)
        self.games = sorter.GameIndex(matchers)

    def test_real_crusader_kings_iii_context_routes_to_iii(self):
        context = sorter.WindowContext(
            "Main Thread",
            'WM_CLASS(STRING) = "steam_app_1158310", "steam_app_1158310"',
            '_NET_WM_NAME(UTF8_STRING) = "Crusader Kings III"',
        )
        self.assertEqual(sorter.pick_folder(context, self.games, sorter.DEFAULT_CONFIG, False),
                         "Crusader Kings III")

    def test_both_games_and_compact_executable_names_remain_distinct(self):
        for suffix in ("II", "III"):
            for title in (f"Crusader Kings {suffix}", f"CrusaderKings{suffix}.exe",
                          f"Crusader_Kings_{suffix}"):
                with self.subTest(title=title):
                    self.assertEqual(self.games.match(sorter.WindowContext(window_title=title)),
                                     f"Crusader Kings {suffix}")

    def test_short_game_name_does_not_match_longer_roman_numeral(self):
        self.games.matchers = self.games.matchers[:1]
        for title in ("Crusader Kings III", "CrusaderKingsIII.exe"):
            with self.subTest(title=title):
                self.assertIsNone(self.games.match(sorter.WindowContext(window_title=title)))


class InstalledEntryPointTests(unittest.TestCase):
    def test_launcher_finds_its_package_from_another_working_directory(self):
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "bin"
            target.mkdir()
            shutil.copy2(SCRIPT, target / SCRIPT.name)
            shutil.copytree(SCRIPT.parent / "klipper_obs_sorter", target / "klipper_obs_sorter")
            result = subprocess.run(
                [sys.executable, "-B", str(target / SCRIPT.name), "--help"],
                cwd=directory, capture_output=True, text=True, timeout=10,
            )
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("--dump-games", result.stdout)


if __name__ == "__main__":
    unittest.main()
