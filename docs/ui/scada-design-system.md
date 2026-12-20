# WindPark SCADA Visual Design System

WindPark uses a **high-contrast, non-3D Dark-Board industrial SCADA aesthetic** (`src/ui/Theme/ScadaTheme.xaml`) designed for Windows 11 desktop clarity, rapid fault triage, and calm normal operations.

## Core Palette & Strict Semantic Color Ownership

Canvas `#0B1016`, primary cards `#131B24`, nested surfaces `#1A2430`, recessed readouts `#0E151E`, primary text `#E6EDF3`, and muted secondary text `#8B9EB0`. Every accent color carries one exclusive semantic meaning:

- **Neutral Slate (`#1E2A38` fill, `#33465C` border, `#263445` outer card border):** Default resting state for all dialog launchers (`...`), inline action buttons, unselected choice buttons, `CANCEL`/`CLOSE`/`ACKNOWLEDGED`, and nominal outer cards. Hovering lifts slate brightness only (never turns teal).
- **Teal (`#2DD4BF` outline, `#164E56` selected/active fill):** Strictly reserved for active/selected choices, selected DataGrid rows, immediate click confirmation, slow-flashing in-transition execution feedback, and inner nominal status badges. Never used as a static outline on dialog launchers, `PROCEED` buttons, or nominal outer cards.
- **Purple (`#A855F7` `1.5px` outline, dark fill, bold white text):** Strictly reserved for dialog-box primary commit actions (`PROCEED`, plus `Start New Map` / `Load Map` linked-card selection in `MapSelectorDialog` and `GameMenuWindow`).
- **Two-Tier Red:**
  - *Tier 1 Solid Red (`#991B1B` fill, `#F43F5E` border):* Irreversible destructive actions and immediate physical E-Stops (`PLANT EMERGENCY`, `UNIT EMERGENCY`, `Delete`).
  - *Tier 2 Soft Red (`#1E2A38` fill, `#F43F5E` outline, `#FDA4AF` text):* Reversible danger or emergency workflows (`Emergency Services (911)`, `Cancel Work Order`, and selected `911 / USCG` responder choice).
- **Amber (`#F59E0B`), Sky Blue (`#38BDF8`), and LOTO Grey (`#9CA3AF` / `#404854`):** Warning/caution states and abnormal warning card borders (Amber); informational telemetry and logistics readouts (Sky Blue); active Lock-Out / Tag-Out safety isolation (LOTO Grey).

## Interaction & Layout Standards

- **Typography & Tabular Numerals:** `Segoe UI` for headers/labels paired with `Consolas` + `Typography.NumeralAlignment="Tabular"` for all live telemetry, clocks, KPIs, IDs, and DataGrid cells (`11px`) so values never jitter during `1X`–`100X` ticks.
- **Exception-Only Card Borders:** Outer cards remain quiet neutral slate (`#263445`) when nominal and highlight only on active abnormal conditions (LOTO Grey, Amber warning, Critical Red).
- **4-Stage Command Execution Lifecycle:** State-changing controls update immediately in the ViewModel without directly mutating simulation state: Teal outline on click -> slow-flashing subtle teal fill while executing across simulation ticks -> solid settled state on confirming `ScadaSnapshot` (or brief dim red flash on unexpected rejection).
- **CheckBoxes vs. Two-Button Toggles:** `CheckBox` is reserved strictly for instant, durable, zero-confirmation changes (client-side filters, UI preferences). Delayed or confirmable operational toggles use explicit two-button pairs (`ENABLE` / `DISABLE` or domain modes).
- **Unified DataGrids (`ScadaDataGrid*Style`):** `#111923` tab header banner, `Segoe UI 11.5px SemiBold` Title Case headers, `Consolas 11px` tabular cells, `MinRowHeight="26"`, `#131B24`/`#17202B` zebra striping, `#164E56` dark-teal row selection, permanent thin dark vertical scrollbars (`Width="8"`), in-place live collection sync, and double-click row inspection on every table.
- **3-Row Pinned-Footer Dialogs & First-Open Fit:** Every dialog uses a 3-row `Grid` (`Auto` header, `*` `ScrollViewer`, `Auto` pinned footer with `CLOSE` or `CANCEL` + Purple `PROCEED` bottom-right). Variable-content dialogs use `SizeToContent="Height"` + `DialogSizeMemory.AttachVariableContentFit(...)` so all text and footer buttons are 100% visible on first open without clipping.

## Primary SCADA Surfaces (`src/ui/`)

1. **Top Control Bar & Emergency Banner:** Full-width red `WP_EMERGENCY_BANNER` during Plant Emergency Shutdown V2, live simulation clock and speed controls (`⏸`, `1X`, `10X`, `50X`, `100X`), live weather/POI/cash KPIs, `MENU`, `SAVE`, and `?` Quick Reference.
2. **SCADA Alarms Annunciator Rail (`WP_ALARMS_PANEL`):** Severity-coded unread/read annunciator cards (`CRITICAL`/`EMERGENCY` Red, `WARNING` Amber, `ADVISORY` Teal, `INFO` Sky Blue, `LOTO` Grey), `ACK ALARMS`, `SILENCE` (`F9`), and `MUTE ALARMS` (`Ctrl+M`).
3. **Center Upper Views (`WP_MAP_CARD`):** 2D `Site Overview` (wind vectors, wake cones, feeder lines, clickable turbines), animated `Plant & Grid Mimic`, and 24-hour `Grid Market & Forecast` chart.
4. **Center Lower Operational Tables (`WP_TABS_CARD`):** `Turbine Matrix`, `Sensors` (4-tier filterable), `Watchlist`, `Operational Log` (with floating `+` operator note dialog), `Work Orders` (plain-English blocker diagnostics + double-click management), `Inspections` (zero-alarm operator compliance/test logbook with floating `+` custom tracker dialog), and `Alarms History`.
5. **Right Rail (`WP_PLANT_STATS_CARD`, `WP_DETAIL_CARD`, `WP_OPS_CONSOLE`):** Redesigned Plant-Wide Operations hero KPIs with live moving-pip Power Balance and split-color Market Price chart (opening 4-tab `PlantDashboardsWindow`), decluttered Selected Turbine Summary card (opening 6-tab `TurbineDetailWindow`), and tabbed `Dispatch` / `Switchyard` operational launchers (`DispatchOrderWindow`, `BessGridControlWindow`, `FarmExpansionWindow`, `GlobalFeatheringWindow`, `CrewResourceStatusWindow`, `LogisticsStatusWindow`, `AlertsManagementWindow`, `FinancialReportWindow`).
6. **Onboarding & Help:** Framed `ScadaMessageDialog` welcome briefing, reusable interactive spotlight walkthrough overlay (`UiWalkthroughOverlay`), `ControlRoomHelpWindow` (`F1`), and extensible `SettingsWindow`.
