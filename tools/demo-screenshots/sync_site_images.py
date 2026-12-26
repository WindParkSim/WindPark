"""Export captured WindPark PNG screenshots to optimized WebP/JPEG assets under site/assets/images/."""

from __future__ import annotations

import json
import sys
from pathlib import Path

from PIL import Image, ImageOps


def resolve_contained(root: Path, rel_path: str) -> Path:
    root_resolved = root.resolve()
    candidate = (root_resolved / rel_path.replace("\\", "/")).resolve()
    if not candidate.is_relative_to(root_resolved):
        raise ValueError(f"Path escapes allowed root '{root_resolved}': {rel_path}")
    return candidate


def save_optimized(src_png: Path, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    ext = dest.suffix.lower()
    with Image.open(src_png) as img:
        rgb = img.convert("RGB")
        if ext == ".webp":
            rgb.save(dest, format="WEBP", quality=86, method=6)
        elif ext in (".jpg", ".jpeg"):
            rgb.save(dest, format="JPEG", quality=92, optimize=True)
        elif ext == ".png":
            img.save(dest, format="PNG", optimize=True)
        else:
            raise ValueError(f"Unsupported site image extension: {ext}")


def save_og_preview(src_png: Path, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    with Image.open(src_png) as img:
        rgb = img.convert("RGB")
        # Crisp 1200x630 OpenGraph card preserving the full SCADA frame on Graphite Dark canvas
        canvas = Image.new("RGB", (1200, 630), (18, 21, 25))
        fitted = ImageOps.contain(rgb, (1168, 606), method=Image.Resampling.LANCZOS)
        offset = ((1200 - fitted.width) // 2, (630 - fitted.height) // 2)
        canvas.paste(fitted, offset)
        canvas.save(dest, format="JPEG", quality=90, optimize=True)


def main() -> int:
    if len(sys.argv) != 4:
        print("Usage: sync_site_images.py <repo_root> <manifest_path> <screenshots_out_dir>", file=sys.stderr)
        return 2

    repo_root = Path(sys.argv[1]).resolve()
    manifest_path = Path(sys.argv[2]).resolve()
    out_dir = Path(sys.argv[3]).resolve()
    site_images_dir = (repo_root / "site" / "assets" / "images").resolve()

    manifest_files = [manifest_path] if manifest_path.is_file() else sorted(manifest_path.glob("*.json"))
    synced = 0
    og_source: Path | None = None

    for mf in manifest_files:
        doc = json.loads(mf.read_text(encoding="utf-8-sig"))
        for shot in doc.get("shots", []):
            site_rel = (shot.get("siteOutputPath") or "").strip()
            if not site_rel:
                continue

            src_png = resolve_contained(out_dir, f"{shot['categoryFolder']}/{shot['filename']}")
            if not src_png.exists():
                print(f"    [SKIP] Source not present for '{shot['id']}': {src_png}")
                continue

            dest_full = resolve_contained(repo_root, site_rel)
            if not dest_full.is_relative_to(site_images_dir):
                raise ValueError(f"siteOutputPath must stay under site/assets/images/: {site_rel}")

            save_optimized(src_png, dest_full)
            kb = dest_full.stat().st_size / 1024.0
            print(f"    [SITE] {site_rel} ({kb:.1f} KB)")
            synced += 1

            if site_rel.replace("\\", "/") == "site/assets/images/hero-scada-overview.webp":
                og_source = src_png

    if og_source is not None:
        og_dest = resolve_contained(site_images_dir, "og-preview.jpg")
        save_og_preview(og_source, og_dest)
        kb = og_dest.stat().st_size / 1024.0
        print(f"    [SITE] site/assets/images/og-preview.jpg ({kb:.1f} KB, 1200x630)")
        synced += 1

    print(f"    Synced {synced} site image(s).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
