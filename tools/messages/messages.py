#!/usr/bin/env python3
"""
WindPark Domain-Sharded Message Registry, Validator & Partial C# Emitter CLI (BL-184).

Zero external dependencies (Python 3.10+ stdlib only).

Commands:
    uv run tools/messages/messages.py search "<term>"
    uv run tools/messages/messages.py show <MESSAGE_ID>
    uv run tools/messages/messages.py generate [--check]
    uv run tools/messages/messages.py export-locale en-US [--out <dir>]
    uv run tools/messages/messages.py validate
    uv run tools/messages/messages.py audit-unused
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
REGISTRY_DIR = REPO_ROOT / "data" / "messages" / "registry"
LOCALES_DIR = REPO_ROOT / "data" / "messages" / "locales"
INDEX_MD_PATH = REPO_ROOT / "data" / "messages" / "INDEX.md"
GENERATED_CS_DIR = REPO_ROOT / "src" / "contracts" / "Common" / "Generated"

SHARD_SPECS: dict[str, dict[str, Any]] = {
    "turbine": {
        "class_suffix": "Turbine",
        "prefixes": ("TURB",),
        "owners": ("TURBINE_SUBSYSTEMS",),
    },
    "plant-bess-grid": {
        "class_suffix": "PlantBessGrid",
        "prefixes": ("PLANT",),
        "owners": ("PLANT_BESS_GRID",),
    },
    "weather-site": {
        "class_suffix": "WeatherSite",
        "prefixes": ("WX",),
        "owners": ("WEATHER_SITE",),
    },
    "work-emergency": {
        "class_suffix": "WorkEmergency",
        "prefixes": ("WORK",),
        "owners": ("WORK_FLEET_EMERGENCY",),
    },
    "sensor-oem-turbine": {
        "class_suffix": "SensorOemTurbine",
        "prefixes": ("OEM",),
        "owners": ("TURBINE_SUBSYSTEMS",),
    },
    "sensor-oem-plant-site": {
        "class_suffix": "SensorOemPlantSite",
        "prefixes": ("OEM", "USR"),
        "owners": ("PLANT_BESS_GRID", "WEATHER_SITE"),
    },
    "session-ui": {
        "class_suffix": "SessionUi",
        "prefixes": ("UI", "SYS"),
        "owners": (),
    },
}

CHANNEL_PREFIX_MAP: dict[str, str] = {
    "ALERT": "ALT",
    "MESSAGE": "MSG",
    "NOTICE": "NTC",
}

ALLOWED_MULTI_SEVERITY_CODES = frozenset({
    "YAW-105",
    "EXP-101",
    "EXP-103",
    "WO-106",
    "BRAKE-201",
    "MAINT-104",
    "EVT-000",
    "USR-000",
})

TOKEN_RE = re.compile(r"\{(@?[A-Za-z0-9_.-]+)(?::([A-Za-z0-9_.-]+))?\}")
MESSAGE_ID_RE = re.compile(r"^(ALT|MSG|NTC)_(TURB|PLANT|WX|WORK|OEM|USR|UI|SYS)_[A-Z0-9_]{2,56}$")
PLURAL_KEYS = ("zero", "one", "two", "few", "many", "other")


def load_all_shards() -> tuple[dict[str, dict[str, Any]], list[str]]:
    errors: list[str] = []
    shards: dict[str, dict[str, Any]] = {}
    if not REGISTRY_DIR.exists():
        errors.append(f"Missing registry directory: {REGISTRY_DIR.relative_to(REPO_ROOT)}")
        return shards, errors

    for shard_name in SHARD_SPECS:
        path = REGISTRY_DIR / f"{shard_name}.json"
        if not path.exists():
            errors.append(f"Missing required registry shard: {path.relative_to(REPO_ROOT)}")
            continue
        try:
            shards[shard_name] = json.loads(path.read_text(encoding="utf-8"))
        except Exception as exc:
            errors.append(f"Invalid JSON in {path.relative_to(REPO_ROOT)}: {exc}")

    for extra in sorted(REGISTRY_DIR.glob("*.json")):
        if extra.stem not in SHARD_SPECS:
            errors.append(f"Unexpected registry shard file: {extra.relative_to(REPO_ROOT)}")

    return shards, errors


def extract_template_strings(tpl: Any) -> list[str]:
    if tpl is None:
        return []
    if isinstance(tpl, str):
        return [tpl]
    if isinstance(tpl, dict):
        return [tpl[k] for k in PLURAL_KEYS if isinstance(tpl.get(k), str)]
    return []


def extract_tokens(text: str) -> tuple[set[str], set[str], list[str]]:
    """Returns (param_tokens, term_or_loc_tokens, syntax_errors)."""
    params: set[str] = set()
    terms: set[str] = set()
    syntax_errs: list[str] = []

    # Check balanced braces (disallow recursive / nested braces)
    depth = 0
    for ch in text:
        if ch == "{":
            depth += 1
            if depth > 1:
                syntax_errs.append(f"Nested/recursive braces are forbidden in template: {text!r}")
                break
        elif ch == "}":
            depth -= 1
            if depth < 0:
                syntax_errs.append(f"Unmatched '}}' in template: {text!r}")
                break
    if depth != 0 and not syntax_errs:
        syntax_errs.append(f"Unclosed '{{' in template: {text!r}")

    for m in TOKEN_RE.finditer(text):
        raw_name = m.group(1)
        if raw_name.startswith("@"):
            terms.add(raw_name[1:])
        else:
            params.add(raw_name)

    return params, terms, syntax_errs


def validate_all(root: Path = REPO_ROOT) -> list[str]:
    global REPO_ROOT, REGISTRY_DIR, LOCALES_DIR, INDEX_MD_PATH, GENERATED_CS_DIR
    if root != REPO_ROOT:
        REPO_ROOT = root
        REGISTRY_DIR = root / "data" / "messages" / "registry"
        LOCALES_DIR = root / "data" / "messages" / "locales"
        INDEX_MD_PATH = root / "data" / "messages" / "INDEX.md"
        GENERATED_CS_DIR = root / "src" / "contracts" / "Common" / "Generated"

    shards, errors = load_all_shards()
    if errors:
        return errors

    all_terms: set[str] = set()
    for doc in shards.values():
        terms = doc.get("localeTerms") or {}
        if isinstance(terms, dict):
            all_terms.update(terms.keys())

    entries_by_id: dict[str, tuple[str, dict[str, Any]]] = {}
    severities_by_code: dict[str, set[str]] = {}

    for shard_name, spec in SHARD_SPECS.items():
        doc = shards[shard_name]
        rel = f"data/messages/registry/{shard_name}.json"

        if doc.get("domainShard") != shard_name:
            errors.append(f"{rel}: domainShard {doc.get('domainShard')!r} != {shard_name!r}")
        if doc.get("csharpClassSuffix") != spec["class_suffix"]:
            errors.append(f"{rel}: csharpClassSuffix {doc.get('csharpClassSuffix')!r} != {spec['class_suffix']!r}")
        if tuple(doc.get("allowedPrefixes", ())) != spec["prefixes"]:
            errors.append(f"{rel}: allowedPrefixes {doc.get('allowedPrefixes')!r} != {list(spec['prefixes'])!r}")
        if tuple(doc.get("ownerEngines", ())) != spec["owners"]:
            errors.append(f"{rel}: ownerEngines {doc.get('ownerEngines')!r} != {list(spec['owners'])!r}")

        for idx, entry in enumerate(doc.get("entries", [])):
            ep = f"{rel}.entries[{idx}]"
            mid = entry.get("messageId", "")
            channel = entry.get("channel", "")

            if not MESSAGE_ID_RE.match(mid):
                errors.append(f"{ep}: invalid messageId '{mid}'")
                continue

            parts = mid.split("_", 2)
            ch_prefix, dom_prefix = parts[0], parts[1]
            if CHANNEL_PREFIX_MAP.get(channel) != ch_prefix:
                errors.append(f"{ep}: messageId '{mid}' prefix '{ch_prefix}' mismatches channel '{channel}'")
            if dom_prefix not in spec["prefixes"]:
                errors.append(f"{ep}: messageId '{mid}' domain '{dom_prefix}' not in shard allowedPrefixes {spec['prefixes']}")

            if mid in entries_by_id:
                prev_shard = entries_by_id[mid][0]
                errors.append(f"{ep}: duplicate messageId '{mid}' (already in {prev_shard})")
            else:
                entries_by_id[mid] = (shard_name, entry)

            # Channel facet defaults check
            has_alert = entry.get("alertDefaults") is not None
            has_msg = entry.get("messageDefaults") is not None
            has_ntc = entry.get("noticeDefaults") is not None
            if channel == "ALERT":
                if not has_alert or has_msg or has_ntc:
                    errors.append(f"{ep} ({mid}): ALERT entries require alertDefaults only")
                else:
                    ad = entry["alertDefaults"]
                    code = ad.get("alarmCode", "")
                    sev = ad.get("defaultSeverity", "")
                    allow_cond = bool(ad.get("allowConditionalSeverity", False))
                    allow_dyn_code = bool(ad.get("allowDynamicAlarmCode", False))
                    if allow_cond and code not in ALLOWED_MULTI_SEVERITY_CODES:
                        errors.append(f"{ep} ({mid}): alarmCode '{code}' is not allowlisted for allowConditionalSeverity")
                    if allow_dyn_code and code not in {"EVT-000", "USR-000"}:
                        errors.append(f"{ep} ({mid}): alarmCode '{code}' is not allowlisted for allowDynamicAlarmCode")
                    if code and sev and code not in ALLOWED_MULTI_SEVERITY_CODES:
                        severities_by_code.setdefault(code, set()).add(sev)
            elif channel == "MESSAGE":
                if not has_msg or has_alert or has_ntc:
                    errors.append(f"{ep} ({mid}): MESSAGE entries require messageDefaults only")
            elif channel == "NOTICE":
                if not has_ntc or has_alert or has_msg:
                    errors.append(f"{ep} ({mid}): NOTICE entries require noticeDefaults only")

            req_params = entry.get("requiredParams", [])
            param_kinds: dict[str, str] = {}
            for p in req_params:
                pname = p.get("name", "")
                pkind = p.get("kind", "")
                if pname in param_kinds:
                    errors.append(f"{ep} ({mid}): duplicate requiredParam '{pname}'")
                param_kinds[pname] = pkind

            # Action link param bindings
            for link in entry.get("actionLinks") or []:
                for sp_field in ("sourceParam", "parentSourceParam"):
                    sp = link.get(sp_field)
                    if sp and sp != "$target" and sp not in param_kinds:
                        errors.append(f"{ep} ({mid}): actionLinks.{sp_field} '{sp}' not in requiredParams")

            # senderId placeholder check on MESSAGE
            if channel == "MESSAGE" and has_msg:
                dsender = entry["messageDefaults"].get("defaultSenderId", "")
                if dsender.startswith("{") and dsender.endswith("}"):
                    sname = dsender[1:-1]
                    if sname not in param_kinds:
                        errors.append(f"{ep} ({mid}): defaultSenderId '{dsender}' references unknown param '{sname}'")
                elif dsender.startswith("@") and dsender[1:] not in all_terms:
                    errors.append(f"{ep} ({mid}): defaultSenderId '{dsender}' references unknown localeTerm '{dsender[1:]}'")

            # Template & plural checks
            for field_name in ("titleTemplate", "template", "detailTemplate"):
                tval = entry.get(field_name)
                if tval is None:
                    continue
                if isinstance(tval, dict):
                    cparam = tval.get("countParam", "")
                    if param_kinds.get(cparam) != "INT":
                        errors.append(f"{ep} ({mid}).{field_name}: countParam '{cparam}' must be an INT in requiredParams")
                for tstr in extract_template_strings(tval):
                    p_toks, term_toks, syn_errs = extract_tokens(tstr)
                    for se in syn_errs:
                        errors.append(f"{ep} ({mid}).{field_name}: {se}")
                    for pt in p_toks:
                        if pt not in param_kinds:
                            errors.append(f"{ep} ({mid}).{field_name}: template token '{{{pt}}}' not declared in requiredParams")
                    for tt in term_toks:
                        if param_kinds.get(tt) == "LOCALE_KEY":
                            continue
                        if tt not in all_terms:
                            errors.append(
                                f"{ep} ({mid}).{field_name}: '{{@{tt}}}' is neither a LOCALE_KEY param nor a declared localeTerms key"
                            )

    for code, sevs in sorted(severities_by_code.items()):
        if len(sevs) > 1:
            errors.append(f"Mixed severities for alarmCode '{code}' across registry: {sorted(sevs)}")

    # Locale overlays parity
    if LOCALES_DIR.exists():
        if (LOCALES_DIR / "en-US").exists():
            errors.append("data/messages/locales/en-US must not exist in Git; en-US is authored solely in data/messages/registry/")
        for loc_dir in sorted(p for p in LOCALES_DIR.iterdir() if p.is_dir()):
            if loc_dir.name == "en-US":
                continue
            for lf in sorted(loc_dir.glob("*.json")):
                rel_l = str(lf.relative_to(REPO_ROOT))
                try:
                    ldoc = json.loads(lf.read_text(encoding="utf-8"))
                except Exception as exc:
                    errors.append(f"Invalid JSON in {rel_l}: {exc}")
                    continue
                shard_name = ldoc.get("domainShard")
                if shard_name != lf.stem or shard_name not in shards:
                    errors.append(f"{rel_l}: domainShard '{shard_name}' invalid or mismatches filename")
                    continue
                overlay_terms = set(all_terms) | set((ldoc.get("localeTerms") or {}).keys())
                for mid, oentry in (ldoc.get("entries") or {}).items():
                    if mid not in entries_by_id:
                        errors.append(f"{rel_l}: unknown messageId '{mid}'")
                        continue
                    base_shard, base_entry = entries_by_id[mid]
                    if base_shard != shard_name:
                        errors.append(f"{rel_l}: '{mid}' belongs to shard '{base_shard}', not '{shard_name}'")
                        continue
                    param_kinds = {p["name"]: p["kind"] for p in base_entry.get("requiredParams", [])}
                    for field_name in ("titleTemplate", "template", "detailTemplate"):
                        otpl = oentry.get(field_name)
                        if otpl is None:
                            continue
                        if isinstance(otpl, dict):
                            cp = otpl.get("countParam")
                            if param_kinds.get(cp) != "INT":
                                errors.append(f"{rel_l} ({mid}).{field_name}: countParam '{cp}' must match INT requiredParam")
                        for tstr in extract_template_strings(otpl):
                            p_toks, term_toks, syn_errs = extract_tokens(tstr)
                            for se in syn_errs:
                                errors.append(f"{rel_l} ({mid}).{field_name}: {se}")
                            for pt in p_toks:
                                if pt not in param_kinds:
                                    errors.append(f"{rel_l} ({mid}).{field_name}: unknown param token '{{{pt}}}'")
                            for tt in term_toks:
                                if param_kinds.get(tt) != "LOCALE_KEY" and tt not in overlay_terms:
                                    errors.append(f"{rel_l} ({mid}).{field_name}: unknown term '{{@{tt}}}'")

    # Chaos preset playerOutputs[] referential & param checks
    for preset_folder in ("events", "wrenches"):
        pdir = REPO_ROOT / "data" / preset_folder
        if not pdir.exists():
            continue
        for pf in sorted(pdir.rglob("*.json")):
            try:
                pdoc = json.loads(pf.read_text(encoding="utf-8"))
            except Exception:
                continue
            rel_p = str(pf.relative_to(REPO_ROOT))
            for idx, po in enumerate(pdoc.get("playerOutputs") or []):
                mid = po.get("messageId", "")
                dshard = po.get("domainShard", "")
                if mid not in entries_by_id:
                    errors.append(f"{rel_p}.playerOutputs[{idx}]: unknown messageId '{mid}'")
                    continue
                actual_shard, base_entry = entries_by_id[mid]
                if dshard != actual_shard:
                    errors.append(f"{rel_p}.playerOutputs[{idx}]: messageId '{mid}' is in shard '{actual_shard}', not '{dshard}'")
                declared_params = {p["name"]: p["kind"] for p in base_entry.get("requiredParams", [])}
                for sarg in po.get("staticArgs") or []:
                    ak = sarg.get("key", "")
                    akind = sarg.get("kind", "")
                    if ak not in declared_params:
                        errors.append(f"{rel_p}.playerOutputs[{idx}]: staticArg '{ak}' not in '{mid}' requiredParams")
                    elif declared_params[ak] != akind:
                        errors.append(f"{rel_p}.playerOutputs[{idx}]: staticArg '{ak}' kind '{akind}' != '{declared_params[ak]}'")

    return errors


def to_pascal(snake_or_camel: str) -> str:
    parts = re.split(r"[_\-\s]+", snake_or_camel)
    out: list[str] = []
    for p in parts:
        if not p:
            continue
        if p.isupper() or p.islower():
            out.append(p[0].upper() + p[1:].lower())
        else:
            out.append(p[0].upper() + p[1:])
    return "".join(out)


def to_camel(name: str) -> str:
    if not name:
        return "arg"
    c = name[0].lower() + name[1:]
    if c in {"event", "params", "string", "int", "double", "bool", "class", "default", "switch", "lock"}:
        return f"@{c}"
    return c


def cs_escape(val: str) -> str:
    return val.replace("\\", "\\\\").replace('"', '\\"').replace("\r", "").replace("\n", "\\n")


def param_csharp_type(kind: str) -> str:
    return {
        "STRING": "string",
        "LOCALE_KEY": "string",
        "ENTITY_ID": "string",
        "NUMBER": "double",
        "INT": "long",
    }[kind]


def param_arg_factory(kind: str, var_expr: str, key_name: str) -> str:
    factory = {
        "STRING": "MessageArg.String",
        "LOCALE_KEY": "MessageArg.LocaleKey",
        "ENTITY_ID": "MessageArg.EntityId",
        "NUMBER": "MessageArg.Number",
        "INT": "MessageArg.Int",
    }[kind]
    return f'{factory}("{cs_escape(key_name)}", {var_expr})'


def render_core_cs(shards: dict[str, dict[str, Any]]) -> str:
    lines: list[str] = [
        "// <auto-generated />",
        "// Generated by tools/messages/messages.py — DO NOT EDIT BY HAND.",
        "#nullable enable",
        "using System.Collections.Frozen;",
        "using System.Collections.Immutable;",
        "",
        "namespace WindPark.Contracts.Common;",
        "",
        "/// <summary>",
        "/// Domain-sharded typed player-event factory (BL-184).",
        "/// Emits structured (MessageId, Args, ChannelFacet) envelopes with zero English prose formatting.",
        "/// </summary>",
        "public static partial class ScadaEventEmitter",
        "{",
        "    private readonly record struct DirectiveLinkSpec(EventEntityLinkKind Kind, string SourceParam, string? ParentSourceParam, string? Role, string? LabelTermKey);",
        "",
        "    private sealed record DirectiveSpec(",
        "        EventChannel Channel,",
        "        string DefaultEventType,",
        "        DirectiveLinkSpec[] Links,",
        "        EventAttribute[] DefaultAttributes,",
        "        string? AlarmCode = null,",
        "        AlarmSeverity DefaultSeverity = AlarmSeverity.INFO,",
        "        AlertOriginKind OriginKind = AlertOriginKind.NON_SENSOR_OPERATIONAL,",
        "        bool IsLoto = false,",
        "        bool AutoClearOnNormal = false,",
        "        string? ReadingUnitKey = null,",
        "        MessageUrgency DefaultUrgency = MessageUrgency.ROUTINE,",
        "        MessageSenderKind SenderKind = MessageSenderKind.PLANT_CREW,",
        "        string? DefaultSenderId = null,",
        "        string? ReferenceCode = null,",
        "        bool RequiresAction = false,",
        "        NoticeTag NoticeTag = NoticeTag.SYSTEM,",
        "        NoticePriority NoticePriority = NoticePriority.OPERATIONAL,",
        "        NoticeActorKind DefaultActorKind = NoticeActorKind.SCADA_SYSTEM);",
        "",
        "    private static readonly FrozenDictionary<(string Shard, string MessageId), DirectiveSpec> DirectiveMap = BuildDirectiveMap();",
        "",
        "    internal static string ResolveLinkSource(string sourceToken, string? targetEntityId, ImmutableArray<MessageArg> args)",
        "    {",
        '        if (sourceToken == "$target")',
        "        {",
        "            return targetEntityId ?? string.Empty;",
        "        }",
        "",
        "        for (int i = 0; i < args.Length; i++)",
        "        {",
        "            if (string.Equals(args[i].Key, sourceToken, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(args[i].StringValue))",
        "            {",
        "                return args[i].StringValue!;",
        "            }",
        "        }",
        "",
        "        return string.Empty;",
        "    }",
        "",
        "    internal static ImmutableArray<EventEntityLink> ResolveNoLinks(IReadOnlyList<EventEntityLink>? extraLinks) =>",
        "        extraLinks is null || extraLinks.Count == 0",
        "            ? ImmutableArray<EventEntityLink>.Empty",
        "            : ImmutableArray.CreateRange(extraLinks);",
        "",
        "    internal static ImmutableArray<EventEntityLink> ResolveSingleLink(",
        "        EventEntityLinkKind kind,",
        "        string? id,",
        "        string? parentId,",
        "        string? role,",
        "        string? labelTermKey,",
        "        IReadOnlyList<EventEntityLink>? extraLinks)",
        "    {",
        "        bool hasLink = !string.IsNullOrEmpty(id);",
        "        if (extraLinks is null || extraLinks.Count == 0)",
        "        {",
        "            return hasLink",
        "                ? ImmutableArray.Create(new EventEntityLink(kind, id!, string.IsNullOrEmpty(parentId) ? null : parentId, role, labelTermKey))",
        "                : ImmutableArray<EventEntityLink>.Empty;",
        "        }",
        "",
        "        var builder = ImmutableArray.CreateBuilder<EventEntityLink>((hasLink ? 1 : 0) + extraLinks.Count);",
        "        if (hasLink)",
        "        {",
        "            builder.Add(new EventEntityLink(kind, id!, string.IsNullOrEmpty(parentId) ? null : parentId, role, labelTermKey));",
        "        }",
        "        for (int i = 0; i < extraLinks.Count; i++) builder.Add(extraLinks[i]);",
        "        return builder.ToImmutable();",
        "    }",
        "",
        "    internal static ImmutableArray<EventEntityLink> ResolveTwoLinks(",
        "        EventEntityLinkKind kind0, string? id0, string? parent0, string? role0, string? label0,",
        "        EventEntityLinkKind kind1, string? id1, string? parent1, string? role1, string? label1,",
        "        IReadOnlyList<EventEntityLink>? extraLinks)",
        "    {",
        "        bool has0 = !string.IsNullOrEmpty(id0);",
        "        bool has1 = !string.IsNullOrEmpty(id1);",
        "        if (extraLinks is null || extraLinks.Count == 0)",
        "        {",
        "            if (has0 && has1)",
        "            {",
        "                return ImmutableArray.Create(",
        "                    new EventEntityLink(kind0, id0!, string.IsNullOrEmpty(parent0) ? null : parent0, role0, label0),",
        "                    new EventEntityLink(kind1, id1!, string.IsNullOrEmpty(parent1) ? null : parent1, role1, label1));",
        "            }",
        "            if (has0) return ImmutableArray.Create(new EventEntityLink(kind0, id0!, string.IsNullOrEmpty(parent0) ? null : parent0, role0, label0));",
        "            if (has1) return ImmutableArray.Create(new EventEntityLink(kind1, id1!, string.IsNullOrEmpty(parent1) ? null : parent1, role1, label1));",
        "            return ImmutableArray<EventEntityLink>.Empty;",
        "        }",
        "",
        "        var builder = ImmutableArray.CreateBuilder<EventEntityLink>((has0 ? 1 : 0) + (has1 ? 1 : 0) + extraLinks.Count);",
        "        if (has0) builder.Add(new EventEntityLink(kind0, id0!, string.IsNullOrEmpty(parent0) ? null : parent0, role0, label0));",
        "        if (has1) builder.Add(new EventEntityLink(kind1, id1!, string.IsNullOrEmpty(parent1) ? null : parent1, role1, label1));",
        "        for (int i = 0; i < extraLinks.Count; i++) builder.Add(extraLinks[i]);",
        "        return builder.ToImmutable();",
        "    }",
        "",
        "    internal static ImmutableArray<EventAttribute> ToImmutableAttributes(IReadOnlyList<EventAttribute>? extra) =>",
        "        extra is null || extra.Count == 0",
        "            ? ImmutableArray<EventAttribute>.Empty",
        "            : ImmutableArray.CreateRange(extra);",
        "",
        "    internal static ImmutableArray<EventAttribute> MergeAttributes(IReadOnlyList<EventAttribute>? extra, params EventAttribute[] defaults)",
        "    {",
        "        if ((extra is null || extra.Count == 0) && defaults.Length == 0)",
        "        {",
        "            return ImmutableArray<EventAttribute>.Empty;",
        "        }",
        "",
        "        var builder = ImmutableArray.CreateBuilder<EventAttribute>(defaults.Length + (extra?.Count ?? 0));",
        "        for (int i = 0; i < defaults.Length; i++)",
        "        {",
        "            builder.Add(defaults[i]);",
        "        }",
        "        if (extra is not null)",
        "        {",
        "            for (int i = 0; i < extra.Count; i++)",
        "            {",
        "                builder.Add(extra[i]);",
        "            }",
        "        }",
        "        return builder.ToImmutable();",
        "    }",
        "",
        "    internal static EventEnvelope CreateAlertEnvelope(",
        "        EngineId sourceEngine,",
        "        string eventId,",
        "        long tick,",
        "        string? targetEntityId,",
        "        string eventType,",
        "        string messageId,",
        "        ImmutableArray<MessageArg> args,",
        "        ImmutableArray<EventEntityLink> links,",
        "        ImmutableArray<EventAttribute> attributes,",
        "        AlertFacet alert,",
        "        string? conditionKey,",
        "        string? groupKey,",
        "        int occurrenceCount,",
        "        IReadOnlyDictionary<string, string>? metadata)",
        "    {",
        "        if (sourceEngine == EngineId.CHAOS_ENGINE)",
        "        {",
        '            throw new InvalidOperationException("Chaos Visibility Firewall: CHAOS_ENGINE cannot emit PLAYER_SCADA events.");',
        "        }",
        "        return new EventEnvelope(eventId, tick, sourceEngine, targetEntityId, eventType, EventVisibility.PLAYER_SCADA,",
        "            EventChannel.ALERT, messageId, args, occurrenceCount: occurrenceCount, conditionKey: conditionKey, groupKey: groupKey,",
        "            inboxState: EventInboxState.ACTIVE, isRead: false, links: links, attributes: attributes, alert: alert, metadata: metadata);",
        "    }",
        "",
        "    internal static EventEnvelope CreateMessageEnvelope(",
        "        EngineId sourceEngine,",
        "        string eventId,",
        "        long tick,",
        "        string? targetEntityId,",
        "        string eventType,",
        "        string messageId,",
        "        ImmutableArray<MessageArg> args,",
        "        ImmutableArray<EventEntityLink> links,",
        "        ImmutableArray<EventAttribute> attributes,",
        "        MessageFacet message,",
        "        string? conditionKey,",
        "        string? groupKey,",
        "        int occurrenceCount,",
        "        IReadOnlyDictionary<string, string>? metadata)",
        "    {",
        "        if (sourceEngine == EngineId.CHAOS_ENGINE)",
        "        {",
        '            throw new InvalidOperationException("Chaos Visibility Firewall: CHAOS_ENGINE cannot emit PLAYER_SCADA events.");',
        "        }",
        "        return new EventEnvelope(eventId, tick, sourceEngine, targetEntityId, eventType, EventVisibility.PLAYER_SCADA,",
        "            EventChannel.MESSAGE, messageId, args, occurrenceCount: occurrenceCount, conditionKey: conditionKey, groupKey: groupKey,",
        "            inboxState: EventInboxState.ACTIVE, isRead: false, links: links, attributes: attributes, message: message, metadata: metadata);",
        "    }",
        "",
        "    internal static EventEnvelope CreateNoticeEnvelope(",
        "        EngineId sourceEngine,",
        "        string eventId,",
        "        long tick,",
        "        string? targetEntityId,",
        "        string eventType,",
        "        string messageId,",
        "        ImmutableArray<MessageArg> args,",
        "        ImmutableArray<EventEntityLink> links,",
        "        ImmutableArray<EventAttribute> attributes,",
        "        NoticeFacet notice,",
        "        string? conditionKey,",
        "        string? groupKey,",
        "        int occurrenceCount,",
        "        IReadOnlyDictionary<string, string>? metadata)",
        "    {",
        "        if (sourceEngine == EngineId.CHAOS_ENGINE)",
        "        {",
        '            throw new InvalidOperationException("Chaos Visibility Firewall: CHAOS_ENGINE cannot emit PLAYER_SCADA events.");',
        "        }",
        "        return new EventEnvelope(eventId, tick, sourceEngine, targetEntityId, eventType, EventVisibility.PLAYER_SCADA,",
        "            EventChannel.NOTICE, messageId, args, occurrenceCount: occurrenceCount, conditionKey: conditionKey, groupKey: groupKey,",
        "            inboxState: EventInboxState.LOG_ONLY, isRead: true, links: links, attributes: attributes, notice: notice, metadata: metadata);",
        "    }",
        "",
        "    /// <summary>",
        "    /// Sanctioned runtime dispatcher exclusively for owning non-Chaos engines executing validated Chaos playerOutputs[] directives.",
        "    /// </summary>",
        "    public static EventEnvelope EmitFromDirective(",
        "        string domainShard,",
        "        EngineId sourceEngine,",
        "        string eventId,",
        "        long tick,",
        "        string? targetEntityId,",
        "        string messageId,",
        "        IReadOnlyList<MessageArg>? args = null,",
        "        string? eventTypeOverride = null,",
        "        string? conditionKey = null,",
        "        string? groupKey = null,",
        "        IReadOnlyList<EventAttribute>? attributes = null,",
        "        IReadOnlyDictionary<string, string>? metadata = null)",
        "    {",
        "        if (sourceEngine == EngineId.CHAOS_ENGINE)",
        "        {",
        '            throw new InvalidOperationException("Chaos Visibility Firewall: CHAOS_ENGINE cannot emit PLAYER_SCADA events.");',
        "        }",
        "",
        "        if (!DirectiveMap.TryGetValue((domainShard, messageId), out var spec))",
        "        {",
        '            throw new ArgumentOutOfRangeException(nameof(messageId), $"Unknown directive ({domainShard}, {messageId}).");',
        "        }",
        "",
        "        var immArgs = args is null || args.Count == 0",
        "            ? ImmutableArray<MessageArg>.Empty",
        "            : ImmutableArray.CreateRange(args);",
        "",
        "        var resolvedLinks = spec.Links.Length == 0",
        "            ? ImmutableArray<EventEntityLink>.Empty",
        "            : ResolveDirectiveLinks(targetEntityId, immArgs, spec.Links);",
        "        var mergedAttrs = spec.DefaultAttributes.Length == 0",
        "            ? ToImmutableAttributes(attributes)",
        "            : MergeAttributes(attributes, spec.DefaultAttributes);",
        "        string eventType = eventTypeOverride ?? spec.DefaultEventType;",
        "",
        "        return spec.Channel switch",
        "        {",
        "            EventChannel.ALERT => CreateAlertEnvelope(",
        "                sourceEngine, eventId, tick, targetEntityId, eventType, messageId, immArgs, resolvedLinks, mergedAttrs,",
        "                new AlertFacet(spec.AlarmCode!, spec.DefaultSeverity, spec.OriginKind, IsLoto: spec.IsLoto, AutoClearOnNormal: spec.AutoClearOnNormal, ReadingUnitKey: spec.ReadingUnitKey),",
        "                conditionKey, groupKey, 1, metadata),",
        "            EventChannel.MESSAGE => CreateMessageEnvelope(",
        "                sourceEngine, eventId, tick, targetEntityId, eventType, messageId, immArgs, resolvedLinks, mergedAttrs,",
        "                new MessageFacet(spec.DefaultUrgency, spec.SenderKind, ResolveDirectiveSender(spec.DefaultSenderId, targetEntityId, immArgs), ReferenceCode: spec.ReferenceCode, RequiresAction: spec.RequiresAction),",
        "                conditionKey, groupKey, 1, metadata),",
        "            _ => CreateNoticeEnvelope(",
        "                sourceEngine, eventId, tick, targetEntityId, eventType, messageId, immArgs, resolvedLinks, mergedAttrs,",
        "                new NoticeFacet(spec.NoticeTag, spec.NoticePriority, spec.DefaultActorKind),",
        "                conditionKey, groupKey, 1, metadata),",
        "        };",
        "    }",
        "",
        "    private static ImmutableArray<EventEntityLink> ResolveDirectiveLinks(string? targetEntityId, ImmutableArray<MessageArg> args, DirectiveLinkSpec[] links)",
        "    {",
        "        var builder = ImmutableArray.CreateBuilder<EventEntityLink>(links.Length);",
        "        for (int i = 0; i < links.Length; i++)",
        "        {",
        "            var spec = links[i];",
        "            string id = ResolveLinkSource(spec.SourceParam, targetEntityId, args);",
        "            if (string.IsNullOrEmpty(id)) continue;",
        "            string? parent = string.IsNullOrEmpty(spec.ParentSourceParam) ? null : ResolveLinkSource(spec.ParentSourceParam, targetEntityId, args);",
        "            builder.Add(new EventEntityLink(spec.Kind, id, string.IsNullOrEmpty(parent) ? null : parent, spec.Role, spec.LabelTermKey));",
        "        }",
        "        return builder.ToImmutable();",
        "    }",
        "",
        "    private static string ResolveDirectiveSender(string? defaultSenderId, string? targetEntityId, ImmutableArray<MessageArg> args)",
        "    {",
        '        if (string.IsNullOrEmpty(defaultSenderId)) return "FIELD";',
        '        if (defaultSenderId.Length > 2 && defaultSenderId[0] == \'{\' && defaultSenderId[^1] == \'}\')',
        "        {",
        "            string resolved = ResolveLinkSource(defaultSenderId[1..^1], targetEntityId, args);",
        '            return string.IsNullOrEmpty(resolved) ? "FIELD" : resolved;',
        "        }",
        "        return defaultSenderId;",
        "    }",
        "",
        "    private static FrozenDictionary<(string Shard, string MessageId), DirectiveSpec> BuildDirectiveMap()",
        "    {",
        "        var map = new Dictionary<(string Shard, string MessageId), DirectiveSpec>();",
    ]

    for shard_name in SHARD_SPECS:
        doc = shards[shard_name]
        for entry in doc.get("entries", []):
            mid = entry["messageId"]
            channel = entry["channel"]
            default_ev_type = cs_escape(entry.get("defaultEventType") or mid)
            action_links = entry.get("actionLinks") or []
            if not action_links:
                links_expr = "[]"
            else:
                link_parts = []
                for lnk in action_links:
                    kind = lnk["kind"]
                    src = f'"{cs_escape(lnk["sourceParam"])}"'
                    psrc = f'"{cs_escape(lnk["parentSourceParam"])}"' if lnk.get("parentSourceParam") else "null"
                    role = f'"{cs_escape(lnk["role"])}"' if lnk.get("role") else "null"
                    lbl = f'"{cs_escape(lnk["labelTermKey"])}"' if lnk.get("labelTermKey") else "null"
                    link_parts.append(f"new(EventEntityLinkKind.{kind}, {src}, {psrc}, {role}, {lbl})")
                links_expr = f"[{', '.join(link_parts)}]"

            default_attrs = entry.get("defaultAttributes") or []
            attrs_expr = "[]" if not default_attrs else render_default_attributes_expr(default_attrs)

            extras: list[str] = []
            if channel == "ALERT":
                ad = entry["alertDefaults"]
                extras.append(f'AlarmCode: "{cs_escape(ad["alarmCode"])}"')
                if ad["defaultSeverity"] != "INFO":
                    extras.append(f'DefaultSeverity: AlarmSeverity.{ad["defaultSeverity"]}')
                if ad["originKind"] != "NON_SENSOR_OPERATIONAL":
                    extras.append(f'OriginKind: AlertOriginKind.{ad["originKind"]}')
                if ad.get("isLoto"):
                    extras.append("IsLoto: true")
                if ad.get("autoClearOnNormal"):
                    extras.append("AutoClearOnNormal: true")
                if ad.get("readingUnitKey"):
                    extras.append(f'ReadingUnitKey: "{cs_escape(ad["readingUnitKey"])}"')
            elif channel == "MESSAGE":
                md = entry["messageDefaults"]
                if md["defaultUrgency"] != "ROUTINE":
                    extras.append(f'DefaultUrgency: MessageUrgency.{md["defaultUrgency"]}')
                if md["senderKind"] != "PLANT_CREW":
                    extras.append(f'SenderKind: MessageSenderKind.{md["senderKind"]}')
                extras.append(f'DefaultSenderId: "{cs_escape(md["defaultSenderId"])}"')
                if md.get("referenceCode"):
                    extras.append(f'ReferenceCode: "{cs_escape(md["referenceCode"])}"')
                if md.get("requiresAction"):
                    extras.append("RequiresAction: true")
            else:
                nd = entry["noticeDefaults"]
                if nd["noticeTag"] != "SYSTEM":
                    extras.append(f'NoticeTag: NoticeTag.{nd["noticeTag"]}')
                if nd["noticePriority"] != "OPERATIONAL":
                    extras.append(f'NoticePriority: NoticePriority.{nd["noticePriority"]}')
                if nd["defaultActorKind"] != "SCADA_SYSTEM":
                    extras.append(f'DefaultActorKind: NoticeActorKind.{nd["defaultActorKind"]}')

            extras_sql = (", " + ", ".join(extras)) if extras else ""
            lines.append(
                f'        map[("{shard_name}", "{mid}")] = new(EventChannel.{channel}, "{default_ev_type}", {links_expr}, {attrs_expr}{extras_sql});'
            )

    lines.extend([
        "        return map.ToFrozenDictionary();",
        "    }",
        "}",
        "",
    ])
    return "\n".join(lines)


def render_default_attributes_expr(default_attrs: list[dict[str, Any]]) -> str:
    if not default_attrs:
        return "Array.Empty<EventAttribute>()"
    parts: list[str] = []
    for a in default_attrs:
        k = cs_escape(a["key"])
        kind = a["kind"]
        if kind == "STRING":
            parts.append(f'EventAttribute.String("{k}", "{cs_escape(str(a.get("stringValue") or ""))}")')
        elif kind == "NUMBER":
            parts.append(f'EventAttribute.Number("{k}", {float(a.get("numberValue") or 0.0)!r})')
        elif kind == "INT":
            parts.append(f'EventAttribute.Int("{k}", {int(a.get("intValue") or 0)}L)')
        elif kind == "BOOL":
            bval = "true" if a.get("boolValue") else "false"
            parts.append(f'EventAttribute.Bool("{k}", {bval})')
    return f"new EventAttribute[] {{ {', '.join(parts)} }}"


def render_direct_link_expr(source_param: str, string_param_vars: dict[str, str]) -> str:
    if source_param == "$target":
        return "targetEntityId"
    if source_param in string_param_vars:
        return string_param_vars[source_param]
    return f'ScadaEventEmitter.ResolveLinkSource("{cs_escape(source_param)}", targetEntityId, immArgs)'


def render_links_builder(action_links: list[dict[str, Any]], string_param_vars: dict[str, str] | None = None) -> list[str]:
    spv = string_param_vars or {}
    if not action_links:
        return ["            var resolvedLinks = ScadaEventEmitter.ResolveNoLinks(extraLinks);"]
    if len(action_links) == 1:
        lnk = action_links[0]
        kind = lnk["kind"]
        id_expr = render_direct_link_expr(lnk["sourceParam"], spv)
        parent_expr = render_direct_link_expr(lnk["parentSourceParam"], spv) if lnk.get("parentSourceParam") else "null"
        role = f'"{cs_escape(lnk["role"])}"' if lnk.get("role") else "null"
        lbl = f'"{cs_escape(lnk["labelTermKey"])}"' if lnk.get("labelTermKey") else "null"
        return [f"            var resolvedLinks = ScadaEventEmitter.ResolveSingleLink(EventEntityLinkKind.{kind}, {id_expr}, {parent_expr}, {role}, {lbl}, extraLinks);"]
    if len(action_links) == 2:
        args_out: list[str] = []
        for lnk in action_links:
            kind = lnk["kind"]
            id_expr = render_direct_link_expr(lnk["sourceParam"], spv)
            parent_expr = render_direct_link_expr(lnk["parentSourceParam"], spv) if lnk.get("parentSourceParam") else "null"
            role = f'"{cs_escape(lnk["role"])}"' if lnk.get("role") else "null"
            lbl = f'"{cs_escape(lnk["labelTermKey"])}"' if lnk.get("labelTermKey") else "null"
            args_out.append(f"EventEntityLinkKind.{kind}, {id_expr}, {parent_expr}, {role}, {lbl}")
        return [f"            var resolvedLinks = ScadaEventEmitter.ResolveTwoLinks({', '.join(args_out)}, extraLinks);"]
    lines = [
        f"            var linkBuilder = ImmutableArray.CreateBuilder<EventEntityLink>({len(action_links)} + (extraLinks?.Count ?? 0));",
    ]
    for idx, lnk in enumerate(action_links):
        kind = lnk["kind"]
        id_expr = render_direct_link_expr(lnk["sourceParam"], spv)
        lines.append(f"            string? lnkId{idx} = {id_expr};")
        parent_expr = "null"
        if lnk.get("parentSourceParam"):
            p_expr = render_direct_link_expr(lnk["parentSourceParam"], spv)
            lines.append(f"            string? lnkParent{idx} = {p_expr};")
            parent_expr = f"string.IsNullOrEmpty(lnkParent{idx}) ? null : lnkParent{idx}"
        role = f'"{cs_escape(lnk["role"])}"' if lnk.get("role") else "null"
        lbl = f'"{cs_escape(lnk["labelTermKey"])}"' if lnk.get("labelTermKey") else "null"
        lines.append(f"            if (!string.IsNullOrEmpty(lnkId{idx})) linkBuilder.Add(new EventEntityLink(EventEntityLinkKind.{kind}, lnkId{idx}, {parent_expr}, {role}, {lbl}));")
    lines.extend([
        "            if (extraLinks is not null) { for (int i = 0; i < extraLinks.Count; i++) linkBuilder.Add(extraLinks[i]); }",
        "            var resolvedLinks = linkBuilder.ToImmutable();",
    ])
    return lines


MAX_ENTRIES_PER_GENERATED_FILE = 155


def render_shard_cs_chunk(shard_name: str, entries_slice: list[dict[str, Any]]) -> str:
    spec = SHARD_SPECS[shard_name]
    suffix = spec["class_suffix"]
    owners = spec["owners"]
    default_engine = f"EngineId.{owners[0]}" if len(owners) == 1 else None

    lines: list[str] = [
        "// <auto-generated />",
        f"// Generated from data/messages/registry/{shard_name}.json by tools/messages/messages.py — DO NOT EDIT BY HAND.",
        "#nullable enable",
        "using System.Collections.Immutable;",
        "",
        "namespace WindPark.Contracts.Common;",
        "",
        "public static partial class ScadaEventEmitter",
        "{",
        f"    public static partial class {suffix}",
        "    {",
    ]

    for entry in entries_slice:
        mid = entry["messageId"]
        const_name = to_pascal(mid)
        lines.append(f'        public const string {const_name} = "{mid}";')

    if entries_slice:
        lines.append("")

    for entry in entries_slice:
        mid = entry["messageId"]
        const_name = to_pascal(mid)
        method_name = f"Emit{const_name}"
        channel = entry["channel"]
        default_ev_type = entry.get("defaultEventType") or mid
        req_params = entry.get("requiredParams", [])
        action_links = entry.get("actionLinks") or []
        default_attrs = entry.get("defaultAttributes") or []
        default_attrs_expr = render_default_attributes_expr(default_attrs)

        sig_params: list[str] = []
        if default_engine is None:
            sig_params.append("EngineId sourceEngine")
        sig_params.extend(["string eventId", "long tick", "string? targetEntityId"])

        used_vars: set[str] = {"sourceEngine", "eventId", "tick", "targetEntityId"}
        for p in req_params:
            ptype = param_csharp_type(p["kind"])
            pvar = to_camel(p["name"])
            sig_params.append(f"{ptype} {pvar}")
            used_vars.add(pvar)

        if channel == "ALERT":
            ad = entry["alertDefaults"]
            if ad.get("allowConditionalSeverity") and "severity" not in used_vars:
                sig_params.append(f'AlarmSeverity severity = AlarmSeverity.{ad["defaultSeverity"]}')
            if ad.get("allowDynamicAlarmCode"):
                if "alarmCodeOverride" not in used_vars:
                    sig_params.append("string? alarmCodeOverride = null")
                if "isLotoOverride" not in used_vars:
                    sig_params.append("bool isLotoOverride = false")
            if "sensorId" not in used_vars:
                sig_params.append("string? sensorId = null")
            if "controllerModuleId" not in used_vars:
                sig_params.append("string? controllerModuleId = null")
            if "readingValue" not in used_vars:
                sig_params.append("double? readingValue = null")
        elif channel == "MESSAGE":
            md = entry["messageDefaults"]
            if md.get("allowUrgencyOverride") and "urgency" not in used_vars:
                sig_params.append(f'MessageUrgency urgency = MessageUrgency.{md["defaultUrgency"]}')
            if "senderIdOverride" not in used_vars:
                sig_params.append("string? senderIdOverride = null")
            if "referenceCodeOverride" not in used_vars:
                sig_params.append("string? referenceCodeOverride = null")
            if "threadKey" not in used_vars:
                sig_params.append("string? threadKey = null")
            if "expiresAtTick" not in used_vars:
                sig_params.append("long? expiresAtTick = null")
        elif channel == "NOTICE":
            nd = entry["noticeDefaults"]
            if nd.get("allowDynamicClassification"):
                if "noticeTag" not in used_vars:
                    sig_params.append(f'NoticeTag noticeTag = NoticeTag.{nd["noticeTag"]}')
                if "noticePriority" not in used_vars:
                    sig_params.append(f'NoticePriority noticePriority = NoticePriority.{nd["noticePriority"]}')
            if "actorKind" not in used_vars:
                sig_params.append(f'NoticeActorKind actorKind = NoticeActorKind.{nd["defaultActorKind"]}')
            if "actorId" not in used_vars:
                sig_params.append("string? actorId = null")

        sig_params.extend([
            "string? eventTypeOverride = null",
            "string? conditionKey = null",
            "string? groupKey = null",
            "int occurrenceCount = 1",
            "IReadOnlyList<EventEntityLink>? extraLinks = null",
            "IReadOnlyList<EventAttribute>? attributes = null",
            "IReadOnlyDictionary<string, string>? metadata = null",
        ])

        lines.append(f"        public static EventEnvelope {method_name}({', '.join(sig_params)})")
        lines.append("        {")
        if not req_params:
            lines.append("            var immArgs = ImmutableArray<MessageArg>.Empty;")
        else:
            arg_exprs = [param_arg_factory(p["kind"], to_camel(p["name"]), p["name"]) for p in req_params]
            lines.append(f"            var immArgs = ImmutableArray.Create({', '.join(arg_exprs)});")

        eng_expr = default_engine if default_engine is not None else "sourceEngine"
        string_param_vars = {
            p["name"]: to_camel(p["name"])
            for p in req_params
            if p["kind"] in {"STRING", "ENTITY_ID", "LOCALE_KEY"}
        }
        lines.extend(render_links_builder(action_links, string_param_vars))
        if not default_attrs:
            lines.append("            var mergedAttrs = ScadaEventEmitter.ToImmutableAttributes(attributes);")
        else:
            lines.append(f"            var mergedAttrs = ScadaEventEmitter.MergeAttributes(attributes, {default_attrs_expr});")

        ev_type_expr = f'eventTypeOverride ?? "{cs_escape(default_ev_type)}"'
        if channel == "ALERT":
            ad = entry["alertDefaults"]
            sev_expr = "severity" if ad.get("allowConditionalSeverity") else f'AlarmSeverity.{ad["defaultSeverity"]}'
            code_lit = f'"{cs_escape(ad["alarmCode"])}"'
            code_expr = f"string.IsNullOrWhiteSpace(alarmCodeOverride) ? {code_lit} : alarmCodeOverride!.Trim().ToUpperInvariant()" if ad.get("allowDynamicAlarmCode") else code_lit
            is_loto_lit = "true" if ad.get("isLoto") else "false"
            is_loto_expr = f"({is_loto_lit} || isLotoOverride)" if ad.get("allowDynamicAlarmCode") else is_loto_lit
            auto_clr = "true" if ad.get("autoClearOnNormal") else "false"
            unit_lit = f'"{cs_escape(ad["readingUnitKey"])}"' if ad.get("readingUnitKey") else "null"
            lines.append(
                f"            var facet = new AlertFacet({code_expr}, {sev_expr}, AlertOriginKind.{ad['originKind']}, "
                f"IsLoto: {is_loto_expr}, AutoClearOnNormal: {auto_clr}, SensorId: sensorId, ControllerModuleId: controllerModuleId, ReadingValue: readingValue, ReadingUnitKey: {unit_lit});"
            )
            lines.append(
                f"            return ScadaEventEmitter.CreateAlertEnvelope({eng_expr}, eventId, tick, targetEntityId, {ev_type_expr}, {const_name}, immArgs, resolvedLinks, mergedAttrs, facet, conditionKey, groupKey, occurrenceCount, metadata);"
            )
        elif channel == "MESSAGE":
            md = entry["messageDefaults"]
            urg_expr = "urgency" if md.get("allowUrgencyOverride") else f'MessageUrgency.{md["defaultUrgency"]}'
            dsender = md["defaultSenderId"]
            sender_default_expr = to_camel(dsender[1:-1]) if (dsender.startswith("{") and dsender.endswith("}")) else f'"{cs_escape(dsender)}"'
            ref_code_lit = f'"{cs_escape(md["referenceCode"])}"' if md.get("referenceCode") else "null"
            ref_code_expr = f"string.IsNullOrWhiteSpace(referenceCodeOverride) ? {ref_code_lit} : referenceCodeOverride!.Trim().ToUpperInvariant()"
            req_act = "true" if md.get("requiresAction") else "false"
            lines.append(f"            string resolvedSender = string.IsNullOrWhiteSpace(senderIdOverride) ? {sender_default_expr} : senderIdOverride!;")
            lines.append(
                f"            var facet = new MessageFacet({urg_expr}, MessageSenderKind.{md['senderKind']}, resolvedSender, ReferenceCode: {ref_code_expr}, RequiresAction: {req_act}, ThreadKey: threadKey, ExpiresAtTick: expiresAtTick);"
            )
            lines.append(
                f"            return ScadaEventEmitter.CreateMessageEnvelope({eng_expr}, eventId, tick, targetEntityId, {ev_type_expr}, {const_name}, immArgs, resolvedLinks, mergedAttrs, facet, conditionKey, groupKey, occurrenceCount, metadata);"
            )
        else:
            nd = entry["noticeDefaults"]
            tag_expr = "noticeTag" if nd.get("allowDynamicClassification") else f'NoticeTag.{nd["noticeTag"]}'
            prio_expr = "noticePriority" if nd.get("allowDynamicClassification") else f'NoticePriority.{nd["noticePriority"]}'
            lines.append(f"            var facet = new NoticeFacet({tag_expr}, {prio_expr}, actorKind, actorId);")
            lines.append(
                f"            return ScadaEventEmitter.CreateNoticeEnvelope({eng_expr}, eventId, tick, targetEntityId, {ev_type_expr}, {const_name}, immArgs, resolvedLinks, mergedAttrs, facet, conditionKey, groupKey, occurrenceCount, metadata);"
            )
        lines.append("        }")
        lines.append("")

    lines.extend(["    }", "}", ""])
    return "\n".join(lines)


def render_shard_cs_files(shard_name: str, doc: dict[str, Any]) -> dict[str, str]:
    suffix = SHARD_SPECS[shard_name]["class_suffix"]
    entries = doc.get("entries", [])
    if len(entries) <= MAX_ENTRIES_PER_GENERATED_FILE:
        return {f"ScadaEventEmitter.{suffix}.g.cs": render_shard_cs_chunk(shard_name, entries)}
    out: dict[str, str] = {}
    chunks = [entries[i:i + MAX_ENTRIES_PER_GENERATED_FILE] for i in range(0, len(entries), MAX_ENTRIES_PER_GENERATED_FILE)]
    for idx, chunk in enumerate(chunks, start=1):
        fname = f"ScadaEventEmitter.{suffix}.g.cs" if idx == 1 else f"ScadaEventEmitter.{suffix}.Part{idx}.g.cs"
        out[fname] = render_shard_cs_chunk(shard_name, chunk)
    return out


def template_preview(tpl: Any) -> str:
    if isinstance(tpl, str):
        raw = tpl
    elif isinstance(tpl, dict):
        raw = f"[plural:{tpl.get('countParam')}] {tpl.get('other') or tpl.get('one') or ''}"
    else:
        raw = ""
    compact = " ".join(raw.split()).replace("|", "\\|")
    return compact if len(compact) <= 110 else compact[:107] + "..."


def entry_code_or_tag(entry: dict[str, Any]) -> str:
    ch = entry["channel"]
    if ch == "ALERT" and entry.get("alertDefaults"):
        ad = entry["alertDefaults"]
        return f"{ad['alarmCode']} ({ad['defaultSeverity']})"
    if ch == "MESSAGE" and entry.get("messageDefaults"):
        md = entry["messageDefaults"]
        ref = md.get("referenceCode")
        return f"{md['defaultUrgency']}" + (f" / {ref}" if ref else "")
    if ch == "NOTICE" and entry.get("noticeDefaults"):
        nd = entry["noticeDefaults"]
        return f"{nd['noticeTag']} ({nd['noticePriority']})"
    return "-"


def render_index_md(shards: dict[str, dict[str, Any]]) -> str:
    total = sum(len(d.get("entries", [])) for d in shards.values())
    lines: list[str] = [
        "<!-- AUTO-GENERATED by tools/messages/messages.py — edit data/messages/registry/*.json and run 'generate' -->",
        "# WindPark — Player Message & Alert Copy Index (`BL-184`)",
        "",
        f"Compact lookup table across all `7` domain shards (`{total}` authoritative `en-US` entries). Run `uv run tools/messages/messages.py show <MESSAGE_ID>` for full typed parameters and templates.",
        "",
        "| MessageId | Channel | Shard | Code / Tag | Params | en-US Preview |",
        "| :--- | :--- | :--- | :--- | :--- | :--- |",
    ]
    for shard_name in SHARD_SPECS:
        doc = shards[shard_name]
        for entry in doc.get("entries", []):
            mid = entry["messageId"]
            ch = entry["channel"]
            code_tag = entry_code_or_tag(entry)
            params = ", ".join(f"{p['name']}:{p['kind']}" for p in entry.get("requiredParams", [])) or "—"
            prev = template_preview(entry.get("template"))
            lines.append(f"| `{mid}` | `{ch}` | `{shard_name}` | `{code_tag}` | `{params}` | {prev} |")
    lines.append("")
    return "\n".join(lines)


def generate_outputs(check_only: bool = False) -> tuple[bool, list[str]]:
    errs = validate_all(REPO_ROOT)
    if errs:
        return False, errs

    shards, _ = load_all_shards()
    expected_files: dict[Path, str] = {
        GENERATED_CS_DIR / "ScadaEventEmitter.Core.g.cs": render_core_cs(shards),
        INDEX_MD_PATH: render_index_md(shards),
    }
    for shard_name in SHARD_SPECS:
        for cs_name, cs_content in render_shard_cs_files(shard_name, shards[shard_name]).items():
            expected_files[GENERATED_CS_DIR / cs_name] = cs_content

    drift: list[str] = []
    if check_only:
        for path, content in expected_files.items():
            if not path.exists():
                drift.append(f"Missing generated file: {path.relative_to(REPO_ROOT)}")
            else:
                existing = path.read_text(encoding="utf-8").replace("\r\n", "\n")
                if existing != content.replace("\r\n", "\n"):
                    drift.append(f"Out-of-date generated file: {path.relative_to(REPO_ROOT)} (run 'uv run tools/messages/messages.py generate')")
        if GENERATED_CS_DIR.exists():
            for existing_cs in sorted(GENERATED_CS_DIR.glob("*.g.cs")):
                if existing_cs not in expected_files:
                    drift.append(f"Unexpected generated file: {existing_cs.relative_to(REPO_ROOT)}")
        return len(drift) == 0, drift

    GENERATED_CS_DIR.mkdir(parents=True, exist_ok=True)
    INDEX_MD_PATH.parent.mkdir(parents=True, exist_ok=True)
    for path, content in expected_files.items():
        path.write_text(content, encoding="utf-8", newline="\n")
    for existing_cs in sorted(GENERATED_CS_DIR.glob("*.g.cs")):
        if existing_cs not in expected_files:
            existing_cs.unlink()

    return True, [str(p.relative_to(REPO_ROOT)) for p in expected_files]


def cmd_search(term: str) -> int:
    shards, errs = load_all_shards()
    if errs:
        for e in errs:
            print(f"[ERROR] {e}", file=sys.stderr)
        return 1
    q = term.lower().strip()
    hits = 0
    for shard_name, doc in shards.items():
        for entry in doc.get("entries", []):
            hay = " ".join([
                entry.get("messageId", ""),
                entry.get("channel", ""),
                shard_name,
                entry_code_or_tag(entry),
                template_preview(entry.get("template")),
            ]).lower()
            if q in hay:
                hits += 1
                print(
                    f"{entry['messageId']} [{entry['channel']} | {shard_name} | {entry_code_or_tag(entry)}]: "
                    f"{template_preview(entry.get('template'))}"
                )
    print(f"\nMatched {hits} message entry(ies).")
    return 0


def cmd_show(message_id: str) -> int:
    shards, errs = load_all_shards()
    if errs:
        for e in errs:
            print(f"[ERROR] {e}", file=sys.stderr)
        return 1
    target = message_id.strip().upper()
    for shard_name, doc in shards.items():
        for entry in doc.get("entries", []):
            if entry.get("messageId") == target:
                overlays: list[str] = []
                if LOCALES_DIR.exists():
                    for loc_dir in sorted(p for p in LOCALES_DIR.iterdir() if p.is_dir()):
                        lf = loc_dir / f"{shard_name}.json"
                        if lf.exists():
                            try:
                                ldoc = json.loads(lf.read_text(encoding="utf-8"))
                                if target in (ldoc.get("entries") or {}):
                                    overlays.append(loc_dir.name)
                            except Exception:
                                pass
                out = {
                    "domainShard": shard_name,
                    "localeOverlays": overlays,
                    "entry": entry,
                }
                print(json.dumps(out, indent=2, ensure_ascii=False))
                return 0
    print(f"MessageId '{target}' not found.", file=sys.stderr)
    return 1


def cmd_export_locale(locale: str, out_dir: str | None) -> int:
    shards, errs = load_all_shards()
    if errs:
        for e in errs:
            print(f"[ERROR] {e}", file=sys.stderr)
        return 1

    bundle: dict[str, Any] = {}
    for shard_name, doc in shards.items():
        entries_map: dict[str, Any] = {}
        for e in doc.get("entries", []):
            item: dict[str, Any] = {"template": e["template"]}
            if e.get("titleTemplate") is not None:
                item["titleTemplate"] = e["titleTemplate"]
            if e.get("detailTemplate") is not None:
                item["detailTemplate"] = e["detailTemplate"]
            entries_map[e["messageId"]] = item
        bundle[shard_name] = {
            "schemaVersion": doc.get("schemaVersion", "0.1.0"),
            "locale": locale,
            "domainShard": shard_name,
            "localeTerms": doc.get("localeTerms") or {},
            "entries": entries_map,
        }

    if out_dir:
        dest = Path(out_dir).resolve()
        if dest == (LOCALES_DIR / "en-US").resolve():
            print("[ERROR] Refusing to write duplicate data/messages/locales/en-US into Git.", file=sys.stderr)
            return 1
        dest.mkdir(parents=True, exist_ok=True)
        for shard_name, payload in bundle.items():
            (dest / f"{shard_name}.json").write_text(
                json.dumps(payload, indent=2, ensure_ascii=False) + "\n",
                encoding="utf-8",
                newline="\n",
            )
        print(f"Exported {len(bundle)} translator handoff shard(s) for '{locale}' to {dest}")
    else:
        print(json.dumps(bundle, indent=2, ensure_ascii=False))
    return 0


def cmd_audit_unused() -> int:
    shards, errs = load_all_shards()
    if errs:
        for e in errs:
            print(f"[ERROR] {e}", file=sys.stderr)
        return 1

    corpus_parts: list[str] = []
    for folder in (REPO_ROOT / "src", REPO_ROOT / "data" / "events", REPO_ROOT / "data" / "wrenches"):
        if not folder.exists():
            continue
        for f in folder.rglob("*"):
            if not f.is_file() or f.suffix.lower() not in {".cs", ".json"}:
                continue
            if GENERATED_CS_DIR in f.parents or f.parent == GENERATED_CS_DIR:
                continue
            corpus_parts.append(f.read_text(encoding="utf-8", errors="replace"))
    corpus = "\n".join(corpus_parts)

    unused: list[str] = []
    for shard_name, doc in shards.items():
        for entry in doc.get("entries", []):
            mid = entry["messageId"]
            const_name = to_pascal(mid)
            emit_name = f"Emit{const_name}"
            if mid not in corpus and const_name not in corpus and emit_name not in corpus:
                unused.append(f"{shard_name}: {mid}")

    if unused:
        print(f"Unused messageId entries ({len(unused)}):")
        for u in unused:
            print(f"  - {u}")
    else:
        print("All registered messageIds are referenced in C# or preset data.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="WindPark Domain-Sharded Message Registry CLI (BL-184)")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_search = sub.add_parser("search", help="Search message IDs, codes, and en-US templates")
    p_search.add_argument("term", help="Substring search query")

    p_show = sub.add_parser("show", help="Inspect a single MESSAGE_ID entry")
    p_show.add_argument("message_id", help="Canonical MESSAGE_ID")

    p_gen = sub.add_parser("generate", help="Regenerate ScadaEventEmitter.*.g.cs and data/messages/INDEX.md")
    p_gen.add_argument("--check", action="store_true", help="Fail if generated outputs are stale without writing")

    p_exp = sub.add_parser("export-locale", help="Export translator handoff bundle on demand")
    p_exp.add_argument("locale", help="Locale tag (e.g., en-US)")
    p_exp.add_argument("--out", help="Optional output directory outside data/messages/locales/en-US")

    sub.add_parser("validate", help="Validate registry shards, locale overlays, and playerOutputs[] references")
    sub.add_parser("audit-unused", help="Report messageIds unreferenced in non-generated C# or preset data")

    args = parser.parse_args()
    if args.cmd == "search":
        return cmd_search(args.term)
    if args.cmd == "show":
        return cmd_show(args.message_id)
    if args.cmd == "generate":
        ok, details = generate_outputs(check_only=args.check)
        if not ok:
            print("Message generation check FAILED:", file=sys.stderr)
            for d in details:
                print(f"  [ERROR] {d}", file=sys.stderr)
            return 1
        if args.check:
            print("Message codegen & INDEX.md parity PASSED.")
        else:
            print(f"Generated {len(details)} file(s): {', '.join(details)}")
        return 0
    if args.cmd == "export-locale":
        return cmd_export_locale(args.locale, args.out)
    if args.cmd == "validate":
        errs = validate_all(REPO_ROOT)
        if errs:
            print("Message registry validation FAILED:", file=sys.stderr)
            for e in errs:
                print(f"  [ERROR] {e}", file=sys.stderr)
            return 1
        shards, _ = load_all_shards()
        total = sum(len(d.get("entries", [])) for d in shards.values())
        print(f"Message registry validation PASSED: {len(shards)} shards, {total} entries.")
        return 0
    if args.cmd == "audit-unused":
        return cmd_audit_unused()
    return 1


if __name__ == "__main__":
    sys.exit(main())
