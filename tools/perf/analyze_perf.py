#!/usr/bin/env python3
"""
WindPark Performance Trace, Runtime Counter & Managed Heap Analyzer.

Zero-dependency Python 3 parser and diff engine for captures produced by
tools/Profile-WindPark.ps1 (dotnet-trace Speedscope JSON, dotnet-counters JSON,
dotnet-gcdump plain-text reports, and StressTestProfiler JSON).

Produces compact, PII-sanitized, agent-readable summary.md and machine-readable
report.json artifacts under gitignored dist/perf-reports/.
"""

from __future__ import annotations

import argparse
import glob
import json
import math
import os
import re
import socket
import sys
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

WAIT_FRAME_MARKERS = (
    "GetMessage",
    "WaitForSignal",
    "WaitOneNoCheck",
    "LowLevelLifoSemaphore",
    "WaitMultiple",
    "Sleep",
    "TimerThread",
    "GateThread",
    "MsgWaitForMultipleObjects",
)

WPF_FRAME_MARKERS = (
    "PresentationCore",
    "PresentationFramework",
    "WindowsBase",
    "wpfgfx",
    "MilCore",
    "DirectWrite",
    "UIAutomation",
    "System.Windows",
)

DOTNET_FRAME_MARKERS = (
    "System.Private",
    "System.",
    "Microsoft.",
    "coreclr",
    "clrjit",
)

USER_PATH_RE = re.compile(r"[A-Za-z]:\\Users\\[^\\/\s\"']+", re.IGNORECASE)
UNIX_USER_PATH_RE = re.compile(r"/(?:home|Users)/[^/\s\"']+")
CHAOS_INTERNAL_RE = re.compile(r"\b(?:chaosInternal\w*|trueRootCause|pacingBudget|causalGraphId)\b", re.IGNORECASE)
COUNTER_UNIT_SUFFIX_RE = re.compile(r"\s*\([^)]*\)\s*$")
GCDUMP_ROW_RE = re.compile(r"^\s*([\d,]+)\s+([\d,]+)\s+(.+?)\s*$")
GCDUMP_TOTAL_BYTES_RE = re.compile(r"^\s*([\d,]+)\s+GC Heap bytes\s*$", re.IGNORECASE)
GCDUMP_TOTAL_OBJECTS_RE = re.compile(r"^\s*([\d,]+)\s+GC Heap objects\s*$", re.IGNORECASE)

WINDPARK_TIMING_COUNTERS = (
    "tick-total-ms",
    "engine-weather-ms",
    "engine-chaos-ms",
    "engine-turbine-ms",
    "engine-work-ms",
    "engine-plant-ms",
    "snapshot-project-ms",
    "sensor-builder-ms",
    "timer-main-diagram-ms",
    "timer-mimic-anim-ms",
    "timer-audio-cadence-ms",
    "ui-render-frame-ms",
    "ui-dispatcher-lag-ms",
    "ui-refresh-main-ms",
    "ui-refresh-mimic-ms",
    "ui-refresh-turbine-detail-ms",
    "ui-refresh-sensor-detail-ms",
    "ui-refresh-other-consoles-ms",
)

WINDPARK_GAUGE_COUNTERS = (
    "sim-speed-multiplier",
    "sim-paused",
    "sim-tick",
    "active-turbines",
    "active-sensors",
    "active-controllers",
    "active-alarms",
    "open-work-orders",
    "open-console-windows",
    "historian-samples",
    "oplog-entries",
)

WINDPARK_TIMING_SET = set(WINDPARK_TIMING_COUNTERS)
WINDPARK_GAUGE_SET = set(WINDPARK_GAUGE_COUNTERS)
WINDPARK_INTERMITTENT_TIMING_SET = frozenset({
    "ui-refresh-mimic-ms",
    "ui-refresh-turbine-detail-ms",
    "ui-refresh-sensor-detail-ms",
    "ui-refresh-other-consoles-ms",
})


def sanitize_text(value: str) -> str:
    """Scrub local Windows/Unix user paths and local hostnames from output text."""
    if not value:
        return value
    cleaned = USER_PATH_RE.sub("%USERPROFILE%", value)
    cleaned = UNIX_USER_PATH_RE.sub("$HOME", cleaned)
    cleaned = CHAOS_INTERNAL_RE.sub("[REDACTED]", cleaned)
    user_profile = os.environ.get("USERPROFILE")
    if user_profile:
        cleaned = cleaned.replace(user_profile, "%USERPROFILE%")
        cleaned = cleaned.replace(user_profile.replace("\\", "/"), "%USERPROFILE%")
    username = os.environ.get("USERNAME") or os.environ.get("USER")
    if username and len(username) >= 3:
        cleaned = re.sub(
            rf"(?<=[\\/:]){re.escape(username)}(?=[\\/\s\"']|$)",
            "<USER>",
            cleaned,
            flags=re.IGNORECASE,
        )
    try:
        hostname = socket.gethostname()
        if hostname and len(hostname) >= 3:
            cleaned = re.sub(re.escape(hostname), "<HOST>", cleaned, flags=re.IGNORECASE)
    except OSError:
        pass
    return cleaned


def _get_ci(mapping: dict[str, Any], *keys: str, default: Any = None) -> Any:
    for key in keys:
        if key in mapping and mapping[key] is not None:
            return mapping[key]
    return default


def _percentile(values: list[float], pct: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    idx = (len(ordered) - 1) * (pct / 100.0)
    lo = int(math.floor(idx))
    hi = int(math.ceil(idx))
    if lo == hi:
        return ordered[lo]
    frac = idx - lo
    return ordered[lo] + (ordered[hi] - ordered[lo]) * frac


def _classify_frame(name: str) -> str:
    if "WindPark" in name:
        return "WindPark"
    if any(marker in name for marker in WPF_FRAME_MARKERS):
        return "WPF/Render"
    if any(marker in name for marker in DOTNET_FRAME_MARKERS):
        return ".NET/Runtime"
    return "Other/Native"


def _is_wait_stack(frame_names: list[str]) -> bool:
    for fn in frame_names:
        for marker in WAIT_FRAME_MARKERS:
            if marker in fn:
                return True
    return False


def _short_method(name: str) -> str:
    cleaned = sanitize_text(name)
    if "!" in cleaned:
        _, rest = cleaned.split("!", 1)
    else:
        rest = cleaned
    return rest


def _normalize_windpark_counter_key(raw_name: str) -> str:
    cleaned = sanitize_text(raw_name).strip()
    cleaned = COUNTER_UNIT_SUFFIX_RE.sub("", cleaned).strip()
    return cleaned


def parse_counters_json(path: Path) -> dict[str, Any]:
    if not path.is_file():
        return {}
    with path.open("r", encoding="utf-8-sig") as f:
        data = json.load(f)

    by_name: dict[str, list[float]] = defaultdict(list)
    wp_by_name: dict[str, list[float]] = defaultdict(list)
    for ev in data.get("Events", []):
        provider = str(ev.get("provider") or "")
        name = ev.get("name")
        val = ev.get("value")
        if not isinstance(name, str) or not isinstance(val, (int, float)):
            continue
        fval = float(val)
        if math.isnan(fval) or math.isinf(fval):
            continue
        by_name[name].append(fval)

        norm_key = _normalize_windpark_counter_key(name)
        is_wp_provider = provider.strip().lower() == "windpark-perf"
        if is_wp_provider or norm_key in WINDPARK_TIMING_SET or norm_key in WINDPARK_GAUGE_SET:
            wp_by_name[norm_key].append(fval)

    def summarize(raw_key: str, scale: float = 1.0) -> dict[str, float] | None:
        vals = by_name.get(raw_key)
        if not vals:
            return None
        scaled = [v * scale for v in vals]
        return {
            "avg": round(sum(scaled) / len(scaled), 3),
            "p95": round(_percentile(scaled, 95.0), 3),
            "max": round(max(scaled), 3),
            "min": round(min(scaled), 3),
            "samples": len(scaled),
        }

    metrics: dict[str, Any] = {}
    key_map = [
        ("cpuCores", "dotnet.process.cpu.time (s / 1 sec)", 1.0),
        ("allocRateMbPerSec", "dotnet.gc.heap.total_allocated (By / 1 sec)", 1.0 / (1024.0 * 1024.0)),
        ("gcCollectionsPerSec", "dotnet.gc.collections ({collection} / 1 sec)", 1.0),
        ("gcPauseMsPerSec", "dotnet.gc.pause.time (s / 1 sec)", 1000.0),
        ("workingSetMb", "dotnet.process.memory.working_set (By)", 1.0 / (1024.0 * 1024.0)),
        ("gcHeapMb", "dotnet.gc.last_collection.heap.size (By)", 1.0 / (1024.0 * 1024.0)),
        ("gcCommittedMb", "dotnet.gc.last_collection.memory.committed_size (By)", 1.0 / (1024.0 * 1024.0)),
        ("lockContentionsPerSec", "dotnet.monitor.lock_contentions ({contention} / 1 sec)", 1.0),
        ("threadPoolQueueLength", "dotnet.threadpool.queue.length ({work_item})", 1.0),
        ("exceptionsPerSec", "dotnet.exceptions ({exception} / 1 sec)", 1.0),
    ]
    for out_key, raw_key, scale in key_map:
        summary = summarize(raw_key, scale)
        if summary is not None:
            metrics[out_key] = summary

    # Parse structured WindPark-Perf EventSource timings and session gauges.
    wp_timings: dict[str, Any] = {}
    wp_gauges: dict[str, Any] = {}
    ordered_timing_keys = [k for k in WINDPARK_TIMING_COUNTERS if k in wp_by_name] + sorted(
        k for k in wp_by_name if k not in WINDPARK_TIMING_SET and k not in WINDPARK_GAUGE_SET and k.endswith("-ms")
    )
    for key in ordered_timing_keys:
        vals = wp_by_name[key]
        active_vals = [v for v in vals if v > 0.0]
        wp_timings[key] = {
            "avg": round(sum(vals) / len(vals), 3),
            "activeAvg": round(sum(active_vals) / len(active_vals), 3) if active_vals else 0.0,
            "activeSamples": len(active_vals),
            "p95": round(_percentile(vals, 95.0), 3),
            "max": round(max(vals), 3),
            "min": round(min(vals), 3),
            "samples": len(vals),
        }

    ordered_gauge_keys = [k for k in WINDPARK_GAUGE_COUNTERS if k in wp_by_name] + sorted(
        k for k in wp_by_name if k not in WINDPARK_TIMING_SET and k not in WINDPARK_GAUGE_SET and not k.endswith("-ms")
    )
    for key in ordered_gauge_keys:
        vals = wp_by_name[key]
        wp_gauges[key] = {
            "avg": round(sum(vals) / len(vals), 2),
            "min": round(min(vals), 2),
            "max": round(max(vals), 2),
            "last": round(vals[-1], 2),
            "samples": len(vals),
        }

    if wp_timings:
        metrics["windParkPerfTimings"] = wp_timings
    if wp_gauges:
        metrics["windParkPerfGauges"] = wp_gauges

    return metrics


def parse_speedscope_json(path: Path, duration_seconds: float) -> dict[str, Any]:
    if not path.is_file():
        return {}
    with path.open("r", encoding="utf-8-sig") as f:
        data = json.load(f)

    frames = [fr.get("name", "<unknown>") for fr in data.get("shared", {}).get("frames", [])]
    profiles = data.get("profiles", [])
    dur = max(0.1, float(duration_seconds))

    # Auto-detect the WPF UI thread.
    ui_thread_name: str | None = None
    for p in profiles:
        ptype = p.get("type")
        if ptype == "evented":
            for ev in p.get("events", [])[:400]:
                if ev.get("type") == "O":
                    idx = ev.get("frame", -1)
                    if 0 <= idx < len(frames):
                        fn = frames[idx]
                        if "WindPark.App.App.Main" in fn or "Dispatcher.PushFrameImpl" in fn:
                            ui_thread_name = p.get("name")
                            break
        elif ptype == "sampled":
            for stack in p.get("samples", [])[:200]:
                for idx in stack:
                    if 0 <= idx < len(frames):
                        fn = frames[idx]
                        if "WindPark.App.App.Main" in fn or "Dispatcher.PushFrameImpl" in fn:
                            ui_thread_name = p.get("name")
                            break
                if ui_thread_name:
                    break
        if ui_thread_name:
            break

    ui_managed_ms = 0.0
    ui_unmanaged_wpf_ms = 0.0
    bg_managed_ms = 0.0
    bg_finalizer_ms = 0.0
    category_ms: dict[str, float] = defaultdict(float)
    ui_wp_inc: dict[str, float] = defaultdict(float)
    bg_wp_inc: dict[str, float] = defaultdict(float)
    wp_deep: dict[str, float] = defaultdict(float)
    ui_leaf: dict[str, float] = defaultdict(float)
    all_wp_inc: dict[str, float] = defaultdict(float)

    def record_sample(is_ui: bool, stack_indices: list[int], dt_ms: float) -> None:
        nonlocal ui_managed_ms, ui_unmanaged_wpf_ms, bg_managed_ms, bg_finalizer_ms
        if not stack_indices or dt_ms <= 0.0:
            return
        names = [frames[i] for i in stack_indices if 0 <= i < len(frames)]
        if not names:
            return
        leaf = names[-1]
        is_wait = _is_wait_stack(names)

        # Support both dotnet-trace synthetic leaf frames (CPU_TIME / UNMANAGED_CODE_TIME)
        # and generic Speedscope sampled stacks without synthetic leaves.
        if leaf == "UNMANAGED_CODE_TIME":
            if not is_wait and is_ui and any(
                "WindPark" in fn or any(m in fn for m in WPF_FRAME_MARKERS) for fn in names[:-1]
            ):
                ui_unmanaged_wpf_ms += dt_ms
            return

        if is_wait:
            return

        effective_stack = names[:-1] if leaf == "CPU_TIME" else names
        if not effective_stack:
            return

        # Skip parked CLR finalizer-thread wait samples where RunFinalizers is the leaf frame.
        if not is_ui and "System.GC.RunFinalizers" in effective_stack[-1]:
            return

        if is_ui:
            ui_managed_ms += dt_ms
            ui_leaf[effective_stack[-1]] += dt_ms
        else:
            if any("RunFinalizers" in fn for fn in effective_stack):
                bg_finalizer_ms += dt_ms
            else:
                bg_managed_ms += dt_ms

        category_ms[_classify_frame(effective_stack[-1])] += dt_ms

        wp_frames = [
            fn for fn in effective_stack
            if "WindPark" in fn and not fn.startswith("Process64") and not fn.startswith("Process32")
        ]
        if wp_frames:
            wp_deep[wp_frames[-1]] += dt_ms
            for wf in set(wp_frames):
                all_wp_inc[wf] += dt_ms
                if is_ui:
                    ui_wp_inc[wf] += dt_ms
                else:
                    bg_wp_inc[wf] += dt_ms

    detected_max_t = 0.0
    for p in profiles:
        pname = p.get("name", "thread")
        is_ui = pname == ui_thread_name
        ptype = p.get("type")
        if ptype == "evented":
            stack: list[int] = []
            last_t: float | None = None
            for ev in p.get("events", []):
                t = float(ev.get("at", 0.0))
                if t > detected_max_t:
                    detected_max_t = t
                if last_t is not None and stack and t > last_t:
                    record_sample(is_ui, stack, t - last_t)
                etype = ev.get("type")
                if etype == "O":
                    stack.append(int(ev["frame"]))
                elif etype == "C" and stack:
                    stack.pop()
                last_t = t
        elif ptype == "sampled":
            samples = p.get("samples", [])
            weights = p.get("weights", [])
            for stack, weight in zip(samples, weights):
                record_sample(is_ui, stack, float(weight))

    # If duration wasn't explicitly supplied, infer from event timestamps (Speedscope unit is usually ms).
    if duration_seconds <= 0.0 and detected_max_t > 100.0:
        dur = detected_max_t / 1000.0

    def top_list(mapping: dict[str, float], limit: int) -> list[dict[str, Any]]:
        rows = sorted(mapping.items(), key=lambda kv: -kv[1])[:limit]
        return [
            {
                "method": _short_method(name),
                "msPerSec": round(ms / dur, 2),
                "totalMs": round(ms, 1),
                "pctOfOneCore": round((ms / (dur * 1000.0)) * 100.0, 2),
            }
            for name, ms in rows
        ]

    total_active = sum(category_ms.values())
    cat_summary = {
        cat: {
            "msPerSec": round(ms / dur, 2),
            "pctOfActive": round((ms / total_active) * 100.0, 1) if total_active > 0 else 0.0,
        }
        for cat, ms in sorted(category_ms.items(), key=lambda kv: -kv[1])
    }

    return {
        "durationSeconds": round(dur, 2),
        "threadCount": len(profiles),
        "uiThreadName": sanitize_text(ui_thread_name or "unknown"),
        "uiManagedMsPerSec": round(ui_managed_ms / dur, 2),
        "uiUnmanagedWpfMsPerSec": round(ui_unmanaged_wpf_ms / dur, 2),
        "bgManagedMsPerSec": round(bg_managed_ms / dur, 2),
        "finalizerThreadMsPerSec": round(bg_finalizer_ms / dur, 2),
        "categoryBreakdown": cat_summary,
        "topUiWindParkInclusive": top_list(ui_wp_inc, 20),
        "topBgWindParkInclusive": top_list(bg_wp_inc, 15),
        "topDeepestWindPark": top_list(wp_deep, 20),
        "topUiExclusiveLeaves": top_list(ui_leaf, 15),
        "allWindParkInclusive": {
            _short_method(k): round(v / dur, 2) for k, v in sorted(all_wp_inc.items(), key=lambda kv: -kv[1])[:60]
        },
    }


def parse_stress_report(capture_dir: Path) -> dict[str, Any]:
    candidates = sorted(glob.glob(str(capture_dir / "stress-report" / "*.json")))
    if not candidates:
        candidates = sorted(glob.glob(str(capture_dir / "stress-ui-*.json")))
    if not candidates:
        return {}
    path = Path(candidates[-1])
    with path.open("r", encoding="utf-8-sig") as f:
        s = json.load(f)
    ui = _get_ci(s, "uiFrameLatencyMs", "UiFrameLatencyMs", default={}) or {}
    hw = _get_ci(s, "hostHardware", "HostHardware", default={}) or {}
    raw_markers = _get_ci(s, "phaseMarkers", "PhaseMarkers", default=[]) or []
    markers = []
    for m in raw_markers:
        if not isinstance(m, dict):
            continue
        markers.append({
            "phaseIndex": int(_get_ci(m, "phaseIndex", "PhaseIndex", default=0)),
            "phaseId": sanitize_text(str(_get_ci(m, "phaseId", "PhaseId", default=""))),
            "phaseName": sanitize_text(str(_get_ci(m, "phaseName", "PhaseName", default=""))),
            "startTick": int(_get_ci(m, "startTick", "StartTick", default=0)),
            "elapsedSeconds": round(float(_get_ci(m, "elapsedSeconds", "ElapsedSeconds", default=0.0)), 3),
            "detail": sanitize_text(str(_get_ci(m, "detail", "Detail", default=""))),
        })

    return {
        "mapId": sanitize_text(str(_get_ci(s, "mapId", "MapId", default="unknown"))),
        "stressProfile": sanitize_text(str(_get_ci(s, "stressProfile", "StressProfile", default="steady"))),
        "totalTicksProfiled": int(_get_ci(s, "totalTicksProfiled", "TotalTicksProfiled", default=0)),
        "effectiveTicksPerSecond": round(float(_get_ci(s, "effectiveTicksPerSecond", "EffectiveTicksPerSecond", default=0.0)), 2),
        "maxTurbineCount": int(_get_ci(s, "maxTurbineCount", "MaxTurbineCount", default=0)),
        "maxSensorCount": int(_get_ci(s, "maxSensorCount", "MaxSensorCount", default=0)),
        "maxControllerCount": int(_get_ci(s, "maxControllerCount", "MaxControllerCount", default=0)),
        "allRingBuffersBounded": bool(_get_ci(s, "allRingBuffersBounded", "AllRingBuffersBounded", default=True)),
        "watchedSensorCount": int(_get_ci(s, "watchedSensorCount", "WatchedSensorCount", default=0)),
        "userAlarmRuleCount": int(_get_ci(s, "userAlarmRuleCount", "UserAlarmRuleCount", default=0)),
        "uiChurnActionsExecuted": int(_get_ci(s, "uiChurnActionsExecuted", "UiChurnActionsExecuted", default=0)),
        "serializationStressRuns": int(_get_ci(s, "serializationStressRuns", "SerializationStressRuns", default=0)),
        "maxSerializationMs": round(float(_get_ci(s, "maxSerializationMs", "MaxSerializationMs", default=0.0)), 2),
        "finalOpenChildWindowCount": int(_get_ci(s, "finalOpenChildWindowCount", "FinalOpenChildWindowCount", default=0)),
        "phaseMarkers": markers,
        "uiFrameLatencyMs": {
            "p50": round(float(_get_ci(ui, "p50", "P50", default=0.0)), 2),
            "p95": round(float(_get_ci(ui, "p95", "P95", default=0.0)), 2),
            "p99": round(float(_get_ci(ui, "p99", "P99", default=0.0)), 2),
            "max": round(float(_get_ci(ui, "max", "Max", default=0.0)), 2),
        },
        "hostHardware": {
            "os": sanitize_text(str(_get_ci(hw, "osDescription", "OsDescription", default=""))),
            "dotnet": sanitize_text(str(_get_ci(hw, "dotNetRuntime", "DotNetRuntime", default=""))),
            "logicalProcessors": int(_get_ci(hw, "logicalProcessorCount", "LogicalProcessorCount", default=0)),
        },
    }


def parse_gcdump_report_text(path: Path) -> dict[str, Any]:
    if not path.is_file():
        return {}
    total_bytes = 0
    total_objects = 0
    types: dict[str, dict[str, int]] = {}
    with path.open("r", encoding="utf-8-sig", errors="replace") as f:
        for line in f:
            mb = GCDUMP_TOTAL_BYTES_RE.match(line)
            if mb:
                total_bytes = int(mb.group(1).replace(",", ""))
                continue
            mo = GCDUMP_TOTAL_OBJECTS_RE.match(line)
            if mo:
                total_objects = int(mo.group(1).replace(",", ""))
                continue
            mr = GCDUMP_ROW_RE.match(line)
            if mr:
                obj_bytes = int(mr.group(1).replace(",", ""))
                count = int(mr.group(2).replace(",", ""))
                type_name = sanitize_text(mr.group(3).strip())
                if type_name.lower() == "type":
                    continue
                prev = types.get(type_name)
                if prev:
                    prev["bytes"] += obj_bytes
                    prev["count"] += count
                else:
                    types[type_name] = {"bytes": obj_bytes, "count": count}

    top_types = [
        {"type": t, "bytes": info["bytes"], "count": info["count"]}
        for t, info in sorted(types.items(), key=lambda kv: -kv[1]["bytes"])[:25]
    ]
    return {
        "totalHeapBytes": total_bytes,
        "totalHeapMb": round(total_bytes / (1024.0 * 1024.0), 2),
        "totalObjects": total_objects,
        "topTypes": top_types,
        "_allTypes": types,
    }


def _find_retained_child_windows(
    after_types: dict[str, dict[str, int]],
    before_types: dict[str, dict[str, int]] | None = None,
) -> list[dict[str, Any]]:
    leaked: list[dict[str, Any]] = []
    for type_name, info in after_types.items():
        if info["count"] <= 0:
            continue
        base_type = re.sub(r"(?:\s+\(Bytes > [^)]+\))?\s+\[[^\[\]]+\.dll\]\s*$", "", type_name).strip()
        if not base_type.startswith("WindPark.UI.") or not base_type.endswith("Window"):
            continue
        if base_type == "WindPark.UI.MainWindow" or base_type.endswith(".MainWindow"):
            continue
        before_count = (before_types or {}).get(type_name, {"count": 0})["count"]
        leaked.append({
            "type": type_name,
            "count": info["count"],
            "bytes": info["bytes"],
            "deltaCount": info["count"] - before_count,
        })
    leaked.sort(key=lambda r: (-r["count"], -r["bytes"]))
    return leaked


def build_memory_section(capture_dir: Path) -> dict[str, Any]:
    before_txt = capture_dir / "mem-before.gcdump.txt"
    after_txt = capture_dir / "mem-after.gcdump.txt"
    single_txt = capture_dir / "mem.gcdump.txt"

    if before_txt.is_file() and after_txt.is_file():
        b = parse_gcdump_report_text(before_txt)
        a = parse_gcdump_report_text(after_txt)
        b_map = b.pop("_allTypes", {})
        a_map = a.pop("_allTypes", {})
        deltas = []
        for t in set(b_map.keys()) | set(a_map.keys()):
            bb = b_map.get(t, {"bytes": 0, "count": 0})
            aa = a_map.get(t, {"bytes": 0, "count": 0})
            d_bytes = aa["bytes"] - bb["bytes"]
            d_count = aa["count"] - bb["count"]
            if d_bytes > 0 or d_count > 0:
                deltas.append({
                    "type": t,
                    "deltaBytes": d_bytes,
                    "deltaCount": d_count,
                    "afterBytes": aa["bytes"],
                    "afterCount": aa["count"],
                })
        deltas.sort(key=lambda r: -r["deltaBytes"])
        return {
            "mode": "diff",
            "before": b,
            "after": a,
            "deltaHeapBytes": a["totalHeapBytes"] - b["totalHeapBytes"],
            "deltaHeapMb": round((a["totalHeapBytes"] - b["totalHeapBytes"]) / (1024.0 * 1024.0), 2),
            "deltaObjects": a["totalObjects"] - b["totalObjects"],
            "topGrowingTypes": deltas[:20],
            "retainedChildWindows": _find_retained_child_windows(a_map, b_map),
        }

    if single_txt.is_file():
        s = parse_gcdump_report_text(single_txt)
        s_map = s.pop("_allTypes", {})
        return {
            "mode": "snapshot",
            "snapshot": s,
            "retainedChildWindows": _find_retained_child_windows(s_map),
        }

    return {}


def build_triage_signals(report: dict[str, Any]) -> list[str]:
    signals: list[str] = []
    counters = report.get("counters", {})
    trace = report.get("trace", {})
    stress = report.get("stressReport", {})
    memory = report.get("memory", {})

    alloc = counters.get("allocRateMbPerSec")
    if alloc and alloc["max"] >= 50.0:
        signals.append(f"HIGH_ALLOC_SPIKE: Allocation rate peaked at {alloc['max']:.1f} MB/s (avg {alloc['avg']:.1f} MB/s).")
    elif alloc and alloc["avg"] >= 20.0:
        signals.append(f"ELEVATED_ALLOC_RATE: Sustained allocation rate avg {alloc['avg']:.1f} MB/s.")

    gc_pause = counters.get("gcPauseMsPerSec")
    if gc_pause and gc_pause["max"] >= 25.0:
        signals.append(f"GC_PAUSE_SPIKE: GC pause reached {gc_pause['max']:.1f} ms/s (avg {gc_pause['avg']:.1f} ms/s).")

    cpu = counters.get("cpuCores")
    if cpu and cpu["avg"] >= 0.50:
        signals.append(f"HIGH_CPU_USAGE: Process CPU averaged {cpu['avg']:.2f} cores (max {cpu['max']:.2f}).")

    if trace and trace.get("uiManagedMsPerSec", 0.0) >= 150.0:
        signals.append(f"HEAVY_UI_THREAD: UI thread active managed CPU is {trace['uiManagedMsPerSec']:.1f} ms/s.")

    ui_frame = stress.get("uiFrameLatencyMs")
    if ui_frame and ui_frame.get("p95", 0.0) > 22.0:
        signals.append(f"UI_FRAME_JITTER: UI frame latency p95={ui_frame['p95']:.1f} ms (max {ui_frame['max']:.1f} ms).")

    if memory.get("mode") == "diff" and memory.get("deltaHeapMb", 0.0) >= 10.0:
        signals.append(f"HEAP_GROWTH: Managed GC heap grew by +{memory['deltaHeapMb']:.2f} MB (+{memory['deltaObjects']:,} objects).")

    retained_windows = memory.get("retainedChildWindows") or []
    if retained_windows:
        names = ", ".join(f"{w['type']} ({w['count']})" for w in retained_windows[:5])
        signals.append(f"CHILD_WINDOW_LEAK: {len(retained_windows)} retained child window type(s) found in heap dump: {names}.")

    open_child_count = int(stress.get("finalOpenChildWindowCount", 0) or 0)
    wp_gauges = counters.get("windParkPerfGauges") or {}
    last_open_gauge = float((wp_gauges.get("open-console-windows") or {}).get("last", 0.0))
    if open_child_count > 0 or (str(report.get("meta", {}).get("mode", "")).lower() == "stress" and last_open_gauge > 0.0):
        signals.append(
            f"OPEN_CHILD_WINDOW_LEAK: Stress run ended with open child windows (stressReport={open_child_count}, counter={last_open_gauge:.0f})."
        )

    max_ser_ms = float(stress.get("maxSerializationMs", 0.0) or 0.0)
    if max_ser_ms >= 150.0:
        signals.append(f"SLOW_SAVE_SERIALIZATION: In-memory save serialization peaked at {max_ser_ms:.1f} ms.")

    if not signals:
        signals.append("HEALTHY: No major CPU, GC pause, frame latency, or managed heap leak flags triggered.")
    return signals


def render_summary_markdown(report: dict[str, Any]) -> str:
    meta = report["meta"]
    counters = report.get("counters", {})
    trace = report.get("trace", {})
    stress = report.get("stressReport", {})
    memory = report.get("memory", {})
    signals = report.get("triageSignals", [])

    lines: list[str] = [
        f"# WindPark Performance Report - {meta['label']}",
        "",
        f"- **Generated (UTC):** `{meta['generatedAtUtc']}`",
        f"- **Mode:** `{meta['mode']}` | **Duration:** `{meta['durationSeconds']}s` | **Git Commit:** `{meta['gitCommit']}`",
    ]
    if meta.get("note"):
        lines.append(f"- **Developer Note:** {meta['note']}")
    if stress:
        ui = stress["uiFrameLatencyMs"]
        lines.append(
            f"- **Stress Scenario:** `{stress['mapId']}` (`{stress.get('stressProfile', 'steady')}`) | `{stress['maxTurbineCount']}` turbines | "
            f"`{stress['maxSensorCount']}` sensors | `{stress['maxControllerCount']}` controllers | "
            f"`{stress['totalTicksProfiled']}` ticks (`{stress['effectiveTicksPerSecond']:.2f} ticks/s`) | "
            f"UI Frame `p50={ui['p50']:.1f}ms / p95={ui['p95']:.1f}ms / max={ui['max']:.1f}ms` | "
            f"RingBuffersBounded=`{stress['allRingBuffersBounded']}`"
        )
        if stress.get("watchedSensorCount") or stress.get("userAlarmRuleCount") or stress.get("uiChurnActionsExecuted"):
            lines.append(
                f"- **Stress Load Details:** Watched Sensors=`{stress.get('watchedSensorCount', 0)}` | "
                f"`USR-*` Rules=`{stress.get('userAlarmRuleCount', 0)}` | "
                f"UI Churn Actions=`{stress.get('uiChurnActionsExecuted', 0)}` | "
                f"Save Ser Runs=`{stress.get('serializationStressRuns', 0)}` (max `{stress.get('maxSerializationMs', 0.0):.1f}ms`) | "
                f"Final Open Child Windows=`{stress.get('finalOpenChildWindowCount', 0)}`"
            )

    lines.extend(["", "## Automated Triage Signals", ""])
    for sig in signals:
        lines.append(f"- {sig}")

    phase_markers = stress.get("phaseMarkers") or []
    if phase_markers:
        lines.extend([
            "",
            "## Stress-Test Phase Timeline",
            "",
            "| # | Phase | Elapsed (s) | Start Tick | Detail |",
            "| ---: | :--- | ---: | ---: | :--- |",
        ])
        for pm in phase_markers:
            lines.append(f"| {pm['phaseIndex']} | `{pm['phaseId']}` | {pm['elapsedSeconds']:.2f} | {pm['startTick']} | {pm['detail']} |")

    if counters:
        lines.extend([
            "",
            "## Runtime Counters (`dotnet-counters`)",
            "",
            "| Metric | Avg | P95 | Max |",
            "| :--- | ---: | ---: | ---: |",
        ])
        for key, label in [
            ("cpuCores", "Process CPU (cores)"),
            ("allocRateMbPerSec", "Allocation Rate (MB/s)"),
            ("gcCollectionsPerSec", "GC Collections / sec"),
            ("gcPauseMsPerSec", "GC Pause (ms/s)"),
            ("workingSetMb", "Working Set (MB)"),
            ("gcHeapMb", "GC Heap Size (MB)"),
            ("lockContentionsPerSec", "Monitor Lock Contentions / sec"),
            ("threadPoolQueueLength", "ThreadPool Queue Length"),
        ]:
            m = counters.get(key)
            if m:
                lines.append(f"| {label} | {m['avg']:.2f} | {m['p95']:.2f} | {m['max']:.2f} |")

        wp_timings = counters.get("windParkPerfTimings") or {}
        wp_gauges = counters.get("windParkPerfGauges") or {}
        if wp_timings or wp_gauges:
            lines.extend(["", "## In-App Counters (`WindPark-Perf`)", ""])
            if wp_timings:
                lines.extend([
                    "### Domain Timing Buckets (ms)",
                    "",
                    "| Counter | Avg (ms) | Active Avg (ms) | P95 (ms) | Max (ms) | Active (s) |",
                    "| :--- | ---: | ---: | ---: | ---: | ---: |",
                ])
                for key, m in wp_timings.items():
                    active_avg = m.get("activeAvg", m["avg"])
                    active_samples = m.get("activeSamples", m.get("samples", 0))
                    total_samples = m.get("samples", 0)
                    active_col = f"{active_samples}/{total_samples}" if total_samples else f"{active_samples}"
                    lines.append(
                        f"| `{key}` | {m['avg']:.3f} | {active_avg:.3f} | {m['p95']:.3f} | {m['max']:.3f} | {active_col} |"
                    )
                lines.append("")
            if wp_gauges:
                lines.extend([
                    "### Session & Ring-Buffer Gauges",
                    "",
                    "| Gauge | Min | Max | Last |",
                    "| :--- | ---: | ---: | ---: |",
                ])
                for key, g in wp_gauges.items():
                    lines.append(f"| `{key}` | {g['min']:.0f} | {g['max']:.0f} | {g['last']:.0f} |")

    if trace:
        lines.extend([
            "",
            "## Active CPU Breakdown (`dotnet-trace` Speedscope, Idle Waits Filtered)",
            "",
            f"- **UI Thread (`{trace['uiThreadName']}`):** Managed `{trace['uiManagedMsPerSec']:.1f} ms/s` | Active WPF Unmanaged `{trace['uiUnmanagedWpfMsPerSec']:.1f} ms/s`",
            f"- **Background / Simulation Threads:** Managed `{trace['bgManagedMsPerSec']:.1f} ms/s`",
            "",
        ])
        if trace.get("categoryBreakdown"):
            lines.append("| Category | Active ms/s | Share |")
            lines.append("| :--- | ---: | ---: |")
            for cat, info in trace["categoryBreakdown"].items():
                lines.append(f"| {cat} | {info['msPerSec']:.2f} | {info['pctOfActive']:.1f}% |")
            lines.append("")

        def add_method_table(heading: str, rows: list[dict[str, Any]], max_rows: int = 15) -> None:
            if not rows:
                return
            lines.extend([f"### {heading}", "", "| ms/s | % Core | Method |", "| ---: | ---: | :--- |"])
            for r in rows[:max_rows]:
                lines.append(f"| {r['msPerSec']:.2f} | {r['pctOfOneCore']:.2f}% | `{r['method']}` |")
            lines.append("")

        add_method_table("Top UI Thread `WindPark.*` Methods (Inclusive)", trace.get("topUiWindParkInclusive", []), 15)
        add_method_table("Top Background/Sim `WindPark.*` Methods (Inclusive)", trace.get("topBgWindParkInclusive", []), 12)
        add_method_table("Top Deepest `WindPark.*` Callsites", trace.get("topDeepestWindPark", []), 15)
        add_method_table("Top UI Thread Exclusive Leaf Methods", trace.get("topUiExclusiveLeaves", []), 12)

    if memory:
        lines.extend(["## Managed Memory (`dotnet-gcdump`)", ""])
        if memory["mode"] == "diff":
            b, a = memory["before"], memory["after"]
            lines.append(
                f"- **Before:** `{b['totalHeapMb']:.2f} MB` (`{b['totalObjects']:,}` objects) -> "
                f"**After:** `{a['totalHeapMb']:.2f} MB` (`{a['totalObjects']:,}` objects) | "
                f"**Delta:** `{memory['deltaHeapMb']:+.2f} MB` (`{memory['deltaObjects']:+,}` objects)"
            )
            growing = memory.get("topGrowingTypes", [])
            if growing:
                lines.extend(["", "### Top Growing Retained Types", "", "| +Bytes | +Count | After Bytes | Type |", "| ---: | ---: | ---: | :--- |"])
                for r in growing[:15]:
                    lines.append(f"| {r['deltaBytes']:+,} | {r['deltaCount']:+,} | {r['afterBytes']:,} | `{r['type']}` |")
                lines.append("")
        elif memory["mode"] == "snapshot":
            s = memory["snapshot"]
            lines.append(f"- **Total GC Heap:** `{s['totalHeapMb']:.2f} MB` (`{s['totalObjects']:,}` objects)")
            top_t = s.get("topTypes", [])
            if top_t:
                lines.extend(["", "### Top Retained Managed Types", "", "| Bytes | Count | Type |", "| ---: | ---: | :--- |"])
                for r in top_t[:15]:
                    lines.append(f"| {r['bytes']:,} | {r['count']:,} | `{r['type']}` |")
                lines.append("")

        retained_windows = memory.get("retainedChildWindows") or []
        lines.append("### Child Window Leak Check")
        lines.append("")
        if not retained_windows:
            lines.append("- **PASS:** Zero retained `WindPark.UI.*Window` child instances found in GC heap.")
        else:
            lines.append(f"- **FAIL:** {len(retained_windows)} retained child window type(s) detected:")
            lines.extend(["", "| Count | +Delta | Bytes | Type |", "| ---: | ---: | ---: | :--- |"])
            for w in retained_windows:
                lines.append(f"| {w['count']} | {w['deltaCount']:+d} | {w['bytes']:,} | `{w['type']}` |")
        lines.append("")

    return "\n".join(lines).rstrip() + "\n"


def _resolve_report_json(target: str) -> Path:
    p = Path(target)
    if p.is_dir():
        return p / "report.json"
    return p


def compare_reports(before_path: Path, after_path: Path) -> tuple[dict[str, Any], str]:
    with before_path.open("r", encoding="utf-8-sig") as f:
        b = json.load(f)
    with after_path.open("r", encoding="utf-8-sig") as f:
        a = json.load(f)

    def metric_row(name: str, bv: float | None, av: float | None, unit: str = "") -> dict[str, Any] | None:
        if bv is None or av is None:
            return None
        delta = av - bv
        pct = ((delta / bv) * 100.0) if abs(bv) > 1e-9 else (0.0 if abs(av) <= 1e-9 else 100.0)
        return {
            "metric": name,
            "unit": unit,
            "before": round(bv, 2),
            "after": round(av, 2),
            "delta": round(delta, 2),
            "pctChange": round(pct, 1),
        }

    bc, ac = b.get("counters", {}), a.get("counters", {})
    bt, at = b.get("trace", {}), a.get("trace", {})
    bs, as_ = b.get("stressReport", {}), a.get("stressReport", {})

    rows = [
        metric_row("Process CPU Avg", (bc.get("cpuCores") or {}).get("avg"), (ac.get("cpuCores") or {}).get("avg"), "cores"),
        metric_row("Process CPU Max", (bc.get("cpuCores") or {}).get("max"), (ac.get("cpuCores") or {}).get("max"), "cores"),
        metric_row("Alloc Rate Avg", (bc.get("allocRateMbPerSec") or {}).get("avg"), (ac.get("allocRateMbPerSec") or {}).get("avg"), "MB/s"),
        metric_row("Alloc Rate Max", (bc.get("allocRateMbPerSec") or {}).get("max"), (ac.get("allocRateMbPerSec") or {}).get("max"), "MB/s"),
        metric_row("GC Pause Avg", (bc.get("gcPauseMsPerSec") or {}).get("avg"), (ac.get("gcPauseMsPerSec") or {}).get("avg"), "ms/s"),
        metric_row("GC Pause Max", (bc.get("gcPauseMsPerSec") or {}).get("max"), (ac.get("gcPauseMsPerSec") or {}).get("max"), "ms/s"),
        metric_row("Working Set Avg", (bc.get("workingSetMb") or {}).get("avg"), (ac.get("workingSetMb") or {}).get("avg"), "MB"),
        metric_row("GC Heap Avg", (bc.get("gcHeapMb") or {}).get("avg"), (ac.get("gcHeapMb") or {}).get("avg"), "MB"),
        metric_row("UI Managed CPU", bt.get("uiManagedMsPerSec"), at.get("uiManagedMsPerSec"), "ms/s"),
        metric_row("UI Unmanaged WPF", bt.get("uiUnmanagedWpfMsPerSec"), at.get("uiUnmanagedWpfMsPerSec"), "ms/s"),
        metric_row("BG/Sim Managed CPU", bt.get("bgManagedMsPerSec"), at.get("bgManagedMsPerSec"), "ms/s"),
        metric_row("Effective Ticks/sec", bs.get("effectiveTicksPerSecond"), as_.get("effectiveTicksPerSecond"), "ticks/s"),
        metric_row("UI Frame P50", (bs.get("uiFrameLatencyMs") or {}).get("p50"), (as_.get("uiFrameLatencyMs") or {}).get("p50"), "ms"),
        metric_row("UI Frame P95", (bs.get("uiFrameLatencyMs") or {}).get("p95"), (as_.get("uiFrameLatencyMs") or {}).get("p95"), "ms"),
    ]
    rows = [r for r in rows if r is not None]

    # Top method deltas across WindPark.* methods
    bm = bt.get("allWindParkInclusive", {})
    am = at.get("allWindParkInclusive", {})
    method_deltas = []
    for method in set(bm.keys()) | set(am.keys()):
        bv = float(bm.get(method, 0.0))
        av = float(am.get(method, 0.0))
        delta = av - bv
        if abs(delta) >= 0.25:
            method_deltas.append({
                "method": method,
                "beforeMsPerSec": round(bv, 2),
                "afterMsPerSec": round(av, 2),
                "deltaMsPerSec": round(delta, 2),
            })
    method_deltas.sort(key=lambda r: r["deltaMsPerSec"])

    # WindPark-Perf in-app timing counter deltas (when both runs captured WindPark-Perf)
    b_wp = bc.get("windParkPerfTimings") or {}
    a_wp = ac.get("windParkPerfTimings") or {}
    wp_deltas = []
    for key in WINDPARK_TIMING_COUNTERS:
        if key in b_wp and key in a_wp:
            use_active = (
                key in WINDPARK_INTERMITTENT_TIMING_SET
                and "activeAvg" in b_wp[key]
                and "activeAvg" in a_wp[key]
            )
            b_val = b_wp[key].get("activeAvg") if use_active else b_wp[key].get("avg")
            a_val = a_wp[key].get("activeAvg") if use_active else a_wp[key].get("avg")
            label = f"{key} (active)" if use_active else key
            row = metric_row(label, b_val, a_val, "ms")
            if row is not None and (abs(row["before"]) > 1e-6 or abs(row["after"]) > 1e-6):
                if use_active:
                    row["beforeActiveSamples"] = b_wp[key].get("activeSamples", 0)
                    row["afterActiveSamples"] = a_wp[key].get("activeSamples", 0)
                wp_deltas.append(row)

    diff_obj = {
        "beforeLabel": b.get("meta", {}).get("label", str(before_path)),
        "afterLabel": a.get("meta", {}).get("label", str(after_path)),
        "metrics": rows,
        "windParkPerfDeltas": wp_deltas,
        "topImprovements": [m for m in method_deltas if m["deltaMsPerSec"] < 0][:12],
        "topRegressions": list(reversed([m for m in method_deltas if m["deltaMsPerSec"] > 0]))[:10],
    }

    md = [
        f"# WindPark Performance Comparison: `{diff_obj['beforeLabel']}` -> `{diff_obj['afterLabel']}`",
        "",
        "| Metric | Before | After | Delta | % Change |",
        "| :--- | ---: | ---: | ---: | ---: |",
    ]
    for r in rows:
        unit = f" {r['unit']}" if r["unit"] else ""
        md.append(f"| {r['metric']} | {r['before']:.2f}{unit} | {r['after']:.2f}{unit} | {r['delta']:+.2f}{unit} | {r['pctChange']:+.1f}% |")

    if wp_deltas:
        md.extend(["", "## `WindPark-Perf` In-App Timing Deltas (Avg ms)", "", "| Counter | Before | After | Delta | % Change |", "| :--- | ---: | ---: | ---: | ---: |"])
        for r in wp_deltas:
            md.append(f"| `{r['metric']}` | {r['before']:.3f} ms | {r['after']:.3f} ms | {r['delta']:+.3f} ms | {r['pctChange']:+.1f}% |")

    if diff_obj["topImprovements"]:
        md.extend(["", "## Biggest `WindPark.*` Improvements (ms/s)", "", "| Before | After | Delta | Method |", "| ---: | ---: | ---: | :--- |"])
        for m in diff_obj["topImprovements"]:
            md.append(f"| {m['beforeMsPerSec']:.2f} | {m['afterMsPerSec']:.2f} | {m['deltaMsPerSec']:+.2f} | `{m['method']}` |")

    if diff_obj["topRegressions"]:
        md.extend(["", "## Notable `WindPark.*` Increases (ms/s)", "", "| Before | After | Delta | Method |", "| ---: | ---: | ---: | :--- |"])
        for m in diff_obj["topRegressions"]:
            md.append(f"| {m['beforeMsPerSec']:.2f} | {m['afterMsPerSec']:.2f} | {m['deltaMsPerSec']:+.2f} | `{m['method']}` |")

    return diff_obj, "\n".join(md).rstrip() + "\n"


def cmd_analyze(args: argparse.Namespace) -> int:
    capture_dir = Path(args.dir).resolve()
    if not capture_dir.is_dir():
        print(f"ERROR: Capture directory does not exist: {capture_dir}", file=sys.stderr)
        return 2

    speedscope_path = capture_dir / "trace.speedscope.json"
    if not speedscope_path.is_file():
        matches = sorted(capture_dir.glob("*.speedscope.json"))
        if matches:
            speedscope_path = matches[-1]

    counters_path = capture_dir / "counters.json"
    if not counters_path.is_file():
        matches = sorted(capture_dir.glob("*-counters.json"))
        if matches:
            counters_path = matches[-1]

    report: dict[str, Any] = {
        "schemaVersion": "1.0.0",
        "meta": {
            "label": sanitize_text(args.label or capture_dir.name),
            "mode": sanitize_text(args.mode),
            "durationSeconds": float(args.duration),
            "gitCommit": sanitize_text(args.git_commit or "unknown"),
            "note": sanitize_text(args.note or ""),
            "generatedAtUtc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        },
        "counters": parse_counters_json(counters_path),
        "trace": parse_speedscope_json(speedscope_path, float(args.duration)),
        "stressReport": parse_stress_report(capture_dir),
        "memory": build_memory_section(capture_dir),
    }
    report["triageSignals"] = build_triage_signals(report)

    report_path = capture_dir / "report.json"
    summary_path = capture_dir / "summary.md"

    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    summary_md = render_summary_markdown(report)
    summary_path.write_text(summary_md, encoding="utf-8")

    print(f"Wrote {summary_path.name} and {report_path.name} in {sanitize_text(str(capture_dir))}")
    return 0


def cmd_compare(args: argparse.Namespace) -> int:
    before_json = _resolve_report_json(args.before)
    after_json = _resolve_report_json(args.after)
    if not before_json.is_file():
        print(f"ERROR: Before report not found: {before_json}", file=sys.stderr)
        return 2
    if not after_json.is_file():
        print(f"ERROR: After report not found: {after_json}", file=sys.stderr)
        return 2

    diff_obj, md = compare_reports(before_json, after_json)
    print(md)
    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(md, encoding="utf-8")
        json_out = out_path.with_suffix(".json")
        json_out.write_text(json.dumps(diff_obj, indent=2) + "\n", encoding="utf-8")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Analyze and compare WindPark performance captures.")
    sub = parser.add_subparsers(dest="command", required=True)

    p_analyze = sub.add_parser("analyze", help="Analyze a capture folder into report.json and summary.md.")
    p_analyze.add_argument("--dir", required=True, help="Directory containing trace/counters/gcdump artifacts.")
    p_analyze.add_argument("--duration", type=float, default=25.0, help="Capture duration in seconds.")
    p_analyze.add_argument("--mode", default="Attach", help="Capture mode label (Attach, Launch, Stress).")
    p_analyze.add_argument("--label", default="", help="Friendly benchmark label.")
    p_analyze.add_argument("--note", default="", help="Developer scenario description or manual test notes.")
    p_analyze.add_argument("--git-commit", default="unknown", help="Short git commit SHA.")
    p_analyze.set_defaults(func=cmd_analyze)

    p_compare = sub.add_parser("compare", help="Compare two report.json files or capture directories.")
    p_compare.add_argument("--before", required=True, help="Before capture directory or report.json path.")
    p_compare.add_argument("--after", required=True, help="After capture directory or report.json path.")
    p_compare.add_argument("--out", default="", help="Optional path to write Markdown/JSON comparison output.")
    p_compare.set_defaults(func=cmd_compare)

    parsed = parser.parse_args(argv)
    return int(parsed.func(parsed))


if __name__ == "__main__":
    raise SystemExit(main())
