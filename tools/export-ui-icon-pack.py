#!/usr/bin/env python3
"""Generate standalone high-res SVG iconography and docs/ui/iconography-reference.html.

Outputs:
  - docs/ui/assets/svg/*.svg
  - docs/ui/iconography-reference.html
"""

from __future__ import annotations

from pathlib import Path

THEMES: dict[str, dict[str, str]] = {
    "dark": {
        "label": "Dark",
        "canvas": "#121519",
        "panel": "#171B20",
        "well": "#0E1114",
        "border_major": "#414B56",
        "border_minor": "#2C343D",
        "text": "#D5DCE3",
        "secondary": "#94A1AE",
        "muted": "#707E8C",
        "p1_bg": "#CF343C",
        "p1_fg": "#FFFFFF",
        "p2_bg": "#D98A16",
        "p2_fg": "#151A1F",
        "p3_bg": "#CBB23B",
        "p3_fg": "#151A1F",
        "p4_bg": "#236696",
        "p4_fg": "#FFFFFF",
        "loto_bg": "#6E7A86",
        "loto_fg": "#F1F5F9",
        "nom_bar": "#6C7A89",
        "mai_track": "#1A2027",
        "mai_normal": "#344250",
        "mai_pointer": "#EFF4F8",
        "watch_off_fg": "#566370",
        "watch_on_fg": "#E8EDF2",
    },
    "warm": {
        "label": "Warm",
        "canvas": "#E6E2DC",
        "panel": "#DFDBD4",
        "well": "#ECE9E3",
        "border_major": "#8B867E",
        "border_minor": "#BEB9B0",
        "text": "#1F1D1A",
        "secondary": "#4F4B45",
        "muted": "#6D6860",
        "p1_bg": "#BA3238",
        "p1_fg": "#FAF7F2",
        "p2_bg": "#D48818",
        "p2_fg": "#1F1D1A",
        "p3_bg": "#B59B28",
        "p3_fg": "#1F1D1A",
        "p4_bg": "#255A80",
        "p4_fg": "#FAF7F2",
        "loto_bg": "#6F6B64",
        "loto_fg": "#F5F2EC",
        "nom_bar": "#6B665E",
        "mai_track": "#D5D0C8",
        "mai_normal": "#BAB5AC",
        "mai_pointer": "#1F1D1A",
        "watch_off_fg": "#857F76",
        "watch_on_fg": "#1F1D1A",
    },
    "light": {
        "label": "Light",
        "canvas": "#F5F7F8",
        "panel": "#E7EBEF",
        "well": "#FFFFFF",
        "border_major": "#85919E",
        "border_minor": "#BEC6CF",
        "text": "#151A1F",
        "secondary": "#47535E",
        "muted": "#63707C",
        "p1_bg": "#C9242D",
        "p1_fg": "#FFFFFF",
        "p2_bg": "#DC8908",
        "p2_fg": "#151A1F",
        "p3_bg": "#C2A418",
        "p3_fg": "#151A1F",
        "p4_bg": "#1A5C8A",
        "p4_fg": "#FFFFFF",
        "loto_bg": "#6E7A86",
        "loto_fg": "#FFFFFF",
        "nom_bar": "#5C6B7A",
        "mai_track": "#DCE2E8",
        "mai_normal": "#B9C7D6",
        "mai_pointer": "#151A1F",
        "watch_off_fg": "#8C99A6",
        "watch_on_fg": "#151A1F",
    },
}

IEC_LAMPS = [
    ("red", "Emergency / Fault / Lockout", "#EF4444", "#FCA5A5", "#451A1C", "#6B272A"),
    ("yellow", "Warning / Abnormal / Isolation", "#FACC15", "#FEF08A", "#4A3D12", "#6E5B1C"),
    ("green", "Expected Nominal / Energized", "#22C55E", "#4ADE80", "#133A24", "#215B3A"),
    ("white", "Benign ON / Neutral Mode", "#FFFFFF", "#FFFFFF", "#2A313A", "#434D59"),
]


def luminance(hex_c: str) -> float:
    r, g, b = (int(hex_c[i : i + 2], 16) / 255.0 for i in (1, 3, 5))
    lin = lambda c: c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4
    return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b)


def contrast_ratio(c1: str, c2: str) -> float:
    l1, l2 = luminance(c1), luminance(c2)
    return (max(l1, l2) + 0.05) / (min(l1, l2) + 0.05)


def badge_svg(tier: str, t: dict[str, str], size: int = 256) -> str:
    if tier == "p1":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24">'
            f'<rect x="2" y="2" width="20" height="20" rx="2" fill="{t["p1_bg"]}" stroke="#FFFFFF" stroke-opacity="0.22" stroke-width="1"/>'
            f'<text x="12" y="16.8" text-anchor="middle" font-family="Segoe UI,Arial,sans-serif" font-size="13.5" font-weight="800" fill="{t["p1_fg"]}">1</text>'
            f'</svg>'
        )
    if tier == "p2":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24">'
            f'<polygon points="12,1.8 22.5,20.8 1.5,20.8" fill="{t["p2_bg"]}" stroke="#000000" stroke-opacity="0.18" stroke-width="1" stroke-linejoin="round"/>'
            f'<text x="12" y="18.3" text-anchor="middle" font-family="Segoe UI,Arial,sans-serif" font-size="11.5" font-weight="800" fill="{t["p2_fg"]}">2</text>'
            f'</svg>'
        )
    if tier == "p3":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24">'
            f'<polygon points="12,1.5 22.5,12 12,22.5 1.5,12" fill="{t["p3_bg"]}" stroke="#000000" stroke-opacity="0.18" stroke-width="1" stroke-linejoin="round"/>'
            f'<text x="12" y="16.2" text-anchor="middle" font-family="Segoe UI,Arial,sans-serif" font-size="11.5" font-weight="800" fill="{t["p3_fg"]}">3</text>'
            f'</svg>'
        )
    if tier == "p4":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24">'
            f'<circle cx="12" cy="12" r="10" fill="{t["p4_bg"]}" stroke="#FFFFFF" stroke-opacity="0.22" stroke-width="1"/>'
            f'<text x="12" y="16.7" text-anchor="middle" font-family="Segoe UI,Arial,sans-serif" font-size="13" font-weight="800" fill="{t["p4_fg"]}">4</text>'
            f'</svg>'
        )
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24">'
        f'<defs><clipPath id="lotoClip"><rect x="2" y="2" width="20" height="20" rx="2"/></clipPath></defs>'
        f'<rect x="2" y="2" width="20" height="20" rx="2" fill="{t["loto_bg"]}" stroke="{t["text"]}" stroke-opacity="0.28" stroke-width="0.8"/>'
        f'<path clip-path="url(#lotoClip)" d="M2 10 L10 2 M2 18 L18 2 M8 22 L22 8 M16 22 L22 16" stroke="#000000" stroke-opacity="0.18" stroke-width="1.5"/>'
        f'<path d="M8.5 11V8.5a3.5 3.5 0 0 1 7 0V11" fill="none" stroke="{t["loto_fg"]}" stroke-width="2" stroke-linecap="round"/>'
        f'<rect x="7" y="10.8" width="10" height="8" rx="1" fill="{t["loto_fg"]}"/>'
        f'</svg>'
    )


def ui_icon_svg(icon: str, t: dict[str, str], size: int = 256) -> str:
    if icon == "open-in-new":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 16 16" fill="none" stroke="{t["text"]}" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round">'
            f'<path d="M9.5 2.5h4v4"/><path d="M13.5 2.5L7 9"/><path d="M12.5 9.2v3.3a1 1 0 0 1-1 1h-8a1 1 0 0 1-1-1v-8a1 1 0 0 1 1-1h3.3"/></svg>'
        )
    if icon == "eye-off":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 16 16" fill="none" stroke="{t["watch_off_fg"]}" stroke-width="1.4">'
            f'<path d="M1.5 8s2.4-4.2 6.5-4.2S14.5 8 14.5 8s-2.4 4.2-6.5 4.2S1.5 8 1.5 8z"/><circle cx="8" cy="8" r="2"/></svg>'
        )
    if icon == "eye-on":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 16 16" fill="{t["watch_on_fg"]}">'
            f'<path d="M8 3.2C3.6 3.2 1.2 8 1.2 8s2.4 4.8 6.8 4.8 6.8-4.8 6.8-4.8S12.4 3.2 8 3.2zm0 7.6A2.8 2.8 0 1 1 8 5.2a2.8 2.8 0 0 1 0 5.6zm0-4.2a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8z"/></svg>'
        )
    if icon == "envelope-closed":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 16 16" fill="none" stroke="{t["text"]}" stroke-width="1.4" stroke-linejoin="round">'
            f'<rect x="1.5" y="3.2" width="13" height="9.6" rx="1"/><path d="M2 4l6 4.6L14 4"/></svg>'
        )
    if icon == "envelope-open":
        return (
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 16 16" fill="none" stroke="{t["text"]}" stroke-width="1.3" stroke-linejoin="round">'
            f'<path d="M1.5 6.2L8 2l6.5 4.2v6.6a1 1 0 0 1-1 1h-11a1 1 0 0 1-1-1V6.2z"/><path d="M1.8 6.5L8 10.4l6.2-3.9"/></svg>'
        )
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24" fill="none" stroke="{t["nom_bar"]}" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">'
        f'<circle cx="12" cy="12" r="9"/><path d="M8.5 12.2l2.3 2.3 4.7-4.8"/></svg>'
    )


def mai_svg(kind: str, t: dict[str, str]) -> str:
    if kind == "crit":
        label, val_txt, ptr, x_val, x_n0, x_n1, x_w, x_c = (
            "OIL LVL",
            "38.4 % ↓",
            t["p1_bg"],
            41.4,
            90.0,
            168.75,
            67.5,
            45.0,
        )
    else:
        label, val_txt, ptr, x_val, x_n0, x_n1, x_w, x_c = (
            "RH",
            "88 % ↑",
            t["p2_bg"],
            158.4,
            36.0,
            117.0,
            135.0,
            165.6,
        )
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="620" height="56" viewBox="0 0 310 28">'
        f'<text x="4" y="17.5" font-family="Consolas,monospace" font-size="10" fill="{t["secondary"]}">{label}</text>'
        f'<g transform="translate(56,4)">'
        f'<rect x="0" y="5" width="180" height="10" fill="{t["mai_track"]}" stroke="{t["border_minor"]}" stroke-width="1"/>'
        f'<rect x="{x_n0:.1f}" y="6" width="{x_n1 - x_n0:.1f}" height="8" fill="{t["mai_normal"]}"/>'
        f'<line x1="{x_w:.1f}" y1="2" x2="{x_w:.1f}" y2="18" stroke="{t["p2_bg"]}" stroke-width="1.6"/>'
        f'<line x1="{x_c:.1f}" y1="1" x2="{x_c:.1f}" y2="19" stroke="{t["p1_bg"]}" stroke-width="2"/>'
        f'<polygon points="{x_val:.1f},10 {x_val - 4.5:.1f},2 {x_val + 4.5:.1f},2" fill="{ptr}" stroke="{t["well"]}" stroke-width="0.6"/>'
        f'<line x1="{x_val:.1f}" y1="4" x2="{x_val:.1f}" y2="17" stroke="{t["mai_pointer"]}" stroke-width="1.5"/>'
        f'</g>'
        f'<text x="244" y="17.5" font-family="Consolas,monospace" font-size="11" font-weight="700" fill="{t["text"]}">{val_txt}</text>'
        f'</svg>'
    )


def lamp_svg(fill: str, rim: str, size: int = 128) -> str:
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 24 24">'
        f'<circle cx="12" cy="12" r="9" fill="{fill}" stroke="{rim}" stroke-width="2"/></svg>'
    )


def write_html_catalog(out_root: Path) -> None:
    rows_html = []
    for t_key, t in THEMES.items():
        badge_cells = []
        for tier, label in [("p1", "P1 Critical"), ("p2", "P2 Warning"), ("p3", "P3 Advisory"), ("p4", "P4 Info/Msg"), ("loto", "LOTO")]:
            ratio_html = ""
            if tier != "loto":
                cr = contrast_ratio(t[f"{tier}_bg"], t[f"{tier}_fg"])
                ratio_html = f'<div class="meta">{t[f"{tier}_fg"]} on {t[f"{tier}_bg"]}<br><strong>{cr:.2f}:1</strong></div>'
            else:
                ratio_html = f'<div class="meta">{t["loto_fg"]} on {t["loto_bg"]}<br>Steady (no pulse)</div>'
            badge_cells.append(
                f'<div class="tile">'
                f'<div class="sizes">'
                f'<img src="assets/svg/priority-{tier}-{t_key}.svg" width="22" height="22" alt="{label} {t_key} 22px">'
                f'<img src="assets/svg/priority-{tier}-{t_key}.svg" width="44" height="44" alt="{label} {t_key} 44px">'
                f'<img src="assets/svg/priority-{tier}-{t_key}.svg" width="72" height="72" alt="{label} {t_key} 72px">'
                f'</div>'
                f'<div class="name">{label}</div>{ratio_html}'
                f'<div class="paths"><code>svg/priority-{tier}-{t_key}.svg</code><br><code>png/priority-{tier}-{t_key}-256.png</code><br><code>png/priority-{tier}-{t_key}-512.png</code></div>'
                f'</div>'
            )
        rows_html.append(
            f'<section class="card theme-card" style="background:{t["canvas"]};color:{t["text"]};border-color:{t["border_major"]}">'
            f'<h2 style="color:{t["text"]};border-color:{t["border_minor"]}">{t["label"]} Theme Priority Badges (Consistent 2-Rule WCAG AA+)</h2>'
            f'<div class="grid-5">{"".join(badge_cells)}</div>'
            f'</section>'
        )

    icon_names = [
        ("open-in-new", "Option A OpenInNew", "Clickable tiles, hero IDs, table/chip links, Pop Out"),
        ("eye-off", "Watch Eye (Off)", "Unwatched sensor toggle"),
        ("eye-on", "Watch Eye (On)", "Watched sensor toggle"),
        ("envelope-closed", "Envelope (Unseen)", "MESSAGES tab when unread messages exist"),
        ("envelope-open", "Envelope (Read)", "MESSAGES tab when all messages read"),
        ("all-clear-check", "All Clear Check", "Calm empty ALERTS / MESSAGES / HISTORY state"),
    ]
    icon_cards = []
    for key, title, desc in icon_names:
        previews = "".join(
            f'<div class="swatch" style="background:{t["panel"]};border-color:{t["border_minor"]}">'
            f'<img src="assets/svg/icon-{key}-{tk}.svg" width="48" height="48" alt="{title} {tk}">'
            f'<span style="color:{t["secondary"]}">{t["label"]}</span></div>'
            for tk, t in THEMES.items()
        )
        icon_cards.append(
            f'<div class="icon-card"><div class="name">{title}</div><div class="meta">{desc}</div>'
            f'<div class="swatch-row">{previews}</div>'
            f'<div class="paths"><code>svg/icon-{key}-{{dark,warm,light}}.svg</code> · <code>png/icon-{key}-{{dark,warm,light}}-256.png</code></div></div>'
        )

    mai_cards = "".join(
        f'<div class="mai-card" style="background:{t["canvas"]};border-color:{t["border_major"]}">'
        f'<div class="name" style="color:{t["text"]}">{t["label"]} Theme — Critical &amp; Warning MAI (4x High-Res)</div>'
        f'<img src="assets/svg/mai-crit-{tk}.svg" style="max-width:100%;height:auto;" alt="MAI critical {tk}">'
        f'<img src="assets/svg/mai-warn-{tk}.svg" style="max-width:100%;height:auto;margin-top:6px;" alt="MAI warning {tk}">'
        f'<div class="paths" style="color:{t["muted"]}"><code>svg/mai-{{crit,warn}}-{tk}.svg</code> · <code>png/mai-{{crit,warn}}-{tk}-4x.png</code></div></div>'
        for tk, t in THEMES.items()
    )

    lamp_cards = "".join(
        f'<div class="lamp-card">'
        f'<div class="lamp-pair">'
        f'<img src="assets/svg/iec-lamp-{key}-lit.svg" width="44" height="44" alt="IEC {key} lit">'
        f'<img src="assets/svg/iec-lamp-{key}-off.svg" width="44" height="44" alt="IEC {key} off">'
        f'</div>'
        f'<div class="name">IEC {key.upper()}</div><div class="meta">{desc}</div>'
        f'<div class="paths"><code>svg/iec-lamp-{key}-{{lit,off}}.svg</code></div></div>'
        for key, desc, *_ in IEC_LAMPS
    )

    html = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>WindPark SCADA — High-Resolution Iconography &amp; Graphics Reference</title>
<style>
  body {{ margin:0; padding:24px; font-family:"Segoe UI",system-ui,sans-serif; background:#121519; color:#D5DCE3; }}
  h1 {{ margin:0 0 6px; font-size:20px; }}
  p.lead {{ margin:0 0 18px; color:#94A1AE; font-size:13px; max-width:920px; line-height:1.45; }}
  h2 {{ margin:0 0 12px; padding-bottom:6px; font-size:12px; text-transform:uppercase; letter-spacing:0.5px; border-bottom:1px solid #2C343D; }}
  .card {{ background:#171B20; border:1px solid #414B56; padding:16px; margin-bottom:16px; }}
  .grid-5 {{ display:grid; grid-template-columns:repeat(5, minmax(0,1fr)); gap:12px; }}
  .grid-3 {{ display:grid; grid-template-columns:repeat(3, minmax(0,1fr)); gap:12px; }}
  .grid-4 {{ display:grid; grid-template-columns:repeat(4, minmax(0,1fr)); gap:12px; }}
  .tile {{ border:1px solid rgba(128,128,128,0.35); padding:10px; display:flex; flex-direction:column; gap:6px; }}
  .sizes {{ display:flex; align-items:center; gap:10px; min-height:74px; }}
  .name {{ font-weight:700; font-size:12.5px; }}
  .meta {{ font-size:11px; opacity:0.8; line-height:1.35; }}
  .paths {{ font-family:Consolas,monospace; font-size:10px; opacity:0.78; line-height:1.35; word-break:break-all; }}
  .icon-card {{ background:#1E2329; border:1px solid #2C343D; padding:12px; display:flex; flex-direction:column; gap:8px; }}
  .swatch-row {{ display:grid; grid-template-columns:repeat(3,1fr); gap:6px; }}
  .swatch {{ border:1px solid; padding:8px 4px; display:flex; flex-direction:column; align-items:center; gap:4px; font-size:10px; }}
  .mai-card {{ border:1px solid; padding:12px; display:flex; flex-direction:column; gap:8px; }}
  .lamp-card {{ background:#2E353E; border:1px solid #4A5460; color:#E5EBF1; padding:12px; display:flex; flex-direction:column; gap:6px; }}
  .lamp-pair {{ display:flex; gap:14px; align-items:center; }}
  code {{ font-family:Consolas,monospace; }}
</style>
</head>
<body>
  <h1>WindPark SCADA — High-Resolution Iconography &amp; Graphics Reference</h1>
  <p class="lead">
    Canonical scalable SVG and high-DPI transparent PNG reference pack generated by
    <code>tools/export-ui-icon-pack.py</code> and WPF <code>Isa101ComplianceGuardrailTests</code>.
    All P1–P4 badges enforce the locked <strong>consistent 2-rule WCAG AA+ (&ge; 5.0:1) numeral standard</strong>
    across Dark, Warm, and Light: crisp <strong>White/Light</strong> ink on <code>P1</code> Red &amp; deepened
    <code>P4</code> Steel Blue; crisp <strong>Dark</strong> ink on <code>P2</code> Amber &amp; <code>P3</code> Yellow.
  </p>

  {"".join(rows_html)}

  <section class="card">
    <h2>Standard UI Iconography (Scalable SVGs + 256px Transparent PNGs)</h2>
    <div class="grid-3">{"".join(icon_cards)}</div>
  </section>

  <section class="card">
    <h2>Moving Analog Indicators (Inline Flat MAI — 4x High-Res)</h2>
    <div class="grid-3">{mai_cards}</div>
  </section>

  <section class="card">
    <h2>IEC 60073 4-Color Annunciator Lamps (Dark-Neutral Bezel Across All 3 Themes)</h2>
    <div class="grid-4">{lamp_cards}</div>
  </section>
</body>
</html>
"""
    (out_root / "iconography-reference.html").write_text(html, encoding="utf-8")


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    docs_ui = repo_root / "docs" / "ui"
    svg_dir = docs_ui / "assets" / "svg"
    svg_dir.mkdir(parents=True, exist_ok=True)

    count = 0
    for tk, t in THEMES.items():
        for tier in ("p1", "p2", "p3", "p4", "loto"):
            (svg_dir / f"priority-{tier}-{tk}.svg").write_text(badge_svg(tier, t), encoding="utf-8")
            count += 1
        for icon in ("open-in-new", "eye-off", "eye-on", "envelope-closed", "envelope-open", "all-clear-check"):
            (svg_dir / f"icon-{icon}-{tk}.svg").write_text(ui_icon_svg(icon, t), encoding="utf-8")
            count += 1
        for kind in ("crit", "warn"):
            (svg_dir / f"mai-{kind}-{tk}.svg").write_text(mai_svg(kind, t), encoding="utf-8")
            count += 1

    for key, _, lit_fill, lit_rim, off_fill, off_rim in IEC_LAMPS:
        (svg_dir / f"iec-lamp-{key}-lit.svg").write_text(lamp_svg(lit_fill, lit_rim), encoding="utf-8")
        (svg_dir / f"iec-lamp-{key}-off.svg").write_text(lamp_svg(off_fill, off_rim), encoding="utf-8")
        count += 2

    write_html_catalog(docs_ui)
    print(f"Exported {count} SVG assets to docs/ui/assets/svg/ and updated docs/ui/iconography-reference.html.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
