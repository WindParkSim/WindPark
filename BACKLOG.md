# WindPark — Product Backlog & Roadmap

This file is the canonical roadmap and backlog for **WindPark**. Every Antigravity agent session reads this file before planning or implementing work so new designs align cleanly with upcoming features, updates statuses upon completion, populates missing Effort & Technical Notes, and keeps items sorted in canonical order.

### Priority Legend & Visual Indicators
- 🟣 **`[MVP]`** — Required for the first complete standalone WindPark release
- 🔴 **`[CRITICAL]`** — Blocker, severe bug, or urgent architectural/gameplay fix
- 🟠 **`[HIGH]`** — Major upcoming gameplay or operational pillar
- 🔵 **`[MEDIUM]`** — Standard planned feature or enhancement *(default)*
- ⚪ **`[LOW]`** — Nice-to-have polish, QoL, or optional tooling
- ✅ **`[COMPLETE]`** — Shipped & verified milestone

### How to Add or Edit Items Manually
Add a new card anywhere under `## Planned` using the template below (at minimum provide a **Title** and **Details** — Priority defaults to `Medium`, and Antigravity will assign the next `BL-XXX` ID, apply the priority marker, analyze **Approximate Effort**, populate **Technical Notes**, and re-sort on the next session):

```markdown
### 🔵 [MEDIUM] [BL-XXX] Short Descriptive Title
- **Status:** Planned
- **Priority:** Medium
- **Approximate Effort:** TBD
- **Details:** What the feature, tweak, or bug fix should do for the player.
- **Technical Notes:** *(Populated by Antigravity)*
```

**Canonical Sorting Order:**
1. **Status:** `In-progress` → `Planned` → `Complete`
2. **Priority:** `MVP` → `Critical` → `High` → `Medium` *(default)* → `Low`

*(Once `## Complete` exceeds 25 items, older completed items are archived to `docs/BACKLOG_ARCHIVE.md`.)*

---

## 🗺️ Active Cross-Feature Synergies & Recommended Build Order

Before implementing any planned item, align with these active cross-cutting invariants across the remaining roadmap *(historical Waves 1–7 architecture notes and 76 shipped milestones are archived in [`docs/BACKLOG_ARCHIVE.md`](docs/BACKLOG_ARCHIVE.md))*:

### Active Architectural Invariants & Synergies
1. **UI Consistency, Help Hub & Walkthrough Parity (`BL-085` + `BL-086` + `BL-087` ↔ `BL-083`):** Moving `WP_TOP_KPI_CASH` into `WP_PLANT_STATS_CARD` (`BL-086`), redesigning the Plant & Grid Mimic (`BL-085`), and overhauling `CrewResourceStatusWindow` (`BL-087`) all affect UI targets and screenshots referenced by `UiWalkthroughCatalog` and the `?` Help Hub (`BL-083`)—keep XAML `x:Name` parity, walkthrough targets, and offline Help guides synchronized.
2. **Markdown-First `Map / Event / Wrench` Catalog (`BL-088`, `BL-061`):** Every Event, Wrench, and Map change is authored first under `docs/catalog/{events,wrenches,maps}/`, regenerated via `tools/catalog-generator/generate_presets.py`, and validated with `tools/schema-validator/validate.py` (never hand-editing generated `data/` JSON out of band).
3. **Save-Schema Forward Compatibility (`BL-087`, `BL-088`, `BL-061`):** Every planned feature adding persistent state (`SaveSessionBuffers` crew history/utilization in `BL-087`, catalog/map updates) MUST supply backward-compatible defaults in `SaveGameMigrator.cs` (`0.4.0+`) so existing careers load cleanly.
4. **Hidden Chaos Visibility Firewall & Release Boundary (`BL-088`, `BL-089`):** Never leak `INTERNAL_ONLY` Chaos fields, event probabilities, or dev-only playtest/screenshot tooling into `ScadaSnapshot`, player UI, or release packages.

### Recommended Implementation Order
- **Waves 1–7 — ✅ COMPLETE** *(76 archived milestones in [`docs/BACKLOG_ARCHIVE.md`](docs/BACKLOG_ARCHIVE.md))*.
- **Wave 8 (Finishing Up — 9/10 Complete):** `BL-083` (Reworked `?` Help Hub: Full Help Menu, Targeted Element/Screen Walkthrough Launcher & Utility SCADA Glossary).
- **Wave 9 (SCADA Mimic Architecture, KPI Consolidation, Workforce Analytics & Chaos Catalog Audit):** `BL-085` (Plant & Grid Mimic Redesign) → `BL-086` (Relocate Cash Balance KPI Into `WP_PLANT_STATS_CARD`) → `BL-087` (Crew & Emergency Resource Status Report Redesign: Tabbed DataGrids, Crew Load & Job History) → `BL-088` (Full Event & Wrench Catalog Parity Audit & Deconfliction Review).
- **On Hold (Do Not Implement Without Explicit User Authorization):** `BL-055` (New SCADA Operator Training Program), `BL-061` (All 50 US States + Puerto Rico Map Expansion), and `BL-089` (Autonomous Agentic Playtester & Full Event Simulation Test Suite).

---

## 🔄 In-progress

*(None currently active.)*

---

## 📋 Planned

### 🟠 [HIGH] [BL-083] Reworked In-Game Help Hub ("?" Menu): Full Help Menu System, Targeted Element/Screen Walkthrough Launcher & Utility SCADA Glossary
- **Status:** Planned
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Rework the upper-right **`?`** help button (`WP_TOP_HELP_BTN` / `F1`) and `ControlRoomHelpWindow` from a single long scrolling reference page into a full, structured **In-Game Help Hub** menu system that pairs quick lookup with on-demand interactive guidance:
  - **Full Help Menu Navigation (Left-Rail Sidebar):** Replace the monolithic scroll sheet with a clean sidebar menu (matching `SettingsWindow`'s navigation layout) organized into clear, scannable sections:
    1. **Quick Reference & Keyboard Shortcuts:** Refreshed control-room navigation overview and hotkeys (`Space`, `1`–`4`, `Ctrl+D`, `Ctrl+S`, `F9`, `Ctrl+M`, `F1`).
    2. **Interactive Walkthroughs (Screen & Specific-Element Launcher):** Provide a dedicated walkthrough launcher inside the `?` Help menu where players can:
       - Replay the streamlined default **Quick Tour** (`BL-082`) for the Main Console or any operational sub-panel,
       - Launch an opt-in **Detailed Walkthrough** for deeper widget-level explanation of a screen, or
       - **Activate a targeted spotlight walkthrough for a specific UI element / control group** (e.g., Top Clock & Speed, SCADA Alarms Annunciator, Site Map / One-Line / Market Forecast, Fleet Matrix & Sensors, Plant Overview KPIs, Crew Dispatch & LOTO, BESS & Switchyard) directly on demand without resetting first-time onboarding flags.
    3. **Utility Wind & SCADA Glossary:** Add a searchable, category-filterable plain-English **Glossary** inside the `?` Help menu explaining real utility-scale wind power, electrical grid, and SCADA terms/acronyms encountered during play (e.g., `SCADA`, `POI`, `BESS`, `PCS`, `BMS`, `LOTO`, `LMP`, `AGC`, `PPC`, `MV`, `CMMS`, `HWRT`, `STATCOM` / `WindFREE™`, `CMS`, `LPS`, `PLC`, `RTU`, `IED`, `ATS`, `Wake Effect`, `Feathering`, `Curtailment`, `Negative Pricing`), strictly in Instructional voice with zero Chaos internal leakage.
    4. **Operating Procedures & Safety Guides:** Break existing operator handbook guides (LOTO safety isolation, 4-tier OT/SCADA hierarchy & `COMMS_LOSS` triage, Power Markets & Negative LMP, Fleet Policies, and Plant Emergency Recovery) into dedicated, focused menu tabs for fast in-shift lookup.
- **Technical Notes:**
  - **Help Hub Shell (`src/ui/ControlRoomHelpWindow.xaml`, `src/ui/ControlRoomHelpWindow.xaml.cs`, `src/ui/MainWindow.xaml.cs`):** Refactor `ControlRoomHelpWindow` into a 2-column menu layout (left category rail + right scrollable content view + pinned bottom-right `CLOSE` footer, preserving `DialogSizeMemory` and `F1` / `WP_TOP_HELP_BTN` entry). Add live search filtering and category pills (`All`, `SCADA & OT`, `Grid & Markets`, `Turbines & Physics`, `Safety & Maintenance`) for the Glossary.
  - **On-Demand & Element-Targeted Walkthrough API (`src/ui/Helpers/UiWalkthroughCatalog.cs`, `src/ui/Helpers/UiWalkthroughOverlay.cs`):** Extend `UiWalkthroughCoordinator` with `StartImmediate(Window, UiWalkthroughDefinition, ...)` and single-element spotlight helpers so launching a tour or element spotlight from the `?` Help menu closes the Help window, activates the spotlight immediately (bypassing `Walkthrough.Enabled` and `CompletedSurfaceIds` without overwriting the player's automatic tour preference), and auto-scrolls the target UI element into view. Support both concise default `QuickTour` steps and richer opt-in `DetailedTour` / element-spotlight entries.
  - **Glossary Catalog & Interactive Help Assets (`src/ui/Helpers/HelpGlossaryCatalog.cs`, `docs/help/operations-overview-guide.html`, `docs/help/turbine-summary-card-guide.html`):** Centralize structured glossary definitions (`Term`, `Acronym`, `Category`, `Definition`, optional `RelatedElementTarget`) following Instructional voice rules (zero em-dashes, IEEE `plant` naming, zero `"simulation tick"`, zero Chaos internal leakage). Integrate or mirror the saved offline interactive operator guides (`docs/help/operations-overview-guide.html` from `BL-068` and `docs/help/turbine-summary-card-guide.html` with numbered UX Element Key from `BL-084`) so players can experiment with live sliders inside the Help Hub to see how console cards react across operating conditions.
  - **Tests (`tests/WindPark.UI.Tests/`):** Add unit tests validating Instructional copy rules across all glossary entries, verifying all element-spotlight targets map to real XAML `x:Name` controls, and verifying on-demand walkthrough/element launches succeed even when automatic first-time tours are disabled or already completed.

### 🟠 [HIGH] [BL-085] Plant & Grid Mimic Redesign: Map-Adaptive Topology, Feeder-Grouped Turbines, Interactive Navigation & Seamless Directional Flow Animations
- **Status:** Planned
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Redesign the **Plant & Grid Mimic** tab (`WP_MAP_TAB_PLANT_DIAGRAM`) from the ground up so it delivers an intuitive, authentic SCADA one-line mental model of the entire wind power plant and how every major electrical and balance-of-plant component interconnects:
  - **Map-Concept-Adaptive Topology:** Adapt the mimic layout cleanly across every playable map archetype, including onshore collector topologies, offshore maps (e.g., Virginia offshore array, offshore collector/subsea export cable, and onshore substation), and zero-infrastructure `FROM_SCRATCH` maps (e.g., Nevada) where feeders, BESS racks, and substation tiers visually populate as construction progresses.
  - **Scalable Feeder-Grouped Turbine Display:** Fix the UX clutter of drawing individual wind turbines on the mimic by grouping turbines onto their **MV Collector Feeder bus blocks** (`FDR-001`, `FDR-002`, etc.), displaying crisp online/fault/LOTO unit counts, aggregate feeder MW, and breaker/LOTO status that scale cleanly from `0` to `48` turbines.
  - **Complete Plant Architecture & Clear Live Status:** Represent the full electrical and auxiliary hierarchy cleanly: MV Collector Feeders → Main 138 kV Substation & Step-Up Transformer (`SUB-001`) → BESS Storage Yard & PCS/Racks (`BES-001`) → Station Auxiliary Bus (125 V DC UPS + ATS + Backup Diesel Generator) → Point of Interconnection (POI) Breaker → External Utility Grid & Connected Load, with unmistakable live energization, isolation/LOTO, fault, islanded, and blackout states.
  - **Interactive Mimic Elements (Interaction Depth TBD During `/plan`):** Make mimic elements interactive so clicking or double-clicking a component opens its corresponding control/detail console (`BessGridControlWindow`, filtered `Turbine Matrix` / `Sensors`, etc.), while deciding during `/plan` whether select breaker/mode actions should also be operable directly from the mimic.
  - **Clean Header Subtext:** Replace the current `"Steady Lights = Nominal • Flickering = Brownout / Fault • Dark = Outage"` subtitle in `WP_PLANT_DIAG_HEADER` so consumer lighting behavior is visually self-explanatory and the subtext concisely explains how to read/interact with the mimic.
  - **Accurate, Seamless Animations:** Fix directional power-flow animations so flow direction accurately reflects real-time energy movement (turbine export, BESS charging vs. discharging, POI export vs. grid import, aux bus feeding from grid vs. backup diesel/BESS) and loops continuously with zero visual jumps or dash-offset snaps.
- **Technical Notes:**
  - **Renderer & Animation Loop (`src/ui/Rendering/PlantGridDiagramRenderer.cs`, `src/ui/MainWindow.xaml`, `src/ui/MainWindow.xaml.cs`):** Refactor `PlantGridDiagramRenderer` around a structured topology layout model driven by `ScadaSnapshot` (`WeatherSite.SiteAccessMode`, `TurbineFleet.Turbines` grouped by `FeederId`, `PlantBessGrid` feeders/BESS racks/substation tier/aux bus/POI export & import). Fix the dash-offset wrap bug (`_flowDashOffset` must wrap cleanly modulo the exact `StrokeDashArray` period sum and reverse sign dynamically based on real MW flow direction, pausing when flow is `0 MW` or de-energized).
  - **Interactive Hit-Testing & Navigation (`src/ui/Rendering/PlantGridDiagramRenderer.cs`, `src/ui/MainWindow.xaml.cs`):** Attach structured hit targets (`Tag` + hover states + `[WP-MIMIC-...]` `DebugTag.Info`) to feeder blocks, BESS yard, substation/aux bus, backup diesel, and POI tie-in so click/double-click delegates cleanly to existing `MainWindow` consoles (preserving unidirectional command dispatch if direct mimic controls are approved in `/plan`).
  - **UI Style Guide & Tests (`tests/WindPark.UI.Tests/`):** Enforce dark-board exception-only borders (`#263445` nominal, Amber/Red/LOTO Grey only on abnormal states), zero em-dashes in header copy, and add unit tests validating directional flow sign, seamless modulo-aligned animation wrap, and `0..48` turbine feeder aggregation across onshore/offshore/from-scratch snapshots.

---

### 🔵 [MEDIUM] [BL-086] Relocate Cash Balance KPI (`WP_TOP_KPI_CASH`) Into Plant-Wide Operations (`WP_PLANT_STATS_CARD`)
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Revisit where and how WindPark displays the plant's live **Cash Balance (USD)** (`WP_TOP_KPI_CASH`), which was omitted during the `BL-068` `WP_PLANT_STATS_CARD` redesign:
  - **Consolidate Into `WP_PLANT_STATS_CARD`:** Integrate the live Cash Balance cleanly inside the right-rail **Plant-Wide Operations** overview card as a crisp, clickable tabular readout (opening `FinancialReportWindow` on click, optionally paired with live net `+$X/hr` / `-$X/hr` cashflow rate or compact balance styling consistent with `BL-068`'s compact visual language).
  - **Declutter Top Bar:** Remove the standalone `WP_TOP_KPI_CASH` button from `WP_TOP_BAR` once cash is cleanly surfaced in `WP_PLANT_STATS_CARD`, keeping the top header bar focused on clock/speed, emergency status, and global window chrome while preserving zero right-rail vertical scrolling at `1280×720` / `1080p`.
- **Technical Notes:**
  - **Main Console Layout (`src/ui/MainWindow.xaml`, `src/ui/MainWindow.xaml.cs`, `src/ui/ViewModels/ScadaMainViewModel.cs`):** Move the clickable Cash Balance element (`OpenFinancialReportButton_Click`) from `WP_TOP_BAR` into `WP_PLANT_STATS_CARD` with `Consolas` tabular numerals, neutral dark button/tile chrome (zero static teal outline; exception-only red tint only on negative/low cash if desired), and compact vertical geometry so `WP_PLANT_STATS_CARD` + `WP_DETAIL_CARD` continue to fit cleanly without scrolling.
  - **Walkthrough & Screenshot Manifest Parity (`src/ui/Helpers/UiWalkthroughCatalog.cs`, `tools/demo-screenshots/manifests/`, `tests/WindPark.UI.Tests/`):** Update any walkthrough copy, `[WP-...]` debug tags, or tests referencing `WP_TOP_KPI_CASH` so all static XAML element parity tests remain green.

### 🔵 [MEDIUM] [BL-087] Crew & Emergency Resource Status Report Redesign: Tabbed DataGrids, Rolling 7-Day Crew Load & Double-Click Crew History
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Overhaul the **Crew & Emergency Resource Status Report** (`CrewResourceStatusWindow`) from a long stacked card list into a crisp, high-readability, visually engaging SCADA workforce management console that scales gracefully into late-game plants with up to 25+ plant crews, external contractors, and 911 agencies:
  - **Tabbed, Unified DataGrid Architecture:** Replace the monolithic scrolling list with a clean summary header + tabbed resource view (e.g., `Plant Field Crews`, `External Contractors`, `Emergency Services (911 / USCG)`) using WindPark's unified `Consolas 11px` DataGrid styling (`#131B24`/`#17202B` zebra rows, `#164E56` dark-teal selection, inline stamina bars/status pills, search/filter bar, and quick `Crew Rest` controls where applicable).
  - **Rolling 7-Day Crew Load & Workforce Utilization KPIs:** Compute and display a visual **Crew Load** overview (rolling 7-day active-work utilization percentage + average plant crew stamina + busy/standby/resting breakdown) so operators can immediately judge whether their plant workforce is underutilized, balanced, or overworked and ready for additional hiring (`FarmExpansionWindow`).
  - **Double-Click Crew / Contractor Detail & Persisted Job History:** Support double-clicking any crew or contractor row in the grid (per UI Style Guide Section 10.6) to open a dedicated **Crew Detail & Job History** dialog showing current status/assignment, stamina & rest timer, cumulative performance summary (jobs completed, emergency responses, total field hours), a chronological **Completed Job History** table (last 50 jobs per crew, persisted across saves), and direct crew actions (`Order 24h Crew Rest` for eligible plant crews).
- **Technical Notes:**
  - **Contracts & Save Persistence (`src/contracts/Runtime/`, `src/persistence/SaveGameModels.cs`, `schemas/runtime/save-game.schema.json`, `src/persistence/SaveGameMigrator.cs`):** Add bounded per-crew completed job history (`CrewJobHistoryEntry`, capped at 50 entries per crew) and rolling 7-day crew utilization buckets (`CrewUtilizationSample` or daily active-work minutes per crew) inside `SaveSessionBuffers` with backward-compatible null/empty defaults for older saves.
  - **Session Host Tracking (`src/adapters/Session/ISimulationSessionHost.cs`, `src/adapters/Session/SimulationSessionHost.cs`):** Record per-crew completed job records on `WORK_ORDER_COMPLETED` (and aborted/failed completions) and accumulate rolling 7-day active-work vs. standby minutes per plant crew inside `SimulationSessionHost` with zero cross-engine imports and zero Chaos internal leakage.
  - **UI Console & Detail Dialog (`src/ui/CrewResourceStatusWindow.xaml(.cs)`, `src/ui/ViewModels/CrewResourceStatusViewModel.cs`, `src/ui/CrewDetailWindow.xaml(.cs)`):** Refactor `CrewResourceStatusWindow` to use a visual top KPI/Crew Load strip + tabbed unified DataGrids + pinned bottom-right `CLOSE` footer (`DialogSizeMemory`), add `CrewDetailWindow` (3-row pinned-footer Grid + `DialogSizeMemory.AttachVariableContentFit`), update `UiWalkthroughCatalog.cs` targets if needed, and add unit + save-round-trip tests under `tests/` and `tests/WindPark.UI.Tests/`.

### 🔵 [MEDIUM] [BL-088] Full Event & Wrench Catalog Parity Audit, Dead-Trigger Detection & Deconfliction Review
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Details:** Conduct a systematic end-to-end audit across all **41 Event** specs (`docs/catalog/events/**/*.md` / `data/events/**/*.json`) and **34 Wrench** specs (`docs/catalog/wrenches/**/*.md` / `data/wrenches/**/*.json`) against the current state of WindPark's 5 simulation engines, capability-gated turbine models, 4-tier OT/SCADA sensors, dispatch catalog, and map rules:
  - **Engine & Feature Parity Check:** Verify every Event and Wrench's trigger conditions, affected subsystems, emitted SCADA symptoms/alarms, escalation paths, and resolution criteria still align cleanly with shipped features—including capability-differentiated turbine models & zero-ghost sensors (`BL-069`, `BL-063` blade heaters, `BL-064` cooling/HVAC classes, `BL-070` flexible rating/boost, `BL-071` HWRT, `BL-072` STATCOM, `BL-073` Oil Debris CMS, `BL-074` Storm Yaw Backup Battery, `BL-075` per-unit overrides & retrofits), Plant Emergency Shutdown V2 (`BL-076` / `BL-081`), removed legacy global posture controls (`BL-067`), 4-tier CMMS master/child dispatch templates (`BL-050` / `BL-051`), map wind regimes (`BL-052`), `chaosHoldDays` (`BL-056`), and zero-infrastructure `FROM_SCRATCH` maps (Nevada `0 MW / 0 MWh` BESS / 0 starting turbines).
  - **Dead-Trigger & Obsolete-Entry Identification:** Flag any Event or Wrench that can never fire due to removed/refactored engine capabilities, relies on retired controls (such as legacy global posture switching), references missing sensors/dispatch templates, or no longer makes logical operational sense—explicitly calling out candidates for removal, consolidation, or rework.
  - **Interactive Deconfliction & Call-Out Review:** Before removing or rewriting ambiguous specs, produce a structured audit report surfacing every discrepancy, dead trigger, overlap, and missing capability hook as clear questions and recommended call-outs for operator/director sign-off, then apply approved updates cleanly through the Markdown-first catalog pipeline.
- **Technical Notes:**
  - **Audit Scope & Engine Cross-Check (`docs/catalog/{events,wrenches}/`, `data/{events,wrenches}/`, `src/engines/chaos-engine/ChaosEngine.cs`, `src/engines/*`, `data/dispatch/dispatch-catalog.json`, `src/contracts/Domains/SensorHealthContracts.cs`):** Cross-reference every spec's `triggerConditions`, `targetEquipment`, `symptomClues`, `resolutionCriteria`, and `mapCompatibility` against actual runtime handlers in `ChaosEngine`, `TurbineSubsystemsEngine`, `PlantBessGridEngine`, `WeatherSiteEngine`, and `WorkFleetEmergencyEngine`.
  - **Markdown-First Regeneration & Validation (`tools/catalog-generator/generate_presets.py`, `tools/schema-validator/validate.py`):** Author all approved edits/removals in `docs/catalog/{events,wrenches}/**/*.md`, regenerate `data/{events,wrenches}/**/*.json` (pruning orphaned JSON files for any removed specs), preserve 1:1 `docs/catalog` ↔ `data/` parity and strict Hidden Chaos Visibility Firewall compliance, and add headless reachability/resolution regression tests under `tests/chaos/` ensuring every remaining Event and Wrench can fire and resolve deterministically.

---

### ⚪ [LOW] [BL-055] New SCADA Operator Training Program (Series of Focused One-Page Tutorials, Debug Sandbox & Screenshot-Backed Guides)
> **⛔ HOLD — DO NOT IMPLEMENT WITHOUT EXPLICIT USER AUTHORIZATION:** Do **not** start or automatically build this feature until the user explicitly authorizes it after the game engine and feature set stabilize and most other backlog items are complete.
- **Status:** Planned *(On Hold — Awaiting Feature Stability & Explicit Authorization)*
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Create a manually driven **series of concise, one-page tutorial modules** structured like a realistic onboarding training program for new SCADA operators—balancing authentic utility-scale wind-farm industry instruction with clear, practical guidance on controlling WindPark's virtual simulation. Each topic below lives on its own focused one-page module, pairing clean explanations and screenshot callouts (`BL-053`) with optional hands-on practice via the debug window (`DebugControlsWindow`) to trigger example events and test controls safely, then leaving players to discover deeper nuances on their own. Completing the full series should leave the player feeling accomplished, confident in real-world terminology/abbreviations (e.g., SCADA, POI, BESS, PCS, BMS, LOTO, LMP, AGC, PPC, MV, CMMS, LEE, LPS, PLC/RTU/IED), and ready to operate the simulator effectively.
  - **Prioritized One-Page Training Module Series (10 Modules — ~1 Focused Page Each):**
    1. **Module 1 — General Simulation Background:** What is a SCADA system? Why do utility-scale wind turbine farms need human operators, and what do operators actually do day to day?
    2. **Module 2 — Main UI Overview:** Core console layout, time controls (`1X`–`100X`, pause, auto-drop on alarms), SCADA alarms strip/acknowledgement, and main central/right tab views.
    3. **Module 3 — Managing Alerts:** Navigating Alarms & Sensors, creating custom user alerts (`USR-*`), and watching an alert/sensor on the Watchlist.
    4. **Module 4 — Dispatching & Work Order Management:** How to think through the 4-tier CMMS dispatch workflow (Plant → Asset → Tracked Controller → Physical Sensor), choosing responder teams/job actions, and tracking active work orders.
    5. **Module 5 — Individual Turbine Settings:** Inspecting the 6-tab `TurbineDetailWindow` (`BL-066`) and capability-differentiated OEM models (`BL-069`), operating controls (park/restart, Flexible Power Rating & Boost from `BL-070`, High-Wind Ride-Through from `BL-071`, `WindFREE™` reactive power from `BL-072`, feathering, blade heaters including dry-cold `AUTO` wear/energy management from `BL-063`, nacelle cooling/HVAC & `> 30°C` ambient derating from `BL-064`, yaw wake steering/untwist & storm backup battery from `BL-074`, PLC reboot, per-unit compliance/retrofits from `BL-075`), and reading the live Power Curve, predictive Oil Debris/CMS diagnostics (`BL-073`), and dedicated turbine `Sensors` tab.
    6. **Module 6 — BESS & Switchyard Controls:** Operating `BessGridControlWindow`, PCS modes (`AUTO_PLANT_BALANCE`, charge/discharge/standby), MV feeders, POI/BESS breakers, curtailment limits, and islanded/black-start recovery.
    7. **Module 7 — Finances & Market Forecasts:** Reading `FinancialReportWindow` and the 24-hour Grid Market & Forecast chart (PPA vs. spot LMP, demand curves, curtailment/lost-MWh attribution, and maintenance window hinting).
    8. **Module 8 — Construction Basics, LOTO & Logistics:** Ordering new turbines and substation/BESS upgrades, enforcing Lockout/Tagout (`LOTO`) safety gates, heavy-crane bookings, and major-parts freight/lead times.
    9. **Module 9 — Weather & Wind Basics ("The Raw Materials"):** Wind speed/direction/shear/turbulence/wakes, reading weather alerts, and managing the fleet through adverse conditions (high-wind cut-out, icing, heat waves, wildfire smoke/dust, lightning, wildlife/flicker windows).
    10. **Module 10 — Play Tips & Making Money:** Practical profitability strategies, including real utility-market background on **negative wholesale pricing (negative LMP)**—why grids sometimes pay operators to absorb/charge power instead of supplying it, and how to leverage BESS arbitrage and economic curtailment.
- **Technical Notes:**
  - **Explicit Gate & Dependencies:** Blocked by design until remaining UI/catalog overhauls (`BL-083`, `BL-085`, `BL-086`, `BL-087`, `BL-088`) stabilize and explicit user go-ahead is given.
  - **Authoring & Voice Tone:** Follow the **Instructional** voice tone in `.agents/skills/copywriter-style-guide/SKILL.md` for all tutorial prose, terminology callouts, and glossary definitions, keeping each module crisp and scannable as a standalone one-page training brief with clear progression/completion across the series.
  - **Screenshot Pipeline Integration (`BL-053` ✅ Ready):** `BL-053`'s `ELEMENT` cropping, auto-tracked `WP_*` callout overlays (`ScreenshotCalloutOverlay.cs`), and starter `tools/demo-screenshots/manifests/tutorial-ready.json` pattern are shipped and ready—when `BL-055` is authorized, expand `tools/demo-screenshots/manifests/` with Module 1–10 entries without harness changes.
  - **Interactive Practice & Delivery Surface:** Pair the multi-page operator training series (deliverable as a paginated/indexed in-app WPF Training Manual companion to `ControlRoomHelpWindow.xaml` and/or standalone one-page-per-module documentation—confirm exact format with user upon authorization) with curated hands-on trigger recipes using `DebugControlsWindow.xaml` (and/or a safe tutorial trigger panel) while strictly preserving the Chaos Visibility Firewall (`INTERNAL_ONLY` fields never exposed to players).

### ⚪ [LOW] [BL-061] All 50 US States + Puerto Rico Map Expansion & Searchable Scalable Map Selector *(Placeholder)*
> **⛔ HOLD — DO NOT IMPLEMENT WITHOUT EXPLICIT USER AUTHORIZATION:** Temporary low-priority backlog placeholder to be expanded and scoped later. Do **not** start or implement this item until the user explicitly requests it.
- **Status:** Planned *(On Hold — Placeholder Awaiting Explicit Request)*
- **Priority:** ⚪ Low
- **Approximate Effort:** High *(Placeholder — Final scope & batching TBD)*
- **Details:** Expand WindPark's playable map catalog from the core 8 US-state maps to a unique, region-authentic map for **all 50 US states plus Puerto Rico (51 total maps)**, and upgrade `MapSelectorDialog` so players can effortlessly browse and locate maps across a large catalog:
  - **51 Unique State & Territory Maps (All 50 US States + Puerto Rico):** Author distinct terrain geometry, regional wind/climate regimes, local market/curtailment profiles, site access modes (onshore/offshore/island), turbine size eligibility, and regional Event/Wrench probability modifiers for each state and Puerto Rico *(detailed state-by-state design to be fleshed out later)*.
  - **Scalable Map Selector & Search Bar:** Upgrade `MapSelectorDialog` / `MapSelectorViewModel` for 50+ map navigation with a live **Search box** (match by state name, abbreviation, region, or map title so players can immediately jump to their favorite state), plus clean filtering/grouping (e.g., difficulty, region, onshore/offshore) and smooth virtualized scrolling.
- **Technical Notes:**
  - **Placeholder Scope & Authoring Pipeline:** Follow the canonical Markdown-first workflow (`docs/catalog/maps/*.md` → `tools/catalog-generator/generate_presets.py` → `data/maps/*.json` validated against `schemas/presets/map.schema.json` by `tools/schema-validator/validate.py`). Wait until upstream map-level schema extensions (`BL-052` wind regimes, `BL-056` Chaos hold periods, `BL-060` turbine size/mega gates) stabilize before authoring the remaining 43 maps in structured regional batches.
  - **Scalable Map Picker UI (`src/ui/MapSelectorDialog.xaml(.cs)`, `src/ui/ViewModels/MapSelectorViewModel.cs`):** Add instant case-insensitive search filtering (state name, postal code, title, biome/region), optional region/difficulty filter chips, clear-search reset, and keyboard-friendly virtualized list/card browsing while preserving `BL-059`'s beginner default highlight and `1280×720` layout compliance.

### ⚪ [LOW] [BL-089] Autonomous Agentic Playtester & Full Event Simulation Test Suite *(Agentic Player Reports)*
> **⛔ HOLD — DO NOT IMPLEMENT WITHOUT EXPLICIT USER AUTHORIZATION:** High-effort, token-intensive autonomous testing system. Do **not** build, schedule, or execute this item without express, specific user authorization.
- **Status:** Planned *(On Hold — Express & Specific Authorization Required)*
- **Priority:** ⚪ Low
- **Approximate Effort:** High
- **Details:** Build a full, token-budget-aware **Autonomous Agentic Playtester & Event Test Suite** that plays WindPark end-to-end across maps, events, wrenches, and player behaviors to measure simulation fidelity, gameplay pacing, and bugs—synthesizing findings into durable **Agentic Player Reports**:
  - **Autonomous Agentic Gameplay Loop:** An AI playtester operates the simulation via the real player surface (reading player-visible telemetry, alarms, logs, and market forecasts, and dispatching authentic operator commands) across multiple triggers, Events, and Wrenches on every playable map.
  - **Competent & Deliberately Poor / Adversarial Play Modes:** Support distinct operator personas—ranging from optimal utility-grade play to **deliberately poor or negligent play** (ignoring warnings, delaying LOTO, skipping maintenance/inspections, mis-dispatching crews, over-straining BESS)—to stress-test recovery paths, deadlocks, edge-case crashes, and penalty fairness.
  - **Expected vs. Actual Behavioral Classification:** Automatically compare expected sensor readings, SCADA alarms, operational exceptions, escalation chains, and resolution outcomes against actual runtime behavior to uncover subtle bugs, silent stalls, or broken causal chains.
  - **Real-World Game Experience & Progression Metrics:** Measure end-to-end gameplay pacing and balance metrics across maps—such as simulated days and real play-hours required to expand a full base and effectively "win" / max out a map, cashflow curves, crew workload saturation, and downtime profiles.
  - **Goal-Based & Time-Bound Execution Modes:** Support both **goal-based testing** (e.g., playtest a specific Event, Wrench, or newly shipped feature) and **time-bound / budget-capped sessions** (e.g., play for 1 hour or N simulated days).
  - **Token-Conscious Incremental Campaign Scheduling:** Architect scenarios, coverage manifests, and resumable checkpoints so comprehensive testing can unfold gradually over months—running small, targeted weekly slices without burning excessive tokens, and scaling up to deeper burst campaigns whenever spare token budget is available.
  - **Durable Markdown Output (`Agentic Player Reports`):** After each session, an AI analyst evaluates the run's logs, metrics, and expected-vs-actual diffs, producing structured, durable Markdown reports detailing gameplay impressions, discovered defects, root-cause hypotheses, and proposed balance or engineering improvements.
- **Technical Notes:**
  - **Headless Driver & Deterministic Reproducibility (`src/headless/`, `src/core/orchestrator/`, `src/adapters/Session/`):** Drive the playtester through WindPark's deterministic, seedable headless runner (`SimulationOrchestrator` / `SimulationSessionHost`) recording `(mapId, masterSeed, commandJournal[])` for every run so any bug or soft-lock discovered by the agent can be exported as a permanent deterministic regression test under `tests/chaos/` or `tests/integration/`.
  - **Strict In-Play Firewall vs. Post-Mortem Audit:** Keep the playing agent strictly blind to `INTERNAL_ONLY` Chaos fields during execution (reading only `ScadaSnapshot`), then let the post-run analyzer compare player-visible outcomes against `ChaosInternalState` / `DebugHiddenDiagnosticsSnapshot` and expected catalog specs (`data/events/`, `data/wrenches/`) to classify expected vs. actual sensor/alarm/exception behavior.
  - **Token Discipline & Release Exclusion (`tools/`, `tools/publish-release.ps1`):** Store scenario manifests, incremental coverage state, and generated Markdown `Agentic Player Reports` strictly under dev-tooling / non-release paths (never bundled into release binaries or public packages per `security-release-hygiene`), with hard per-run step/token caps and optional resumable save checkpoints.

<br>
<br>

---
---

> [!NOTE]
> ### ✅ COMPLETED & SHIPPED MILESTONES BELOW
> Everything below this divider has already been **implemented, verified, and committed**. Older completed items are archived to `docs/BACKLOG_ARCHIVE.md` once this list exceeds 25 entries.

---

## ✅ Complete

### ✅ `[BL-065]` Equipment Inspections, Safety Compliance & Maintenance Tracker (`Inspections` Tab)
- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Added a calm, pure-operator **`Inspections`** tab (`WP_TAB_INSPECTIONS`) on `WP_TABS_CARD` immediately after `Work Orders` that generates zero SCADA alarms and zero calls to action: (1) **Core Engineered Cycles (Capability-Gated, Zero Ghost Hardware):** automatically projects per-turbine 30-day routine compliance, 90-day blade anti-ice heater / nacelle HVAC / storm yaw backup battery tests (and 720 hr runtime service windows where installed or retrofitted), plus `SUB-001` 90-day backup diesel load test and 720 hr service; (2) **Unified 5-Column DataGrid (`WP_INSPECTIONS_GRID`):** `Location`, `Description`, `Type` (`Safety`, `Maintenance`, `Other`), `Last Test` (elapsed days or metered runtime hours), and `Due` (remaining days/hours or overdue status), sorted soonest-due first with numeric column sorting and Type / `Group Fleet Sweeps` / `Due Soon Only` / Search filters; (3) **Double-Click Detail & Pre-Filtered Dispatch:** double-clicking any built-in or grouped `FLEET (N)` row opens `InspectionDetailWindow` (showing full cycle metrics, active open work order info, fleet unit breakdown when grouped, neutral **`Dispatch & Ticketing...`** launcher opening `DispatchOrderWindow` pre-filtered to that asset/fleet sweep, and **`View Turbine Details...`** / **`BESS & Switchyard...`** jump); double-clicking any custom row opens `InspectionTrackerDialog` in Edit mode with **`Log Completed Today`**, **`Dispatch & Ticketing...`**, full schedule editing, and confirmed Tier-1 Red **`Delete`**; and (4) **Floating Lower-Right `+` Button (`WP_INSP_ADD_BTN`):** matches `Operational Log`, letting operators add custom trackers for any plant location, `SITE-WIDE`, or all commissioned turbines at once, with automatic `Last Test` reset upon matching `WORK_ORDER_COMPLETED` (and completed `SITE-WIDE` master sweeps) persisted backward-compatibly in `SaveSessionBuffers`.
- **Technical Notes:** Updated `schemas/runtime/save-game.schema.json`, `src/persistence/SaveGameModels.cs`, `src/adapters/Session/ISimulationSessionHost.cs`, `src/adapters/Session/SimulationSessionHost.cs`, `src/ui/MainWindow.xaml(.cs)`, and `src/ui/ViewModels/ScadaMainViewModel.cs`; added `src/contracts/Runtime/InspectionTrackerModels.cs`, `src/ui/Helpers/InspectionTrackerCatalog.cs`, `src/ui/InspectionDetailWindow.xaml(.cs)`, `src/ui/InspectionTrackerDialog.xaml(.cs)`, `tests/InspectionTrackerSessionTests.cs`, and `tests/WindPark.UI.Tests/InspectionTrackerTests.cs`. Verified with `validate.py`, Release build (`0w/0e`), and `361/361` tests passing (`269/269` `WindPark.Tests` + `92/92` `WindPark.UI.Tests`).

### ✅ `[BL-084]` Selected Turbine Summary Card (`WP-DETAIL-CARD`) Cleanup & Authentic Telemetry Alignment
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Decluttered the right-rail Selected Turbine Summary card (`WP_DETAIL_HEADER_BLOCK` / `WP_DETAIL_TELEMETRY_BOX`) in `MainWindow.xaml` to match `BL-068`'s crisp visual language and removed non-realistic video-game metrics across both the summary card and `TurbineDetailWindow`: (1) updated header identity to **`TURBINE // {ID} - {NAME}`** (with clean ellipsis truncation for long custom/OEM names), removed confusing `WP_DETAIL_AVAILABILITY` (`Plant Avail`), and aligned the Operational State badge + exception-only active alarm pill (`⚠ N`) on the right; (2) upgraded **Active Output vs. Rated Capacity** (`2.84 / 3.5 MW`) to a clean clickable hero bar (`WP_DETAIL_OUTPUT_CARD`) with zero artificial `Health %` or `Wear 1.22x` spoilers; (3) retained prominent **Live Status & Active Command Transition** bar (with gentle teal pulse while executing transitions) and **Exception-Only Hazard Banner** (now also surfacing PLC Comms Loss, Nacelle Moisture alerts, and compromised weather seals); (4) replaced dense component-temp/seal/exposure/last-service lines with a compact 3-tile **Basic Live Telemetry** row (`LOCAL WIND`, `ROTOR SPEED`, `BLADE PITCH` switching to `---` on PLC loss) plus quiet-slate **Safety Interlock Pills** (`BRK`, `LOTO`, `PLC`) next to `View Details...`; (5) replaced `UNIT HEALTH` in `TurbineDetailWindow`'s top 6-KPI strip with **`BREAKER / PLC`** and scrubbed explicit wear-multiplier wording from `WindExposureNote`; and (6) archived a 100% offline interactive Help Guide with numbered UX Element Key at `docs/help/turbine-summary-card-guide.html` for `BL-083`.
- **Technical Notes:** Updated `src/ui/MainWindow.xaml`, `src/ui/MainWindow.xaml.cs`, `src/ui/ViewModels/ScadaMainViewModel.cs`, `src/ui/TurbineDetailWindow.xaml`, `src/ui/ViewModels/TurbineDetailViewModel.cs`, and `src/ui/Helpers/UiWalkthroughCatalog.cs`; added `docs/help/turbine-summary-card-guide.html` and tests in `tests/WindPark.UI.Tests/PlantOverviewAndDashboardsTests.cs`. Verified with `validate.py`, Release build (`0w/0e`), and full test suite.

### ✅ `[BL-068]` Plant-Wide Operations Overview Hero KPI Redesign, Live Moving-Pip Power Balance & Unified 4-Tab Plant Dashboards
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Overhauled the right-rail **`PLANT-WIDE OPERATIONS`** card (`WP_PLANT_STATS_CARD`) into a clean, high-readability Hybrid 1 + Layout 1B telemetry surface and introduced a unified 4-tab **`PlantDashboardsWindow`** for historical trends and plain-English metric breakdowns: (1) **Decluttered Hero KPIs:** elevated **Generation** (`WP_PLANT_STAT_GEN`) and **Grid Demand** (`WP_PLANT_STAT_DEMAND`) to crisp `23px` tabular numerals with zero cryptic abbreviated subtext, retiring the duplicated `Site & Ops`, `Fleet Status`, and `BESS & Aux` tiles; (2) **Live Moving-Pip Power Balance (`WP_PLANT_STAT_BALANCE`):** dynamic `▼ GEN` and `▲ DEM` pips moving across the megawatt scale with **Teal** profitable surplus, **Red Zebra Stripes** + `OVER-PROD (LOSS)` badge when exporting surplus into negative spot pricing, and **Sky-Blue Zebra Stripes** during grid demand deficits; (3) **Full-Width Split-Color Market Price Card (`WP_PLANT_STAT_MARKET`):** compact header + edge-to-edge 2-hour price chart that smoothly splits color across the `$0` break-even axis with zero jump, keeping restrained exception borders (only the Market Price card border turns red during negative-LMP troughs, while `12/12 ONLINE`, Power Balance, and the bottom Status Strip stay calm unless actual equipment/grid/BESS exceptions occur); (4) **Slim Clickable Status & Exception Strip (`WP_PLANT_STAT_SWITCHYARD_BAR`):** summarizes Switchyard, BESS, Aux Bus, and real operational exceptions in one line and opens `BessGridControlWindow` on click; (5) **Unified 4-Tab `PlantDashboardsWindow`:** clicking any hero card, the balance bar, or **`Dashboards...`** opens `Generation & Fleet`, `Grid Demand & BESS`, `Market & Prices`, or `Financials & P&L` with `2H / 24H / 7D / 30D` ranges backed by bounded multi-resolution session historians (`1m` / `15m` / `60m`) and bi-directional cross-links to the standalone `FinancialReportWindow` ledger; and (6) archived an offline interactive operator guide at `docs/help/operations-overview-guide.html` for future `BL-083` Help Hub integration.
- **Technical Notes:** Extended `schemas/runtime/scada-snapshot.schema.json`, `HistorianSample` (`ScadaSnapshot.cs`), `SaveSessionBuffers` (`SaveGameModels.cs`), `ISimulationSessionHost`, and `SimulationSessionHost` (bounded `120 × 1m`, `96 × 15m`, `168 × 60m` rollups); added `PlantOverviewMetricsCalculator.cs`, `PlantOverviewVisualRenderer.cs`, `PlantDashboardChartRenderer.cs`, `PlantDashboardsViewModel.cs`, and `PlantDashboardsWindow.xaml(.cs)`; updated `MainWindow.xaml(.cs)`, `ScadaMainViewModel.cs`, and `FinancialReportWindow.xaml(.cs)`. Verified by `PlantOverviewAndDashboardsTests`, `validate.py`, Release build (`0w/0e`), and full test suite.

### ✅ `[BL-082]` Streamlined Default "Short" Interactive UI Walkthrough Flows & "Disable All Tours" Confirmation
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Details:** Streamlined the default first-time interactive spotlight walkthroughs across all 9 UI surfaces from 35 steps down to **26 crisp, scannable steps** so initial onboarding is fast and non-tedious (while deeper opt-in walkthroughs and targeted element spotlights are planned under `BL-083`): (1) **Main Console (`main-console`):** condensed from 8 steps to **5 steps** (`WP_TOP_BAR`, `WP_ALARMS_PANEL`, `WP_MAP_CARD`, `WP_TABS_CARD`, `WP_PLANT_STATS_CARD`); (2) **All 8 Operational Sub-Panels:** condensed to **2–3 focused steps** each (`TurbineDetailWindow`, `BessGridControlWindow`, `DispatchOrderWindow`, `FarmExpansionWindow`, `GlobalFeatheringWindow` = 3 steps each; `FinancialReportWindow`, `AlertsManagementWindow`, `CrewResourceStatusWindow` = 2 steps each) with tight 1–2 sentence Instructional copy; and (3) added a **"Disable All Tours"** button in the walkthrough callout card footer alongside `SKIP` and `NEXT`/`FINISH` that opens a styled `ConfirmActionDialog` (standard Purple `PROCEED` / neutral `CANCEL` chrome) explicitly pointing players to **MENU → Settings → Plant & Simulation → UI Walkthroughs** (and **Reset Walkthroughs**) to re-enable or replay walkthroughs later, persisting `Walkthrough.Enabled = false` only upon confirmation.
- **Technical Notes:** Updated `src/ui/Helpers/UiWalkthroughCatalog.cs`, `src/ui/Helpers/UiWalkthroughOverlay.cs` (`UiWalkthroughSession.TryDisableAllTours`, `UiWalkthroughCoordinator` confirmation copy constants, `ScadaButtonStyle` footer styling, widened `396px` crisp card), and `tests/WindPark.UI.Tests/UiWalkthroughTests.cs` (enforcing `4–5` main / `2–3` sub-panel step counts, concise body bounds, static XAML `x:Name` parity, Instructional voice checks, and cancel/accept confirmation coverage). Verified with `validate.py`, `dotnet build WindPark.sln -c Release` (`0w/0e`), and `347/347` tests passing.

### ✅ `[BL-079]` Monitor-Aware Maximized Startup, Auto Window State Persistence & `--fixed-screen-size=WxH` CLI Override
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Replaced the fixed `1540×880` windowed startup with monitor-aware smart defaults, automatic window-state persistence (with zero extra Settings menu clutter), and a CLI troubleshooting override: (1) on first launch or after `--clean-start`, `MainWindow` launches **Maximized** on standard/laptop displays (`<= 2560` DIPs wide) and centered at ~90% height windowed on ultrawide monitors (`> 2560` DIPs wide); (2) on close, interactive launches automatically persist `IsMaximized` and `RestoreBounds` (`Width`, `Height`, `Left`, `Top`) in `user-settings.json` (v1.5.0) and restore them on subsequent launches with multi-monitor off-screen clamping; (3) added `--fixed-screen-size=WxH` (standard Width × Height, e.g., `--fixed-screen-size=1600x900`) so players troubleshooting large/multi-monitor setups can force an exact centered windowed size (clamped >= `1260×720`) without overwriting saved window preferences; and (4) kept `--capture-screenshots` deterministic dimensions completely untouched.
- **Technical Notes:** Updated `src/adapters/Session/LaunchOptions.cs`, `src/ui/Audio/UserSettingsModels.cs`, `src/ui/MainWindow.xaml.cs`, and `src/app/App.xaml.cs`; added `src/ui/Helpers/MainWindowPlacementHelper.cs`. Verified by `LaunchOptionsTests` and `MainWindowPlacementTests` (`345/345` tests passing, `validate.py` clean, Release build `0w/0e`).
