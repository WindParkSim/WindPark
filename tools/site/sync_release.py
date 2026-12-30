#!/usr/bin/env python3
"""Zero-dependency release-to-site version synchronization tool for site/.

Updates current release links, structured metadata, checksums, archive size,
GTM tracking metadata, and sitemap <lastmod> dates across WindPark's
promotional website while preserving all historical release entries inside
site/changelog.html (<main>...</main>).

Usage:
    uv run tools/site/sync_release.py --version 0.8.2-playtest --size "70.10 MB" --sha256 <64-hex> --lastmod 2027-01-05 --touch-changelog
    uv run tools/site/sync_release.py --version 0.8.1-playtest --size "69.32 MB" --sha256 ac3ea6b2... --check
"""

from __future__ import annotations

import argparse
import datetime as dt
import re
import sys
from pathlib import Path
from typing import Iterable

SEMVER_RE = re.compile(r"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")
SIZE_RE = re.compile(r"^\d+(?:\.\d+)?\s*(?:KB|MB|GB)$")
SHA256_RE = re.compile(r"^[0-9a-fA-F]{64}$")
DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}$")

MAIN_BLOCK_RE = re.compile(r"(<main\b[^>]*>.*?</main>)", re.DOTALL | re.IGNORECASE)
ZIP_DOWNLOAD_RE = re.compile(
    r"releases/download/v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?/WindPark-v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?-win-x64\.zip(?!\.sigstore\.json)"
)
MOBILE_CTA_RE = re.compile(r"Download for Windows 11 \(v[^)]+\)")


def _normalize_version(raw: str) -> str:
    bare = raw.strip().removeprefix("v")
    if not SEMVER_RE.match(bare):
        raise ValueError(f"Invalid SemVer version '{raw}'. Expected format like '0.8.2-playtest' or '1.0.0'.")
    return bare


def _normalize_size(raw: str) -> str:
    cleaned = " ".join(raw.strip().split())
    if not SIZE_RE.match(cleaned):
        raise ValueError(f"Invalid archive size '{raw}'. Expected format like '69.32 MB'.")
    return cleaned


def _normalize_sha256(raw: str) -> str:
    cleaned = raw.strip().lower()
    if not SHA256_RE.match(cleaned):
        raise ValueError(f"Invalid SHA-256 digest '{raw}'. Expected 64 hexadecimal characters.")
    return cleaned


def _normalize_date(raw: str) -> str:
    cleaned = raw.strip()
    if not DATE_RE.match(cleaned):
        raise ValueError(f"Invalid date '{raw}'. Expected YYYY-MM-DD.")
    dt.date.fromisoformat(cleaned)
    return cleaned


def _update_html_chrome(text: str, bare_ver: str) -> str:
    v_tag = f"v{bare_ver}"
    text = ZIP_DOWNLOAD_RE.sub(f"releases/download/{v_tag}/WindPark-{v_tag}-win-x64.zip", text)
    text = MOBILE_CTA_RE.sub(f"Download for Windows 11 ({v_tag})", text)
    return text


def _update_index_html(text: str, bare_ver: str, size: str | None) -> str:
    v_tag = f"v{bare_ver}"
    text = re.sub(r'("softwareVersion":\s*")[^"]+(")', rf"\g<1>{bare_ver}\g<2>", text)
    text = re.sub(
        r'("downloadUrl":\s*"https://github\.com/WindParkSim/WindPark/releases/download/)v[^"]+/WindPark-v[^"]+-win-x64\.zip(")',
        rf"\g<1>{v_tag}/WindPark-{v_tag}-win-x64.zip\g<2>",
        text,
    )
    text = re.sub(r"(<span>)v[^\s<]+(\s+&bull;\s+Portable ZIP</span>)", rf"\g<1>{v_tag}\g<2>", text)
    if size is not None:
        text = re.sub(
            r"(Free open-playtest portable release \(<code>)v[^<]+(</code>,\s*)[^)]+?(\s+portable ZIP\))",
            rf"\g<1>{v_tag}\g<2>{size}\g<3>",
            text,
        )
    else:
        text = re.sub(
            r"(Free open-playtest portable release \(<code>)v[^<]+(</code>,\s*[^)]+?\s+portable ZIP\))",
            rf"\g<1>{v_tag}\g<2>",
            text,
        )
    return text


def _update_download_html(text: str, bare_ver: str, size: str | None, sha256: str | None) -> str:
    v_tag = f"v{bare_ver}"
    ver_pat = r"v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?"

    # Meta/OG/Twitter tags mentioning the current release version
    for meta_re in (
        re.compile(rf'(<meta\s+name="description"\s+content="[^"]*?){ver_pat}([^"]*")', re.IGNORECASE),
        re.compile(rf'(<meta\s+property="og:title"\s+content="[^"]*?){ver_pat}([^"]*")', re.IGNORECASE),
        re.compile(rf'(<meta\s+name="twitter:title"\s+content="[^"]*?){ver_pat}([^"]*")', re.IGNORECASE),
    ):
        text = meta_re.sub(rf"\g<1>{v_tag}\g<2>", text)

    text = re.sub(r"(Latest Release:\s*<code>)v[^<]+(</code>)", rf"\g<1>{v_tag}\g<2>", text)
    text = re.sub(rf"WindPark-{ver_pat}-win-x64\.zip", f"WindPark-{v_tag}-win-x64.zip", text)
    text = re.sub(rf"releases/download/{ver_pat}/", f"releases/download/{v_tag}/", text)
    text = re.sub(rf"releases/tag/{ver_pat}", f"releases/tag/{v_tag}", text)
    text = re.sub(r"(<span>Version</span><strong>)v[^<]+(</strong>)", rf"\g<1>{v_tag}\g<2>", text)
    text = re.sub(r"(# PowerShell SHA-256 check for )v[^\r\n]+", rf"\g<1>{v_tag}", text)

    if size is not None:
        text = re.sub(r"(<span>Archive Size</span><strong>)[^<]+(</strong>)", rf"\g<1>{size}\g<2>", text)
    if sha256 is not None:
        text = re.sub(r"(# Expected SHA-256:\s*)[0-9a-fA-F]{64}", rf"\g<1>{sha256}", text)

    return text


def _update_app_js(text: str, bare_ver: str) -> str:
    v_tag = f"v{bare_ver}"
    text = re.sub(r'(release_version:\s*")v[^"]+(")', rf"\g<1>{v_tag}\g<2>", text)
    text = re.sub(r'(file_name:\s*")WindPark-v[^"]+-win-x64\.zip(")', rf"\g<1>WindPark-{v_tag}-win-x64.zip\g<2>", text)
    return text


def _update_sitemap_lastmod(text: str, lastmod: str, touch_changelog: bool) -> str:
    target_locs = [
        "https://windparksim.com/",
        "https://windparksim.com/download.html",
    ]
    if touch_changelog:
        target_locs.append("https://windparksim.com/changelog.html")

    for loc in target_locs:
        escaped = re.escape(loc)
        text = re.sub(
            rf"(<loc>{escaped}</loc>\s*<lastmod>)\d{{4}}-\d{{2}}-\d{{2}}(</lastmod>)",
            rf"\g<1>{lastmod}\g<2>",
            text,
        )
    return text


def sync_site(
    root: Path,
    version: str,
    size: str | None = None,
    sha256: str | None = None,
    lastmod: str | None = None,
    touch_changelog: bool = False,
    dry_run: bool = False,
    check: bool = False,
) -> list[str]:
    site_dir = root / "site"
    if not site_dir.is_dir():
        raise FileNotFoundError(f"Directory not found: {site_dir}")

    bare_ver = _normalize_version(version)
    norm_size = _normalize_size(size) if size is not None else None
    norm_sha256 = _normalize_sha256(sha256) if sha256 is not None else None
    norm_lastmod = _normalize_date(lastmod) if lastmod is not None else None

    changed_files: list[str] = []

    def apply_file(path: Path, transform) -> None:
        if not path.is_file():
            return
        with path.open("r", encoding="utf-8", newline="") as f:
            original = f.read()
        updated = transform(original)
        if updated != original:
            changed_files.append(path.relative_to(root).as_posix())
            if not dry_run and not check:
                with path.open("w", encoding="utf-8", newline="") as f:
                    f.write(updated)

    for html_path in sorted(site_dir.rglob("*.html")):
        rel = html_path.relative_to(site_dir).as_posix()
        if rel == "changelog.html":
            def transform_changelog(src: str) -> str:
                m = MAIN_BLOCK_RE.search(src)
                if not m:
                    return _update_html_chrome(src, bare_ver)
                before = _update_html_chrome(src[: m.start()], bare_ver)
                main_block = m.group(1)  # Preserve all historical release entries byte-for-byte.
                after = _update_html_chrome(src[m.end() :], bare_ver)
                return before + main_block + after

            apply_file(html_path, transform_changelog)
        elif rel == "index.html":
            apply_file(html_path, lambda src: _update_index_html(_update_html_chrome(src, bare_ver), bare_ver, norm_size))
        elif rel == "download.html":
            apply_file(
                html_path,
                lambda src: _update_download_html(_update_html_chrome(src, bare_ver), bare_ver, norm_size, norm_sha256),
            )
        else:
            apply_file(html_path, lambda src: _update_html_chrome(src, bare_ver))

    apply_file(site_dir / "assets" / "app.js", lambda src: _update_app_js(src, bare_ver))

    if norm_lastmod is not None:
        apply_file(
            site_dir / "sitemap.xml",
            lambda src: _update_sitemap_lastmod(src, norm_lastmod, touch_changelog),
        )

    return changed_files


def main(argv: Iterable[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Synchronize WindPark release version/metadata across site/.")
    parser.add_argument("--version", required=True, help="Release SemVer (e.g. 0.8.2-playtest or 1.0.0).")
    parser.add_argument("--size", help='Portable ZIP size label (e.g. "69.32 MB").')
    parser.add_argument("--sha256", help="Portable ZIP SHA-256 hex digest (64 hex chars).")
    parser.add_argument("--lastmod", help="YYYY-MM-DD date to stamp on index.html and download.html in sitemap.xml.")
    parser.add_argument("--touch-changelog", action="store_true", help="Also update changelog.html <lastmod> when --lastmod is set.")
    parser.add_argument("--root", type=Path, default=Path("."), help="Repository root directory.")
    parser.add_argument("--dry-run", action="store_true", help="Show files that would change without writing.")
    parser.add_argument("--check", action="store_true", help="Exit 1 if any file would change (writes nothing).")
    args = parser.parse_args(list(argv) if argv is not None else None)

    try:
        changed = sync_site(
            root=args.root.resolve(),
            version=args.version,
            size=args.size,
            sha256=args.sha256,
            lastmod=args.lastmod,
            touch_changelog=args.touch_changelog,
            dry_run=args.dry_run,
            check=args.check,
        )
    except (ValueError, FileNotFoundError) as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 2

    if args.check:
        if changed:
            print(f"Release sync CHECK FAILED: {len(changed)} file(s) out of sync:")
            for rel in changed:
                print(f"  - {rel}")
            return 1
        print(f"Release sync CHECK PASSED: site/ is in sync with v{args.version.strip().removeprefix('v')}.")
        return 0

    if args.dry_run:
        print(f"Dry run: {len(changed)} file(s) would be updated:")
        for rel in changed:
            print(f"  - {rel}")
        return 0

    print(f"Release sync complete: updated {len(changed)} file(s) to v{args.version.strip().removeprefix('v')}.")
    for rel in changed:
        print(f"  - {rel}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
