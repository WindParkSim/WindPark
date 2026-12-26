#!/usr/bin/env python3
"""
Automated unit tests for tools/backlog/backlog.py (modular backlog, archive pruning & validation).

Run with:
  uv run python -m unittest discover -s tests/backlog -v
"""

from __future__ import annotations

import importlib.util
import io
import json
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
BACKLOG_CLI_PATH = REPO_ROOT / "tools" / "backlog" / "backlog.py"


def _load_cli():
    spec = importlib.util.spec_from_file_location("windpark_backlog_cli_under_test", BACKLOG_CLI_PATH)
    assert spec is not None and spec.loader is not None
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


cli = _load_cli()


class BacklogCliTests(unittest.TestCase):
    def _run(self, root: Path, *args: str) -> tuple[int, str, str]:
        out = io.StringIO()
        err = io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            rc = cli.main(["--root", str(root), *args])
        return rc, out.getvalue(), err.getvalue()

    def test_init_add_sort_and_validate_with_custom_config(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / ".backlog.json").write_text(
                json.dumps({"projectName": "DemoApp", "idPrefix": "TASK", "idDigits": 3, "maxComplete": 3}),
                encoding="utf-8",
            )
            rc, _, _ = self._run(root, "init")
            self.assertEqual(rc, 0)

            self.assertEqual(self._run(root, "add", "--title", "Low polish", "--priority", "Low", "--effort", "Low")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Critical fix", "--priority", "Critical", "--effort", "High")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "MVP launch", "--priority", "MVP", "--effort", "Medium")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "High task", "--priority", "High", "--effort", "Low")[0], 0)

            rc, out, _ = self._run(root, "list")
            self.assertEqual(rc, 0)
            lines = [ln for ln in out.splitlines() if ln.startswith("TASK-")]
            # Descending numerical order (most recent on top) regardless of priority.
            self.assertEqual(
                [ln.split("|")[0].strip() for ln in lines],
                ["TASK-004", "TASK-003", "TASK-002", "TASK-001"],
            )

            index_text = (root / "BACKLOG.md").read_text(encoding="utf-8")
            positions = [index_text.index(f"`TASK-00{n}`") for n in (4, 3, 2, 1)]
            self.assertEqual(positions, sorted(positions))

            rc, _, _ = self._run(root, "validate")
            self.assertEqual(rc, 0)

    def test_id_allocation_avoids_archived_ids(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(self._run(root, "init")[0], 0)
            archive = root / "docs" / "BACKLOG_ARCHIVE.md"
            archive.write_text(
                "# Demo — Archive\n\n## ✅ Archived Completed Items\n\n"
                "### ✅ `[BL-042]` Older Shipped Feature\n"
                "- **Status:** Complete\n"
                "- **Priority:** 🔵 Medium\n"
                "- **Approximate Effort:** Low\n"
                "- **Details:** Archived details.\n"
                "- **Technical Notes:** Archived notes.\n",
                encoding="utf-8",
            )
            rc, out, _ = self._run(root, "add", "--title", "Fresh task", "--details", "New work.")
            self.assertEqual(rc, 0)
            self.assertIn("BL-043.md", out)
            self.assertTrue((root / "docs" / "backlog" / "BL-043.md").exists())

    def test_hold_guardrail_blocks_unless_forced(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(self._run(root, "init")[0], 0)
            rc, _, _ = self._run(
                root,
                "add",
                "--title",
                "Deferred feature",
                "--hold",
                "--hold-reason",
                "Await user authorization.",
            )
            self.assertEqual(rc, 0)

            rc, _, err = self._run(root, "status", "BL-001", "In-progress")
            self.assertEqual(rc, 1)
            self.assertIn("BLOCKED", err)

            rc, _, _ = self._run(root, "status", "BL-001", "In-progress", "--force-hold")
            self.assertEqual(rc, 0)
            spec = cli.parse_spec_file(root / "docs" / "backlog" / "BL-001.md")
            self.assertEqual(spec.status, "In-progress")
            self.assertFalse(spec.hold)

    def test_prune_archives_oldest_preserves_trailing_notes_and_stays_searchable(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / ".backlog.json").write_text(json.dumps({"maxComplete": 2}), encoding="utf-8")
            self.assertEqual(self._run(root, "init")[0], 0)

            # Seed trailing historical notes in archive to ensure verbatim preservation.
            archive = root / "docs" / "BACKLOG_ARCHIVE.md"
            archive.write_text(
                archive.read_text(encoding="utf-8").rstrip()
                + "\n\n---\n\n## 📜 Historical Notes\n\nKeep this section untouched.\n",
                encoding="utf-8",
            )

            for idx, label in enumerate(("Alpha Sensor", "Beta Feeder", "Gamma Turbine", "Delta BESS"), start=1):
                self.assertEqual(
                    self._run(
                        root,
                        "add",
                        "--title",
                        label,
                        "--details",
                        f"Implemented {label} telemetry.",
                        "--notes",
                        f"Verified {label} unit tests.",
                    )[0],
                    0,
                )
                self.assertEqual(self._run(root, "status", f"BL-00{idx}", "Complete")[0], 0)

            # 4 complete > cap 2 -> check and validate should both fail until pruned.
            self.assertEqual(self._run(root, "prune", "--check")[0], 1)
            self.assertEqual(self._run(root, "validate")[0], 1)

            rc, out, _ = self._run(root, "prune")
            self.assertEqual(rc, 0)
            self.assertIn("BL-002", out)
            self.assertIn("BL-001", out)

            # Oldest 2 (BL-001, BL-002) archived & deleted from docs/backlog/; newest 2 kept.
            self.assertFalse((root / "docs" / "backlog" / "BL-001.md").exists())
            self.assertFalse((root / "docs" / "backlog" / "BL-002.md").exists())
            self.assertTrue((root / "docs" / "backlog" / "BL-003.md").exists())
            self.assertTrue((root / "docs" / "backlog" / "BL-004.md").exists())

            archive_text = archive.read_text(encoding="utf-8")
            self.assertIn("Keep this section untouched.", archive_text)
            self.assertIn("BL-001", archive_text)
            self.assertIn("BL-002", archive_text)

            # Archived items remain transparently retrievable via show & search.
            rc, show_out, _ = self._run(root, "show", "BL-001")
            self.assertEqual(rc, 0)
            self.assertIn("[ARCHIVED", show_out)
            self.assertIn("Alpha Sensor", show_out)

            rc, search_out, _ = self._run(root, "search", "Alpha Sensor")
            self.assertEqual(rc, 0)
            self.assertIn("BL-001", search_out)
            self.assertIn("ARCHIVED", search_out)

            # Validation now passes cleanly.
            self.assertEqual(self._run(root, "validate")[0], 0)

    def test_explicit_prune_ids_and_drift_detection(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(self._run(root, "init")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Still Planned")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Done Early", "--status", "Complete")[0], 0)

            # Cannot archive Planned item
            self.assertEqual(self._run(root, "prune", "--ids", "BL-001")[0], 1)
            # Can explicitly archive Complete item even below cap
            self.assertEqual(self._run(root, "prune", "--ids", "BL-002")[0], 0)
            self.assertFalse((root / "docs" / "backlog" / "BL-002.md").exists())

            # Introduce drift in BACKLOG.md -> render --check and validate must fail
            (root / "BACKLOG.md").write_text("# Drifted\n", encoding="utf-8")
            self.assertEqual(self._run(root, "render", "--check")[0], 1)
            self.assertEqual(self._run(root, "validate")[0], 1)

            # Re-render restores parity
            self.assertEqual(self._run(root, "render")[0], 0)
            self.assertEqual(self._run(root, "validate")[0], 0)

    def test_validate_catches_privacy_and_dangling_dependency(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(self._run(root, "init")[0], 0)
            self.assertEqual(
                self._run(
                    root,
                    "add",
                    "--title",
                    "Placeholder OK",
                    "--details",
                    r"Scrub `C:\Users\<username>` cleanly.",
                )[0],
                0,
            )
            self.assertEqual(self._run(root, "validate")[0], 0)

            self.assertEqual(
                self._run(
                    root,
                    "add",
                    "--title",
                    "Bad Leak",
                    "--details",
                    r"Hardcoded C:\Users\alice\secret.txt path.",
                    "--depends-on",
                    "BL-999",
                )[0],
                0,
            )
            errs = cli.validate_backlog(root)
            self.assertTrue(any("privacy violation" in e for e in errs), errs)
            self.assertTrue(any("BL-999" in e for e in errs), errs)

            # Path-traversal / malformed IDs are rejected cleanly
            rc, _, err = self._run(root, "show", "../README")
            self.assertEqual(rc, 1)
            self.assertIn("Invalid backlog ID", err)

    def test_legacy_migration_preserves_backtick_titles_and_holds(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "BACKLOG.md").write_text(
                "# Demo Backlog\n\n"
                "## 🗺️ Active Cross-Feature Synergies & Recommended Build Order\n\n"
                "- Order: `BL-001` -> `BL-002`\n\n"
                "---\n\n"
                "## 🔄 In-progress\n\n*(None)*\n\n"
                "## 📋 Planned\n\n"
                "### 🔵 [MEDIUM] [BL-001] `SensorDetailWindow` Upgrade\n"
                "- **Status:** Planned\n"
                "- **Priority:** 🔵 Medium\n"
                "- **Approximate Effort:** Low\n"
                "- **Details:** Upgrade `SensorDetailWindow` tabs.\n"
                "- **Technical Notes:** Update XAML.\n\n"
                "### ⚪ [LOW] [BL-002] Future Expansion\n"
                "> **⛔ HOLD — DO NOT IMPLEMENT WITHOUT EXPLICIT USER AUTHORIZATION:** Wait for sign-off.\n"
                "- **Status:** Planned *(On Hold)*\n"
                "- **Priority:** ⚪ Low\n"
                "- **Approximate Effort:** High\n"
                "- **Details:** Big future feature.\n"
                "- **Technical Notes:** TBD.\n\n"
                "## ✅ Complete\n\n"
                "### ✅ `[BL-000]` Initial Setup\n"
                "- **Status:** Complete\n"
                "- **Priority:** 🟣 MVP\n"
                "- **Approximate Effort:** Low\n"
                "- **Details:** Shipped.\n"
                "- **Technical Notes:** Verified.\n",
                encoding="utf-8",
            )
            rc, _, _ = self._run(root, "migrate")
            self.assertEqual(rc, 0)
            s1 = cli.parse_spec_file(root / "docs" / "backlog" / "BL-001.md")
            self.assertEqual(s1.title, "`SensorDetailWindow` Upgrade")
            s2 = cli.parse_spec_file(root / "docs" / "backlog" / "BL-002.md")
            self.assertTrue(s2.hold)
            self.assertIn("Wait for sign-off", s2.hold_reason)
            self.assertEqual(self._run(root, "validate")[0], 0)

    def test_backburner_workflow_hold_preservation_and_section_order(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(self._run(root, "init")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Normal Idea")[0], 0)
            self.assertEqual(
                self._run(
                    root,
                    "add",
                    "--title",
                    "Held Idea",
                    "--hold",
                    "--hold-reason",
                    "Needs conceptual thought.",
                )[0],
                0,
            )

            # Moving normal and HOLD items to Backburner succeeds without --force-hold.
            self.assertEqual(self._run(root, "status", "BL-001", "Backburner")[0], 0)
            self.assertEqual(self._run(root, "status", "BL-002", "Backburner")[0], 0)

            s2 = cli.parse_spec_file(root / "docs" / "backlog" / "BL-002.md")
            self.assertEqual(s2.status, "Backburner")
            self.assertTrue(s2.hold)
            self.assertIn("Needs conceptual thought.", s2.hold_reason)

            # Starting a held Backburner item without --force-hold is still blocked.
            rc, _, err = self._run(root, "status", "BL-002", "In-progress")
            self.assertEqual(rc, 1)
            self.assertIn("BLOCKED", err)

            # Cannot prune a Backburner item.
            self.assertEqual(self._run(root, "prune", "--ids", "BL-001")[0], 1)

            # list --status Backburner returns descending ID order.
            rc, out, _ = self._run(root, "list", "--status", "Backburner")
            self.assertEqual(rc, 0)
            lines = [ln for ln in out.splitlines() if ln.startswith("BL-")]
            self.assertEqual([ln.split("|")[0].strip() for ln in lines], ["BL-002", "BL-001"])

            # Verify canonical section ordering in BACKLOG.md.
            index_text = (root / "BACKLOG.md").read_text(encoding="utf-8")
            headings = [
                "## 🗺️ Roadmap Notes & Build Order",
                "## 🔄 In-progress (0)",
                "## 📋 Planned (0)",
                "## ⏳ Backburner (2)",
                "## ✅ Complete (0 recent / max 25)",
                "## 🛠️ Managing This Backlog",
            ]
            indices = [index_text.index(h) for h in headings]
            self.assertEqual(indices, sorted(indices))
            self.assertIn("⛔ **HOLD**", index_text)
            self.assertEqual(self._run(root, "validate")[0], 0)

    def test_complete_display_order_vs_completion_order_pruning(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / ".backlog.json").write_text(json.dumps({"maxComplete": 2}), encoding="utf-8")
            self.assertEqual(self._run(root, "init")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "First ID")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Second ID")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Third ID")[0], 0)

            # Complete BL-002 first, then BL-003, then BL-001 last.
            self.assertEqual(self._run(root, "status", "BL-002", "Complete")[0], 0)
            self.assertEqual(self._run(root, "status", "BL-003", "Complete")[0], 0)
            self.assertEqual(self._run(root, "status", "BL-001", "Complete")[0], 0)

            rc, out, _ = self._run(root, "prune")
            self.assertEqual(rc, 0)
            self.assertIn("BL-002", out)

            # Oldest-completed (BL-002) archived; BL-003 and BL-001 retained.
            self.assertFalse((root / "docs" / "backlog" / "BL-002.md").exists())
            self.assertTrue((root / "docs" / "backlog" / "BL-003.md").exists())
            self.assertTrue((root / "docs" / "backlog" / "BL-001.md").exists())

            # Display order in BACKLOG.md is descending numerical ID (BL-003 above BL-001).
            index_text = (root / "BACKLOG.md").read_text(encoding="utf-8")
            self.assertLess(index_text.index("`BL-003`"), index_text.index("`BL-001`"))
            self.assertEqual(self._run(root, "validate")[0], 0)

    def test_completed_dependency_checkmarks_in_index_and_cli(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(self._run(root, "init")[0], 0)
            archive = root / "docs" / "BACKLOG_ARCHIVE.md"
            archive.write_text(
                "# Demo — Archive\n\n## ✅ Archived Completed Items\n\n"
                "### ✅ `[BL-010]` Archived Foundation\n"
                "- **Status:** Complete\n"
                "- **Priority:** 🔵 Medium\n"
                "- **Approximate Effort:** Low\n"
                "- **Details:** Already shipped.\n"
                "- **Technical Notes:** Done.\n",
                encoding="utf-8",
            )
            self.assertEqual(self._run(root, "add", "--title", "Open Prereq")[0], 0)
            self.assertEqual(self._run(root, "add", "--title", "Active Done", "--status", "Complete")[0], 0)
            self.assertEqual(
                self._run(
                    root,
                    "add",
                    "--title",
                    "InProg Consumer",
                    "--status",
                    "In-progress",
                    "--depends-on",
                    "BL-010",
                    "BL-011",
                    "BL-012",
                )[0],
                0,
            )
            self.assertEqual(
                self._run(
                    root,
                    "add",
                    "--title",
                    "Planned Consumer",
                    "--status",
                    "Planned",
                    "--depends-on",
                    "BL-010",
                    "BL-011",
                    "BL-012",
                )[0],
                0,
            )
            self.assertEqual(
                self._run(
                    root,
                    "add",
                    "--title",
                    "Backburner Consumer",
                    "--status",
                    "Backburner",
                    "--depends-on",
                    "BL-010",
                    "BL-011",
                    "BL-012",
                )[0],
                0,
            )

            index_text = (root / "BACKLOG.md").read_text(encoding="utf-8")
            self.assertIn("| `BL-010` ✅, `BL-011`, `BL-012` ✅ |", index_text)
            self.assertEqual(index_text.count("Deps: `BL-010` ✅, `BL-011`, `BL-012` ✅"), 2)

            rc, list_out, _ = self._run(root, "list")
            self.assertEqual(rc, 0)
            self.assertEqual(list_out.count("(deps: BL-010 ✅, BL-011, BL-012 ✅)"), 3)

            rc, json_out, _ = self._run(root, "list", "--json")
            self.assertEqual(rc, 0)
            parsed = json.loads(json_out)
            by_id = {entry["id"]: entry for entry in parsed["active"]}
            self.assertEqual(by_id["BL-013"]["depends_on"], ["BL-010", "BL-011", "BL-012"])
            self.assertEqual(by_id["BL-014"]["depends_on"], ["BL-010", "BL-011", "BL-012"])
            self.assertEqual(by_id["BL-015"]["depends_on"], ["BL-010", "BL-011", "BL-012"])
            self.assertEqual(self._run(root, "validate")[0], 0)


if __name__ == "__main__":
    unittest.main()
