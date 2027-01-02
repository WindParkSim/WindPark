#!/usr/bin/env python3
"""Reusable player-facing copy auditor for WindPark (BL-150).

Scans player-facing string literals across src/ui/, src/contracts/, src/engines/,
data/, and docs/catalog/ for internal engine/tick jargon, em-dashes, raw enum
leaks, Chaos/hidden-state terms, and non-IEEE 'wind farm' phrasing while
filtering out code identifiers, comments, internal bus/debug events, and JSON
schema keys.

Usage:
    uv run tools/copy-audit/scan_copy.py
    uv run tools/copy-audit/scan_copy.py --root . --json
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path
from typing import Iterable

SCAN_TARGETS: tuple[tuple[str, tuple[str, ...]], ...] = (
    ("src/ui", (".cs", ".xaml")),
    ("src/contracts", (".cs",)),
    ("src/engines", (".cs",)),
    ("data", (".json",)),
    ("docs/catalog/maps", (".md",)),
)

# Files that are intentionally developer/debug/stress/internal-capture-only and not player-facing.
IGNORED_FILE_NAME_RE = re.compile(r"^(?:Debug|StressTest|ScreenshotOutputManager).*\.(?:cs|xaml)$", re.IGNORECASE)
IGNORED_PATH_PARTS = ("bin", "obj", ".git", "__pycache__")

# Allowed narrow Promotional phrases (e.g., Welcome dialog opening line).
PROMOTIONAL_ALLOWLIST: tuple[str, ...] = (
    "simulation of a utility-grade wind power plant",
    "full-featured simulation of a utility-grade wind power plant",
)

# JSON keys that hold player-facing copy (all other JSON keys hold IDs, enum values, or numeric fields).
PLAYER_FACING_JSON_KEYS = frozenset({
    "displayName",
    "offshoreName",
    "description",
    "effect",
    "perks",
    "summary",
    "title",
    "tooltip",
    "label",
    "notes",
    "lotoSummary",
    "otSensorNote",
    "rackSpecLabel",
    "phases",
    "message",
    "alarmText",
    "clueText",
    "flavorText",
    "warningText",
    "template",
    "titleTemplate",
    "detailTemplate",
    "zero",
    "one",
    "two",
    "few",
    "many",
    "other",
})

# C# / XAML line contexts that are strictly internal identifiers or non-player-facing diagnostics.
INTERNAL_LINE_RE = re.compile(
    r"""(?x)
    ^\s*(?://|///|\*|/\*)                          # C# comments
    | \bEventVisibility\.(?:INTERNAL_BUS_ONLY|DEV_DIAGNOSTIC_ONLY)\b
    | \bEventType\s*[:=]
    | \bEventId\s*[:=]
    | \bCommandId\s*[:=]
    | \bCommandParameter\s*=
    | \bActionBtnTag\s*[:=]
    | \bActionBtnControlId\s*[:=]
    | \bAlarmCode\s*[:=]
    | \bTemplateId\s*[:=]
    | \bDebugTag\.Info\s*=
    | \b(?:x:Name|Name|Key|ResourceKey|x:Key|ConverterParameter|Tag)\s*=\s*"
    | \b(?:StaticResource|DynamicResource|Binding|x:Static)\b
    | \bDeriveSubstream\s*\(
    | \bThrow(?:If|Invalid|Argument)
    | \bnew\s+(?:InvalidOperation|Argument|NotSupported|FileNotFound|DirectoryNotFound)Exception\b
    | \bthrow\s+new\s+
    | \bConsole\.Write
    | \bDebug\.Write
    | \bLogger\.
    | \bDiagnosticLogger
    | \bDebugLog
    | \b\[(?:JsonPropertyName|Obsolete|SuppressMessage|DescriptionAttribute)
    | \bnameof\s*\(
    | \bMetadata\s*\[\s*"
    | \bPayload\.(?:TryGetValue|ContainsKey)\s*\(
    | \bPayload\s*\[\s*"
    | \bTryGetValue\s*\(
    | \bStartsWith\s*\(
    | \bEndsWith\s*\(
    | \bContains\s*\(\s*"
    | \bEquals\s*\(
    | \bstring\.Equals\s*\(
    | \bOrdinalIgnoreCase\b
    | \bACTION_BTN:
    | \bWP_
    | \bWP-
    | \bvar\s+\w*key\w*\s*=
    | \bconst\s+string\s+\w*(?:Id|Key|Tag|Code|Path|Pattern|Regex)\s*=
    | \bregex\b|\bRegex\b
    | \bSensorSource\b|\["sensorSource"\]
    """,
    re.IGNORECASE,
)

# XAML attributes that carry player-facing text.
XAML_TEXT_ATTR_RE = re.compile(
    r'\b(?:Text|Content|Header|Title|ToolTip|AutomationProperties\.Name)\s*=\s*"([^"]*)"'
)

# C# string literal extraction (handles verbatim @"..." and normal/interpolated "..." loosely).
CS_STRING_RE = re.compile(r'@?"((?:\\.|""|[^"\\])*)"')

# Rules: (rule_id, compiled_regex, description)
RULES: tuple[tuple[str, re.Pattern[str], str], ...] = (
    (
        "tick_jargon",
        re.compile(r"\b(?:next\s+tick|0-tick|ticks?|reconcil(?:e|ing|ed|es|iation)|unpause|simulation)\b", re.IGNORECASE),
        "Internal tick/simulation jargon leaked to player-facing copy.",
    ),
    (
        "spool_tick_abbrev",
        re.compile(r"(?<![.\d])\b\d+t\b"),
        "Spool-tick abbreviation (e.g., '3t') leaked to player-facing copy.",
    ),
    (
        "em_dash",
        re.compile(r"\u2014"),
        "Em-dash ('—') prohibited in WindPark copy.",
    ),
    (
        "raw_enum",
        re.compile(
            r"\b(?:MANUAL_[A-Z0-9_]+|AUTO_STANDBY|IDLE_OFF|START_RUN|"
            r"GRID_STATION_SERVICE|BACKUP_DIESEL_GENERATOR|BESS_ISLANDED_PCS|"
            r"UPS_BATTERY|DE_ENERGIZED)\b"
        ),
        "Raw SCREAMING_SNAKE_CASE enum name leaked to player-facing copy.",
    ),
    (
        "internal_leak",
        re.compile(
            r"\b(?:Chaos\s+Engine|chaosInternal\w*|pacingBudget|trueRootCause|publicSentimentScore)\b|exp/ui-flat-hmi",
            re.IGNORECASE,
        ),
        "Hidden Chaos / internal architecture identifier leaked to player-facing copy.",
    ),
    (
        "wind_farm",
        re.compile(r"\bwind\s+farms?\b", re.IGNORECASE),
        "Use IEEE facility naming ('wind power plant' / 'plant') instead of 'wind farm'.",
    ),
    (
        "mojibake",
        re.compile(r"Ã.|Â°|Â·|â€|â†|â€”|â€“|â‰|ï»¿"),
        "UTF-8 mojibake sequence detected; save text with clean UTF-8 characters.",
    ),
    (
        "bracket_entity_prefix",
        re.compile(r"^\[[A-Z]{2,5}-\d{3}\]"),
        "Use canonical 'ENTITY-001: ' prefix instead of '[ENTITY-001]' bracket prefix.",
    ),
)

# Phrases that are pure UI code/identifiers if they appear alone as a string literal.
CODE_TOKEN_ONLY_RE = re.compile(r"^[A-Za-z0-9_.:/\-]+$")
INTERPOLATION_RE = re.compile(r"\{[^{}]*\}")


def _is_allowlisted(text: str) -> bool:
    lower = text.lower()
    return any(phrase in lower for phrase in PROMOTIONAL_ALLOWLIST)


def _strip_interpolations(text: str) -> str:
    return INTERPOLATION_RE.sub(" ", text)


def _check_text(
    findings: list[dict[str, object]],
    rel_path: str,
    line_no: int,
    text: str,
) -> None:
    if not text or not text.strip():
        return
    if _is_allowlisted(text):
        return
    if "ACTION_BTN:" in text or text.startswith(("WP_", "WP-", "avares://", "pack://")):
        return
    # Skip single-token code keys like "durationTicks" or "AUTO_STANDBY" used in switch/dict lookups
    # unless they contain an em-dash or are inside prose with spaces.
    is_prose = " " in text.strip()
    cleaned = _strip_interpolations(text)

    for rule_id, pattern, message in RULES:
        if rule_id == "em_dash" and text.strip() == "\u2014":
            continue
        if rule_id == "bracket_entity_prefix" and not is_prose:
            continue
        if rule_id in ("raw_enum", "tick_jargon", "spool_tick_abbrev", "wind_farm") and not is_prose:
            # Allow standalone enum constants in C# dictionaries/switches/JSON enum fields;
            # still catch standalone em-dash and internal_leak tokens.
            if rule_id != "raw_enum":
                pass
            else:
                continue
        if rule_id == "tick_jargon" and not is_prose and CODE_TOKEN_ONLY_RE.match(text.strip()):
            continue
        if rule_id == "spool_tick_abbrev" and not is_prose:
            continue
        for m in pattern.finditer(cleaned):
            # Ignore exact match on allowlisted substring when inside a longer sentence.
            findings.append({
                "file": rel_path,
                "line": line_no,
                "rule": rule_id,
                "match": m.group(0),
                "message": message,
                "text": text.strip()[:160],
            })
            break  # One finding per rule per string literal keeps reports compact.


def _is_ignored_file(path: Path) -> bool:
    if any(part in IGNORED_PATH_PARTS for part in path.parts):
        return True
    if IGNORED_FILE_NAME_RE.match(path.name):
        return True
    return False


def _scan_xaml(path: Path, rel_path: str, findings: list[dict[str, object]]) -> None:
    content = path.read_text(encoding="utf-8", errors="replace")
    # Strip XML comments while preserving line numbers.
    content = re.sub(r"<!--.*?-->", lambda m: "\n" * m.group(0).count("\n"), content, flags=re.DOTALL)
    for line_no, line in enumerate(content.splitlines(), start=1):
        for m in XAML_TEXT_ATTR_RE.finditer(line):
            val = m.group(1)
            if val.startswith("{") and val.endswith("}"):
                continue
            _check_text(findings, rel_path, line_no, val)


def _scan_cs(path: Path, rel_path: str, findings: list[dict[str, object]]) -> None:
    content = path.read_text(encoding="utf-8", errors="replace")
    lines = content.splitlines()
    in_block_comment = False
    in_internal_event = False
    internal_brace_depth = 0

    for line_no, line in enumerate(lines, start=1):
        stripped = line.strip()
        if in_block_comment:
            if "*/" in stripped:
                in_block_comment = False
            continue
        if stripped.startswith("/*"):
            if "*/" not in stripped:
                in_block_comment = True
            continue
        if stripped.startswith("//"):
            continue

        # Skip multiline EventEnvelope blocks tagged INTERNAL_BUS_ONLY or DEV_DIAGNOSTIC_ONLY.
        if "INTERNAL_BUS_ONLY" in line or "DEV_DIAGNOSTIC_ONLY" in line:
            in_internal_event = True
            internal_brace_depth = 0
            continue
        if in_internal_event:
            internal_brace_depth += line.count("(") - line.count(")")
            if ");" in line and internal_brace_depth <= 0:
                in_internal_event = False
            continue

        if INTERNAL_LINE_RE.search(line):
            continue

        # Look ahead 1-6 lines for EventVisibility.INTERNAL_BUS_ONLY / DEV_DIAGNOSTIC_ONLY on emitted.Add(new EventEnvelope(...)).
        if "Summary:" in line or "EventType:" in line:
            window = "\n".join(lines[max(0, line_no - 6):min(len(lines), line_no + 6)])
            if "INTERNAL_BUS_ONLY" in window or "DEV_DIAGNOSTIC_ONLY" in window:
                continue

        # Skip lines whose only string literals are dictionary lookups or pure formatting tokens.
        code_no_comment = line.split("//", 1)[0]
        for m in CS_STRING_RE.finditer(code_no_comment):
            val = m.group(1)
            # Filter out attribute arguments / nameof-like / switch arms.
            if " => " in code_no_comment and code_no_comment.index(" => ") > m.start():
                continue
            if code_no_comment.lstrip().startswith("case "):
                continue
            if "EventType" in code_no_comment and "Summary" not in code_no_comment:
                continue
            # Filter out internal event Summary lines with "Internal " prefix.
            if "Summary:" in code_no_comment and val.startswith("Internal "):
                continue
            _check_text(findings, rel_path, line_no, val)


def _walk_json(
    node: object,
    key: str,
    rel_path: str,
    findings: list[dict[str, object]],
    skip_description: bool = False,
) -> None:
    if isinstance(node, dict):
        if key == "localeTerms":
            for term_val in node.values():
                if isinstance(term_val, str):
                    _check_text(findings, rel_path, 0, term_val)
            return
        for k, v in node.items():
            _walk_json(v, k, rel_path, findings, skip_description=skip_description)
    elif isinstance(node, list):
        for item in node:
            _walk_json(item, key, rel_path, findings, skip_description=skip_description)
    elif isinstance(node, str) and key in PLAYER_FACING_JSON_KEYS:
        if skip_description and key == "description":
            return
        _check_text(findings, rel_path, 0, node)


def _scan_json(path: Path, rel_path: str, findings: list[dict[str, object]]) -> None:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (json.JSONDecodeError, UnicodeDecodeError):
        return
    # Event/wrench/message-param design descriptions are developer-only notes (never rendered in player UI).
    skip_desc = rel_path.startswith(("data/events/", "data/wrenches/", "data/messages/"))
    _walk_json(data, "", rel_path, findings, skip_description=skip_desc)


def _scan_markdown(path: Path, rel_path: str, findings: list[dict[str, object]]) -> None:
    # Only scan player-facing prose lines (skip YAML frontmatter & code fences & internal-only catalog notes).
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    in_frontmatter = False
    in_fence = False
    for line_no, line in enumerate(lines, start=1):
        stripped = line.strip()
        if line_no == 1 and stripped == "---":
            in_frontmatter = True
            continue
        if in_frontmatter:
            if stripped == "---":
                in_frontmatter = False
            continue
        if stripped.startswith("```"):
            in_fence = not in_fence
            continue
        if in_fence or not stripped or stripped.startswith("|") or stripped.startswith("#"):
            continue
        # Only inspect explicit player-facing fields in catalog Markdown.
        if re.match(r"^(?:-\s*\*\*(?:Description|Summary|Alarm|Text|Title|Player[^*]*|Message|Effect)[^*]*\*\*)", stripped, re.IGNORECASE):
            _check_text(findings, rel_path, line_no, stripped)


def scan_repository(root: Path) -> list[dict[str, object]]:
    findings: list[dict[str, object]] = []
    for rel_dir, exts in SCAN_TARGETS:
        target = root / rel_dir
        if not target.exists():
            continue
        for path in sorted(target.rglob("*")):
            if not path.is_file() or path.suffix.lower() not in exts:
                continue
            if _is_ignored_file(path):
                continue
            rel_path = path.relative_to(root).as_posix()
            suffix = path.suffix.lower()
            if suffix == ".xaml":
                _scan_xaml(path, rel_path, findings)
            elif suffix == ".cs":
                _scan_cs(path, rel_path, findings)
            elif suffix == ".json":
                _scan_json(path, rel_path, findings)
            elif suffix == ".md":
                _scan_markdown(path, rel_path, findings)
    return findings


def main(argv: Iterable[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Audit WindPark player-facing copy (BL-150).")
    parser.add_argument("--root", type=Path, default=Path("."), help="Repository root directory.")
    parser.add_argument("--json", action="store_true", help="Emit findings as JSON.")
    args = parser.parse_args(list(argv) if argv is not None else None)

    root = args.root.resolve()
    findings = scan_repository(root)

    if args.json:
        print(json.dumps({"findingCount": len(findings), "findings": findings}, indent=2, ensure_ascii=False))
    elif not findings:
        print("WindPark copy audit PASSED: 0 player-facing copy findings.")
    else:
        print(f"WindPark copy audit found {len(findings)} finding(s):")
        for f in findings:
            loc = f"{f['file']}:{f['line']}" if f["line"] else f"{f['file']}"
            print(f"  [{f['rule']}] {loc} -> '{f['match']}' in: {f['text']}")

    return 0 if not findings else 1


if __name__ == "__main__":
    sys.exit(main())
