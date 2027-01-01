#!/usr/bin/env python3
"""Generate Dark, Warm, and Light promotional orthographic icon sets into dist/promo-icons/.

Preserves the exact orthographic CAD wind turbine geometry from site/favicon.svg without
modifying any in-app or website icon assets (src/app/Assets/WindPark.ico, site/favicon.*).

Usage:
    uv run --with pillow --with resvg-py python tools/export-promo-icons.py
"""

from __future__ import annotations

from pathlib import Path

import resvg_py

PALETTES: dict[str, dict[str, str]] = {
    "dark": {
        "outer_fill": "#121519",
        "outer_stroke": "#36414C",
        "well_fill": "#101418",
        "well_stroke": "#28313A",
        "grid": "#1D242C",
        "datum": "#637486",
        "swept_ring": "#4B80A6",
        "accent": "#58A4D6",
        "linework": "#E4ECF4",
        "turbine_fill": "#12171D",
        "hub_fill": "#101418",
        "flanges": "#6E8296",
        "centerline": "#7D91A6",
        "footing": "#6C7E91",
        "bearing": "#8598AB",
    },
    "warm": {
        "outer_fill": "#DFDBD4",
        "outer_stroke": "#8B867E",
        "well_fill": "#ECE9E3",
        "well_stroke": "#BEB9B0",
        "grid": "#CFCAC1",
        "datum": "#6D6860",
        "swept_ring": "#3D6E8F",
        "accent": "#2C5E80",
        "linework": "#1F1D1A",
        "turbine_fill": "#E6E2DC",
        "hub_fill": "#ECE9E3",
        "flanges": "#6D6860",
        "centerline": "#5C5750",
        "footing": "#6D6860",
        "bearing": "#4F4B45",
    },
    "light": {
        "outer_fill": "#E7EBEF",
        "outer_stroke": "#85919E",
        "well_fill": "#F5F7F8",
        "well_stroke": "#BEC6CF",
        "grid": "#D2D8DF",
        "datum": "#63707C",
        "swept_ring": "#2B6E9E",
        "accent": "#185A87",
        "linework": "#151A1F",
        "turbine_fill": "#FFFFFF",
        "hub_fill": "#F5F7F8",
        "flanges": "#63707C",
        "centerline": "#47535E",
        "footing": "#63707C",
        "bearing": "#47535E",
    },
}

TILE_SIZES = (128, 512, 1024, 2048)
ROUND_SIZES = (512, 1024)


def build_svg(palette: dict[str, str], *, rounded_circle: bool) -> str:
    if rounded_circle:
        clip_shape = '<circle cx="128" cy="128" r="108"/>'
        frame_shapes = (
            f'  <circle cx="128" cy="128" r="118" fill="{palette["outer_fill"]}" stroke="{palette["outer_stroke"]}" stroke-width="6"/>\n'
            f'  <circle cx="128" cy="128" r="109" fill="{palette["well_fill"]}" stroke="{palette["well_stroke"]}" stroke-width="2.5"/>'
        )
        grid_bounds = (18, 238)
        content_open = '  <g transform="translate(128 128) scale(0.86) translate(-128 -128)">'
        content_close = "  </g>"
        clip_id = "orthoRoundWellClip"
    else:
        clip_shape = '<rect x="20" y="20" width="216" height="216" rx="22" ry="22"/>'
        frame_shapes = (
            f'  <rect x="10" y="10" width="236" height="236" rx="30" ry="30" fill="{palette["outer_fill"]}" stroke="{palette["outer_stroke"]}" stroke-width="6"/>\n'
            f'  <rect x="19" y="19" width="218" height="218" rx="22" ry="22" fill="{palette["well_fill"]}" stroke="{palette["well_stroke"]}" stroke-width="2.5"/>'
        )
        grid_bounds = (20, 236)
        content_open = ""
        content_close = ""
        clip_id = "orthoWellClip"

    lo, hi = grid_bounds
    grid_lines = "\n".join(
        [f'    <line x1="{c}" y1="{lo}" x2="{c}" y2="{hi}"/>' for c in range(36, 230, 24)]
        + [f'    <line x1="{lo}" y1="{c}" x2="{hi}" y2="{c}"/>' for c in range(36, 230, 24)]
    )

    footing_lines = "\n".join(
        f'    <line x1="{x}" y1="225" x2="{x - 6}" y2="233"/>' for x in range(58, 200, 14)
    )

    return f"""<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256">
  <defs>
    <clipPath id="{clip_id}">
      {clip_shape}
    </clipPath>
    <path id="orthoBlade"
          d="M 122.4 95.0
             C 122.0 74.0, 123.6 46.0, 127.0 26.8
             C 127.4 24.8, 128.6 24.8, 129.0 26.8
             C 134.8 48.0, 139.2 70.0, 138.0 85.0
             C 137.4 90.8, 135.8 94.8, 133.6 97.6
             Z"/>
  </defs>

{frame_shapes}

  <g clip-path="url(#{clip_id})" stroke="{palette["grid"]}" stroke-width="1.2">
{grid_lines}
  </g>

{content_open}
  <line x1="36" y1="108" x2="220" y2="108"
        stroke="{palette["datum"]}" stroke-width="1.4" stroke-dasharray="9 4 2 4"/>
  <g stroke="{palette["accent"]}" stroke-width="2.4" stroke-linecap="round">
    <line x1="46" y1="104" x2="46" y2="112"/>
    <line x1="210" y1="104" x2="210" y2="112"/>
    <line x1="128" y1="21" x2="128" y2="28"/>
  </g>

  <circle cx="128" cy="108" r="82"
          fill="none" stroke="{palette["swept_ring"]}" stroke-width="2.4" stroke-dasharray="8 6"/>

  <g stroke="{palette["footing"]}" stroke-width="2.0" stroke-linecap="round">
{footing_lines}
  </g>
  <line x1="49" y1="225" x2="207" y2="225"
        stroke="{palette["linework"]}" stroke-width="2.8" stroke-linecap="round"/>

  <polygon points="120.8,118 135.2,118 144.2,220 111.8,220"
           fill="{palette["turbine_fill"]}" stroke="{palette["linework"]}" stroke-width="3.0" stroke-linejoin="round"/>
  <rect x="107.5" y="219.5" width="41" height="5.5" rx="1"
        fill="{palette["turbine_fill"]}" stroke="{palette["linework"]}" stroke-width="2.6" stroke-linejoin="round"/>
  <g stroke="{palette["flanges"]}" stroke-width="1.6">
    <line x1="117.6" y1="158" x2="138.4" y2="158"/>
    <line x1="115.6" y1="180" x2="140.4" y2="180"/>
    <line x1="113.8" y1="201" x2="142.2" y2="201"/>
  </g>
  <line x1="128" y1="123" x2="128" y2="217"
        stroke="{palette["centerline"]}" stroke-width="1.5" stroke-dasharray="8 4 2 4"/>

  <g stroke-linejoin="round" stroke-linecap="round">
    <g>
      <use href="#orthoBlade" fill="{palette["turbine_fill"]}" stroke="{palette["linework"]}" stroke-width="3.2"/>
      <line x1="128" y1="94" x2="128" y2="33" stroke="{palette["accent"]}" stroke-width="2.2"/>
    </g>
    <g transform="rotate(120 128 108)">
      <use href="#orthoBlade" fill="{palette["turbine_fill"]}" stroke="{palette["linework"]}" stroke-width="3.2"/>
      <line x1="128" y1="94" x2="128" y2="33" stroke="{palette["accent"]}" stroke-width="2.2"/>
    </g>
    <g transform="rotate(240 128 108)">
      <use href="#orthoBlade" fill="{palette["turbine_fill"]}" stroke="{palette["linework"]}" stroke-width="3.2"/>
      <line x1="128" y1="94" x2="128" y2="33" stroke="{palette["accent"]}" stroke-width="2.2"/>
    </g>
  </g>

  <circle cx="128" cy="108" r="16.5" fill="{palette["hub_fill"]}" stroke="{palette["linework"]}" stroke-width="3.0"/>
  <circle cx="128" cy="108" r="11.2" fill="none" stroke="{palette["bearing"]}" stroke-width="1.6" stroke-dasharray="4 3"/>
  <circle cx="128" cy="108" r="5.5" fill="{palette["accent"]}" stroke="{palette["linework"]}" stroke-width="1.8"/>
{content_close}
</svg>
"""


def render_png(svg_text: str, out_path: Path, size: int) -> None:
    png_bytes = resvg_py.svg_to_bytes(
        svg_string=svg_text,
        width=size,
        height=size,
        shape_rendering="geometric_precision",
    )
    out_path.write_bytes(png_bytes)


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    out_dir = repo_root / "dist" / "promo-icons"
    out_dir.mkdir(parents=True, exist_ok=True)

    written = 0
    for theme_name, palette in PALETTES.items():
        tile_svg = build_svg(palette, rounded_circle=False)
        tile_svg_path = out_dir / f"windpark-ortho-icon-{theme_name}.svg"
        tile_svg_path.write_text(tile_svg, encoding="utf-8")
        written += 1

        for size in TILE_SIZES:
            png_path = out_dir / f"windpark-ortho-icon-{theme_name}-{size}.png"
            render_png(tile_svg, png_path, size)
            written += 1

        round_svg = build_svg(palette, rounded_circle=True)
        round_svg_path = out_dir / f"windpark-ortho-icon-round-{theme_name}.svg"
        round_svg_path.write_text(round_svg, encoding="utf-8")
        written += 1

        for size in ROUND_SIZES:
            png_path = out_dir / f"windpark-ortho-icon-round-{theme_name}-{size}.png"
            render_png(round_svg, png_path, size)
            written += 1

    print(f"Exported {written} promo icon files (Dark, Warm, Light) to {out_dir}.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
