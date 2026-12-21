#!/usr/bin/env python3
"""
WindPark Backlog Pruner & Archiver (Compatibility Wrapper).

Delegates to `tools/backlog/backlog.py prune` so existing scripts and commands
(`uv run tools/backlog-pruner/prune_backlog.py [--check] [--max-complete N]`)
continue operating seamlessly on the modular `docs/backlog/` + `docs/BACKLOG_ARCHIVE.md`
architecture.

Zero external dependencies (Python 3.10+ stdlib only).
"""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
BACKLOG_CLI_PATH = REPO_ROOT / "tools" / "backlog" / "backlog.py"


def _load_backlog_cli():
    spec = importlib.util.spec_from_file_location("windpark_backlog_cli", BACKLOG_CLI_PATH)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"Could not load {BACKLOG_CLI_PATH}")
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


def main(argv: list[str] | None = None) -> int:
    cli = _load_backlog_cli()
    forwarded = ["--root", str(REPO_ROOT), "prune"] + (list(argv) if argv is not None else sys.argv[1:])
    return int(cli.main(forwarded))


if __name__ == "__main__":
    sys.exit(main())
