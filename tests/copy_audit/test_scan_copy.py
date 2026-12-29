"""Unit tests for tools/copy-audit/scan_copy.py (BL-150)."""

from __future__ import annotations

import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT_PATH = Path(__file__).resolve().parents[2] / "tools" / "copy-audit" / "scan_copy.py"
SPEC = importlib.util.spec_from_file_location("scan_copy", SCRIPT_PATH)
assert SPEC and SPEC.loader
scan_copy = importlib.util.module_from_spec(SPEC)
sys.modules["scan_copy"] = scan_copy
SPEC.loader.exec_module(scan_copy)


class ScanCopyTests(unittest.TestCase):
    def _scan_files(self, files: dict[str, str]) -> list[dict[str, object]]:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            for rel, content in files.items():
                p = root / rel
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_text(content, encoding="utf-8")
            return scan_copy.scan_repository(root)

    def test_detects_tick_jargon_em_dash_raw_enum_chaos_and_wind_farm(self) -> None:
        findings = self._scan_files({
            "src/ui/SampleView.cs": (
                'string a = "Reconciling on next tick.";\n'
                'string b = "Breaker — Open";\n'
                'string c = "Mode is BACKUP_DIESEL_GENERATOR now.";\n'
                'string d = "Triggered by Chaos Engine rule.";\n'
                'string e = "Welcome to the wind farm console.";\n'
                'string f = "Command queued (3t spool).";\n'
            )
        })
        rules = {f["rule"] for f in findings}
        self.assertIn("tick_jargon", rules)
        self.assertIn("em_dash", rules)
        self.assertIn("raw_enum", rules)
        self.assertIn("internal_leak", rules)
        self.assertIn("wind_farm", rules)
        self.assertIn("spool_tick_abbrev", rules)

    def test_filters_internal_identifiers_comments_debug_files_and_json_schema_keys(self) -> None:
        findings = self._scan_files({
            "src/ui/Sample.xaml": (
                '<!-- tick simulation — ignored comment -->\n'
                '<Button x:Name="WP_TICK_BTN" Tag="ACTION_BTN:TURBINE:RESET" '
                'CommandParameter="MANUAL_STOP" Content="Reset Unit" />\n'
            ),
            "src/ui/DebugControlsWindow.xaml": '<TextBlock Text="Jump 60 ticks" />\n',
            "src/ui/Capture/ScreenshotOutputManager.cs": 'string s = "Tick {t} — INDEX";\n',
            "src/ui/TurnsLabel.cs": (
                'string twist = "Twist 0.00t";\n'
                'string empty = "—";\n'
            ),
            "src/engines/SampleEngine.cs": (
                '// Internal tick comment — ignored\n'
                'var ev = new EventEnvelope(\n'
                '    EventType: "INTERNAL_TICK_SYNC",\n'
                '    Visibility: EventVisibility.INTERNAL_BUS_ONLY,\n'
                '    Summary: "Internal simulation tick reconciliation.");\n'
            ),
            "src/ui/DebugOverlay.cs": 'string dbg = "Next tick simulation — debug only";\n',
            "data/sample.json": (
                '{\n'
                '  "id": "AUTO_STANDBY",\n'
                '  "durationTicks": 120,\n'
                '  "displayName": "Backup Diesel Generator",\n'
                '  "description": "Automatic backup generator ready for plant start."\n'
                '}\n'
            ),
            "data/events/sample-event.json": (
                '{\n'
                '  "id": "sample",\n'
                '  "description": "Developer Chaos Engine note — hidden publicSentimentScore.",\n'
                '  "alarmText": "Grid fault detected."\n'
                '}\n'
            ),
        })
        self.assertEqual([], findings)

    def test_compliant_promotional_welcome_copy_passes(self) -> None:
        findings = self._scan_files({
            "src/ui/ScadaMessageDialog.cs": (
                'public const string Welcome = "Welcome to WindPark, a full-featured '
                'simulation of a utility-grade wind power plant control panel.";\n'
            )
        })
        self.assertEqual([], findings)


if __name__ == "__main__":
    unittest.main()
