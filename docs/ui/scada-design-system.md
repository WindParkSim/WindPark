# WindPark SCADA Visual Design System

WindPark uses a **flat, 3-theme ISA-101 / ISA-18.2 High-Performance HMI aesthetic** (`Dark` default in `src/ui/Theme/ScadaTheme.Dark.xaml`, `Warm` Warm Soft in `src/ui/Theme/ScadaTheme.Warm.xaml`, and `Light` in `src/ui/Theme/ScadaTheme.Light.xaml`) designed for Windows 11 desktop clarity, rapid fault triage, and low-fatigue normal operations.

Canonical tracked references:
- **Shell, Themes, Alerts Browser, Reports Summary & Iconography:** [`docs/ui/isa101-ui-alignment-reference.html`](isa101-ui-alignment-reference.html) (Rev 6)
- **Unified `ACTION_BTN` / `SYS ARM` / `LOTO_SELECTED` System:** [`docs/ui/action-btn-reference.html`](action-btn-reference.html) (Rev 8, 3-theme neutral button chrome)

## Core Palette & Strict Semantic Color Ownership

- **`Dark` (Default):** Chrome `#1B1F24`, menu bar `#22272E`, toolbar `#1E2329`, section header `#252B33`, panel `#171B20`, canvas `#121519`, well `#0E1114`, primary text `#D5DCE3`, secondary `#94A1AE`, muted `#707E8C`, header text `#C8D2DC`.
- **`Warm` (Warm Soft, low-blue-light stone/parchment):** Chrome `#CBC6BE`, menu bar `#D9D4CC`, toolbar `#D2CDC5`, section header `#C5BFB6`, panel `#DFDBD4`, canvas `#E6E2DC`, well `#ECE9E3`, primary text `#1F1D1A`, secondary `#4F4B45`, muted `#6D6860`, header text `#24211D`.
- **`Light` (Neutral Daylight):** Chrome `#CFD5DB`, menu bar `#DFE4E9`, toolbar `#D6DCE2`, section header `#C7CFD7`, panel `#E7EBEF`, canvas `#F5F7F8`, well `#FFFFFF`, primary text `#151A1F`, secondary `#47535E`, muted `#63707C`, header text `#1B242D`.
- **Neutral Button Chrome (Zero Decorative Blue Shading):** Standard action buttons, console launchers (`Switchyard...`, `BESS...`, `Fleet Auto...`, `DISPATCH & TICKETING...`), `Post Note`, and resting choices use neutral surface tokens (`#262D35` Dark / `#DCD7CF` Warm / `#E1E6EB` Light). Hover lifts neutrality only.
- **Quiet Nominal Baseline:** Healthy equipment, nominal states, live sensor readings, balance bars, and healthy Site Overview units/wakes stay neutral/uncolored (`#6C7A89` Dark / `#6B665E` Warm / `#5C6B7A` Light) so abnormal states stand out immediately.
- **Steel Blue Accent (`#58A4D6` Dark / `#2C5E80` Warm / `#185A87` Light):** `CONFIRMED_SELECTED`, active tab top bar, selected DataGrid rows, and button-only executing pulse.
- **4-Tier ISA-18.2 Priority Palette & Redundant Geometric Coding (`ScadaPriorityBadge`):**
  Consistent WCAG AA+ (`>= 5.0:1`) 2-rule numeral contrast across all 3 themes (White/Light ink on `P1` Red & `P4` Steel Blue; Dark ink on `P2` Amber & `P3` Yellow). High-resolution SVG/PNG reference pack: [`docs/ui/iconography-reference.html`](iconography-reference.html) (`docs/ui/assets/{svg,png}/`).
  - **P1 Critical / Emergency:** Red Square `"1"`, white/light ink (`#CF343C` Dark / `#BA3238` Warm / `#C9242D` Light), unread gutter pulse `1.2s`.
  - **P2 Warning:** Amber Triangle `"2"`, dark ink (`#D98A16` Dark / `#D48818` Warm / `#DC8908` Light), unread gutter pulse `2.0s`.
  - **P3 Advisory:** Yellow Diamond `"3"`, dark ink (`#CBB23B` Dark / `#B59B28` Warm / `#C2A418` Light), unread gutter pulse `3.0s`.
  - **P4 Message / Info:** Deepened Steel Circle `"4"`, white/light ink (`#236696` Dark / `#255A80` Warm / `#1A5C8A` Light), unread gutter pulse `2.4s`.
  - **LOTO / Interlocked:** Hatched Grey Padlock (`#6E7A86` Dark / `#6F6B64` Warm / `#6E7A86` Light), steady (no pulse).
- **Purple (`#A855F7` Dark / `#7E22CE` Warm & Light):** Strictly reserved for dialog commit actions (`PROCEED`, `Start New Map`, `Load Map`).
- **Two-Tier Red & `SYS ARM` Recovery (ISA-101):**
  - *Tier 1 Danger (`ActionButtonRole.Danger`):* Fixed-width **`176px x 28px` centered `PLANT EMERGENCY`** on `MainWindow` toolbar (0 px shift across all 5 states). Muted neutral fill + red left keyline at rest, solid crimson on hover, pulsing red during active isolation, dimmed `LOCKED_RED` during lockout.
  - *`SYS ARM` Recovery (`ActionButtonRole.SysArm`):* Amber-keyline safety reset (`#D98A16` Dark / `#C47A12` Warm / `#D68100` Light) with calm Steel Blue pulse while arming.
  - *Tier 2 Soft Danger (`ActionButtonRole.SoftDanger`):* Compact **`68px` `911`** behind vertical divider beside `DISPATCH & TICKETING...`, plus `Cancel Work Order`.
- **Locked `LOTO ON` Selected (`LOTO_SELECTED`):** Inverted physical lockout tag (solid mid-slate/stone fill + light text), visually distinct from Steel Blue `LOTO OFF`.
- **Quiet One-Shot Hold & Rejection Hold:** `CONFIRMED_COMPLETE` holds a quiet `1400ms` solid Steel Blue outline; `REJECTED` holds a quiet `1000ms` dim-amber caution outline.

## IEC 60073 4-Color Annunciator & Indicator Standard

All physical-style annunciator lamp banks, status lamps, and equipment indicators (such as `TurbineDetailWindow` `UNIT ANNUNCIATOR`) standardize on a **flat 4-color IEC 60073 palette** with **zero gradients and zero glow halos**:

| Color | Lit Fill / Rim | Dimmed Off Fill / Rim (Dark / Warm & Light Bezel) | Semantic Meaning | Examples |
| :--- | :--- | :--- | :--- | :--- |
| **Red** | `#EF4444` / `#FCA5A5` | `#521E23` / `#592228` | Emergency, critical alert, fault, lockout, or hazardous condition | `Fire Alarm`, `Emgcy Lockout`, `E-Brake`, `LPS Fault` |
| **Yellow** | `#FACC15` / `#FEF08A` | `#524414` / `#594A17` | Warning, abnormal state, caution, isolation, or standby/backup active | `Unit LOTO`, `89G Earthing`, `Yaw Batt UPS`, `Feathered`, `Rotor Pin`, `Tower Door`, `Nac. Hatch`, `Smoke Recirc` |
| **Green** | `#22C55E` / `#4ADE80` | `#184029` / `#1B472E` | Expected nominal, energized, closed-in-service, or healthy condition | `52-WTG Bkr`, `52-FDR Bkr`, `480V Aux Bus`, `LPS Ground` (intact), `Nac. Intake` (fresh air) |
| **White** | `#FFFFFF` / `#FFFFFF` | `#303741` / `#48525E` | Neutral / benign active state or enabled operational mode | `Rotor Brake`, `Yaw Brake`, `Blade De-Ice`, `HWRT Mode`, `Low-Noise`, `FAA Strobe` |

Mandatory annunciator rules:
- **Cross-Theme Dark Neutral Faceplate:** Render inside a dark neutral bezel across **all 3 themes** (`#0E1114` Dark; `#2E353E` with `#E5EBF1` labels Warm & Light).
- **Constant Label Typography:** Regular weight (`400`) constant color regardless of lamp state.
- **OT Hierarchy Ordering:** Safety criticality top-to-bottom.
- **Quiet `COMMS_LOSS` Masking:** Force every live lamp off on comms loss.
- **Momentary `Lamp Test`:** Hold-to-test push-button directly beneath the 2-column grid.

## Centralized Components, Iconography & Layout Rules

- **Shared Controls (`src/ui/Theme/` & `src/ui/Controls/`):** `ScadaIcons.xaml`, `ScadaPriorityBadge`, `ScadaMovingAnalogIndicator` (inline flat borderless MAI), `ScadaWatchToggleButton` (`Eye`), `ScadaOpenWindowLink` (Option A `OpenInNew`), `ScadaTriageAccordionRow`, and `ScadaStatusBar`.
- **Option A `OpenInNew` Affordance:** Square frame with emerging top-right arrow on clickable tiles, Unit Hero ID, table/chip entity links, `Expand...`, `Dashboards...`, and `Pop-Out`/`Pop Out` (replacing all bare `↗` arrows). Standard `...` console launcher buttons remain clean neutral text-only.
- **Single Canonical Status Bar:** `ScadaStatusBar` (`30px` `CompactInline` on `MainWindow`, `48px` `TwoLineBanner` on unit/plant headers), quiet panel background; zero duplicate footers or redundant priority counters.
- **No Unapproved Warning/Error Outlining:** Cards, headers, telemetry tiles, and progress bars remain neutral during faults/warnings/LOTO (except Alerts Browser, `ScadaStatusBar`, Tier-1 Red E-Stop / `SYS ARM`).
- **Terse, Factual, Non-Prescriptive Copy:** Zero coaching language outside immediate life-safety emergencies. Zero shortcut keycaps displayed on buttons.
- **Tabular Numerals:** `Consolas` + `Typography.NumeralAlignment="Tabular"` for all live telemetry, clocks, KPIs, and IDs.
- **CheckBoxes vs. Two-Button Toggles:** `CheckBox` strictly for instant, zero-confirmation toggles. Immediate fleet-wide state changes require modal `ConfirmActionDialog` (`PROCEED` / `CANCEL`).

## Primary SCADA Surfaces (`src/ui/`)

1. **Row 0-2 Shell (`MainWindow`):** Clean `ScadaWindowMenuBar` (`26px`), toolbar (`38px`) with fixed `176px` `PLANT EMERGENCY`, and single `30px` `ScadaStatusBar`.
2. **Left Rail `REPORTS SUMMARY` (`304px`):** Locked 5 tabs (`Turbine | Sensors | WOs | Insp | Log`) + `Expand...` launcher for standalone non-modal `ReportsDetailWindow`.
3. **Center Upper Viewports (`1.15fr`):** Flush borderless `Site Overview` (quiet grey healthy units/wakes + de-cluttered dense-map labels), `Plant & Grid Mimic`, and `Grid Market & Forecast` (Wind Historian relocated to `PlantDashboardsWindow`).
4. **Center Bottom `SCADA ALERTS BROWSER` (`1fr`):** Exact header `ALERTS | FILTERS (always visible) | SPACER | HISTORY | MESSAGES`, flat `ScadaTriageAccordionRow` feed with inline MAI, `Shelve`/`Archive`/`Restore`, `Backspace` triage, `Pop Out` sticky note, single-shot tab flashes, `MESSAGES` no-auto-read, muted-default `Silence Horn`, and Option A `INBOX_MESSAGE` chime (`587.33 -> 880 Hz`).
5. **Right Rail (`452px`):** Plant-Wide Operations, clickable Unit Hero (`TUR-004` + rollup badge), Switchyard & Aux Power (Option 2C 4-button BESS PCS strip collapsing when unbuilt), and pinned Dispatch & Crews deck with compact `68px` `911`.
6. **Secondary Consoles, Pop-Outs & Dialogs:** 3-theme parity (`Dark`, `Warm`, `Light`), centralized icons/controls, 3-row pinned-footer dialogs, and IEC 60073 hardware faceplates preserved where installed.

## Operational State Visual Taxonomy (6-Tier Standard)

All turbine state columns, status banners, Site Overview markers, and Plant & Grid Mimic rotors follow a single canonical classifier (`TurbineStatusFormatter`):

| Tier | States | State Text | Status Bar | Map & Mimic |
| :--- | :--- | :--- | :--- | :--- |
| **1. Normal Operating** | `NOMINAL`, `POWER MAX` | Primary neutral | Recessed neutral pill | Solid neutral node / spinning rotor |
| **2. Resting / Stopped** | `PARKED`, `STANDBY` | Muted neutral | Recessed muted pill | Hollow neutral ring / static dimmed rotor |
| **3. Active Command / Constrained** | `CURTAILED`, `DERATED`, `STARTING UP`, `SPINNING DOWN`, `YAW UNTWIST`, `PLC REBOOT`, `ROTOR INDEX`, `PITCH EXERCISE`, `FEATHERING CHANGE` | Steel Blue | Steel Blue pill | Steel Blue node / rotor (`CONSTRAINED_COMMAND`) |
| **4. Physical Safety Lockout** | `<LOTO>` | `<LOTO>` in deep-sleep grey (`LotoSleepText`) | Hatched tag + padlock | Hatched frame + padlock + `<LOTO>` label |
| **5. Warning / Abnormal** | `THERMAL ALERT`, `COMMS LOSS` | Amber (bold) | Amber pill | Amber node / dashed ring |
| **6. Critical / Emergency** | `FAULT TRIP`, `HIGH WIND`, `FIRE ACTIVE`, `E-STOP LOCKOUT`, `EMERG STOP`, `PLANT EMERGENCY` | Crimson Red (bold) | Red pill | Red node / pulsing fire halo |

Angle brackets (`<LOTO>`) are reserved exclusively for physically locked-out assets to act as a compact ASCII padlock cue in dense tables and labels.
