import json
import sys
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO_ROOT / "tools" / "perf"))

import analyze_perf  # noqa: E402


class AnalyzePerfTests(unittest.TestCase):
    def test_sanitize_text_scrubs_windows_and_unix_user_paths(self) -> None:
        raw = r"Loaded C:\Users\JaneDoe\Desktop\WindPark\trace.nettrace and /home/janedoe/logs chaosInternalState trueRootCause"
        cleaned = analyze_perf.sanitize_text(raw)
        self.assertNotIn("JaneDoe", cleaned)
        self.assertNotIn("janedoe", cleaned)
        self.assertNotIn("chaosInternalState", cleaned)
        self.assertNotIn("trueRootCause", cleaned)
        self.assertIn("%USERPROFILE%", cleaned)
        self.assertIn("$HOME", cleaned)
        self.assertIn("[REDACTED]", cleaned)

    def test_analyze_evented_speedscope_counters_stress_and_memory_diff(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cap_dir = Path(tmp)

            # 1. Evented Speedscope JSON (matches dotnet-trace --format speedscope output)
            speedscope = {
                "shared": {
                    "frames": [
                        {"name": 'Process64 WindPark.exe" (1234)'},
                        {"name": "WindPark!WindPark.App.App.Main()"},
                        {"name": "WindPark.UI!WindPark.UI.MainWindow.DrawPlantDiagram()"},
                        {"name": "PresentationCore!System.Windows.Media.Pen.UpdateResource()"},
                        {"name": "WindowsBase!MS.Win32.UnsafeNativeMethods.GetMessageW()"},
                        {"name": "CPU_TIME"},
                        {"name": "UNMANAGED_CODE_TIME"},
                        {"name": "WindPark.Core!WindPark.Core.Orchestrator.SimulationOrchestrator.StepTickAsync()"},
                    ]
                },
                "profiles": [
                    {
                        "type": "evented",
                        "name": "Thread (100)",
                        "events": [
                            # 200 ms active UI work inside DrawPlantDiagram -> Pen.UpdateResource
                            {"type": "O", "at": 0.0, "frame": 0},
                            {"type": "O", "at": 0.0, "frame": 1},
                            {"type": "O", "at": 0.0, "frame": 2},
                            {"type": "O", "at": 0.0, "frame": 3},
                            {"type": "O", "at": 0.0, "frame": 5},
                            {"type": "C", "at": 200.0, "frame": 5},
                            {"type": "C", "at": 200.0, "frame": 3},
                            {"type": "C", "at": 200.0, "frame": 2},
                            # 9800 ms idle blocked in GetMessageW (must be filtered out)
                            {"type": "O", "at": 200.0, "frame": 4},
                            {"type": "O", "at": 200.0, "frame": 6},
                            {"type": "C", "at": 10000.0, "frame": 6},
                            {"type": "C", "at": 10000.0, "frame": 4},
                            {"type": "C", "at": 10000.0, "frame": 1},
                            {"type": "C", "at": 10000.0, "frame": 0},
                        ],
                    },
                    {
                        "type": "evented",
                        "name": "Thread (200)",
                        "events": [
                            {"type": "O", "at": 0.0, "frame": 0},
                            {"type": "O", "at": 0.0, "frame": 7},
                            {"type": "O", "at": 0.0, "frame": 5},
                            {"type": "C", "at": 100.0, "frame": 5},
                            {"type": "C", "at": 100.0, "frame": 7},
                            {"type": "C", "at": 100.0, "frame": 0},
                        ],
                    },
                ],
            }
            (cap_dir / "trace.speedscope.json").write_text(json.dumps(speedscope), encoding="utf-8")

            # 2. dotnet-counters JSON (System.Runtime + WindPark-Perf)
            counters = {
                "Events": [
                    {"provider": "System.Runtime", "name": "dotnet.process.cpu.time (s / 1 sec)", "value": 0.25},
                    {"provider": "System.Runtime", "name": "dotnet.process.cpu.time (s / 1 sec)", "value": 0.55},
                    {"provider": "System.Runtime", "name": "dotnet.gc.heap.total_allocated (By / 1 sec)", "value": 60 * 1024 * 1024},
                    {"provider": "System.Runtime", "name": "dotnet.gc.pause.time (s / 1 sec)", "value": 0.03},
                    {"provider": "System.Runtime", "name": "dotnet.process.memory.working_set (By)", "value": 256 * 1024 * 1024},
                    {"provider": "WindPark-Perf", "name": "tick-total-ms (ms)", "value": 2.4},
                    {"provider": "WindPark-Perf", "name": "tick-total-ms (ms)", "value": 3.6},
                    {"provider": "WindPark-Perf", "name": "ui-refresh-main-ms (ms)", "value": 4.2},
                    {"provider": "WindPark-Perf", "name": "active-turbines", "value": 48},
                    {"provider": "WindPark-Perf", "name": "open-console-windows", "value": 2},
                ]
            }
            (cap_dir / "counters.json").write_text(json.dumps(counters), encoding="utf-8")

            # 3. StressTestProfiler JSON with UTF-8 BOM
            stress_dir = cap_dir / "stress-report"
            stress_dir.mkdir()
            stress_doc = {
                "mapId": "nebraska-great-plains",
                "totalTicksProfiled": 90,
                "effectiveTicksPerSecond": 9.0,
                "maxTurbineCount": 48,
                "maxSensorCount": 2638,
                "maxControllerCount": 420,
                "allRingBuffersBounded": True,
                "uiFrameLatencyMs": {"p50": 15.0, "p95": 16.2, "p99": 18.0, "max": 20.5},
            }
            (stress_dir / "stress-ui-test.json").write_text(json.dumps(stress_doc), encoding="utf-8-sig")

            # 4. Before / After dotnet-gcdump report text
            (cap_dir / "mem-before.gcdump.txt").write_text(
                "     20,000,000  GC Heap bytes\n"
                "        100,000  GC Heap objects\n\n"
                "   Object Bytes     Count  Type\n"
                "      1,000,000       100  System.String  [System.Private.CoreLib.dll]\n",
                encoding="utf-8",
            )
            (cap_dir / "mem-after.gcdump.txt").write_text(
                "     35,000,000  GC Heap bytes\n"
                "        150,000  GC Heap objects\n\n"
                "   Object Bytes     Count  Type\n"
                "     16,000,000       600  System.String  [System.Private.CoreLib.dll]\n",
                encoding="utf-8",
            )

            rc = analyze_perf.main([
                "analyze",
                "--dir", str(cap_dir),
                "--duration", "10",
                "--mode", "Stress",
                "--label", "unit-test-run",
                "--note", r"Checked C:\Users\TestUser\save.json",
                "--git-commit", "abc1234",
            ])
            self.assertEqual(rc, 0)

            report = json.loads((cap_dir / "report.json").read_text(encoding="utf-8"))
            summary = (cap_dir / "summary.md").read_text(encoding="utf-8")

            # Verify idle GetMessageW was filtered out: UI managed = 200ms / 10s = 20 ms/s
            self.assertAlmostEqual(report["trace"]["uiManagedMsPerSec"], 20.0, places=1)
            self.assertAlmostEqual(report["trace"]["bgManagedMsPerSec"], 10.0, places=1)
            self.assertEqual(report["stressReport"]["maxTurbineCount"], 48)
            self.assertEqual(report["memory"]["mode"], "diff")
            self.assertGreater(report["memory"]["deltaHeapMb"], 14.0)
            self.assertEqual(report["memory"]["topGrowingTypes"][0]["deltaBytes"], 15_000_000)
            self.assertAlmostEqual(report["counters"]["windParkPerfTimings"]["tick-total-ms"]["avg"], 3.0, places=2)
            self.assertAlmostEqual(report["counters"]["windParkPerfTimings"]["ui-refresh-main-ms"]["avg"], 4.2, places=2)
            self.assertEqual(report["counters"]["windParkPerfGauges"]["active-turbines"]["last"], 48.0)
            self.assertEqual(report["counters"]["windParkPerfGauges"]["open-console-windows"]["last"], 2.0)
            self.assertIn("In-App Counters (`WindPark-Perf`)", summary)
            self.assertIn("`tick-total-ms`", summary)

            # Verify triage signals & PII scrubbing
            joined_signals = " ".join(report["triageSignals"])
            self.assertIn("HIGH_ALLOC_SPIKE", joined_signals)
            self.assertIn("GC_PAUSE_SPIKE", joined_signals)
            self.assertIn("HEAP_GROWTH", joined_signals)
            self.assertNotIn("TestUser", summary)
            self.assertIn("%USERPROFILE%", summary)

    def test_compare_reports_computes_metric_and_method_deltas(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            before = {
                "meta": {"label": "before"},
                "counters": {
                    "cpuCores": {"avg": 0.50, "max": 1.00},
                    "allocRateMbPerSec": {"avg": 100.0, "max": 150.0},
                    "gcPauseMsPerSec": {"avg": 40.0, "max": 50.0},
                    "windParkPerfTimings": {
                        "tick-total-ms": {"avg": 4.0},
                        "ui-refresh-main-ms": {"avg": 6.0},
                    },
                },
                "trace": {
                    "uiManagedMsPerSec": 300.0,
                    "uiUnmanagedWpfMsPerSec": 10.0,
                    "bgManagedMsPerSec": 50.0,
                    "allWindParkInclusive": {
                        "WindPark.UI.MainWindow.DrawPlantDiagram()": 45.0,
                        "WindPark.Core.Step()": 20.0,
                    },
                },
                "stressReport": {"effectiveTicksPerSecond": 8.5, "uiFrameLatencyMs": {"p50": 15.0, "p95": 25.0}},
            }
            after = {
                "meta": {"label": "after"},
                "counters": {
                    "cpuCores": {"avg": 0.25, "max": 0.60},
                    "allocRateMbPerSec": {"avg": 40.0, "max": 60.0},
                    "gcPauseMsPerSec": {"avg": 15.0, "max": 20.0},
                    "windParkPerfTimings": {
                        "tick-total-ms": {"avg": 2.5},
                        "ui-refresh-main-ms": {"avg": 3.0},
                    },
                },
                "trace": {
                    "uiManagedMsPerSec": 150.0,
                    "uiUnmanagedWpfMsPerSec": 8.0,
                    "bgManagedMsPerSec": 45.0,
                    "allWindParkInclusive": {
                        "WindPark.UI.MainWindow.DrawPlantDiagram()": 18.0,
                        "WindPark.Core.Step()": 24.0,
                    },
                },
                "stressReport": {"effectiveTicksPerSecond": 9.0, "uiFrameLatencyMs": {"p50": 15.0, "p95": 16.5}},
            }
            b_path = root / "before.json"
            a_path = root / "after.json"
            out_md = root / "diff.md"
            b_path.write_text(json.dumps(before), encoding="utf-8")
            a_path.write_text(json.dumps(after), encoding="utf-8")

            rc = analyze_perf.main(["compare", "--before", str(b_path), "--after", str(a_path), "--out", str(out_md)])
            self.assertEqual(rc, 0)
            self.assertTrue(out_md.is_file())
            diff_json = json.loads(out_md.with_suffix(".json").read_text(encoding="utf-8"))
            self.assertEqual(diff_json["topImprovements"][0]["method"], "WindPark.UI.MainWindow.DrawPlantDiagram()")
            self.assertAlmostEqual(diff_json["topImprovements"][0]["deltaMsPerSec"], -27.0, places=1)
            self.assertEqual(diff_json["topRegressions"][0]["method"], "WindPark.Core.Step()")
            self.assertEqual(len(diff_json["windParkPerfDeltas"]), 2)
            self.assertEqual(diff_json["windParkPerfDeltas"][0]["metric"], "tick-total-ms")
            self.assertAlmostEqual(diff_json["windParkPerfDeltas"][0]["delta"], -1.5, places=2)
            self.assertIn("`WindPark-Perf` In-App Timing Deltas", out_md.read_text(encoding="utf-8"))

    def test_analyze_detects_phase_markers_clean_and_leaked_child_windows_and_slow_save(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cap_dir = Path(tmp)
            stress_dir = cap_dir / "stress-report"
            stress_dir.mkdir()
            stress_doc = {
                "mapId": "nebraska-great-plains",
                "stressProfile": "phased",
                "totalTicksProfiled": 120,
                "effectiveTicksPerSecond": 5.0,
                "maxTurbineCount": 48,
                "maxSensorCount": 2638,
                "maxControllerCount": 420,
                "allRingBuffersBounded": True,
                "watchedSensorCount": 2638,
                "userAlarmRuleCount": 72,
                "uiChurnActionsExecuted": 42,
                "serializationStressRuns": 3,
                "maxSerializationMs": 185.4,
                "finalOpenChildWindowCount": 1,
                "phaseMarkers": [
                    {
                        "phaseIndex": 1,
                        "phaseId": "P1_FLEET_FEATHER_POLICIES",
                        "phaseName": "Fleet Feathering",
                        "startTick": 2,
                        "elapsedSeconds": 0.4,
                        "detail": "48-unit wave",
                    }
                ],
                "uiFrameLatencyMs": {"p50": 15.0, "p95": 16.0, "p99": 18.0, "max": 20.0},
            }
            (stress_dir / "stress-ui-report.json").write_text(json.dumps(stress_doc), encoding="utf-8")

            # Clean heap (only MainWindow retained) -> PASS
            (cap_dir / "mem-before.gcdump.txt").write_text(
                "     20,000,000  GC Heap bytes\n"
                "        100,000  GC Heap objects\n\n"
                "   Object Bytes     Count  Type\n"
                "         10,000         1  WindPark.UI.MainWindow  [WindPark.UI.dll]\n",
                encoding="utf-8",
            )
            (cap_dir / "mem-after.gcdump.txt").write_text(
                "     21,000,000  GC Heap bytes\n"
                "        101,000  GC Heap objects\n\n"
                "   Object Bytes     Count  Type\n"
                "         10,000         1  WindPark.UI.MainWindow  [WindPark.UI.dll]\n",
                encoding="utf-8",
            )

            rc = analyze_perf.main([
                "analyze",
                "--dir", str(cap_dir),
                "--duration", "20",
                "--mode", "Stress",
                "--label", "bl141-clean-window-check",
            ])
            self.assertEqual(rc, 0)
            report = json.loads((cap_dir / "report.json").read_text(encoding="utf-8"))
            summary = (cap_dir / "summary.md").read_text(encoding="utf-8")
            self.assertEqual(report["stressReport"]["stressProfile"], "phased")
            self.assertEqual(len(report["stressReport"]["phaseMarkers"]), 1)
            self.assertEqual(report["memory"]["retainedChildWindows"], [])
            self.assertIn("PASS:", summary)
            self.assertIn("Stress-Test Phase Timeline", summary)
            self.assertIn("P1_FLEET_FEATHER_POLICIES", summary)
            joined = " ".join(report["triageSignals"])
            self.assertIn("SLOW_SAVE_SERIALIZATION", joined)
            self.assertIn("OPEN_CHILD_WINDOW_LEAK", joined)
            self.assertFalse(any(s.startswith("CHILD_WINDOW_LEAK:") for s in report["triageSignals"]))

            # Leaked TurbineDetailWindow in after heap -> FAIL + CHILD_WINDOW_LEAK
            (cap_dir / "mem-after.gcdump.txt").write_text(
                "     22,000,000  GC Heap bytes\n"
                "        102,000  GC Heap objects\n\n"
                "   Object Bytes     Count  Type\n"
                "         10,000         1  WindPark.UI.MainWindow  [WindPark.UI.dll]\n"
                "          8,192         2  WindPark.UI.TurbineDetailWindow  [WindPark.UI.dll]\n",
                encoding="utf-8",
            )
            rc2 = analyze_perf.main([
                "analyze",
                "--dir", str(cap_dir),
                "--duration", "20",
                "--mode", "Stress",
                "--label", "bl141-leak-check",
            ])
            self.assertEqual(rc2, 0)
            report2 = json.loads((cap_dir / "report.json").read_text(encoding="utf-8"))
            summary2 = (cap_dir / "summary.md").read_text(encoding="utf-8")
            self.assertEqual(len(report2["memory"]["retainedChildWindows"]), 1)
            self.assertEqual(report2["memory"]["retainedChildWindows"][0]["type"], "WindPark.UI.TurbineDetailWindow  [WindPark.UI.dll]")
            self.assertEqual(report2["memory"]["retainedChildWindows"][0]["deltaCount"], 2)
            self.assertIn("CHILD_WINDOW_LEAK:", " ".join(report2["triageSignals"]))
            self.assertIn("FAIL:", summary2)

    def test_analyze_ignores_idle_runfinalizers_leaf_but_counts_real_finalizer_frames(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cap_dir = Path(tmp)
            speedscope = {
                "shared": {
                    "frames": [
                        {"name": "System.Private.CoreLib!System.GC.RunFinalizers()"},
                        {"name": "System.Private.CoreLib!System.Runtime.CompilerServices.ConditionalWeakTable+Container.Finalize()"},
                        {"name": "CPU_TIME"},
                    ]
                },
                "profiles": [
                    {
                        "type": "evented",
                        "name": "Thread (999) (.NET Finalizer Thread)",
                        "events": [
                            # 900 ms idle parked at bare RunFinalizers() leaf -> must be ignored
                            {"type": "O", "at": 0.0, "frame": 0},
                            {"type": "O", "at": 0.0, "frame": 2},
                            {"type": "C", "at": 900.0, "frame": 2},
                            # 100 ms active finalizer underneath RunFinalizers() -> must be counted
                            {"type": "O", "at": 900.0, "frame": 1},
                            {"type": "O", "at": 900.0, "frame": 2},
                            {"type": "C", "at": 1000.0, "frame": 2},
                            {"type": "C", "at": 1000.0, "frame": 1},
                            {"type": "C", "at": 1000.0, "frame": 0},
                        ],
                    }
                ],
            }
            (cap_dir / "trace.speedscope.json").write_text(json.dumps(speedscope), encoding="utf-8")
            rc = analyze_perf.main([
                "analyze",
                "--dir", str(cap_dir),
                "--duration", "10",
                "--mode", "Stress",
                "--label", "finalizer-filter-test",
            ])
            self.assertEqual(rc, 0)
            report = json.loads((cap_dir / "report.json").read_text(encoding="utf-8"))
            self.assertAlmostEqual(report["trace"]["finalizerThreadMsPerSec"], 10.0, places=2)

    def test_intermittent_child_console_counters_use_active_avg_in_analyze_and_compare(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            before_dir = root / "before"
            after_dir = root / "after"
            before_dir.mkdir()
            after_dir.mkdir()

            # Before: 2 active seconds (~5.0 ms) + 4 closed seconds (0.0 ms) -> avg=1.667, activeAvg=5.0
            before_counters = {
                "Events": [
                    {"provider": "WindPark-Perf", "name": "ui-refresh-turbine-detail-ms (ms)", "value": v}
                    for v in [0.0, 0.0, 4.0, 6.0, 0.0, 0.0]
                ] + [
                    {"provider": "WindPark-Perf", "name": "ui-refresh-mimic-ms (ms)", "value": v}
                    for v in [0.0, 1.0, 0.0, 0.0, 0.0, 0.0]
                ]
            }
            # After: 4 active seconds (~5.0 ms) + 2 closed seconds (0.0 ms) -> avg=3.333 (+100% false alarm!), activeAvg=5.0 (0%)
            after_counters = {
                "Events": [
                    {"provider": "WindPark-Perf", "name": "ui-refresh-turbine-detail-ms (ms)", "value": v}
                    for v in [5.0, 5.0, 0.0, 5.0, 5.0, 0.0]
                ] + [
                    {"provider": "WindPark-Perf", "name": "ui-refresh-mimic-ms (ms)", "value": v}
                    for v in [1.0, 0.0, 1.0, 0.0, 1.0, 0.0]
                ]
            }
            (before_dir / "counters.json").write_text(json.dumps(before_counters), encoding="utf-8")
            (after_dir / "counters.json").write_text(json.dumps(after_counters), encoding="utf-8")

            self.assertEqual(analyze_perf.main(["analyze", "--dir", str(before_dir), "--duration", "6", "--label", "b"]), 0)
            self.assertEqual(analyze_perf.main(["analyze", "--dir", str(after_dir), "--duration", "6", "--label", "a"]), 0)

            b_rep = json.loads((before_dir / "report.json").read_text(encoding="utf-8"))
            a_rep = json.loads((after_dir / "report.json").read_text(encoding="utf-8"))

            self.assertEqual(b_rep["counters"]["windParkPerfTimings"]["ui-refresh-turbine-detail-ms"]["activeSamples"], 2)
            self.assertAlmostEqual(b_rep["counters"]["windParkPerfTimings"]["ui-refresh-turbine-detail-ms"]["activeAvg"], 5.0, places=3)
            self.assertEqual(a_rep["counters"]["windParkPerfTimings"]["ui-refresh-turbine-detail-ms"]["activeSamples"], 4)
            self.assertAlmostEqual(a_rep["counters"]["windParkPerfTimings"]["ui-refresh-turbine-detail-ms"]["activeAvg"], 5.0, places=3)

            out_md = root / "diff.md"
            self.assertEqual(
                analyze_perf.main([
                    "compare",
                    "--before", str(before_dir / "report.json"),
                    "--after", str(after_dir / "report.json"),
                    "--out", str(out_md),
                ]),
                0,
            )
            diff = json.loads(out_md.with_suffix(".json").read_text(encoding="utf-8"))
            by_metric = {d["metric"]: d for d in diff["windParkPerfDeltas"]}
            td = by_metric["ui-refresh-turbine-detail-ms (active)"]
            self.assertAlmostEqual(td["delta"], 0.0, places=3)
            self.assertEqual(td["beforeActiveSamples"], 2)
            self.assertEqual(td["afterActiveSamples"], 4)
            mm = by_metric["ui-refresh-mimic-ms (active)"]
            self.assertAlmostEqual(mm["delta"], 0.0, places=3)
            self.assertIn("ui-refresh-turbine-detail-ms (active)", out_md.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
