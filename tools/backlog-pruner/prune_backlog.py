#!/usr/bin/env python3
"""
WindPark Backlog Pruner & Archiver.

Keeps `BACKLOG.md` crisp by retaining the most recent completed items (default: 25)
under `## ✅ Complete` and archiving older completed items into `docs/BACKLOG_ARCHIVE.md`.

Zero external dependencies (Python 3.10+ stdlib only).
Usage:
  uv run tools/backlog-pruner/prune_backlog.py            # Prune & update archive
  uv run tools/backlog-pruner/prune_backlog.py --check    # Verify <= 25 items without modifying files
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
BACKLOG_PATH = REPO_ROOT / "BACKLOG.md"
ARCHIVE_PATH = REPO_ROOT / "docs" / "BACKLOG_ARCHIVE.md"
DEFAULT_MAX_COMPLETE = 25

COMPLETE_HEADER_RE = re.compile(r"^##\s+(?:✅\s+)?Complete\s*$", re.MULTILINE)
ARCHIVED_ITEMS_HEADER_RE = re.compile(r"^##\s+(?:✅\s+)?Archived Completed Items\s*$", re.MULTILINE)
NEXT_H2_RE = re.compile(r"^##\s+", re.MULTILINE)
CARD_HEADER_RE = re.compile(r"^###\s+", re.MULTILINE)
BL_ID_RE = re.compile(r"\[?(BL-\d{3,4})\]?")

ARCHIVE_HEADER = """# WindPark — Archived Backlog Milestones & Historical Architecture Notes

This archive holds older completed and shipped milestones pruned from [`BACKLOG.md`](../BACKLOG.md) once `## ✅ Complete` exceeds 25 entries, along with historical cross-feature architecture notes retained for reference. Maintained automatically by `uv run tools/backlog-pruner/prune_backlog.py`.

---

## ✅ Archived Completed Items
"""


def extract_bl_id(card_text: str) -> str | None:
    first_line = card_text.splitlines()[0] if card_text else ""
    m = BL_ID_RE.search(first_line)
    return m.group(1) if m else None


def split_cards(section_body: str) -> list[str]:
    matches = list(CARD_HEADER_RE.finditer(section_body))
    if not matches:
        return []
    cards: list[str] = []
    for idx, m in enumerate(matches):
        start = m.start()
        end = matches[idx + 1].start() if idx + 1 < len(matches) else len(section_body)
        card = section_body[start:end].strip()
        if card:
            cards.append(card)
    return cards


def split_archive_sections(archive_text: str | None) -> tuple[str, list[str], str]:
    """Return (header_up_to_archived_items, existing_cards, trailing_sections_verbatim)."""
    if not archive_text:
        return ARCHIVE_HEADER.rstrip(), [], ""

    m_items = ARCHIVED_ITEMS_HEADER_RE.search(archive_text)
    if not m_items:
        return ARCHIVE_HEADER.rstrip(), split_cards(archive_text), ""

    header = archive_text[: m_items.end()].rstrip()
    after_items = archive_text[m_items.end() :]
    m_next = NEXT_H2_RE.search(after_items)
    if m_next:
        items_body = after_items[: m_next.start()]
        # Strip any horizontal rule separator right before the trailing H2 section so we emit one cleanly.
        items_body_clean = re.sub(r"\n+---\s*$", "", items_body.rstrip())
        trailing = after_items[m_next.start() :].strip()
        return header, split_cards(items_body_clean), trailing

    return header, split_cards(after_items), ""


def parse_backlog(backlog_text: str) -> tuple[str, str, list[str]]:
    m = COMPLETE_HEADER_RE.search(backlog_text)
    if not m:
        raise ValueError("Could not locate '## ✅ Complete' section in BACKLOG.md")
    prefix = backlog_text[: m.end()]
    rest = backlog_text[m.end() :]
    cards = split_cards(rest)
    return prefix, rest, cards


def merge_archive_cards(newly_archived: list[str], existing_cards: list[str]) -> list[str]:
    merged: list[str] = []
    seen_ids: set[str] = set()
    seen_headers: set[str] = set()

    # Prepend newly archived (more recent) ahead of older already-archived cards, deduplicating by BL-ID.
    for card in newly_archived + existing_cards:
        bl_id = extract_bl_id(card)
        header = card.splitlines()[0].strip() if card else ""
        if bl_id:
            if bl_id in seen_ids:
                continue
            seen_ids.add(bl_id)
        else:
            if header in seen_headers:
                continue
            seen_headers.add(header)
        merged.append(card)

    return merged


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Prune older completed WindPark backlog items into docs/BACKLOG_ARCHIVE.md.")
    parser.add_argument("--check", action="store_true", help="Check only; exit 1 if BACKLOG.md exceeds --max-complete.")
    parser.add_argument("--max-complete", type=int, default=DEFAULT_MAX_COMPLETE, help="Maximum completed cards retained in BACKLOG.md.")
    args = parser.parse_args(argv)

    if not BACKLOG_PATH.exists():
        print(f"ERROR: Missing {BACKLOG_PATH}", file=sys.stderr)
        return 1

    backlog_text = BACKLOG_PATH.read_text(encoding="utf-8")
    prefix, _, complete_cards = parse_backlog(backlog_text)
    total = len(complete_cards)

    if total <= args.max_complete:
        print(f"BACKLOG.md OK: {total} completed item(s) (limit: {args.max_complete}). No pruning needed.")
        return 0

    overflow = total - args.max_complete
    if args.check:
        print(
            f"BACKLOG.md exceeds completed item limit: {total} > {args.max_complete} ({overflow} to archive). "
            f"Run: uv run tools/backlog-pruner/prune_backlog.py",
            file=sys.stderr,
        )
        return 1

    kept_cards = complete_cards[: args.max_complete]
    to_archive = complete_cards[args.max_complete :]

    existing_archive = ARCHIVE_PATH.read_text(encoding="utf-8") if ARCHIVE_PATH.exists() else None
    archive_header, existing_cards, trailing_sections = split_archive_sections(existing_archive)
    merged_archive = merge_archive_cards(to_archive, existing_cards)

    new_backlog = prefix.rstrip() + "\n\n" + "\n\n".join(kept_cards) + "\n"
    new_archive = archive_header + "\n\n" + "\n\n".join(merged_archive) + "\n"
    if trailing_sections:
        new_archive = new_archive.rstrip() + "\n\n---\n\n" + trailing_sections + "\n"

    ARCHIVE_PATH.parent.mkdir(parents=True, exist_ok=True)
    BACKLOG_PATH.write_text(new_backlog, encoding="utf-8", newline="\n")
    ARCHIVE_PATH.write_text(new_archive, encoding="utf-8", newline="\n")

    print(
        f"Pruned BACKLOG.md: kept {len(kept_cards)} newest completed items, "
        f"archived {len(to_archive)} older items into docs/BACKLOG_ARCHIVE.md (archive total: {len(merged_archive)})."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
