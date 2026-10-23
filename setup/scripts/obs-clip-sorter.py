#!/usr/bin/env python3
"""Compatibility entry point; implementation lives in the klipper_obs_sorter package."""

from pathlib import Path
import sys

# Also support loading this launcher via importlib from outside this directory.
_module_directory = str(Path(__file__).resolve().parent)
if _module_directory not in sys.path:
    sys.path.insert(0, _module_directory)

from klipper_obs_sorter import *  # Re-export the original script's public API.

if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        sys.exit(0)
