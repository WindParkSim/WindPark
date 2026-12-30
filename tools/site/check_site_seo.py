#!/usr/bin/env python3
"""Zero-dependency SEO, copy, link, and release-parity validator for site/.

Validates WindPark's promotional static site (https://windparksim.com/):
- site/robots.txt sitemap pointer
- site/sitemap.xml XML validity, apex URLs, lastmod dates, 1:1 HTML coverage,
  and referenced image file existence
- All site/**/*.html pages:
  - JSON-LD syntax validity
  - Consistent GTM bootstrap (GTM-M2J8LC6R)
  - faq.html navigation link presence
  - Zero em-dashes, Chaos/internal/privacy leaks, or third-party commercial
    SCADA/ticketing trademarks
  - Zero broken local href/src links
- Indexable pages (all HTML excluding 404.html):
  - canonical and og:url match the exact sitemap URL
  - HTML-unescaped meta description length within 135..160 characters
- Release-version parity across app.js, index.html, download.html, and all
  data-download-zip anchor URLs

Usage:
    uv run tools/site/check_site_seo.py
    uv run tools/site/check_site_seo.py --root . --json
"""

from __future__ import annotations

import argparse
import datetime as dt
import html
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Iterable

APEX_ORIGIN = "https://windparksim.com"
EXPECTED_SITEMAP_LINE = f"Sitemap: {APEX_ORIGIN}/sitemap.xml"
GTM_ID = "GTM-M2J8LC6R"
GTM_NOSCRIPT_MARKER = f"googletagmanager.com/ns.html?id={GTM_ID}"
MIN_META_DESC = 135
MAX_META_DESC = 160

SM_NS = {"sm": "http://www.sitemaps.org/schemas/sitemap/0.9", "img": "http://www.google.com/schemas/sitemap-image/1.1"}

LEAK_PATTERNS: tuple[tuple[str, re.Pattern[str], str], ...] = (
    ("chaos_leak", re.compile(r"\bchaos[\s_-]*engine\b", re.IGNORECASE), "Internal Chaos Engine reference."),
    ("chaos_leak", re.compile(r"\bchaosInternal\w*", re.IGNORECASE), "Hidden chaosInternal identifier."),
    ("chaos_leak", re.compile(r"\bpacingBudget\b"), "Hidden pacingBudget identifier."),
    ("chaos_leak", re.compile(r"\btrueRootCause\b"), "Hidden trueRootCause identifier."),
    ("chaos_leak", re.compile(r"\bpublicSentimentScore\b"), "Hidden publicSentimentScore identifier."),
    ("internal_jargon", re.compile(r"\bsimulation ticks?\b", re.IGNORECASE), "Internal simulation-tick jargon."),
    ("privacy_leak", re.compile(r"[A-Za-z]:\\Users\\[^\\\"\s<]+"), "Local Windows user path leaked."),
)

TRADEMARK_RE = re.compile(r"\b(?:WinCC|Jira|ServiceNow|PagerDuty|WindFREE)\b", re.IGNORECASE)
JSONLD_RE = re.compile(r'<script\s+type="application/ld\+json">(.*?)</script>', re.DOTALL | re.IGNORECASE)
META_DESC_RE = re.compile(r'<meta\s+name="description"\s+content="([^"]*)"', re.IGNORECASE)
CANONICAL_RE = re.compile(r'<link\s+rel="canonical"\s+href="([^"]*)"', re.IGNORECASE)
OG_URL_RE = re.compile(r'<meta\s+property="og:url"\s+content="([^"]*)"', re.IGNORECASE)
HREF_SRC_RE = re.compile(r'\b(href|src)="([^"]+)"', re.IGNORECASE)
DOWNLOAD_LINK_RE = re.compile(
    r'<a\b[^>]*\bdata-download-zip\b[^>]*\bhref="([^"]+)"|<a\b[^>]*\bhref="([^"]+)"[^>]*\bdata-download-zip\b',
    re.IGNORECASE,
)
LASTMOD_RE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
SEMVER_ZIP_URL_RE = re.compile(
    r"^https://github\.com/WindParkSim/WindPark/releases/download/(v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?)/WindPark-\1-win-x64\.zip$"
)


def _add(findings: list[dict[str, str]], rule: str, path: str, message: str) -> None:
    findings.append({"rule": rule, "file": path, "message": message})


def _expected_url(rel_posix: str) -> str:
    if rel_posix == "index.html":
        return f"{APEX_ORIGIN}/"
    return f"{APEX_ORIGIN}/{rel_posix}"


def _check_robots(site_dir: Path, findings: list[dict[str, str]]) -> None:
    robots = site_dir / "robots.txt"
    if not robots.is_file():
        _add(findings, "robots_missing", "site/robots.txt", "Missing site/robots.txt.")
        return
    content = robots.read_text(encoding="utf-8")
    if EXPECTED_SITEMAP_LINE not in content:
        _add(findings, "robots_sitemap", "site/robots.txt", f"Expected '{EXPECTED_SITEMAP_LINE}'.")


def _check_sitemap(site_dir: Path, indexable_rels: list[str], findings: list[dict[str, str]]) -> set[str]:
    sitemap_path = site_dir / "sitemap.xml"
    if not sitemap_path.is_file():
        _add(findings, "sitemap_missing", "site/sitemap.xml", "Missing site/sitemap.xml.")
        return set()

    try:
        tree = ET.parse(sitemap_path)
    except ET.ParseError as exc:
        _add(findings, "sitemap_xml", "site/sitemap.xml", f"Invalid XML: {exc}")
        return set()

    root = tree.getroot()
    seen: set[str] = set()
    for url_el in root.findall("sm:url", SM_NS):
        loc_el = url_el.find("sm:loc", SM_NS)
        if loc_el is None or not (loc_el.text or "").strip():
            _add(findings, "sitemap_loc", "site/sitemap.xml", "<url> entry missing <loc>.")
            continue
        loc = loc_el.text.strip()
        if not loc.startswith(f"{APEX_ORIGIN}/"):
            _add(findings, "sitemap_origin", "site/sitemap.xml", f"Non-apex sitemap URL: {loc}")
        if loc in seen:
            _add(findings, "sitemap_duplicate", "site/sitemap.xml", f"Duplicate sitemap URL: {loc}")
        seen.add(loc)

        lastmod_el = url_el.find("sm:lastmod", SM_NS)
        if lastmod_el is None or not (lastmod_el.text or "").strip():
            _add(findings, "sitemap_lastmod", "site/sitemap.xml", f"Missing <lastmod> for {loc}")
        else:
            lm = lastmod_el.text.strip()
            if not LASTMOD_RE.match(lm):
                _add(findings, "sitemap_lastmod", "site/sitemap.xml", f"Invalid <lastmod> format '{lm}' for {loc}")
            else:
                try:
                    dt.date.fromisoformat(lm)
                except ValueError:
                    _add(findings, "sitemap_lastmod", "site/sitemap.xml", f"Invalid calendar date '{lm}' for {loc}")

        for img_loc_el in url_el.findall("img:image/img:loc", SM_NS):
            img_loc = (img_loc_el.text or "").strip()
            if not img_loc.startswith(f"{APEX_ORIGIN}/"):
                _add(findings, "sitemap_image_origin", "site/sitemap.xml", f"Non-apex image URL: {img_loc}")
                continue
            rel_img = img_loc.removeprefix(f"{APEX_ORIGIN}/")
            if not (site_dir / rel_img).is_file():
                _add(findings, "sitemap_image_missing", "site/sitemap.xml", f"Missing image file: site/{rel_img}")

    expected_urls = {_expected_url(rel) for rel in indexable_rels}
    for missing_url in sorted(expected_urls - seen):
        _add(findings, "sitemap_missing_url", "site/sitemap.xml", f"HTML page missing from sitemap: {missing_url}")
    for extra_url in sorted(seen - expected_urls):
        _add(findings, "sitemap_extra_url", "site/sitemap.xml", f"Sitemap URL has no matching HTML file: {extra_url}")

    return seen


def _check_html_files(
    site_dir: Path,
    html_files: list[Path],
    findings: list[dict[str, str]],
) -> list[tuple[str, str]]:
    download_urls: list[tuple[str, str]] = []
    site_resolved = site_dir.resolve()

    for path in html_files:
        rel_posix = path.relative_to(site_dir).as_posix()
        report_path = f"site/{rel_posix}"
        text = path.read_text(encoding="utf-8")

        # 1. JSON-LD syntax
        for idx, block in enumerate(JSONLD_RE.findall(text), start=1):
            try:
                json.loads(block)
            except json.JSONDecodeError as exc:
                _add(findings, "jsonld_invalid", report_path, f"JSON-LD block #{idx} failed to parse: {exc}")

        # 2. GTM bootstrap
        if GTM_ID not in text or GTM_NOSCRIPT_MARKER not in text:
            _add(findings, "gtm_missing", report_path, f"Missing GTM bootstrap or noscript iframe for {GTM_ID}.")

        # 3. FAQ link wiring
        if "faq.html" not in text:
            _add(findings, "faq_unlinked", report_path, "Page does not link to faq.html.")

        # 4. Zero em-dashes
        if "\u2014" in text or "&mdash;" in text or "&#8212;" in text:
            _add(findings, "em_dash", report_path, "Em-dash found; use periods, commas, colons, or parentheses.")

        # 5. Chaos / internal / privacy leaks
        for rule, pattern, desc in LEAK_PATTERNS:
            m = pattern.search(text)
            if m:
                _add(findings, rule, report_path, f"{desc} Match: '{m.group(0)}'")

        # 6. Third-party commercial SCADA/ticketing trademarks
        tm = TRADEMARK_RE.search(text)
        if tm:
            _add(findings, "trademark", report_path, f"Third-party trademark found: '{tm.group(0)}'")

        # 7. Broken local href/src
        for attr, val in HREF_SRC_RE.findall(text):
            if val.startswith(("http://", "https://", "mailto:", "#", "data:", "javascript:")):
                continue
            clean = val.split("#", 1)[0].split("?", 1)[0]
            if not clean:
                continue
            if clean.startswith("/"):
                target = site_resolved / "index.html" if clean == "/" else (site_resolved / clean.lstrip("/")).resolve()
            else:
                target = (path.parent / clean).resolve()
            if target.is_dir():
                target = target / "index.html"
            if not target.exists():
                _add(findings, "broken_link", report_path, f"Broken local {attr}=\"{val}\"")

        # 8. Indexable SEO checks
        if rel_posix != "404.html":
            expected_url = _expected_url(rel_posix)

            can_match = CANONICAL_RE.search(text)
            if not can_match:
                _add(findings, "canonical_missing", report_path, "Missing <link rel=\"canonical\">.")
            elif can_match.group(1) != expected_url:
                _add(findings, "canonical_mismatch", report_path, f"Expected canonical '{expected_url}', got '{can_match.group(1)}'.")

            og_match = OG_URL_RE.search(text)
            if not og_match:
                _add(findings, "og_url_missing", report_path, "Missing <meta property=\"og:url\">.")
            elif og_match.group(1) != expected_url:
                _add(findings, "og_url_mismatch", report_path, f"Expected og:url '{expected_url}', got '{og_match.group(1)}'.")

            desc_match = META_DESC_RE.search(text)
            if not desc_match:
                _add(findings, "meta_desc_missing", report_path, "Missing <meta name=\"description\">.")
            else:
                desc_len = len(html.unescape(desc_match.group(1)))
                if not (MIN_META_DESC <= desc_len <= MAX_META_DESC):
                    _add(
                        findings,
                        "meta_desc_length",
                        report_path,
                        f"Meta description length {desc_len} outside {MIN_META_DESC}..{MAX_META_DESC} chars.",
                    )

        # 9. Collect download links for release parity check
        for m in DOWNLOAD_LINK_RE.finditer(text):
            href = m.group(1) or m.group(2)
            download_urls.append((report_path, href))

    return download_urls


def _check_release_parity(
    site_dir: Path,
    download_urls: list[tuple[str, str]],
    findings: list[dict[str, str]],
) -> str | None:
    app_js = site_dir / "assets" / "app.js"
    if not app_js.is_file():
        _add(findings, "app_js_missing", "site/assets/app.js", "Missing site/assets/app.js.")
        return None

    app_text = app_js.read_text(encoding="utf-8")
    rel_m = re.search(r'release_version:\s*"([^"]+)"', app_text)
    fn_m = re.search(r'file_name:\s*"([^"]+)"', app_text)
    if not rel_m:
        _add(findings, "version_missing", "site/assets/app.js", "Missing release_version in app.js.")
        return None
    if not fn_m:
        _add(findings, "version_missing", "site/assets/app.js", "Missing file_name in app.js.")
        return None

    v_tag = rel_m.group(1)
    if not v_tag.startswith("v"):
        _add(findings, "version_format", "site/assets/app.js", f"release_version should start with 'v', got '{v_tag}'.")
    bare_ver = v_tag.removeprefix("v")
    expected_filename = f"WindPark-{v_tag}-win-x64.zip"
    if fn_m.group(1) != expected_filename:
        _add(
            findings,
            "version_mismatch",
            "site/assets/app.js",
            f"Expected file_name '{expected_filename}', got '{fn_m.group(1)}'.",
        )

    expected_zip_url = f"https://github.com/WindParkSim/WindPark/releases/download/{v_tag}/{expected_filename}"

    # index.html softwareVersion + downloadUrl
    index_path = site_dir / "index.html"
    if index_path.is_file():
        idx_text = index_path.read_text(encoding="utf-8")
        sv_m = re.search(r'"softwareVersion":\s*"([^"]+)"', idx_text)
        if not sv_m:
            _add(findings, "version_missing", "site/index.html", "Missing JSON-LD softwareVersion.")
        elif sv_m.group(1) != bare_ver:
            _add(
                findings,
                "version_mismatch",
                "site/index.html",
                f"Expected softwareVersion '{bare_ver}', got '{sv_m.group(1)}'.",
            )
        du_m = re.search(r'"downloadUrl":\s*"([^"]+)"', idx_text)
        if not du_m:
            _add(findings, "version_missing", "site/index.html", "Missing JSON-LD downloadUrl.")
        elif du_m.group(1) != expected_zip_url:
            _add(
                findings,
                "version_mismatch",
                "site/index.html",
                f"Expected downloadUrl '{expected_zip_url}', got '{du_m.group(1)}'.",
            )

    # download.html Latest Release header
    dl_path = site_dir / "download.html"
    if dl_path.is_file():
        dl_text = dl_path.read_text(encoding="utf-8")
        lr_m = re.search(r"Latest Release:\s*<code>([^<]+)</code>", dl_text)
        if not lr_m:
            _add(findings, "version_missing", "site/download.html", "Missing 'Latest Release: <code>...</code>' heading.")
        elif lr_m.group(1) != v_tag:
            _add(
                findings,
                "version_mismatch",
                "site/download.html",
                f"Expected Latest Release '{v_tag}', got '{lr_m.group(1)}'.",
            )

    # Every data-download-zip anchor across site/
    for report_path, href in download_urls:
        if href != expected_zip_url:
            tag_info = " (unexpected format)" if not SEMVER_ZIP_URL_RE.match(href) else ""
            _add(
                findings,
                "version_mismatch",
                report_path,
                f"data-download-zip href '{href}' != '{expected_zip_url}'{tag_info}.",
            )

    return v_tag


def check_site(root: Path) -> dict[str, object]:
    site_dir = root / "site"
    findings: list[dict[str, str]] = []

    if not site_dir.is_dir():
        _add(findings, "site_missing", "site/", "Directory site/ does not exist.")
        return {"ok": False, "htmlCount": 0, "indexableCount": 0, "releaseVersion": None, "findingCount": len(findings), "findings": findings}

    html_files = sorted(site_dir.rglob("*.html"))
    indexable_rels = [p.relative_to(site_dir).as_posix() for p in html_files if p.name != "404.html"]

    _check_robots(site_dir, findings)
    _check_sitemap(site_dir, indexable_rels, findings)
    download_urls = _check_html_files(site_dir, html_files, findings)
    release_version = _check_release_parity(site_dir, download_urls, findings)

    return {
        "ok": len(findings) == 0,
        "htmlCount": len(html_files),
        "indexableCount": len(indexable_rels),
        "releaseVersion": release_version,
        "findingCount": len(findings),
        "findings": findings,
    }


def main(argv: Iterable[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Validate WindPark promotional site SEO, links, and release parity.")
    parser.add_argument("--root", type=Path, default=Path("."), help="Repository root directory.")
    parser.add_argument("--json", action="store_true", help="Emit JSON report.")
    args = parser.parse_args(list(argv) if argv is not None else None)

    result = check_site(args.root.resolve())
    if args.json:
        print(json.dumps(result, indent=2))
    elif result["ok"]:
        print(
            f"Site SEO check PASSED: {result['htmlCount']} HTML files "
            f"({result['indexableCount']} indexable), sitemap/robots valid, "
            f"release {result['releaseVersion']} in sync, 0 findings."
        )
    else:
        print(f"Site SEO check FAILED: {result['findingCount']} finding(s):")
        for f in result["findings"]:  # type: ignore[union-attr]
            print(f"  [{f['rule']}] {f['file']}: {f['message']}")
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
