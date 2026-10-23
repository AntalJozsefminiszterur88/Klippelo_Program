from __future__ import annotations

import re
import subprocess
import unicodedata


def log(message: str) -> None:
    print(f"[obs-clip-sorter] {message}", flush=True)


def run_command(*args: str) -> str:
    try:
        result = subprocess.run(args, check=False, capture_output=True, text=True)
    except (FileNotFoundError, OSError):
        return ""
    return result.stdout.strip()


def normalize_text(text: str) -> str:
    lowered = unicodedata.normalize("NFKD", text).encode("ascii", "ignore").decode()
    lowered = lowered.lower()
    lowered = re.sub(r"[^a-z0-9]+", " ", lowered)
    return re.sub(r"\s+", " ", lowered).strip()


def sanitize_folder_name(name: str) -> str:
    cleaned = re.sub(r'[<>:"/\\|?*]+', " ", name)
    cleaned = re.sub(r"\s+", " ", cleaned).strip()
    return cleaned or "Unknown"
