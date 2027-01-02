#!/usr/bin/env python3
"""
WindPark Schema, Preset, Skill, Catalog Parity & Chaos Firewall Validator.

Zero external dependencies (Python 3.10+ stdlib only) so it runs reliably
both offline in local workspaces (`uv run tools/schema-validator/validate.py`)
and in GitHub Actions CI.
"""

from __future__ import annotations

import importlib.util
import json
import re
import sys
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
SCHEMAS_DIR = REPO_ROOT / "schemas"
DATA_DIR = REPO_ROOT / "data"
CATALOG_DIR = REPO_ROOT / "docs" / "catalog"
SKILLS_DIR = REPO_ROOT / ".agents" / "skills"
DEMO_SCREENSHOTS_DIR = REPO_ROOT / "tools" / "demo-screenshots"

EXPECTED_DRAFT = "https://json-schema.org/draft/2020-12/schema"
FORBIDDEN_SCADA_TOKENS = (
    "chaos-engine.schema.json",
    "domain-internal.schema.json",
    "event.schema.json",
    "wrench.schema.json",
    "chaosInternal",
    "domainInternal",
    "trueRootCause",
    "pacingBudget",
    "causalGraphId",
    "publicSentimentScore",
    "eventTrackers",
    "wrenchHistory",
    "scenarioTrackers",
)


class ValidationErrorList:
    def __init__(self) -> None:
        self.errors: list[str] = []
        self.warnings: list[str] = []

    def add(self, msg: str) -> None:
        self.errors.append(msg)

    def add_warning(self, msg: str) -> None:
        self.warnings.append(msg)

    @property
    def ok(self) -> bool:
        return not self.errors


def load_json(path: Path, errs: ValidationErrorList) -> Any:
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except Exception as exc:
        errs.add(f"Invalid JSON in {path.relative_to(REPO_ROOT)}: {exc}")
        return None


def resolve_pointer(doc: Any, pointer: str) -> Any:
    if not pointer or pointer == "#":
        return doc
    if not pointer.startswith("#/"):
        raise KeyError(f"Unsupported JSON pointer: {pointer}")
    cur = doc
    for part in pointer[2:].split("/"):
        part = part.replace("~1", "/").replace("~0", "~")
        if isinstance(cur, dict) and part in cur:
            cur = cur[part]
        else:
            raise KeyError(f"Pointer segment '{part}' not found in '{pointer}'")
    return cur


def resolve_ref(
    ref: str,
    current_file: Path,
    schema_cache: dict[Path, Any],
) -> tuple[Any, Path]:
    if "#" in ref:
        file_part, frag = ref.split("#", 1)
        pointer = "#" + frag
    else:
        file_part, pointer = ref, "#"

    target_file = (current_file.parent / file_part).resolve() if file_part else current_file.resolve()
    if target_file not in schema_cache:
        raise FileNotFoundError(f"Referenced schema file not found: {ref} -> {target_file}")
    target_doc = schema_cache[target_file]
    return resolve_pointer(target_doc, pointer), target_file


def check_type(value: Any, expected_type: str) -> bool:
    if expected_type == "object":
        return isinstance(value, dict)
    if expected_type == "array":
        return isinstance(value, list)
    if expected_type == "string":
        return isinstance(value, str)
    if expected_type == "boolean":
        return isinstance(value, bool)
    if expected_type == "null":
        return value is None
    if expected_type == "integer":
        return isinstance(value, int) and not isinstance(value, bool)
    if expected_type == "number":
        return isinstance(value, (int, float)) and not isinstance(value, bool)
    return True


def validate_instance(
    instance: Any,
    schema: dict[str, Any],
    schema_file: Path,
    schema_cache: dict[Path, Any],
    path: str,
    errs: ValidationErrorList,
) -> None:
    if "$ref" in schema:
        try:
            resolved, next_file = resolve_ref(schema["$ref"], schema_file, schema_cache)
        except Exception as exc:
            errs.add(f"{path}: broken $ref '{schema['$ref']}': {exc}")
            return
        validate_instance(instance, resolved, next_file, schema_cache, path, errs)
        return

    if "oneOf" in schema:
        matches = 0
        for branch in schema["oneOf"]:
            branch_errs = ValidationErrorList()
            validate_instance(instance, branch, schema_file, schema_cache, path, branch_errs)
            if branch_errs.ok:
                matches += 1
        if matches != 1:
            errs.add(f"{path}: expected exactly 1 oneOf branch match, got {matches}")
        return

    if "const" in schema and instance != schema["const"]:
        errs.add(f"{path}: expected const {schema['const']!r}, got {instance!r}")

    if "enum" in schema and instance not in schema["enum"]:
        errs.add(f"{path}: value {instance!r} not in enum {schema['enum']}")

    if "type" in schema:
        expected = schema["type"]
        if isinstance(expected, list):
            if not any(check_type(instance, t) for t in expected):
                errs.add(f"{path}: expected one of types {expected}, got {type(instance).__name__}")
                return
        elif not check_type(instance, expected):
            errs.add(f"{path}: expected type '{expected}', got {type(instance).__name__}")
            return

    if isinstance(instance, str):
        if "minLength" in schema and len(instance) < schema["minLength"]:
            errs.add(f"{path}: string length {len(instance)} < minLength {schema['minLength']}")
        if "maxLength" in schema and len(instance) > schema["maxLength"]:
            errs.add(f"{path}: string length {len(instance)} > maxLength {schema['maxLength']}")
        if "pattern" in schema and not re.search(schema["pattern"], instance):
            errs.add(f"{path}: string {instance!r} does not match pattern {schema['pattern']!r}")

    if isinstance(instance, (int, float)) and not isinstance(instance, bool):
        if "minimum" in schema and instance < schema["minimum"]:
            errs.add(f"{path}: {instance} < minimum {schema['minimum']}")
        if "maximum" in schema and instance > schema["maximum"]:
            errs.add(f"{path}: {instance} > maximum {schema['maximum']}")
        if "exclusiveMinimum" in schema and instance <= schema["exclusiveMinimum"]:
            errs.add(f"{path}: {instance} <= exclusiveMinimum {schema['exclusiveMinimum']}")

    if isinstance(instance, list):
        if "minItems" in schema and len(instance) < schema["minItems"]:
            errs.add(f"{path}: array length {len(instance)} < minItems {schema['minItems']}")
        if "maxItems" in schema and len(instance) > schema["maxItems"]:
            errs.add(f"{path}: array length {len(instance)} > maxItems {schema['maxItems']}")
        if schema.get("uniqueItems"):
            seen = [json.dumps(x, sort_keys=True) for x in instance]
            if len(seen) != len(set(seen)):
                errs.add(f"{path}: array contains duplicate items")
        if "items" in schema:
            for idx, item in enumerate(instance):
                validate_instance(item, schema["items"], schema_file, schema_cache, f"{path}[{idx}]", errs)

    if isinstance(instance, dict):
        props = schema.get("properties", {})
        for req in schema.get("required", []):
            if req not in instance:
                errs.add(f"{path}: missing required property '{req}'")

        prop_names_schema = schema.get("propertyNames")
        addl = schema.get("additionalProperties", True)
        for key, val in instance.items():
            if isinstance(prop_names_schema, dict):
                validate_instance(key, prop_names_schema, schema_file, schema_cache, f"{path}[key:{key}]", errs)
            if key in props:
                validate_instance(val, props[key], schema_file, schema_cache, f"{path}.{key}", errs)
            elif addl is False:
                errs.add(f"{path}: unexpected additional property '{key}'")
            elif isinstance(addl, dict):
                validate_instance(val, addl, schema_file, schema_cache, f"{path}.{key}", errs)


def walk_refs(node: Any, file_path: Path, schema_cache: dict[Path, Any], errs: ValidationErrorList) -> None:
    if isinstance(node, dict):
        if "$ref" in node and isinstance(node["$ref"], str):
            try:
                resolve_ref(node["$ref"], file_path, schema_cache)
            except Exception as exc:
                errs.add(f"{file_path.relative_to(REPO_ROOT)}: unresolved $ref '{node['$ref']}': {exc}")
        for val in node.values():
            walk_refs(val, file_path, schema_cache, errs)
    elif isinstance(node, list):
        for item in node:
            walk_refs(item, file_path, schema_cache, errs)


def validate_schemas(errs: ValidationErrorList) -> dict[Path, Any]:
    schema_files = sorted(SCHEMAS_DIR.rglob("*.schema.json"))
    if not schema_files:
        errs.add("No *.schema.json files found under schemas/")
        return {}

    schema_cache: dict[Path, Any] = {}
    seen_ids: set[str] = set()

    for sf in schema_files:
        doc = load_json(sf, errs)
        if doc is None:
            continue
        schema_cache[sf.resolve()] = doc
        rel = sf.relative_to(REPO_ROOT)

        if doc.get("$schema") != EXPECTED_DRAFT:
            errs.add(f"{rel}: expected $schema='{EXPECTED_DRAFT}', got {doc.get('$schema')!r}")
        schema_id = doc.get("$id")
        if not isinstance(schema_id, str) or not schema_id:
            errs.add(f"{rel}: missing non-empty $id")
        elif schema_id in seen_ids:
            errs.add(f"{rel}: duplicate $id '{schema_id}'")
        else:
            seen_ids.add(schema_id)

    for sf, doc in schema_cache.items():
        walk_refs(doc, sf, schema_cache, errs)

    return schema_cache


def validate_chaos_firewall(schema_cache: dict[Path, Any], errs: ValidationErrorList) -> None:
    scada_path = (SCHEMAS_DIR / "runtime" / "scada-snapshot.schema.json").resolve()
    cmd_path = (SCHEMAS_DIR / "common" / "command-envelope.schema.json").resolve()
    chaos_path = (SCHEMAS_DIR / "domains" / "chaos-engine.schema.json").resolve()

    if scada_path in schema_cache:
        raw_text = scada_path.read_text(encoding="utf-8")
        scada_doc = schema_cache[scada_path]
        if scada_doc.get("additionalProperties") is not False:
            errs.add("Chaos Firewall: scada-snapshot.schema.json must set additionalProperties=false")
        for token in FORBIDDEN_SCADA_TOKENS:
            if token in raw_text:
                errs.add(f"Chaos Firewall violation: forbidden token '{token}' found in scada-snapshot.schema.json")
        owner_prop = (
            scada_doc.get("properties", {})
            .get("systemHealth", {})
            .get("items", {})
            .get("properties", {})
            .get("ownerEngine", {})
        )
        if "$ref" in owner_prop:
            try:
                owner_resolved, _ = resolve_ref(owner_prop["$ref"], scada_path, schema_cache)
                sys_health_owners = owner_resolved.get("enum", [])
            except Exception:
                sys_health_owners = []
        else:
            sys_health_owners = owner_prop.get("enum", [])
        if not sys_health_owners:
            errs.add("Chaos Firewall: scada-snapshot systemHealth.ownerEngine must resolve to a non-empty engine enum")
        elif "CHAOS_ENGINE" in sys_health_owners:
            errs.add("Chaos Firewall violation: CHAOS_ENGINE must not appear in scada-snapshot systemHealth.ownerEngine enum")
    else:
        errs.add("Chaos Firewall: scada-snapshot.schema.json missing")

    if cmd_path in schema_cache:
        target_enum = schema_cache[cmd_path].get("properties", {}).get("targetEngine", {}).get("enum", [])
        if "CHAOS_ENGINE" in target_enum:
            errs.add("Chaos Firewall violation: CHAOS_ENGINE must not appear in command-envelope targetEngine enum")

    if chaos_path in schema_cache:
        vis = chaos_path_vis = schema_cache[chaos_path].get("properties", {}).get("visibilityClassification", {}).get("const")
        if chaos_path_vis != "INTERNAL_ONLY":
            errs.add("Chaos Firewall violation: chaos-engine.schema.json must declare visibilityClassification const INTERNAL_ONLY")

    domain_internal_path = (SCHEMAS_DIR / "domains" / "domain-internal.schema.json").resolve()
    if domain_internal_path in schema_cache:
        dom_vis = schema_cache[domain_internal_path].get("properties", {}).get("visibilityClassification", {}).get("const")
        if dom_vis != "INTERNAL_ONLY":
            errs.add("Chaos Firewall violation: domain-internal.schema.json must declare visibilityClassification const INTERNAL_ONLY")


def validate_skills(errs: ValidationErrorList) -> int:
    if not SKILLS_DIR.exists():
        return 0
    skill_files = sorted(SKILLS_DIR.glob("schema-*/SKILL.md"))
    if not skill_files:
        return 0

    for sf in skill_files:
        text = sf.read_text(encoding="utf-8")
        rel = sf.relative_to(REPO_ROOT)
        fm_match = re.match(r"^---\r?\n(.*?)\r?\n---", text, flags=re.DOTALL)
        if not fm_match:
            errs.add(f"{rel}: missing YAML frontmatter")
            continue
        fm = fm_match.group(1)
        name_match = re.search(r"^name:\s*(\S+)\s*$", fm, flags=re.MULTILINE)
        desc_match = re.search(r"^description:\s*.+$", fm, flags=re.MULTILINE)
        if not name_match:
            errs.add(f"{rel}: missing 'name' in frontmatter")
        elif name_match.group(1) != sf.parent.name:
            errs.add(f"{rel}: frontmatter name '{name_match.group(1)}' != directory '{sf.parent.name}'")
        if not desc_match:
            errs.add(f"{rel}: missing 'description' in frontmatter")

        for ref_path in set(re.findall(r"`(schemas/[a-z0-9_./-]+\.schema\.json)`", text)):
            if not (REPO_ROOT / ref_path).exists():
                errs.add(f"{rel}: referenced schema '{ref_path}' does not exist")

    return len(skill_files)


def validate_presets(schema_cache: dict[Path, Any], errs: ValidationErrorList) -> int:
    count = 0
    turbine_ids: set[str] = set()
    map_ids: set[str] = set()
    event_ids: set[str] = set()
    wrench_ids: set[str] = set()

    turbine_schema_path = (SCHEMAS_DIR / "presets" / "turbine-model.schema.json").resolve()
    bess_schema_path = (SCHEMAS_DIR / "presets" / "bess-model.schema.json").resolve()
    map_schema_path = (SCHEMAS_DIR / "presets" / "map.schema.json").resolve()
    event_schema_path = (SCHEMAS_DIR / "presets" / "event.schema.json").resolve()
    wrench_schema_path = (SCHEMAS_DIR / "presets" / "wrench.schema.json").resolve()
    dispatch_schema_path = (SCHEMAS_DIR / "presets" / "dispatch-catalog.schema.json").resolve()
    upgrade_schema_path = (SCHEMAS_DIR / "presets" / "upgrade-catalog.schema.json").resolve()
    contract_schema_path = (SCHEMAS_DIR / "presets" / "contract-catalog.schema.json").resolve()
    msg_registry_schema_path = (SCHEMAS_DIR / "presets" / "message-registry.schema.json").resolve()
    msg_locale_schema_path = (SCHEMAS_DIR / "presets" / "message-locale.schema.json").resolve()

    # 1. Turbines
    turbine_docs: dict[str, dict[str, Any]] = {}
    for tf in sorted((DATA_DIR / "turbines").glob("*.json")):
        doc = load_json(tf, errs)
        if doc is None:
            continue
        count += 1
        rel = str(tf.relative_to(REPO_ROOT))
        validate_instance(doc, schema_cache[turbine_schema_path], turbine_schema_path, schema_cache, rel, errs)
        if isinstance(doc, dict):
            mid = doc.get("modelId")
            if isinstance(mid, str):
                turbine_ids.add(mid)
                turbine_docs[mid] = doc
            caps = doc.get("capabilities")
            if isinstance(caps, dict):
                arch = doc.get("archetype")
                if arch == "DIRECT_DRIVE_SYNCHRONOUS" and caps.get("hasOilDebrisMonitor"):
                    errs.add(f"{rel}: DIRECT_DRIVE_SYNCHRONOUS cannot set capabilities.hasOilDebrisMonitor=true")
                if caps.get("highWindRideThroughSupported"):
                    r_start = caps.get("hwrtRampStartMps")
                    r_end = caps.get("hwrtFinalCutOutMps")
                    if not isinstance(r_start, (int, float)) or not isinstance(r_end, (int, float)) or r_start >= r_end:
                        errs.add(f"{rel}: highWindRideThroughSupported=true requires hwrtRampStartMps < hwrtFinalCutOutMps")
                t_min = caps.get("ambientTempMinC")
                t_der = caps.get("ambientDerateStartC")
                t_max = caps.get("ambientTempMaxC")
                if isinstance(t_min, (int, float)) and isinstance(t_der, (int, float)) and isinstance(t_max, (int, float)):
                    if not (t_min < t_der < t_max):
                        errs.add(f"{rel}: ambient temp envelope must satisfy ambientTempMinC < ambientDerateStartC < ambientTempMaxC")
            if doc.get("archetype") == "DIRECT_DRIVE_SYNCHRONOUS" and "drivetrainGearbox" in doc.get("enabledSubsystems", []):
                errs.add(f"{rel}: DIRECT_DRIVE_SYNCHRONOUS turbine must not enable drivetrainGearbox")
            if not (doc.get("cutInWindSpeedMps", 0) < doc.get("ratedWindSpeedMps", 0) < doc.get("cutOutWindSpeedMps", 0)):
                errs.add(f"{rel}: wind speed thresholds must satisfy cutIn < rated < cutOut")
            if doc.get("reCutInWindSpeedMps", 999) >= doc.get("cutOutWindSpeedMps", 0):
                errs.add(f"{rel}: reCutInWindSpeedMps must be strictly less than cutOutWindSpeedMps")

    # 1B. BESS Rack Models (BL-177)
    bess_ids: set[str] = set()
    if (DATA_DIR / "bess").exists() and bess_schema_path in schema_cache:
        for bf in sorted((DATA_DIR / "bess").glob("*.json")):
            doc = load_json(bf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(bf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[bess_schema_path], bess_schema_path, schema_cache, rel, errs)
            if isinstance(doc, dict):
                bmid = doc.get("modelId")
                if isinstance(bmid, str):
                    if bmid != bf.stem:
                        errs.add(f"{rel}: modelId '{bmid}' must match filename stem '{bf.stem}'")
                    if bmid in bess_ids:
                        errs.add(f"{rel}: duplicate BESS modelId '{bmid}'")
                    bess_ids.add(bmid)

    # 2. Maps
    map_docs: list[tuple[str, dict[str, Any]]] = []
    if (DATA_DIR / "maps").exists():
        for mf in sorted((DATA_DIR / "maps").rglob("*.json")):
            doc = load_json(mf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(mf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[map_schema_path], map_schema_path, schema_cache, rel, errs)
            if isinstance(doc, dict):
                mid = doc.get("mapId")
                if isinstance(mid, str):
                    if mid in map_ids:
                        errs.add(f"{rel}: duplicate mapId '{mid}'")
                    map_ids.add(mid)
                map_docs.append((rel, doc))
                map_access_mode = doc.get("siteAccessMode", "ONSHORE")
                max_rotor_m = doc.get("maxRotorDiameterM")
                allow_mega = bool(doc.get("allowMegaTurbines", False))
                for avail_model in doc.get("availableTurbineModels", []):
                    if avail_model not in turbine_ids:
                        errs.add(f"{rel}: unknown availableTurbineModel '{avail_model}'")
                    else:
                        tdoc = turbine_docs[avail_model]
                        t_mode = tdoc.get("siteAccessMode", "ONSHORE")
                        if t_mode != map_access_mode:
                            errs.add(f"{rel}: availableTurbineModel '{avail_model}' siteAccessMode ({t_mode}) != map siteAccessMode ({map_access_mode})")
                        t_rotor = tdoc.get("rotorDiameterM", 0)
                        if max_rotor_m is not None and t_rotor > max_rotor_m:
                            errs.add(f"{rel}: availableTurbineModel '{avail_model}' rotorDiameterM ({t_rotor}m) exceeds map maxRotorDiameterM ({max_rotor_m}m)")
                        if (tdoc.get("sizeClass") == "MEGA_CLASS" or tdoc.get("requiredSubstationTier", 1) >= 4) and not allow_mega:
                            errs.add(f"{rel}: availableTurbineModel '{avail_model}' is MEGA_CLASS/Tier-4 but map allowMegaTurbines is false")
                for placement in doc.get("turbinePlacements", []):
                    tmid = placement.get("modelId")
                    if tmid not in turbine_ids:
                        errs.add(f"{rel}: unknown turbine placement modelId '{tmid}'")
                for avail_bess in doc.get("availableBessModels", []):
                    if bess_ids and avail_bess not in bess_ids:
                        errs.add(f"{rel}: unknown availableBessModel '{avail_bess}'")
                for bslot in doc.get("bessExpansionSlots", []):
                    dmid = bslot.get("defaultModelId")
                    if dmid is not None and bess_ids and dmid not in bess_ids:
                        errs.add(f"{rel}: unknown bessExpansionSlots defaultModelId '{dmid}'")
                if doc.get("startingTurbineCount") != len(doc.get("turbinePlacements", [])):
                    errs.add(f"{rel}: startingTurbineCount ({doc.get('startingTurbineCount')}) != turbinePlacements length ({len(doc.get('turbinePlacements', []))})")
    else:
        errs.add("Missing data/maps/ directory")

    # 3. Events
    event_docs: list[tuple[str, dict[str, Any]]] = []
    if (DATA_DIR / "events").exists():
        for ef in sorted((DATA_DIR / "events").rglob("*.json")):
            doc = load_json(ef, errs)
            if doc is None:
                continue
            count += 1
            rel = str(ef.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[event_schema_path], event_schema_path, schema_cache, rel, errs)
            if isinstance(doc, dict):
                eid = doc.get("eventId")
                if isinstance(eid, str):
                    if eid in event_ids:
                        errs.add(f"{rel}: duplicate eventId '{eid}'")
                    event_ids.add(eid)
                event_docs.append((rel, doc))
    else:
        errs.add("Missing data/events/ directory")

    # 4. Wrenches
    wrench_docs: list[tuple[str, dict[str, Any]]] = []
    if (DATA_DIR / "wrenches").exists():
        for wf in sorted((DATA_DIR / "wrenches").rglob("*.json")):
            doc = load_json(wf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(wf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[wrench_schema_path], wrench_schema_path, schema_cache, rel, errs)
            if isinstance(doc, dict):
                wid = doc.get("wrenchId")
                if isinstance(wid, str):
                    if wid in wrench_ids:
                        errs.add(f"{rel}: duplicate wrenchId '{wid}'")
                    wrench_ids.add(wid)
                wrench_docs.append((rel, doc))
    else:
        errs.add("Missing data/wrenches/ directory")

    # 5. Cross-reference checks across Maps, Events, and Wrenches
    for rel, doc in event_docs:
        for m in doc.get("eligibleMaps", []):
            if m != "ALL" and m not in map_ids:
                errs.add(f"{rel}: unknown eligibleMap '{m}'")
        for m in doc.get("excludedMaps", []):
            if m not in map_ids:
                errs.add(f"{rel}: unknown excludedMap '{m}'")
        for m in (doc.get("mapWeightOverrides") or {}).keys():
            if m not in map_ids:
                errs.add(f"{rel}: unknown mapWeightOverrides key '{m}'")
        for src in doc.get("chainsFrom", []):
            if src not in event_ids and src not in wrench_ids:
                errs.add(f"{rel}: unknown chainsFrom '{src}'")
        for dst in doc.get("chainsTo", []):
            if dst not in event_ids:
                errs.add(f"{rel}: unknown chainsTo '{dst}'")

    for rel, doc in wrench_docs:
        for m in doc.get("eligibleMaps", []):
            if m != "ALL" and m not in map_ids:
                errs.add(f"{rel}: unknown eligibleMap '{m}'")
        for dst in doc.get("escalationChainsTo", []):
            if dst not in event_ids:
                errs.add(f"{rel}: unknown escalationChainsTo '{dst}'")

    # 6. Markdown-to-JSON catalog 1:1 parity check (docs/catalog/ <-> data/)
    if CATALOG_DIR.exists():
        md_maps = {p.stem for p in (CATALOG_DIR / "maps").glob("*.md") if not p.name.startswith("_")}
        md_events = {p.stem for p in (CATALOG_DIR / "events").rglob("*.md") if not p.name.startswith("_")}
        md_wrenches = {p.stem for p in (CATALOG_DIR / "wrenches").rglob("*.md") if not p.name.startswith("_")}
        if md_maps != map_ids:
            errs.add(f"Catalog parity mismatch for Maps: missing_json={sorted(md_maps - map_ids)}, extra_json={sorted(map_ids - md_maps)}")
        if md_events != event_ids:
            errs.add(f"Catalog parity mismatch for Events: missing_json={sorted(md_events - event_ids)}, extra_json={sorted(event_ids - md_events)}")
        if md_wrenches != wrench_ids:
            errs.add(f"Catalog parity mismatch for Wrenches: missing_json={sorted(md_wrenches - wrench_ids)}, extra_json={sorted(wrench_ids - md_wrenches)}")

    # 7. Dispatch catalog
    if (DATA_DIR / "dispatch").exists() and dispatch_schema_path in schema_cache:
        for df in sorted((DATA_DIR / "dispatch").glob("*.json")):
            doc = load_json(df, errs)
            if doc is None:
                continue
            count += 1
            rel = str(df.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[dispatch_schema_path], dispatch_schema_path, schema_cache, rel, errs)

    # 7b. Construction & Upgrade catalog (BL-100)
    if (DATA_DIR / "upgrades").exists() and upgrade_schema_path in schema_cache:
        for uf in sorted((DATA_DIR / "upgrades").glob("*.json")):
            raw_text = uf.read_text(encoding="utf-8")
            doc = load_json(uf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(uf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[upgrade_schema_path], upgrade_schema_path, schema_cache, rel, errs)
            for token in FORBIDDEN_SCADA_TOKENS:
                if token in raw_text:
                    errs.add(f"Chaos Firewall violation: forbidden token '{token}' found in {rel}")
            if isinstance(doc, dict):
                seen_upg: set[str] = set()
                for item in doc.get("items", []):
                    if isinstance(item, dict):
                        uid = item.get("id")
                        if isinstance(uid, str):
                            if uid in seen_upg:
                                errs.add(f"{rel}: duplicate upgrade catalog id '{uid}'")
                            seen_upg.add(uid)

    # 7c. Contracts, Grants & Awards catalog (BL-108)
    if (DATA_DIR / "contracts").exists() and contract_schema_path in schema_cache:
        for cf in sorted((DATA_DIR / "contracts").glob("*.json")):
            raw_text = cf.read_text(encoding="utf-8")
            doc = load_json(cf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(cf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[contract_schema_path], contract_schema_path, schema_cache, rel, errs)
            for token in FORBIDDEN_SCADA_TOKENS:
                if token in raw_text:
                    errs.add(f"Chaos Firewall violation: forbidden token '{token}' found in {rel}")
            if isinstance(doc, dict):
                seen_cid: set[str] = set()
                for item in doc.get("items", []):
                    if isinstance(item, dict):
                        cid = item.get("contractId")
                        if isinstance(cid, str):
                            if cid in seen_cid:
                                errs.add(f"{rel}: duplicate contract catalog id '{cid}'")
                            seen_cid.add(cid)

    # 7d. Domain-sharded Message Registry & Non-Default Locale Overlays (BL-184)
    registry_dir = DATA_DIR / "messages" / "registry"
    if registry_dir.exists() and msg_registry_schema_path in schema_cache:
        seen_msg_ids: set[str] = set()
        for rf in sorted(registry_dir.glob("*.json")):
            raw_text = rf.read_text(encoding="utf-8")
            doc = load_json(rf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(rf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[msg_registry_schema_path], msg_registry_schema_path, schema_cache, rel, errs)
            for token in FORBIDDEN_SCADA_TOKENS:
                if token in raw_text:
                    errs.add(f"Chaos Firewall violation: forbidden token '{token}' found in {rel}")
            if isinstance(doc, dict):
                shard = doc.get("domainShard")
                if isinstance(shard, str) and shard != rf.stem:
                    errs.add(f"{rel}: domainShard '{shard}' must match filename stem '{rf.stem}'")
                for entry in doc.get("entries", []):
                    if isinstance(entry, dict):
                        mid = entry.get("messageId")
                        if isinstance(mid, str):
                            if mid in seen_msg_ids:
                                errs.add(f"{rel}: duplicate messageId '{mid}' across message registry shards")
                            seen_msg_ids.add(mid)

    locales_dir = DATA_DIR / "messages" / "locales"
    if locales_dir.exists() and msg_locale_schema_path in schema_cache:
        if (locales_dir / "en-US").exists():
            errs.add("data/messages/locales/en-US must not exist in Git; en-US lives solely in data/messages/registry/*.json")
        for lf in sorted(locales_dir.rglob("*.json")):
            raw_text = lf.read_text(encoding="utf-8")
            doc = load_json(lf, errs)
            if doc is None:
                continue
            count += 1
            rel = str(lf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[msg_locale_schema_path], msg_locale_schema_path, schema_cache, rel, errs)
            for token in FORBIDDEN_SCADA_TOKENS:
                if token in raw_text:
                    errs.add(f"Chaos Firewall violation: forbidden token '{token}' found in {rel}")

    # 8. Strict release boundary: demo scenarios/manifests and dev playtest scripts must NEVER live under data/
    if DATA_DIR.exists():
        for data_item in DATA_DIR.rglob("*"):
            rel_lower = str(data_item.relative_to(DATA_DIR)).replace("\\", "/").lower()
            if (
                rel_lower.startswith("demo/")
                or rel_lower == "demo"
                or "demo-screenshot" in rel_lower
                or "demo-save" in rel_lower
                or "screenshot-manifest" in rel_lower
                or "playtest-procedure" in rel_lower
            ):
                errs.add(
                    f"Release boundary violation: '{data_item.relative_to(REPO_ROOT)}' must live under "
                    f"tools/demo-screenshots/ or tests/fixtures/ (never data/) so dev assets are never packaged into releases"
                )
            if data_item.is_file() and data_item.suffix.lower() == ".json" and "playtestProcedures" in data_item.read_text(encoding="utf-8", errors="replace"):
                errs.add(
                    f"Release boundary violation: '{data_item.relative_to(REPO_ROOT)}' contains 'playtestProcedures' "
                    f"(must be stripped by generate_presets.py into tests/fixtures/playtest-procedures.json)"
                )

    # 9. Dev-tooling Demo Scenarios & Screenshot Manifests (tools/demo-screenshots/)
    validate_demo_screenshots(schema_cache, map_ids, turbine_ids, errs)

    # 10. Dev-only Playtest Procedures Manifest (tests/fixtures/playtest-procedures.json)
    validate_playtest_procedures(schema_cache, map_ids, event_ids, wrench_ids, errs)

    return count


def validate_playtest_procedures(
    schema_cache: dict[Path, Any],
    map_ids: set[str],
    event_ids: set[str],
    wrench_ids: set[str],
    errs: ValidationErrorList,
) -> None:
    manifest_path = REPO_ROOT / "tests" / "fixtures" / "playtest-procedures.json"
    schema_path = (SCHEMAS_DIR / "dev" / "playtest-procedures.schema.json").resolve()
    if not manifest_path.exists() or schema_path not in schema_cache:
        return

    doc = load_json(manifest_path, errs)
    if doc is None:
        return
    rel = str(manifest_path.relative_to(REPO_ROOT))
    validate_instance(doc, schema_cache[schema_path], schema_path, schema_cache, rel, errs)

    if isinstance(doc, dict):
        seen_ids: set[str] = set()
        for idx, proc in enumerate(doc.get("procedures", [])):
            if not isinstance(proc, dict):
                continue
            pp = f"{rel}.procedures[{idx}]"
            pid = proc.get("procedureId")
            if isinstance(pid, str):
                if pid in seen_ids:
                    errs.add(f"{pp}: duplicate procedureId '{pid}'")
                seen_ids.add(pid)
            stype = proc.get("specType")
            sid = proc.get("specId")
            if stype == "EVENT" and isinstance(sid, str) and sid not in event_ids:
                errs.add(f"{pp}: unknown EVENT specId '{sid}'")
            elif stype == "WRENCH" and isinstance(sid, str) and sid not in wrench_ids:
                errs.add(f"{pp}: unknown WRENCH specId '{sid}'")
            setup = proc.get("setup")
            if isinstance(setup, dict):
                mid = setup.get("mapId")
                if isinstance(mid, str) and map_ids and mid not in map_ids:
                    errs.add(f"{pp}.setup: unknown mapId '{mid}'")


def validate_demo_screenshots(
    schema_cache: dict[Path, Any],
    map_ids: set[str],
    turbine_ids: set[str],
    errs: ValidationErrorList,
) -> None:
    if not DEMO_SCREENSHOTS_DIR.exists():
        return

    scenario_schema_path = (SCHEMAS_DIR / "presets" / "demo-scenario.schema.json").resolve()
    manifest_schema_path = (SCHEMAS_DIR / "presets" / "screenshot-manifest.schema.json").resolve()
    scenario_ids: set[str] = set()

    scenarios_dir = DEMO_SCREENSHOTS_DIR / "scenarios"
    if scenarios_dir.exists() and scenario_schema_path in schema_cache:
        for sf in sorted(scenarios_dir.glob("*.json")):
            doc = load_json(sf, errs)
            if doc is None:
                continue
            rel = str(sf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[scenario_schema_path], scenario_schema_path, schema_cache, rel, errs)
            if isinstance(doc, dict):
                sid = doc.get("scenarioId")
                if isinstance(sid, str):
                    if sid != sf.stem:
                        errs.add(f"{rel}: scenarioId '{sid}' must match filename stem '{sf.stem}'")
                    if sid in scenario_ids:
                        errs.add(f"{rel}: duplicate scenarioId '{sid}'")
                    scenario_ids.add(sid)
                mid = doc.get("mapId")
                if isinstance(mid, str) and map_ids and mid not in map_ids:
                    errs.add(f"{rel}: unknown mapId '{mid}'")
                for idx, action in enumerate(doc.get("actions", [])):
                    if isinstance(action, dict):
                        model_id = action.get("modelId")
                        if isinstance(model_id, str) and turbine_ids and model_id not in turbine_ids:
                            errs.add(f"{rel}.actions[{idx}]: unknown modelId '{model_id}'")

    manifests_dir = DEMO_SCREENSHOTS_DIR / "manifests"
    if manifests_dir.exists() and manifest_schema_path in schema_cache:
        seen_manifest_ids: set[str] = set()
        seen_shot_ids: set[str] = set()
        seen_outputs: set[str] = set()
        seen_readme_outputs: set[str] = set()
        for mf in sorted(manifests_dir.glob("*.json")):
            raw_text = mf.read_text(encoding="utf-8")
            doc = load_json(mf, errs)
            if doc is None:
                continue
            rel = str(mf.relative_to(REPO_ROOT))
            validate_instance(doc, schema_cache[manifest_schema_path], manifest_schema_path, schema_cache, rel, errs)
            for token in FORBIDDEN_SCADA_TOKENS:
                if token in raw_text:
                    errs.add(f"Chaos Firewall violation: forbidden token '{token}' found in {rel}")
            if isinstance(doc, dict):
                man_id = doc.get("manifestId")
                if isinstance(man_id, str):
                    if man_id in seen_manifest_ids:
                        errs.add(f"{rel}: duplicate manifestId '{man_id}'")
                    seen_manifest_ids.add(man_id)
                for idx, shot in enumerate(doc.get("shots", [])):
                    if not isinstance(shot, dict):
                        continue
                    sp = f"{rel}.shots[{idx}]"
                    shot_id = shot.get("id")
                    if isinstance(shot_id, str):
                        if shot_id in seen_shot_ids:
                            errs.add(f"{sp}: duplicate shot id '{shot_id}' across manifests")
                        seen_shot_ids.add(shot_id)
                    demo_sid = shot.get("demoScenarioId")
                    if isinstance(demo_sid, str) and scenario_ids and demo_sid not in scenario_ids:
                        errs.add(f"{sp}: unknown demoScenarioId '{demo_sid}'")
                    cat = shot.get("categoryFolder", "")
                    fname = shot.get("filename", "")
                    if ".." in cat.split("/"):
                        errs.add(f"{sp}: categoryFolder must not contain '..'")
                    out_key = f"{cat.strip('/')}/{fname}".lower()
                    if out_key in seen_outputs:
                        errs.add(f"{sp}: duplicate output path '{out_key}' across manifests")
                    seen_outputs.add(out_key)
                    target_kind = shot.get("targetKind")
                    if target_kind == "DIALOG" and not shot.get("dialogKey"):
                        errs.add(f"{sp}: targetKind='DIALOG' requires dialogKey")
                    if target_kind == "ELEMENT" and not shot.get("elementName"):
                        errs.add(f"{sp}: targetKind='ELEMENT' requires elementName")
                    readme_path = shot.get("readmeOutputPath")
                    if isinstance(readme_path, str):
                        rk = readme_path.lower()
                        if rk in seen_readme_outputs:
                            errs.add(f"{sp}: duplicate readmeOutputPath '{readme_path}'")
                        seen_readme_outputs.add(rk)


def validate_backlog_pruning(errs: ValidationErrorList, max_complete: int = 25) -> None:
    backlog_cli_path = REPO_ROOT / "tools" / "backlog" / "backlog.py"
    backlog_specs_dir = REPO_ROOT / "docs" / "backlog"
    if backlog_cli_path.exists() and backlog_specs_dir.exists():
        spec = importlib.util.spec_from_file_location("windpark_backlog_cli", backlog_cli_path)
        if spec is None or spec.loader is None:
            errs.add(f"Unable to load backlog validator at {backlog_cli_path.relative_to(REPO_ROOT)}")
            return
        mod = importlib.util.module_from_spec(spec)
        sys.modules[spec.name] = mod
        spec.loader.exec_module(mod)
        for err in mod.validate_backlog(REPO_ROOT, max_complete_override=max_complete):
            errs.add(f"Backlog: {err}")
        return

    backlog_path = REPO_ROOT / "BACKLOG.md"
    if not backlog_path.exists():
        return
    text = backlog_path.read_text(encoding="utf-8")
    m = re.search(r"^##\s+(?:✅\s+)?Complete\s*$", text, re.MULTILINE)
    if not m:
        errs.add("BACKLOG.md: missing '## ✅ Complete' section")
        return
    complete_body = text[m.end() :]
    complete_cards = re.findall(r"^###\s+", complete_body, re.MULTILINE)
    if len(complete_cards) > max_complete:
        errs.add(
            f"BACKLOG.md: '## ✅ Complete' has {len(complete_cards)} items (max {max_complete}). "
            f"Run: uv run tools/backlog/backlog.py prune"
        )


CS_WARN_LINES = 2000
CS_HARD_MAX_LINES = 2200
CS_BASELINE_WARN_CAPS: dict[str, int] = {}
CODEBASE_MAP_WARN_BYTES = 10 * 1024
LOCAL_RULES_WARN_BYTES = 18 * 1024
LOCAL_SKILL_WARN_BYTES = 15 * 1024


def _expand_map_path(raw: str) -> list[str]:
    candidates = [raw]
    if raw.endswith(".xaml(.cs)"):
        base = raw[: -len("(.cs)")]
        candidates = [base, f"{base}.cs"]
    expanded: list[str] = []
    for cand in candidates:
        m = re.search(r"\{([^{}]+)\}", cand)
        if m:
            prefix, suffix = cand[: m.start()], cand[m.end() :]
            for part in m.group(1).split(","):
                expanded.append(f"{prefix}{part.strip()}{suffix}")
        else:
            expanded.append(cand)
    return expanded


def validate_codebase_map(errs: ValidationErrorList) -> int:
    map_path = REPO_ROOT / "docs" / "dev" / "CODEBASE_MAP.md"
    if not map_path.exists():
        return 0
    raw_bytes = map_path.read_bytes()
    if len(raw_bytes) > CODEBASE_MAP_WARN_BYTES:
        errs.add_warning(
            f"docs/dev/CODEBASE_MAP.md is {len(raw_bytes) / 1024.0:.1f} KB (soft budget {CODEBASE_MAP_WARN_BYTES // 1024} KB). "
            "Keep it a compact entry-point map rather than a full directory listing."
        )
    text = raw_bytes.decode("utf-8")
    # Strip fenced code blocks so CLI command examples aren't treated as file paths.
    prose = re.sub(r"```.*?```", "", text, flags=re.DOTALL)
    tokens = re.findall(r"`([^`\r\n]+)`", prose)
    path_prefixes = ("src/", "schemas/", "docs/", "data/", "tools/", "tests/")
    exact_files = {"BACKLOG.md", "CONTRIBUTING.md", "README.md", "SECURITY.md"}

    checked = 0
    for token in tokens:
        t = token.strip()
        if " " in t:
            continue
        if not (t.startswith(path_prefixes) or t in exact_files):
            continue
        for candidate in _expand_map_path(t):
            checked += 1
            if "*" in candidate:
                if not any(REPO_ROOT.glob(candidate)):
                    errs.add(f"docs/dev/CODEBASE_MAP.md: glob '{candidate}' matched no files")
            else:
                target = REPO_ROOT / candidate.rstrip("/")
                if not target.exists():
                    errs.add(f"docs/dev/CODEBASE_MAP.md: referenced path '{candidate}' does not exist")
    return checked


def validate_efficiency_budgets(errs: ValidationErrorList) -> None:
    src_dir = REPO_ROOT / "src"
    if src_dir.exists():
        for cs_file in sorted(src_dir.rglob("*.cs")):
            parts_lower = {p.lower() for p in cs_file.parts}
            if "bin" in parts_lower or "obj" in parts_lower:
                continue
            rel = cs_file.relative_to(REPO_ROOT).as_posix()
            line_count = len(cs_file.read_text(encoding="utf-8", errors="replace").splitlines())
            if line_count > CS_HARD_MAX_LINES:
                errs.add(
                    f"File-size ceiling exceeded: {rel} has {line_count} lines (hard max {CS_HARD_MAX_LINES}). "
                    "Split into coarse partial class files (~800-1,500 lines each) without adding unnecessary abstractions."
                )
            else:
                warn_cap = CS_BASELINE_WARN_CAPS.get(rel, CS_WARN_LINES)
                if line_count > warn_cap:
                    errs.add_warning(
                        f"{rel} has {line_count} lines (soft cap {warn_cap}). "
                        "Consider a coarse partial class split before it grows further."
                    )

    # Local-only context size budgets (skipped automatically in CI where local agent config is excluded).
    agents_md = REPO_ROOT / "AGENTS.md"
    rules_dir = REPO_ROOT / ".agents" / "rules"
    if agents_md.exists() or rules_dir.exists():
        total_rule_bytes = agents_md.stat().st_size if agents_md.exists() else 0
        if rules_dir.exists():
            for rf in rules_dir.glob("*.md"):
                total_rule_bytes += rf.stat().st_size
        if total_rule_bytes > LOCAL_RULES_WARN_BYTES:
            errs.add_warning(
                f"Always-on local rules total {total_rule_bytes / 1024.0:.1f} KB "
                f"(soft budget {LOCAL_RULES_WARN_BYTES // 1024} KB). Move detailed reference prose to on-demand skills."
            )

    if SKILLS_DIR.exists():
        for sf in sorted(SKILLS_DIR.glob("*/SKILL.md")):
            size_bytes = sf.stat().st_size
            if size_bytes > LOCAL_SKILL_WARN_BYTES:
                rel = sf.relative_to(REPO_ROOT).as_posix()
                errs.add_warning(
                    f"{rel} is {size_bytes / 1024.0:.1f} KB (soft budget {LOCAL_SKILL_WARN_BYTES // 1024} KB). "
                    "Move deep topic tables into on-demand references/."
                )


def validate_messages_codegen(errs: ValidationErrorList) -> None:
    msg_cli_path = REPO_ROOT / "tools" / "messages" / "messages.py"
    if not msg_cli_path.exists():
        return
    spec = importlib.util.spec_from_file_location("windpark_messages_cli", msg_cli_path)
    if spec is None or spec.loader is None:
        errs.add(f"Unable to load message CLI validator at {msg_cli_path.relative_to(REPO_ROOT)}")
        return
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    for err in mod.validate_all(REPO_ROOT):
        errs.add(f"Messages: {err}")
    ok, drift = mod.generate_outputs(check_only=True)
    if not ok:
        for d in drift:
            errs.add(f"Messages codegen: {d}")


def main() -> int:
    errs = ValidationErrorList()
    schema_cache = validate_schemas(errs)
    validate_chaos_firewall(schema_cache, errs)
    skill_count = validate_skills(errs)
    preset_count = validate_presets(schema_cache, errs) if schema_cache else 0
    validate_messages_codegen(errs)
    validate_backlog_pruning(errs)
    map_links_checked = validate_codebase_map(errs)
    validate_efficiency_budgets(errs)

    if errs.warnings:
        for w in errs.warnings:
            print(f"  [WARN] {w}")

    if not errs.ok:
        print("WindPark validation FAILED:")
        for e in errs.errors:
            print(f"  [ERROR] {e}")
        return 1

    skills_summary = f", {skill_count} schema skills" if skill_count else ""
    map_summary = f", {map_links_checked} CODEBASE_MAP paths OK" if map_links_checked else ""
    print(
        f"WindPark validation PASSED: "
        f"{len(schema_cache)} schemas{skills_summary}, "
        f"{preset_count} data presets (1:1 docs/catalog parity){map_summary}, Chaos Visibility Firewall OK."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
