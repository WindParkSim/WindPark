#!/usr/bin/env python3
"""
WindPark Catalog Preset Generator (BL-046).

Deterministically translates human-editable Markdown specifications under
docs/catalog/{maps,events,wrenches}/ into schema-validated JSON presets under
data/{maps,events,wrenches}/.

Zero external dependencies (Python 3.10+ stdlib only).
"""

from __future__ import annotations

import json
import math
import re
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
CATALOG_DIR = REPO_ROOT / "docs" / "catalog"
DATA_DIR = REPO_ROOT / "data"
PLAYTEST_MANIFEST_PATH = REPO_ROOT / "tests" / "fixtures" / "playtest-procedures.json"


def parse_simple_yaml(yaml_text: str) -> dict[str, Any]:
    lines = yaml_text.splitlines()
    root: dict[str, Any] = {}
    stack: list[tuple[int, Any]] = [(-1, root)]

    def parse_scalar(val: str) -> Any:
        val = val.strip()
        if not (val.startswith('"') or val.startswith("'")):
            if " #" in val:
                val = val.split(" #", 1)[0].strip()
        if val == "[]":
            return []
        if val == "{}":
            return {}
        if val.startswith("[") and val.endswith("]"):
            inner = val[1:-1].strip()
            if not inner:
                return []
            return [parse_scalar(x) for x in inner.split(",")]
        if (val.startswith('"') and val.endswith('"')) or (val.startswith("'") and val.endswith("'")):
            return val[1:-1]
        if val == "true":
            return True
        if val == "false":
            return False
        try:
            if "." in val:
                return float(val)
            return int(val)
        except ValueError:
            return val

    i = 0
    while i < len(lines):
        raw = lines[i]
        i += 1
        if not raw.strip() or raw.strip().startswith("#"):
            continue
        indent = len(raw) - len(raw.lstrip(" "))
        stripped = raw.strip()

        while len(stack) > 1 and indent <= stack[-1][0]:
            stack.pop()

        _, parent = stack[-1]

        if stripped.startswith("- "):
            item_str = stripped[2:].strip()
            if ":" in item_str and not (item_str.startswith('"') or item_str.startswith("'")):
                k, v = item_str.split(":", 1)
                k = k.strip()
                v = v.strip()
                obj: dict[str, Any] = {}
                parent.append(obj)
                stack.append((indent + 1, obj))
                if v == "":
                    j = i
                    next_is_list = False
                    next_indent = None
                    while j < len(lines):
                        nxt = lines[j]
                        if nxt.strip() and not nxt.strip().startswith("#"):
                            next_indent = len(nxt) - len(nxt.lstrip(" "))
                            next_is_list = nxt.strip().startswith("- ")
                            break
                        j += 1
                    if next_indent is not None and next_indent > indent + 1:
                        container: Any = [] if next_is_list else {}
                        obj[k] = container
                        stack.append((indent + 2, container))
                    else:
                        obj[k] = None
                else:
                    obj[k] = parse_scalar(v)
            else:
                parent.append(parse_scalar(item_str))
        else:
            k, v = stripped.split(":", 1)
            k = k.strip()
            v = v.strip()
            if v == "":
                j = i
                next_is_list = False
                next_indent = None
                while j < len(lines):
                    nxt = lines[j]
                    if nxt.strip() and not nxt.strip().startswith("#"):
                        next_indent = len(nxt) - len(nxt.lstrip(" "))
                        next_is_list = nxt.strip().startswith("- ")
                        break
                    j += 1
                if next_indent is not None and next_indent > indent:
                    container: Any = [] if next_is_list else {}
                    parent[k] = container
                    stack.append((indent, container))
                else:
                    parent[k] = None
            else:
                parent[k] = parse_scalar(v)
    return root


def parse_md_spec(path: Path) -> tuple[dict[str, Any], str]:
    text = path.read_text(encoding="utf-8")
    m = re.match(r"^---\r?\n(.*?)\r?\n---\r?\n(.*)$", text, re.DOTALL)
    if not m:
        raise ValueError(f"{path}: missing YAML frontmatter")
    return parse_simple_yaml(m.group(1)), m.group(2)


def extract_section_summary(body: str, max_len: int = 580) -> str:
    m = re.search(r"^##\s+1\.\s+[^\r\n]+\r?\n+(.*?)(?=\r?\n##\s+2\.|\Z)", body, re.DOTALL | re.MULTILINE)
    raw = m.group(1) if m else body[:max_len]
    cleaned = re.sub(r"\*\*|\*|`|\[([^\]]+)\]\([^\)]+\)", r"\1", raw)
    cleaned = re.sub(r"\s+", " ", cleaned).strip()
    if len(cleaned) > max_len:
        cleaned = cleaned[: max_len - 3].rstrip() + "..."
    return cleaned


def extract_clues(body: str) -> tuple[list[str], list[str]]:
    clues: list[str] = []
    inspections: list[str] = []
    for m in re.finditer(r'\*"([^"]{10,300})"\*', body):
        inspections.append(m.group(1).strip())
    sec4 = re.search(r"^##\s+4\.[^\r\n]+\r?\n+(.*?)(?=\r?\n##\s+5\.|\Z)", body, re.DOTALL | re.MULTILINE)
    if sec4:
        for line in sec4.group(1).splitlines():
            line = line.strip()
            if line.startswith("- **"):
                clean = re.sub(r"^- \*\*[^*]+\*\*\s*", "", line)
                clean = re.sub(r"\*\*|\*|`|\"", "", clean).strip()
                if len(clean) >= 10:
                    clues.append(clean[:220])
    if not clues:
        clues.append("Correlate telemetry trends, weather context, and field observations across SCADA tabs.")
    return clues[:4], inspections[:3]


def extract_first_alarm_code(body: str, fallback: str) -> str:
    m = re.search(r"`([A-Z]{2,6}-[0-9]{3,4})`", body)
    return m.group(1) if m else fallback


def build_map_geometry_pads(fm: dict[str, Any]) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """Generates authentic geometry-specific turbine placements and ordered BL-041 expansionPads."""
    map_id = fm["mapId"]
    max_pads = int(fm["maxPads"])
    max_feeders = int(fm["maxFeeders"])
    starting_count = int(fm["startingTurbineCount"])
    geom = fm["geometryType"]

    coords: list[tuple[float, float]] = []
    if map_id == "texas-high-plains":
        # Purpose-built 210 deg S/SW layout with N+1 balanced dual-bus buildout:
        # - Starter FDR-001 (TUR-001..003): clean upwind leading-edge row.
        # - Starter FDR-002 (TUR-004..006): TUR-004 & TUR-005 get teachable ~9.5% grazing wakes from TUR-001 & TUR-002
        #   (steerable cleanly to 0% via -15 deg yaw steering), while TUR-006 sits in clean staggered freestream!
        # - Pads 7..12 alternate FDR-001 / FDR-002 eastward (N+1 dual-bus redundancy) until both reach 6/6;
        # - Pads 13..48 fill FDR-003..008 sequentially.
        coords = [
            (100.0, 100.0), (640.0, 120.0), (1180.0, 140.0),
            (220.0, 620.0), (760.0, 640.0), (1800.0, 660.0),
            (1720.0, 160.0), (2340.0, 680.0),
            (2260.0, 180.0), (2880.0, 700.0),
            (2800.0, 200.0), (3420.0, 720.0),
        ]
        for idx in range(12, max_pads):
            row = idx // 6  # rows 2..7 -> FDR-003..008
            col = idx % 6
            x = round(100.0 + (col * 540.0) + ((row % 2) * 260.0), 1)
            y = round(1480.0 + ((row - 2) * 860.0) + (col * 20.0), 1)
            coords.append((x, y))
    elif map_id == "nebraska-great-plains":
        # Flat E-W section-line rows aligned broadside to 190 deg S/SSW prevailing & 335 deg NNW winter fronts:
        # 520 m E-W cross-wind, 1,080 m N-S downwind, +260 m alternating X stagger.
        # Keep 3 starter units on FDR-001 and 3 on FDR-002, then alternate Pads 7..12 eastward.
        coords = [
            (0.0, 0.0), (520.0, 0.0), (1040.0, 0.0),
            (260.0, 1080.0), (780.0, 1080.0), (1300.0, 1080.0),
            (1560.0, 0.0), (1820.0, 1080.0),
            (2080.0, 0.0), (2340.0, 1080.0),
            (2600.0, 0.0), (2860.0, 1080.0),
        ]
        for idx in range(12, max_pads):
            row = idx // 6
            col = idx % 6
            x = round((col * 520.0) + ((row % 2) * 260.0), 1)
            y = round(row * 1080.0, 1)
            coords.append((x, y))
    elif geom == "RECTANGULAR_GRID":
        # Nevada Mojave Desert: 7 staggered NW-SE (142 deg) mesa rows stepping NE (52 deg),
        # broadside to both 225 deg SW prevailing and 255 deg WSW secondary desert winds (42 pads).
        row_ang = math.radians(142.0)
        rx_u, ry_u = math.sin(row_ang), math.cos(row_ang)
        dn_ang = math.radians(52.0)
        dx_u, dy_u = math.sin(dn_ang), math.cos(dn_ang)
        raw_coords: list[tuple[float, float]] = []
        for idx in range(max_pads):
            row = idx // 6
            col = idx % 6
            stagger = 250.0 if (row % 2 == 1) else 0.0
            x = (row * 900.0 * dx_u) + ((col * 500.0 + stagger) * rx_u)
            y = (row * 900.0 * dy_u) + ((col * 500.0 + stagger) * ry_u)
            raw_coords.append((x, y))
        min_x = min(p[0] for p in raw_coords)
        min_y = min(p[1] for p in raw_coords)
        coords = [(round(p[0] - min_x, 1), round(p[1] - min_y, 1)) for p in raw_coords]
    elif geom == "TIERED_RIDGELINE":
        # Colorado Front Range: Lower Bench (1..15) + Upper Alpine Crest (16..30)
        for idx in range(max_pads):
            if idx < 15:
                x = round(1100.0 + (idx % 3) * 260.0 + (idx // 3) * 60.0, 1)
                y = round((idx // 3) * 520.0 + (idx % 3) * 140.0, 1)
            else:
                u = idx - 15
                x = round(100.0 + (u % 3) * 240.0 - (u // 3) * 40.0, 1)
                y = round(120.0 + (u // 3) * 540.0 + (u % 3) * 150.0, 1)
            coords.append((x, y))
    elif geom == "TRAPEZOIDAL_CANYON":
        # Utah Redrock Canyon: Trapezoidal/triangular funnel tapering West -> East (6, 6, 5, 4, 3 = 24 pads)
        tier_counts = [6, 6, 5, 4, 3]
        for tier_idx, cnt in enumerate(tier_counts):
            x = round(tier_idx * 580.0, 1)
            span_y = 1800.0 - (tier_idx * 310.0)
            start_y = (1800.0 - span_y) / 2.0
            step_y = span_y / max(1, cnt - 1) if cnt > 1 else 0.0
            for j in range(cnt):
                coords.append((x, round(start_y + j * step_y, 1)))
    elif geom == "LAKESHORE_PENINSULA":
        # Michigan Upper Peninsula: Curved NW lakeshore arc (1..18) + NNE-SSW (32 deg) inland timber tiers (19..36)
        inland_ang = math.radians(32.0)
        ux, uy = math.sin(inland_ang), math.cos(inland_ang)
        wx, wy = math.cos(inland_ang), -math.sin(inland_ang)
        for idx in range(max_pads):
            if idx < 18:
                angle = math.radians(-20.0 + (idx * 6.5))
                radius = 1550.0 + ((idx % 2) * 240.0)
                x = round(1400.0 - radius * math.cos(angle), 1)
                y = round(1400.0 + radius * math.sin(angle), 1)
            else:
                u = idx - 18
                tier = u // 6
                pos_i = u % 6
                stagger = 230.0 if (tier % 2 == 1) else 0.0
                ox = 920.0 + (tier * 920.0 * wx) + (stagger * ux)
                oy = 220.0 + (tier * 920.0 * wy) + (stagger * uy)
                x = round(ox + (pos_i * 460.0 * ux), 1)
                y = round(oy + (pos_i * 460.0 * uy), 1)
            coords.append((x, y))
    elif geom == "COASTAL_CONTOUR":
        # California Coastal Pass (Option A): 4 curved NNE-SSW (10 deg) contour ridges stepping inland W -> E,
        # broadside to 280 deg WNW Pacific inflow and 95 deg ESE reversal (18 aged + 6 upper repower infill = 24).
        ridge_tilt_rad = math.radians(10.0)
        sin_t = math.sin(ridge_tilt_rad)
        cos_t = math.cos(ridge_tilt_rad)
        for idx in range(max_pads):
            tier = idx // 6
            pos_i = idx % 6
            curve_x = math.sin(pos_i * 0.55) * 160.0
            along_y = (pos_i * 460.0) + ((tier % 2) * 230.0)
            x = round((tier * 920.0) + curve_x + (along_y * sin_t), 1)
            y = round(along_y * cos_t, 1)
            coords.append((x, y))
    elif geom == "OFFSHORE_LEASE_BLOCK":
        # Virginia Atlantic Offshore: USCG/BOEM cardinal N-S / E-W maritime transit-corridor grid
        # (modeled after CVOW: 1,650 m E-W x 1,450 m N-S across 4 strings x 8 monopiles = 32).
        for idx in range(max_pads):
            row = idx // 8
            col = idx % 8
            x = round(col * 1650.0, 1)
            y = round(row * 1450.0, 1)
            coords.append((x, y))

    pads_per_feeder = max(1, math.ceil(max_pads / max_feeders))

    # Enforce N+1 dual-bus redundancy across the first two feeders (FDR-001 / FDR-002)
    # on every map until both buses are built out, then expand sequentially (FDR-003+).
    # Texas and Nebraska already place their 6 starter coords as 3 on FDR-001 + 3 on FDR-002
    # followed by alternating Pads 7..12 above; interleave the first two bus rows on all other maps
    # so 2D site collector trunks remain cleanly separated by row with zero criss-crossing cables.
    dual_bus_cap = min(max_pads, 2 * pads_per_feeder) if max_feeders >= 2 else 0
    if map_id not in ("texas-high-plains", "nebraska-great-plains") and dual_bus_cap > 0:
        bus_a_coords = coords[:pads_per_feeder]
        bus_b_coords = coords[pads_per_feeder:dual_bus_cap]
        interleaved: list[tuple[float, float]] = []
        for pair_i in range(pads_per_feeder):
            if pair_i < len(bus_a_coords):
                interleaved.append(bus_a_coords[pair_i])
            if pair_i < len(bus_b_coords):
                interleaved.append(bus_b_coords[pair_i])
        coords = interleaved + coords[dual_bus_cap:]

    def feeder_for(idx: int) -> str:
        if map_id in ("texas-high-plains", "nebraska-great-plains"):
            if idx < 3:
                return "FDR-001"
            if idx < 6:
                return "FDR-002"
            if idx < 12:
                return "FDR-001" if (idx % 2 == 0) else "FDR-002"
        elif idx < dual_bus_cap:
            return "FDR-001" if (idx % 2 == 0) else "FDR-002"
        f_num = min(max_feeders, (idx // pads_per_feeder) + 1)
        return f"FDR-{f_num:03d}"

    def starter_model_for(idx: int) -> str:
        avail = fm["availableTurbineModels"]
        if map_id in ("texas-high-plains", "nebraska-great-plains"):
            return "geared-dfig-3mw" if idx < 4 else "direct-drive-6mw"
        if map_id == "colorado-front-range":
            return "high-wind-class1-4p2mw" if idx < 2 else "cold-climate-dfig-3p6mw"
        if map_id == "utah-redrock-canyon":
            return "high-wind-class1-4p2mw" if idx < 2 else "geared-dfig-3mw"
        if map_id == "michigan-upper-peninsula":
            return "cold-climate-dfig-3p6mw" if idx < 4 else "geared-dfig-3mw"
        if map_id == "california-coastal-basin":
            return "legacy-geared-1p5mw" if idx < 14 else "geared-dfig-3mw"
        if map_id == "virginia-atlantic-offshore":
            return "offshore-starter-6mw" if idx < 2 else "offshore-direct-drive-10mw"
        return avail[0]

    placements: list[dict[str, Any]] = []
    expansion_pads: list[dict[str, Any]] = []

    for idx in range(max_pads):
        tid = f"TUR-{idx + 1:03d}"
        fid = feeder_for(idx)
        px, py = coords[idx]
        if idx < starting_count:
            entry: dict[str, Any] = {
                "turbineId": tid,
                "modelId": starter_model_for(idx),
                "feederId": fid,
                "position": {"xM": px, "yM": py},
            }
            if fm["startingArchetype"] == "AGED_LEGACY_FARM":
                is_legacy = idx < 14
                # Deterministic realistic spread of aging hours/wear across California's 18 pre-built units
                hours = 72000 + ((idx * 3150) % 43000) if is_legacy else 34000 + (idx * 1800)
                oil_pct = round(42.0 + ((idx * 13) % 34), 1) if is_legacy else round(78.0 + (idx % 4) * 3.0, 1)
                wear_pct = round(18.0 + ((idx * 7) % 28), 1) if is_legacy else round(10.0 + (idx % 4) * 2.5, 1)
                seal_pct = round(46.0 + ((idx * 11) % 38), 1) if is_legacy else 88.0
                lee_pct = round(24.0 + ((idx * 9) % 30), 1) if is_legacy else 12.0
                health_pct = round(max(54.0, 100.0 - wear_pct * 0.85), 1)
                entry["initialConditionOverrides"] = {
                    "operatingHours": float(hours),
                    "gearboxOilLevelPct": oil_pct,
                    "gearboxWearPct": wear_pct,
                    "housingSealIntegrityPct": seal_pct,
                    "leadingEdgeErosionPct": lee_pct,
                    "overallHealthPct": health_pct,
                }
                entry["startupConditionOverrides"] = {
                    "cableTwistUrgentProbability": 1.0 if is_legacy else 0.35,
                    "complianceOverdueProbability": 0.28 if is_legacy else 0.05,
                    "inspectionAgeRatioMultiplier": 1.05 if is_legacy else 0.55,
                }
            placements.append(entry)
        else:
            tier_req = 1 if idx < 15 else (2 if idx < 31 else 3)
            if map_id == "virginia-atlantic-offshore" and idx >= 23:
                tier_req = 3
            elif map_id == "california-coastal-basin":
                tier_req = 2
            adj = [f"TUR-{j + 1:03d}" for j in range(max(0, idx - 2), idx)]
            corridor = [f"TUR-{j + 1:03d}" for j in range(max(0, idx - 4), idx, 2)]
            expansion_pads.append({
                "padIndex": idx + 1,
                "turbineId": tid,
                "feederId": fid,
                "position": {"xM": px, "yM": py},
                "substationTierRequired": tier_req,
                "adjacentLotoUnitIds": adj,
                "craneCorridorUnitIds": corridor,
            })

    return placements, expansion_pads


def build_map_bess_slots(fm: dict[str, Any]) -> list[dict[str, Any]]:
    """Generates unique, map-specific ordered BESS rack build-out slots (BES-101..BES-1XX).
    Each rack is a self-contained LFP module with an integrated DC/AC inverter and AC/DC charge controller.
    """
    map_id = fm["mapId"]
    # (starter_count, total_slots, tier_cutoffs(t1, t2, t3), nominal_mw, nominal_kwh, base_capex_usd, spec_label, default_model_id)
    profiles: dict[str, tuple[int, int, tuple[int, int, int], float, float, float, str, str]] = {
        "texas-high-plains": (
            4, 15, (5, 8, 11), 1.0, 4000.0, 272000.0,
            "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)",
            "bess-tesla-megapack-2xl-4mwh",
        ),
        "nebraska-great-plains": (
            4, 15, (5, 8, 11), 1.0, 4000.0, 272000.0,
            "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)",
            "bess-tesla-megapack-2xl-4mwh",
        ),
        "nevada-mojave-desert": (
            0, 13, (4, 7, 10), 0.5, 1000.0, 80000.0,
            "Generac Industrial Energy 1 MWh (1,000 kWh / 0.5 MW Legacy LFP)",
            "bess-generac-1mwh",
        ),
        "california-coastal-basin": (
            6, 8, (6, 7, 8), 0.5, 1000.0, 80000.0,
            "Generac Industrial Energy 1 MWh (1,000 kWh / 0.5 MW Legacy LFP)",
            "bess-generac-1mwh",
        ),
        "michigan-upper-peninsula": (
            5, 11, (5, 7, 9), 1.0, 4000.0, 272000.0,
            "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)",
            "bess-tesla-megapack-2xl-4mwh",
        ),
        "colorado-front-range": (
            4, 10, (4, 6, 8), 1.0, 4000.0, 272000.0,
            "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)",
            "bess-tesla-megapack-2xl-4mwh",
        ),
        "utah-redrock-canyon": (
            5, 8, (5, 6, 7), 1.0, 4000.0, 272000.0,
            "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)",
            "bess-tesla-megapack-2xl-4mwh",
        ),
        "virginia-atlantic-offshore": (
            4, 10, (4, 6, 8), 1.0, 4000.0, 272000.0,
            "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)",
            "bess-tesla-megapack-2xl-4mwh",
        ),
    }

    starter_count, total_slots, (t1, t2, t3), mw, kwh, base_capex, label, default_model_id = profiles.get(
        map_id,
        (4, 12, (4, 7, 10), 1.0, 4000.0, 272000.0, "Tesla Megapack 2 XL 4 MWh (4,000 kWh / 1.0 MW LFP)", "bess-tesla-megapack-2xl-4mwh"),
    )

    slots: list[dict[str, Any]] = []
    for idx in range(total_slots):
        slot_num = idx + 1
        rack_id = f"BES-{100 + slot_num}"
        is_starter = idx < starter_count
        if slot_num <= t1:
            req_tier = 1
        elif slot_num <= t2:
            req_tier = 2
        elif slot_num <= t3:
            req_tier = 3
        else:
            req_tier = 4

        if is_starter and fm["startingArchetype"] == "AGED_LEGACY_FARM":
            # California legacy 1 MWh Generac starter racks start pre-aged (58%..78% health) for repower/refresh gameplay.
            init_health = round(58.0 + (idx * 4.0), 1)
        elif is_starter:
            init_health = round(min(100.0, float(fm["startingBessConfig"].get("initialSohPct", 99.0)) - (idx * 0.2)), 1)
        else:
            init_health = 100.0

        slots.append({
            "slotIndex": slot_num,
            "rackId": rack_id,
            "requiredSubstationTier": req_tier,
            "nominalPowerMw": mw,
            "nominalCapacityKwh": kwh,
            "baseCapexUsd": base_capex,
            "rackSpecLabel": label,
            "isStarterRack": is_starter,
            "initialCellHealthPct": init_health,
            "defaultModelId": default_model_id,
        })
    return slots


MAP_COMPLIANCE_PROFILES: dict[str, dict[str, Any]] = {
    "california-coastal-basin": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": True,
        "residentialNoisePermitEnabled": True,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 60,
            "activeEndDay": 319,
            "peakStartDay": 196,
            "peakEndDay": 304,
            "minTempC": 4.5,
            "peakIntensityScale": 1.00,
        },
    },
    "colorado-front-range": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": True,
        "residentialNoisePermitEnabled": True,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 105,
            "activeEndDay": 293,
            "peakStartDay": 196,
            "peakEndDay": 283,
            "minTempC": 4.5,
            "peakIntensityScale": 0.95,
        },
    },
    "michigan-upper-peninsula": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": True,
        "residentialNoisePermitEnabled": True,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 121,
            "activeEndDay": 288,
            "peakStartDay": 196,
            "peakEndDay": 283,
            "minTempC": 4.5,
            "peakIntensityScale": 1.15,
        },
    },
    "nebraska-great-plains": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": True,
        "residentialNoisePermitEnabled": True,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 105,
            "activeEndDay": 293,
            "peakStartDay": 196,
            "peakEndDay": 283,
            "minTempC": 4.5,
            "peakIntensityScale": 1.00,
        },
    },
    "texas-high-plains": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": True,
        "residentialNoisePermitEnabled": True,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 60,
            "activeEndDay": 319,
            "peakStartDay": 196,
            "peakEndDay": 304,
            "minTempC": 4.5,
            "peakIntensityScale": 1.05,
        },
    },
    "utah-redrock-canyon": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": False,
        "residentialNoisePermitEnabled": False,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 91,
            "activeEndDay": 304,
            "peakStartDay": 196,
            "peakEndDay": 288,
            "minTempC": 4.5,
            "peakIntensityScale": 0.85,
        },
    },
    "nevada-mojave-desert": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": False,
        "residentialNoisePermitEnabled": False,
        "batActivityProfile": {
            "enabled": True,
            "activeStartDay": 60,
            "activeEndDay": 319,
            "peakStartDay": 196,
            "peakEndDay": 304,
            "minTempC": 4.5,
            "peakIntensityScale": 0.90,
        },
    },
    "virginia-atlantic-offshore": {
        "wildlifeCurtailmentEnabled": True,
        "shadowFlickerEnabled": False,
        "residentialNoisePermitEnabled": False,
        "batActivityProfile": {
            "enabled": False,
            "activeStartDay": 196,
            "activeEndDay": 288,
            "peakStartDay": 196,
            "peakEndDay": 288,
            "minTempC": 4.5,
            "peakIntensityScale": 0.0,
        },
    },
}


def site_modifiers_for_map(fm: dict[str, Any]) -> dict[str, Any]:
    biome = fm["biome"]
    rough_map = {
        "TEMPERATE_PLAINS": "FLAT_PLAINS",
        "ARID_DESERT": "FLAT_PLAINS",
        "ALPINE_MOUNTAIN": "ALPINE_CREST",
        "WIND_CANYON": "CANYON_GAP",
        "NORTHERN_SUBARCTIC": "COMPLEX_FOREST",
        "COASTAL_BASIN": "COASTAL_RIDGE",
        "OFFSHORE_MARINE": "OPEN_OCEAN",
    }
    found_map = {
        "TEMPERATE_PLAINS": "GRAVITY_BASE",
        "ARID_DESERT": "GRAVITY_BASE",
        "ALPINE_MOUNTAIN": "ROCK_ANCHORED",
        "WIND_CANYON": "ROCK_ANCHORED",
        "NORTHERN_SUBARCTIC": "PILED_CAISSON",
        "COASTAL_BASIN": "ROCK_ANCHORED",
        "OFFSHORE_MARINE": "OFFSHORE_MONOPILE",
    }
    soil_map = {
        "TEMPERATE_PLAINS": "LOW",
        "ARID_DESERT": "HIGH",
        "ALPINE_MOUNTAIN": "HIGH",
        "WIND_CANYON": "HIGH",
        "NORTHERN_SUBARCTIC": "MODERATE",
        "COASTAL_BASIN": "MODERATE",
        "OFFSHORE_MARINE": "LOW",
    }
    compliance = MAP_COMPLIANCE_PROFILES.get(fm["mapId"], {
        "wildlifeCurtailmentEnabled": fm["modifierProfile"]["wildlifeActivityRisk"] >= 0.6,
        "shadowFlickerEnabled": fm["siteAccessMode"] == "ONSHORE",
        "residentialNoisePermitEnabled": fm["siteAccessMode"] == "ONSHORE",
        "batActivityProfile": {
            "enabled": fm["siteAccessMode"] == "ONSHORE",
            "activeStartDay": 105,
            "activeEndDay": 293,
            "peakStartDay": 196,
            "peakEndDay": 283,
            "minTempC": 4.5,
            "peakIntensityScale": 1.0 if fm["siteAccessMode"] == "ONSHORE" else 0.0,
        },
    })
    return {
        "prevailingWindDeg": fm["environmentProfile"]["prevailingWindDeg"],
        "terrainRoughnessClass": rough_map[biome],
        "foundationType": found_map[biome],
        "foundationCapexMultiplier": fm["economyProfile"]["foundationCapexMultiplier"],
        "soilResistivityRisk": soil_map[biome],
        "wildlifeCurtailmentEnabled": compliance["wildlifeCurtailmentEnabled"],
        "shadowFlickerEnabled": compliance["shadowFlickerEnabled"],
        "residentialNoisePermitEnabled": compliance["residentialNoisePermitEnabled"],
        "batActivityProfile": dict(compliance["batActivityProfile"]),
    }


def generate_maps() -> int:
    out_dir = DATA_DIR / "maps"
    out_dir.mkdir(parents=True, exist_ok=True)
    count = 0
    for md_path in sorted((CATALOG_DIR / "maps").glob("*.md")):
        if md_path.name.startswith("_"):
            continue
        fm, body = parse_md_spec(md_path)
        placements, expansion_pads = build_map_geometry_pads(fm)
        bess_slots = build_map_bess_slots(fm)
        starter_bess_slots = [s for s in bess_slots if s["isStarterRack"]]
        synced_starting_bess = dict(fm["startingBessConfig"])
        synced_starting_bess["ratedPowerMw"] = round(sum(s["nominalPowerMw"] for s in starter_bess_slots), 2)
        synced_starting_bess["capacityMwh"] = round(sum(s["nominalCapacityKwh"] for s in starter_bess_slots) / 1000.0, 2)
        if not starter_bess_slots:
            synced_starting_bess["initialSocPct"] = 0.0
        doc = {
            "schemaVersion": "0.3.0",
            "mapId": fm["mapId"],
            "displayName": fm["displayName"],
            "description": extract_section_summary(body),
            "usState": fm["usState"],
            "regionCode": fm["regionCode"],
            "biome": fm["biome"],
            "siteAccessMode": fm["siteAccessMode"],
            "difficulty": fm["difficulty"],
            "startingArchetype": fm["startingArchetype"],
            "defaultSeed": int(fm["defaultSeed"]),
            "simulatedMinutesPerTick": 1,
            "startingCashUsd": float(fm["startingCashUsd"]),
            "startingDieselFuelPct": float(fm.get("startingDieselFuelPct", 80.0)),
            "chaosHoldDays": int(fm.get("chaosHoldDays", 0)),
            "startingTurbineCount": int(fm["startingTurbineCount"]),
            "maxPads": int(fm["maxPads"]),
            "maxFeeders": int(fm["maxFeeders"]),
            "geometryType": fm["geometryType"],
            "siteModifiers": site_modifiers_for_map(fm),
            "environmentProfile": fm["environmentProfile"],
            "windRegimeProfile": fm["windRegimeProfile"],
            "economyProfile": fm["economyProfile"],
            "marketProfile": fm["marketProfile"],
            "availableTurbineModels": fm["availableTurbineModels"],
            "availableBessModels": [
                "bess-generac-1mwh",
                "bess-tesla-megapack-2xl-4mwh",
                "bess-envision-8mwh",
            ],
            "maxRotorDiameterM": float(fm["maxRotorDiameterM"]) if fm.get("maxRotorDiameterM") is not None else None,
            "allowMegaTurbines": bool(fm.get("allowMegaTurbines", False)),
            "startingBessConfig": synced_starting_bess,
            "modifierProfile": fm["modifierProfile"],
            "turbinePlacements": placements,
            "expansionPads": expansion_pads,
            "bessExpansionSlots": bess_slots,
            "engineReadiness": fm["engineReadiness"],
            "backlogDependencies": fm.get("backlogDependencies", []),
        }
        if fm.get("dayOneTrigger"):
            d1 = fm["dayOneTrigger"]
            doc["dayOneTrigger"] = {
                "enabled": bool(d1.get("enabled", False)),
                "earliestHour": int(d1.get("earliestHour", 8)),
                "latestHour": int(d1.get("latestHour", 14)),
                "excludeCatastrophic": bool(d1.get("excludeCatastrophic", True)),
            }
        if "startingPlantCrews" in fm and fm["startingPlantCrews"] is not None:
            doc["startingPlantCrews"] = [
                {
                    "unitCode": str(entry["unitCode"]),
                    "tier": str(entry["tier"]),
                    "initialStaminaPct": float(entry.get("initialStaminaPct", 100.0)),
                    "initialBurnoutPct": float(entry.get("initialBurnoutPct", 0.0)),
                }
                for entry in fm["startingPlantCrews"]
            ]
        if fm.get("startingInstalledUpgrades"):
            doc["startingInstalledUpgrades"] = [str(u) for u in fm["startingInstalledUpgrades"]]
        if fm.get("startupConditionProfile"):
            doc["startupConditionProfile"] = fm["startupConditionProfile"]
        (out_dir / f"{fm['mapId']}.json").write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
        count += 1
    return count


EVENT_BEHAVIOR_OVERRIDES: dict[str, dict[str, Any]] = {
    "rain-nacelle-seal-ground-fault": {
        "triggerConditions": {
            "minPrecipitationMmph": 1.0,
            "maxSealIntegrityPct": 72.0,
            "ingressDelayTicks": 40,
            "moistureSensorThresholdMmph": 8.0,
        },
        "hiddenRootCause": {
            "subsystem": "NACELLE_HOUSING_SEAL",
            "internalSummary": "Degraded nacelle housing skylight/hatch seal slowly leaks rainwater onto converter cabinet busbars.",
        },
        "surfaceSymptom": {
            "subsystem": "CONVERTER_ELECTRICAL",
            "alarmCode": "ELEC-402",
            "severity": "CRITICAL",
            "scadaAlarmText": "ELECTRICAL GROUND/INSULATION FAULT: PROTECTIVE TRIP",
            "forcesTurbineTrip": True,
            "clearedByControllerReboot": False,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": "NACELLE_HOUSING_SEAL",
            "requiredWorkType": "CORRECTIVE",
            "inspectionRevealsRootCause": True,
        },
    },
    "brush-wildfire-front": {
        "triggerConditions": {"minAmbientTempC": 12.0, "ingressDelayTicks": 20},
        "hiddenRootCause": {
            "subsystem": "CIVIL_ROAD_PAD",
            "internalSummary": "Brush wildfire ignited along vegetated ridge spreads smoke toward intakes and enforces 730-day regrowth lockout.",
        },
        "surfaceSymptom": {
            "subsystem": "CIVIL_ROAD_PAD",
            "alarmCode": "FIRE-401",
            "severity": "EMERGENCY",
            "scadaAlarmText": "SITE BRUSH WILDFIRE FRONT & HEAVY SMOKE PLUME DETECTED",
            "forcesTurbineTrip": False,
            "clearedByControllerReboot": False,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": "CIVIL_ROAD_PAD",
            "requiredWorkType": "EMERGENCY_RESCUE_RESPONSE",
            "inspectionRevealsRootCause": False,
        },
    },
    "substation-xfmr-cooling-dga-creep": {
        "triggerConditions": {"minAmbientTempC": 16.0},
        "hiddenRootCause": {
            "subsystem": "MV_FEEDER_SUBSTATION",
            "internalSummary": "Radiator fan seizure and cooling fin fouling drive afternoon 138 kV transformer oil temperature & DGA creep.",
        },
        "surfaceSymptom": {
            "subsystem": "MV_FEEDER_SUBSTATION",
            "alarmCode": "XFMR-201",
            "severity": "WARNING",
            "scadaAlarmText": "138 KV MAIN TRANSFORMER TOP-OIL & DGA ELEVATED",
            "forcesTurbineTrip": False,
            "clearedByControllerReboot": False,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": "MV_FEEDER_SUBSTATION",
            "requiredWorkType": "CORRECTIVE",
            "inspectionRevealsRootCause": True,
        },
    },
    "yaw-brake-drag-heat-cascade": {
        "hiddenRootCause": {
            "subsystem": "YAW_TOWER_NACELLE",
            "internalSummary": "Partially seized hydraulic yaw brake caliper drags during slewing, elevating yaw motor current and nacelle heat.",
        },
        "surfaceSymptom": {
            "subsystem": "YAW_TOWER_NACELLE",
            "alarmCode": "YAW-202",
            "severity": "WARNING",
            "scadaAlarmText": "YAW DRIVE OVER-CURRENT & NACELLE AMBIENT HEAT ELEVATED",
            "forcesTurbineTrip": False,
            "clearedByControllerReboot": True,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": "YAW_TOWER_NACELLE",
            "requiredWorkType": "CORRECTIVE",
            "inspectionRevealsRootCause": True,
        },
    },
    "rime-icing-rotor-imbalance": {
        "triggerConditions": {"maxAmbientTempC": 1.0, "minPrecipitationMmph": 0.2},
        "hiddenRootCause": {
            "subsystem": "ROTOR_BLADES_PITCH",
            "internalSummary": "Asymmetric rime ice buildup on blades produces drivetrain vibration mimicking mechanical bearing failure.",
        },
        "surfaceSymptom": {
            "subsystem": "DRIVETRAIN_GEARBOX",
            "alarmCode": "VIB-401",
            "severity": "CRITICAL",
            "scadaAlarmText": "EXCESSIVE ROTOR/DRIVETRAIN VIBRATION: PROTECTIVE TRIP",
            "forcesTurbineTrip": True,
            "clearedByControllerReboot": False,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": "ROTOR_BLADES_PITCH",
            "requiredWorkType": "OPERATIONAL_MITIGATION",
            "inspectionRevealsRootCause": True,
        },
    },
    "perimeter-intrusion-sabotage-chain": {
        "hiddenRootCause": {
            "subsystem": "CIVIL_ROAD_PAD",
            "internalSummary": "Coordinated perimeter breach advancing toward switchyard, BESS, or tower infrastructure.",
        },
        "surfaceSymptom": {
            "subsystem": "CIVIL_ROAD_PAD",
            "alarmCode": "SEC-401",
            "severity": "CRITICAL",
            "scadaAlarmText": "CORRELATED PERIMETER BREACH: INTRUDER ADVANCING ON SITE",
            "forcesTurbineTrip": False,
            "clearedByControllerReboot": False,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": "CIVIL_ROAD_PAD",
            "requiredWorkType": "EMERGENCY_RESCUE_RESPONSE",
            "inspectionRevealsRootCause": False,
        },
    },
}


def default_event_behavior(fm: dict[str, Any], body: str) -> dict[str, Any]:
    cat = fm["category"]
    sub_by_cat = {
        "WEATHER_CLIMATE": ("WEATHER_SITE", "OPERATIONAL_MITIGATION", "WX-201", "WARNING"),
        "ELECTRICAL_GRID": ("MV_FEEDER_SUBSTATION", "CORRECTIVE", "GRID-301", "CRITICAL"),
        "MECHANICAL_STRUCTURAL": ("DRIVETRAIN_GEARBOX", "CORRECTIVE", "MECH-301", "CRITICAL"),
        "ENVIRONMENTAL_HAZARDS": ("CIVIL_ROAD_PAD", "CIVIL_REPAIR", "ENV-301", "WARNING"),
        "SECURITY_COMMUNITY": ("CIVIL_ROAD_PAD", "EMERGENCY_RESCUE_RESPONSE", "SEC-210", "WARNING"),
        "OPERATIONS_LOGISTICS": ("CMS_ANCILLARY", "OPERATIONAL_MITIGATION", "OPS-201", "WARNING"),
        "OFFSHORE_MARINE": ("CIVIL_ROAD_PAD", "EMERGENCY_RESCUE_RESPONSE", "MAR-205", "WARNING"),
    }
    sub, wtype, fallback_code, sev = sub_by_cat[cat]
    alarm_code = extract_first_alarm_code(body, fallback_code)
    if "EMERGENCY" in body:
        sev = "EMERGENCY"
    elif "CRITICAL" in body:
        sev = "CRITICAL"
    return {
        "hiddenRootCause": {
            "subsystem": sub,
            "internalSummary": f"Event '{fm['eventId']}': {fm['displayName']}.",
        },
        "surfaceSymptom": {
            "subsystem": sub,
            "alarmCode": alarm_code,
            "severity": sev,
            "scadaAlarmText": fm["displayName"].upper()[:140],
            "forcesTurbineTrip": cat == "MECHANICAL_STRUCTURAL" and sev in ("CRITICAL", "EMERGENCY"),
            "clearedByControllerReboot": False,
        },
        "resolutionCriteria": {
            "requiredWorkOrderSubsystem": sub,
            "requiredWorkType": wtype,
            "inspectionRevealsRootCause": cat in ("MECHANICAL_STRUCTURAL", "ELECTRICAL_GRID"),
        },
    }


def extract_playtest_procedures(
    fm: dict[str, Any],
    spec_type: str,
    spec_id: str,
) -> list[dict[str, Any]]:
    raw = fm.get("playtestProcedures")
    if not raw:
        return []
    if not isinstance(raw, list):
        raise ValueError(f"{spec_id}: playtestProcedures must be a YAML list")
    out: list[dict[str, Any]] = []
    for entry in raw:
        if not isinstance(entry, dict):
            raise ValueError(f"{spec_id}: playtestProcedures entry must be a mapping")
        proc = dict(entry)
        proc["specType"] = spec_type
        proc["specId"] = spec_id
        out.append(proc)
    return out


def generate_events(collected_procedures: list[dict[str, Any]]) -> int:
    count = 0
    for md_path in sorted((CATALOG_DIR / "events").rglob("*.md")):
        if md_path.name.startswith("_"):
            continue
        fm, body = parse_md_spec(md_path)
        collected_procedures.extend(extract_playtest_procedures(fm, "EVENT", fm["eventId"]))
        rel_cat = md_path.parent.name
        out_dir = DATA_DIR / "events" / rel_cat
        out_dir.mkdir(parents=True, exist_ok=True)

        clues, insp = extract_clues(body)
        behavior = EVENT_BEHAVIOR_OVERRIDES.get(fm["eventId"], default_event_behavior(fm, body))

        doc: dict[str, Any] = {
            "schemaVersion": "0.3.0",
            "eventId": fm["eventId"],
            "displayName": fm["displayName"],
            "description": extract_section_summary(body),
            "category": fm["category"],
            "structure": fm["structure"],
            "scope": fm["scope"],
            "eligibleMaps": fm["eligibleMaps"],
            "excludedMaps": fm.get("excludedMaps", []),
            "stressWeight": float(fm["stressWeight"]),
            "zoneScope": fm["zoneScope"],
            "retriggerPolicy": fm["retriggerPolicy"],
            "cooldownGameDays": int(fm["cooldownGameDays"]),
            "triggers": fm["triggers"],
            "mapWeightOverrides": fm.get("mapWeightOverrides") or {},
            "chainsFrom": fm.get("chainsFrom", []),
            "chainsTo": fm.get("chainsTo", []),
            "hiddenRootCause": behavior["hiddenRootCause"],
            "surfaceSymptom": behavior["surfaceSymptom"],
            "corroboratingClues": clues,
            "inspectionClueTemplates": insp,
            "resolutionCriteria": behavior["resolutionCriteria"],
            "otHierarchyMapping": fm["otHierarchyMapping"],
            "engineReadiness": fm["engineReadiness"],
            "backlogDependencies": fm.get("backlogDependencies", []),
        }
        if "triggerConditions" in behavior:
            doc["triggerConditions"] = behavior["triggerConditions"]

        (out_dir / f"{fm['eventId']}.json").write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
        count += 1
    return count


def generate_wrenches(collected_procedures: list[dict[str, Any]]) -> int:
    count = 0
    for md_path in sorted((CATALOG_DIR / "wrenches").rglob("*.md")):
        if md_path.name.startswith("_"):
            continue
        fm, body = parse_md_spec(md_path)
        collected_procedures.extend(extract_playtest_procedures(fm, "WRENCH", fm["wrenchId"]))
        rel_cat = md_path.parent.name
        out_dir = DATA_DIR / "wrenches" / rel_cat
        out_dir.mkdir(parents=True, exist_ok=True)

        alarm_match = re.search(r"Alarms Emitted:\*\*\s*`([A-Z]{2,6}-[0-9]{3,4})`", body)
        alarm_code = alarm_match.group(1) if alarm_match else None
        sev = None
        if alarm_code:
            if "CRITICAL" in body:
                sev = "CRITICAL"
            elif "WARNING" in body:
                sev = "WARNING"
            else:
                sev = "INFO"

        doc = {
            "schemaVersion": "0.3.0",
            "wrenchId": fm["wrenchId"],
            "displayName": fm["displayName"],
            "description": extract_section_summary(body, 520),
            "category": fm["category"],
            "scope": fm["scope"],
            "eligibleMaps": fm["eligibleMaps"],
            "stressWeight": float(fm["stressWeight"]),
            "cooldownGameDays": int(fm["cooldownGameDays"]),
            "trigger": fm["trigger"],
            "targetSelection": fm["targetSelection"],
            "otHierarchyMapping": fm["otHierarchyMapping"],
            "remoteResetClears": bool(fm["remoteResetClears"]),
            "requiresPhysicalDispatch": bool(fm["requiresPhysicalDispatch"]),
            "surfaceAlarmCode": alarm_code,
            "surfaceAlarmSeverity": sev,
            "surfaceAlarmText": fm.get("surfaceAlarmText") or (fm["displayName"].upper()[:140] if alarm_code else None),
            "escalationChainsTo": fm.get("escalationChainsTo", []),
            "engineReadiness": fm["engineReadiness"],
            "backlogDependencies": fm.get("backlogDependencies", []),
        }
        (out_dir / f"{fm['wrenchId']}.json").write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
        count += 1
    return count


def write_playtest_manifest(procedures: list[dict[str, Any]]) -> None:
    PLAYTEST_MANIFEST_PATH.parent.mkdir(parents=True, exist_ok=True)
    procedures_sorted = sorted(
        procedures,
        key=lambda p: (p.get("specType", ""), p.get("specId", ""), p.get("procedureId", "")),
    )
    doc = {
        "schemaVersion": "0.1.0",
        "procedures": procedures_sorted,
    }
    PLAYTEST_MANIFEST_PATH.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")


def main() -> int:
    procedures: list[dict[str, Any]] = []
    m_cnt = generate_maps()
    e_cnt = generate_events(procedures)
    w_cnt = generate_wrenches(procedures)
    write_playtest_manifest(procedures)
    print(
        f"Generated {m_cnt} Maps, {e_cnt} Events, and {w_cnt} Wrenches under data/ "
        f"(and {len(procedures)} dev-only playtest procedure(s) in tests/fixtures/playtest-procedures.json)."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
