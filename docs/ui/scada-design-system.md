# WindPark SCADA Visual Design System

WindPark uses a **high-contrast, flat dual-theme industrial SCADA aesthetic** (`Graphite Dark` default in `src/ui/Theme/ScadaTheme.Dark.xaml` and `WinCC Light` in `src/ui/Theme/ScadaTheme.Light.xaml`) designed for Windows 11 desktop clarity, rapid fault triage, and calm normal operations.

## Core Palette & Strict Semantic Color Ownership

- **Graphite Dark (Default):** Canvas `#121519`, panel `#171B20`, panel-alt `#1E2329`, section header `#252B33`, recessed well `#0E1114`, primary text `#D5DCE3`, secondary `#94A1AE`, muted `#707E8C`, **card/panel headers (`ScadaHeaderTextBrush`) `#C8D2DC`** (neutral slate — never teal or green).
- **WinCC Light:** Canvas `#F5F7F8`, panel `#E7EBEF`, panel-alt `#DFE4E9`, section header `#C7CFD7`, recessed well `#FFFFFF`, primary text `#151A1F`, secondary `#47535E`, muted `#63707C`, **card/panel headers (`ScadaHeaderTextBrush`) `#1B242D`**.
- **Neutral Slate (`#262D35` / `#414B56` Dark; `#E1E6EB` / `#85919E` Light):** Default resting state for all dialog launchers (`...`), inline action buttons, unselected choices, `CANCEL`/`CLOSE`/`ACKNOWLEDGED`, outer cards, and telemetry/gauge tiles. Hovering lifts slate brightness only.
- **Steel Blue Accent (`#58A4D6` / `#183044` Dark; `#185A87` / `#D6E7F5` Light):** Active/selected choices (`CONFIRMED_SELECTED`), active tab top bar, selected DataGrid rows (`#1B354B` / `#C5DCF0`), and button-only pulse while an actuator is queued or executing. Never used as a static outline on launchers, `PROCEED`, hover highlights, executing buttons, or card headers.
- **Nominal Green (`#4EAD73` Dark; `#1E6B3E` Light):** Nominal status badges and inline controller status text (`ONLINE`, `NOMINAL`). Never used for card headers, active tabs, buttons, or outer card borders.
- **Purple (`#A855F7` Dark; `#7E22CE` Light):** Strictly reserved for dialog-box primary commit actions (`PROCEED`, plus `Start New Map` / `Load Map` linked-card selection in `MapSelectorDialog` and `GameMenuWindow`). Never used on Controllers tabs.
- **Two-Tier Red:**
  - *Tier 1 Solid Red (`#871A20` fill, `#C93840` border Dark; `SYS ARM` `#5C1622` / `#F43F5E`):* Irreversible destructive actions and immediate physical E-Stops (`PLANT EMERGENCY`, `UNIT EMERGENCY`, `Delete`). Active E-Stop isolation and `SYS ARM` sequences pulse Red, and locked-out E-Stop states render in Dimmed Red (`#38121A` / `#88273A` / `#D48896`, `Opacity="1.0"`, never grey).
  - *Tier 2 Soft Red (`#CF343C` outline, `#FDA4AF` text Dark):* Reversible danger or emergency workflows (`Emergency Services (911)`, `Cancel Work Order`, and selected `911 / USCG` responder choice).
- **Amber (`#E09A2B` / `#D98A16`) & LOTO Grey (`#A2ADB8` / `#7E8B98`):** Warning and Lock-Out / Tag-Out states strictly inside **SCADA Alarms**, **`ScadaStatusBar`**, and explicitly approved indicators.

## IEC 60073 4-Color Annunciator & Indicator Standard

All physical-style annunciator lamp banks, status lamps, and equipment indicators (starting with the `TurbineDetailWindow` `UNIT ANNUNCIATOR`) standardize on a **flat 4-color IEC 60073 palette** with **zero gradients and zero glow halos**:

| Color | Lit Fill / Rim | Dimmed Off Fill / Rim (Dark / Light Bezel) | Semantic Meaning | Examples |
| :--- | :--- | :--- | :--- | :--- |
| **Red** | `#EF4444` / `#FCA5A5` | `#521E23` / `#592228` | Emergency, critical alert, fault, lockout, or hazardous condition | `Fire Alarm`, `Emgcy Lockout`, `E-Brake`, `LPS Fault` |
| **Yellow** | `#FACC15` / `#FEF08A` | `#524414` / `#594A17` | Warning, abnormal state, caution, isolation, or standby/backup active | `Unit LOTO`, `89G Earthing`, `Yaw Batt UPS`, `Feathered`, `Rotor Pin`, `Tower Door`, `Nac. Hatch`, `Smoke Recirc` |
| **Green** | `#22C55E` / `#4ADE80` | `#184029` / `#1B472E` | Expected nominal, energized, closed-in-service, or healthy condition | `52-WTG Bkr`, `52-FDR Bkr`, `480V Aux Bus`, `LPS Ground` (intact), `Nac. Intake` (fresh air) |
| **White** | `#FFFFFF` / `#FFFFFF` | `#303741` / `#48525E` | Neutral / benign active state or enabled operational mode (neither fault nor abnormal) | `Rotor Brake` (engaged), `Yaw Brake` (clamped), `Blade De-Ice`, `HWRT Mode`, `Low-Noise`, `FAA Strobe` |

Mandatory annunciator construction rules:
- **Cross-Theme Dark Neutral Faceplate:** Render annunciator panels inside a dark neutral bezel in **both** themes (`#0E1114` border `#2C343D` on Graphite Dark; **`#2E353E`** border `#4B5563` with `#E5EBF1` light labels on WinCC Light). This keeps lit White lamps pure `#FFFFFF`, unlit lamps dimmed color-keyed grey/tinted, and safety-color interpretation identical across dark and light consoles.
- **Constant Label Typography:** In mirrored 2-column annunciator lists (`left lamps | left labels | 1px divider | right labels | right lamps`), label text stays regular weight (`400`) and constant color regardless of lamp state — only the lamp dot changes.
- **OT Hierarchy Ordering:** Order rows top-to-bottom by safety criticality and OT hierarchy (e.g., Fire & Emergency Lockout on Row 1, LOTO/Earthing on Row 2, Electrical/Aux on Rows 3–4, LPS/Mechanical/Environmental modes below).
- **Quiet `COMMS_LOSS` Masking:** When controller telemetry is lost, force **every** live lamp off (including mode lamps) — never leave stale states lit.
- **Built-In Momentary `Lamp Test`:** Provide a dedicated momentary hold-to-test **`Lamp Test`** push-button (no indicator dot) directly beneath the annunciator grid: holding illuminates all lamps simultaneously, and releasing automatically restores live status (supporting future simulated failed-lamp faults).

## Non-Negotiable UI Discipline Rules

1. **Single Canonical Status Bar:** `ScadaStatusBar` (`TwoLineBanner`, fixed `Height="48"`, quiet `ScadaPanelBrush` outer background — never solid-flooded) is the canonical reporting field for unit and plant status. Do not add secondary status bars, extra header state badges, or duplicate status views. New status messages must be vetted/approved to avoid misleading operators.
2. **No Unapproved Warning/Error Outlining:** Do not outline, tint, or recolor UI cards, header cards, telemetry tiles, or gauge bars during warnings, LOTO, or error conditions unless specifically allowed (SCADA Alarms carve-out, `ScadaStatusBar`, and approved E-Stop / `SYS ARM` controls). Alerts belong in SCADA Alarms and `ScadaStatusBar`, not on panels or gauges.
3. **No Unapproved Extra Badging:** Do not add extra status badges, pills, or duplicate status items unless explicitly approved during review.
4. **Terse, Factual, Non-Prescriptive Copy:** Keep gauge readouts, status bars, and console details terse, factual, and descriptive. Never suggest to the operator what to do (no coaching language), except in designated emergency action cases (such as an active fire).

## Interaction & Layout Standards

- **Typography & Tabular Numerals:** `Segoe UI` for headers/labels paired with `Consolas` + `Typography.NumeralAlignment="Tabular"` for live telemetry, clocks, KPIs, IDs, and DataGrid cells (`11–11.5px`) so values never jitter during `1X`–`100X` ticks.
- **Canonical `ACTION_BTN` Command Execution Lifecycle (Frozen Master Reference: `docs/ui/action-btn-reference.html`):** All interactive operational buttons obey the frozen visual and interaction contract (**do not modify without express user permission**). Motion lives strictly on the clicked action button (never pulse status bars or banners).
- **Controllers Tabs (`BessControlsWindow` Pattern):** Master controller row + compact 2-column secondary controllers + stacked 3-column subsystem rows with status-colored `[ID • STATUS]` badges, muted controller IDs, and neutral **`Sensors`** buttons.
- **CheckBoxes vs. Two-Button Toggles:** `CheckBox` is reserved strictly for instant, durable, zero-confirmation changes. Delayed or confirmable operational toggles use explicit two-button pairs (`ENABLE` / `DISABLE` or domain modes).
- **Unified DataGrids (`ScadaDataGrid*Style`):** `ScadaSectionHdrBrush` banner, `ScadaHeaderTextBrush` bold ALL-CAPS title, `Consolas 11–11.5px` tabular cells, `MinRowHeight="25"`, `ScadaPanelBrush`/`ScadaTableZebraBrush` zebra striping, `ScadaRowSelectedBrush` row selection, thin permanent vertical scrollbars (`Width="8"`), in-place collection sync, and double-click row inspection.
- **3-Row Pinned-Footer Dialogs & First-Open Fit:** Every dialog uses a 3-row `Grid` (`Auto` header, `*` `ScrollViewer`, `Auto` pinned footer with `CLOSE` or `CANCEL` + Purple `PROCEED` bottom-right).

## Primary SCADA Surfaces (`src/ui/`)

1. **Top Control Bar & Emergency Banner:** Full-width `WP_EMERGENCY_BANNER` during Plant Emergency Shutdown V2, live simulation clock and speed controls (`⏸`, `1X`–`100X`), weather/POI/cash KPIs, `MENU`, `SAVE`, and `?` Quick Reference.
2. **SCADA Alarms Annunciator Rail (`WP_ALARMS_PANEL`, Locked Reference: `docs/ui/scada-alarm-cards-mockup.html`):** Unified 5-tier ISA-18.2 severity palette, unread-to-read dimming, canonical `Short` / `Long` / `Info` alarm card taxonomy, subtle clickable asset/controller/sensor/WO tokens, `ACK ALARMS`, `SILENCE` (`F9`), and `MUTE ALARMS` (`Ctrl+M`).
3. **Center Upper Views (`WP_MAP_CARD`):** 2D `Site Overview`, animated `Plant & Grid Mimic`, and 24-hour `Grid Market & Forecast` chart.
4. **Center Lower Operational Tables (`WP_TABS_CARD`):** `Turbine Matrix`, `Sensors`, `Watchlist`, `Operational Log`, `Work Orders`, `Inspections`, and `Alarms History`.
5. **Right Rail & Operational Consoles:** Plant-Wide Operations, Selected Turbine Summary (`TurbineDetailWindow`, Wave 1 locked layout in `docs/ui/turbine-detail-mimic-mockup.html`), and tabbed `Dispatch` / `Switchyard` launchers.
6. **Onboarding & Help:** Framed `ScadaMessageDialog`, `UiWalkthroughOverlay`, `ControlRoomHelpWindow` (`F1`), and `SettingsWindow`.
