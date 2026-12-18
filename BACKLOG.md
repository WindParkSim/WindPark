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

## 🗺️ Cross-Feature Synergies, Resolved Architecture & Recommended Build Order

Before implementing any planned item, align with these cross-cutting invariants and synergies across the roadmap:

### Core Architectural Synergies
1. **Shared Climate, Biome & 365-Day Seasonal Backbone (`BL-023` → `BL-008`, `BL-026`, `BL-028`, `BL-032`, `BL-033`):** `BL-023` Phase 2 establishes the canonical site environment contract (`climateZone`, `latitudeDeg`, `vegetationFuelDensity`, `marineSaltExposure`, `coastalTsunamiRisk`, `seasonalTempAmplitudeC`, `siteAccessMode`), which directly powers winter icing (`BL-026`), seasonal bird/bat windows (`BL-028`), heat-wave air density (`BL-032`), sunrise/sunset shadow flicker (`BL-033`), and the 4 launch scenarios (`BL-008`).
2. **Unified Hidden Community Relations (`BL-025` + `BL-028` + `BL-033` → `BL-023` → `BL-024` + `BL-006`):** Shipped acoustic noise (`BL-025`), uncurtailed wildlife strikes (`BL-028`), and excess shadow flicker (`BL-033`) all erode one `INTERNAL_ONLY` global `publicSentimentScore` inside `ChaosInternalState` (`BL-023`), organically increasing protest, gate-interference, trespass, and sabotage risk detected via `BL-024` PIDS/PACS sensors and resolved by `BL-018`/`BL-006` Police/K9/Investigative dispatches.
3. **Sensor Instrumentation Backbone (`BL-040` → 7 Domain Features + `BL-041` Scale):** `BL-040` Phase 1's multi-criteria `WP-TAB-SENSORS` filter bar is a prerequisite for `BL-041`'s 48-turbine scale (~1,600+ sensors), while `BL-040` Phases 1–3 provide the live sensors consumed by `BL-005` (BESS racks/off-gas), `BL-006`/`BL-032` (substation DGA & intake ΔP), `BL-027` (blade root strain), `BL-029` (LPS counter), `BL-030` (yaw twist/drive), and `BL-031` (per-blade pitch & backup reserve).
4. **Heavy-Lift, Blade Failure & Blackout Compound Chains:** Neglected blade erosion (`BL-027`) and uninspected lightning-compromised LPS (`BL-029`) both funnel into `BL-011` heavy-crane blade swaps; `BL-041` construction cranes share `BL-011`'s `CraneBookingRecord` & `LogisticsStatusWindow`; `BL-041` full-farm electrical tie-in shutdowns synergize with `BL-005` BESS Islanded Aux Bus & Sequential Ramp-In; and `BL-005` utility blackouts trigger real rotor overspeed risk on ignored `BL-031` low pitch-backup warnings.
5. **Realistic Diurnal/Seasonal Power Markets, External Grid Feed & Curtailment (`BL-047` → `BL-048` → `BL-049` + `BL-005`/`BL-042`/`BL-045`):** Replaces unlimited green-energy demand with map-specific 24-hour seasonal demand & wholesale price curves (including negative overnight pricing), multi-month demand growth, an external utility grid feed serving unmet consumer load (so wind-farm earnings depend strictly on power delivered & consumed from the wind farm + BESS, while excess generation beyond demand/BESS becomes wasted/spilled generation that wears turbines for zero benefit), 3-cause POI `maxExportMW` curtailment (AGC, Transmission Congestion, Economic Floor), PPC pitch-to-feather smooth derating & ramp-rate caps, grid-controller demand-cycle SCADA alarms & conventional baseload outage Events (hydro/nuclear/coal/gas), and a non-cluttering 24-hour Forecast & Maintenance Window Hinting dashboard.
6. **Save-Schema Forward Compatibility (`BL-001`):** Every feature adding persistent state MUST supply backward-compatible defaults in `SaveGameMigrator.cs` (`0.2.0` → `0.4.0+`) so existing player careers upgrade cleanly.

### Resolved Cross-Feature Architecture Decisions
- **Onshore vs. Offshore Site Modes (`BL-008`, `BL-011`, `BL-018`, `BL-024`, `BL-033`):** Parameterize `dispatch-catalog.json` with `siteAccessMode` (`ONSHORE` | `OFFSHORE`). Offshore scenarios swap onshore roads/fences/trucks/cranes for Offshore Substation Platform, CTV/Helicopter wave-height access gates, Jack-Up Vessel, and Coast Guard / Marine SAR / Fireboat, while automatically disabling onshore-only hazards (wildfire, perimeter fence trespass, shadow flicker).
- **Clean Pitch vs. Blade-Surface Service Split (`BL-018`, `BL-027`, `BL-031`):** Plant Workforce `pw-rotor-blade-service` handles **Pitch Hydraulics, Accumulators, Backup Batteries & Hub Actuators (`BL-031`) ONLY**; external blade-surface erosion/delamination belongs exclusively to External Contractor **Drone Inspection** + **Rope-Access Composite/LEP Repair (`BL-027`)** (and Heavy-Crane/Jack-Up Blade Swap via `BL-011`).
- **48-Turbine / 8-Feeder Scale & Crew Caps (`BL-004`, `BL-005`, `BL-041`):** Scale `MaxHireablePlantCrews` with Substation Upgrade Tiers (**6 → 10 → 16** crews at Tier 1 / Tier 2 [16+ units] / Tier 3 [32+ units]). Keep only **POI + BESS** quick breakers inside `WP_DETAIL_CARD` while placing all dynamic MV Feeders (`feeder-a`..`feeder-h`) inside `BessGridControlWindow` (`BL-005`) and `WP_TAB_PLANT_ISOLATION`.
- **Consolidated Fleet Policies Dialog (`BL-026`, `BL-028`, `BL-032`, `BL-033`):** Per user direction, consolidate all fleet-wide operating & environmental policies—Prop Feathering profiles, Blade Heaters, Ice-Throw Exclusion, HVAC Smoke/Dust Recirculation, Wildlife Smart Curtailment, and Shadow Flicker—inside the unified **`GlobalFeatheringWindow`** (*"Global Turbine Fleet Policies & Feathering"*), with per-turbine controls in `TurbineDetailWindow`, keeping the right drawer uncluttered.
- **0-Turbine "From Scratch" UX (`BL-008`, `BL-041`, `BL-046`):** When a Map starts with 0 turbines (such as **Nevada — Mojave High Desert**), `WP_DETAIL_CARD` displays a clean *"No Turbines Commissioned Yet — Open Farm Expansion..."* placeholder card and waives fixed starter crew payroll until Turbine #1 is ordered.
- **Canonical `Map / Event / Wrench` Taxonomy & Markdown-First Catalog (`BL-046`):** Retire the overloaded word `Scenario` via a clean-break refactor (no legacy save migration needed) into three crisp contracts: **Map** (`data/maps/`, `schemas/presets/map.schema.json` — 7 real US-state environments with custom terrain geometry, physical connections, pre-engineered build-out patterns, cost/equipment profiles, and probability modifiers), **Event** (`data/events/`, `schemas/presets/event.schema.json` — 38 one-shot or multi-phased structured challenges with explicit triggers, cross-chains, and map modifiers), and **Wrench** (`data/wrenches/`, `schemas/presets/wrench.schema.json` — 34 random ambient Chaos Engine disruptions obeying the 4-tier OT/SCADA hierarchy and Chaos Visibility Firewall). Every Map, Event, and Wrench is authored first as a human-editable Markdown spec with YAML frontmatter under `docs/catalog/{maps,events,wrenches}/` before JSON/code generation.
- **Farm-Only Settlement & External Grid Feed (`BL-047` / `BL-048` / `BL-049`):** Consumers receive supplemental power from an **external utility grid feed** when wind + BESS output falls short (preventing artificial consumer blackouts during calm winds while costing the wind farm lost peak-demand revenue); wind-farm earnings strictly settle ONLY MWh delivered and consumed from the wind farm + BESS (split by PPA vs. spot market, including negative-price charges when generating uncurtailed into negative spot prices). Excess generation above demand/POI ceiling charges the BESS (`SoC < 100%`) or is spilled/wasted for zero revenue while still accruing mechanical turbine wear. All map-specific seasonal demand/price curves and baseload-plant outage capacity-request Events MUST be authored first in `docs/catalog/maps/*.md` and `docs/catalog/events/electrical-grid/*.md` so changes remain durable and generator-reproducible.

### Recommended Autonomous Implementation Order
- **Wave 1 (Foundations & Diagnostics) — ✅ COMPLETE:** `BL-039` (Debug Toolbox — `c0f08f5`) → `BL-040` Phase 1 (Scalable Sensors Filter Bar + BESS/Substation Sensors — `ad3b7a4`) → `BL-023` (Biome/Seasonal Engine & Recursive Scenario/Chaos Director — `f023e61`).
- **Wave 2 (Core Grid, Logistics & Expansion) — ✅ COMPLETE:** ✅ `BL-046` (Map/Event/Wrench Markdown Catalog & Clean-Break Refactor) → ✅ `BL-008` (7 US-State Maps, ONSHORE/OFFSHORE Mode & Map Selector) → ✅ `BL-005` (BESS Arbitrage, Black-Start & Dynamic Feeder Switchyard) → ✅ `BL-011` (Major-Parts & Heavy Crane Logistics) → ✅ `BL-041` (Phased Construction Expansion).
- **Wave 3A (Dynamic Power Markets, Curtailment & Grid Capacity Events) — ✅ COMPLETE:** ✅ `BL-047` (Diurnal/Seasonal Demand & Price Curves, External Grid Feed, 3-Cause POI Curtailment, PPC Smooth Derating/Ramp Caps & Expanded Settlement) → ✅ `BL-048` (Grid Controller Demand-Cycle SCADA Alarms & Baseload Plant Outage Capacity-Request Events in `docs/catalog/`) → ✅ `BL-049` (24-Hour Demand/Price/Export Forecast Chart, Curtailment Controls & Maintenance Window Hinting) → ✅ `BL-045` (Modular BESS Capacity Scaling) & ✅ `BL-042` (`AUTO_PLANT_BALANCE` BESS Mode).
- **Wave 3B (Instrumentation & Mechanical/Environmental Depth) — ✅ COMPLETE:** ✅ `BL-040` Phases 2–3 (Converter/Generator/CMS Sensors) → ✅ `BL-026` (Blade Icing + Unified Fleet Policies in `GlobalFeatheringWindow`) → ✅ `BL-027` (Blade LEE/Drone/Rope-Access) → ✅ `BL-031` (Pitch Actuator Reliability) → ✅ `BL-032` (Thermal/Cooling/Smoke) → ✅ `BL-029` (Lightning/LPS) → ✅ `BL-030` (Yaw Untwist & Wake Steering) → ✅ `BL-028` (Wildlife & `publicSentimentScore`) → ✅ `BL-006` (Wave 1 Multi-Layered Chaos Chains tying everything together).
- **Wave 4 (Polish, Verification & Release) — ✅ COMPLETE:** ✅ `BL-033` (Shadow Flicker & FAA Beacons) → ✅ `BL-044` (Low-Stamina Failure Curve) → ✅ `BL-043` (Settings Console) → ✅ `BL-013` (Automated UI ViewModel Tests) → ✅ `BL-003` (SteamPipe-Ready Packaged Release Tooling & Templates).

---

## 🔄 In-progress

*(None currently active.)*

---

## 📋 Planned

### 🟠 [HIGH] [BL-062] Developer `--clean-start` CLI Flag (Fresh Local User-Data Reset for Testing)
- **Status:** Planned
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Details:** Add a developer-focused `--clean-start` CLI flag (also accepting `-clean-start`) that wipes all locally persisted player-created files before the application initializes any repositories, audio caches, or UI windows—guaranteeing a completely fresh first-run state for QA, onboarding, and regression testing:
  - **Complete Local Player-Data Wipe:** Removes all player-generated files under `%LOCALAPPDATA%\WindPark\` before `SaveSlotRepository`, `FeatheringProfileStore`, `UserSettingsStore`, and `ScadaAudioAssetResolver` load:
    - Save slots (`%LOCALAPPDATA%\WindPark\saves\`)
    - Custom fleet feathering profiles (`%LOCALAPPDATA%\WindPark\feathering-profiles.json`)
    - Persisted user/audio settings (`%LOCALAPPDATA%\WindPark\user-settings.json`)
    - User custom audio overrides & synthesized cache (`%LOCALAPPDATA%\WindPark\audio\`, `%LOCALAPPDATA%\WindPark\audio-cache\`)
    - Any other player-created local state files or diagnostic exports inside `%LOCALAPPDATA%\WindPark\`
  - **Safe & Strict Directory Containment:** Strictly confines deletion to the canonical WindPark local app-data root (`%LOCALAPPDATA%\WindPark`)—never touching repository `data/` presets, install-directory assets, or unrelated user directories—and handles missing or partially locked files gracefully without crashing startup.
  - **Composable With Other Dev Flags:** Works seamlessly alongside `--debug-ui` (e.g., `WindPark.App.exe --clean-start --debug-ui`) and supports clean launch verification in development scripts.
- **Technical Notes:**
  - **CLI Parsing (`src/adapters/Session/LaunchOptions.cs`, `tests/LaunchOptionsTests.cs`):** Extend `LaunchOptions` with `bool CleanStart = false` parsed from `--clean-start` / `-clean-start` (plus optional `WINDPARK_CLEAN_START=1|true` env var check for symmetry with `WINDPARK_DEBUG_UI`), preserving backward compatibility for existing callers/tests.
  - **Clean-Start Purger (`src/persistence/LocalUserDataCleaner.cs` or `src/adapters/Session/`):** Implement a dedicated, unit-testable helper accepting an injectable target directory (defaulting to `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindPark")`) that verifies the resolved directory is a non-root `WindPark` app-data folder before recursively deleting its contents and recreating the empty root cleanly.
  - **Immediate Early Execution (`src/app/App.xaml.cs`):** Parse `LaunchOptions` at the very start of `OnStartup` and run `LocalUserDataCleaner.Purge()` *before* instantiating `SaveSlotRepository`, `UserSettingsStore`, `ScadaAudioService`, or `GameMenuWindow` (convert `_saveRepository` from field initializer to post-clean initialization so it never reads stale slots first).
  - **Tests:** Extend `tests/LaunchOptionsTests.cs` with flag/env-var parsing tests and add temp-directory unit tests verifying `LocalUserDataCleaner` deletes saves, `feathering-profiles.json`, `user-settings.json`, and `audio/` cleanly while refusing unsafe/empty paths.

---

### 🔵 [MEDIUM] [BL-052] Map-Specific Realistic Wind Regimes & Directional Patterns (8 Maps)
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Replace generic wind dynamics with distinct, data-driven realistic wind patterns tailored to all **8 playable US-state maps** (building on `BL-059`)—honoring a **Pre-Engineered Siting Anchor + Regional Tendency** principle (every farm assumes developers selected a viable prevailing wind corridor, while map-specific wind regimes deliver authentic regional behavior) plus an **NWS 24-Hour Wind Forecast** model (reasonably reliable on diurnal curves, macro regimes, and frontal arrivals, with realistic uncertainty rather than oracle-perfect gust/shift timing):
  - **Texas (`texas-high-plains` — Beginner Default):** Very stable, predictable persistent **S/SW (`~205°–215°`)** Southern High Plains wind corridor (with occasional spring dryline/dust interruptions)—ideal for beginners learning SCADA operations.
  - **Nebraska (`nebraska-great-plains` — Intermediate):** Authentic Central Plains jet-stream corridor experiencing **3–7 day synoptic frontal shifts** (bimodal `S/SE` warm-sector flows flipping `90°–180°` to `NW` behind cold fronts) alongside seasonal Plains storms.
  - **California (`california-coastal-basin`):** Diurnal coastal circulation featuring afternoon onshore breezes transitioning into overnight offshore drainage winds *(detailed map-by-map refinement to resume after `BL-059`)*.
  - **Nevada (`nevada-mojave-desert`):** Gusty, turbulent desert winds interspersed with occasional lulls and dead-air calms *(detailed map-by-map refinement to resume after `BL-059`)*.
  - **Michigan (`michigan-upper-peninsula`):** Extended, sustained, steady Great Lakes gales testing long-duration high-wind operations and curtailment/wear management *(detailed map-by-map refinement to resume after `BL-059`)*.
  - **Virginia (`virginia-atlantic-offshore`):** Optimized, high-capacity marine windflows paired with optimized offshore turbine placement, balanced by higher offshore operating costs *(detailed map-by-map refinement to resume after `BL-059`)*.
  - **Utah (`utah-redrock-canyon`):** Prevailing down-canyon drainage winds punctuated by occasional monsoon storms that reverse wind flow back up the canyon *(detailed map-by-map refinement to resume after `BL-059`)*.
  - **Colorado (`colorado-front-range`):** Frequently variable wind speed and shifting directions requiring regular operator adjustments (prop feathering, yaw wake steering, and BESS balancing) *(detailed map-by-map refinement to resume after `BL-059`)*.
- **Technical Notes:** Depends on `BL-059` (8-map Texas realignment). Author a data-driven `windRegimeProfile` contract in `schemas/presets/map.schema.json` and `schemas/domains/weather-site.schema.json` (updating paired `.agents/skills/schema-tick-save/SKILL.md` and `.agents/skills/schema-weather-site/SKILL.md` first). Author all 8 map wind profiles in `docs/catalog/maps/*.md` (plus Virginia offshore OpEx/placement balance verification) and regenerate `data/maps/*.json` via `tools/catalog-generator/generate_presets.py`. Wire regime parameters through `MapPresetLoader.cs` into `WeatherSiteState` and `WeatherSiteEngine.cs` using strictly seeded `WEATHER_SITE` PRNG substreams (persistent S/SW High Plains corridor, 3–7 day Central Plains synoptic frontal flips, diurnal onshore/offshore cycles, desert lull/dead-air and sustained-gale persistence states, monsoon canyon-reversal triggers, and directional variability), keep `PlantBessGridEngine` 24-hour NWS `Forecast24h` wind projections reasonably reliable on macro trends with realistic forecast error bounds, supply backward-compatible defaults in `SaveGameMigrator.cs`, and add deterministic headless regression tests across all 8 maps under `tests/`.

### 🔵 [MEDIUM] [BL-053] Automated Demo Mode, Scripted Demo-Save Generator & High-DPI Promotional Screenshot Pipeline
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Build an automated, repeatable screenshot and media-capture pipeline for WindPark promotional materials, websites, documentation, emails, and changelogs:
  - **Fully Scripted Headless Demo-Save Generator:** Deterministic headless generator scripts produce a curated library of version-current `.json` demo save files from fixed seeds, scripted operator commands, and controlled scenario triggers (e.g., nominal 2D SCADA map + wake cones, active fault/alarm cascade, 24-hour Grid Market & Forecast chart with negative pricing/curtailment, BESS & Switchgear control, 4-tier CMMS Dispatch Console, Farm Expansion, Offshore map, and multi-layered crisis states). Whenever features or schemas evolve, re-running one command regenerates every demo save cleanly against the latest contracts without hand-editing stale save JSONs.
  - **Interactive `--demo-mode` CLI Injection:** Launch `WindPark.App.exe --demo-mode --save <path>` directly into a specified demo save, bypassing `GameMenuWindow`, initializing the simulation **paused** in the exact deterministic state, suppressing `DebugTag` overlays, and disabling player save-slot writes/autosaves so operators or designers can inspect states or compose ad-hoc shots safely.
  - **Manifest-Driven In-App WPF Screenshot Capture (`--capture-screenshots`):** Launch `WindPark.App.exe --demo-mode --capture-screenshots [--manifest <path>] [--out <dir>] [--dpi 96|192]` to iterate through a declarative screenshot manifest (`data/demo/screenshot-manifest.json` or `tools/demo-screenshots/manifest.json`), load each generated demo save paused, switch tabs or open target WPF dialogs/panels (`MainWindow`, `TurbineDetailWindow`, `BessGridControlWindow`, `DispatchOrderWindow`, `FinancialReportWindow`, `GlobalFeatheringWindow`, `FarmExpansionWindow`, `AlertsManagementWindow`, etc.), wait for WPF layout/binding/render completion, and capture crisp PNGs via in-process `RenderTargetBitmap` (default `1920×1080` at `96 DPI`, optional `2×` HiDPI `192 DPI` / `3840×2160`, plus cropped dialog and widget/panel captures unaffected by overlapping OS windows).
  - **Self-Cleaning Organized Output & Paired `.txt` Descriptions:** Output into a gitignored local folder (default `dist/screenshots/`) organized into clean feature/category subfolders with clear filenames. For every captured `<shot-name>.png`, automatically generate a paired `<shot-name>.txt` sidecar describing what the image shows, the active map/state, featured UI controls, and intended promo/docs usage—plus a root `INDEX.txt` catalog summarizing every current asset. Automatically prune orphaned `.png`, `.txt`, and empty folders from prior runs whenever screenshots are renamed, retired, or replaced in the manifest so the output directory always stays clean and up to date.
- **Technical Notes:**
  - **Contracts & Manifest Schema:** Define a JSON Schema (`schemas/presets/screenshot-manifest.schema.json`, validated by `tools/schema-validator/validate.py`) specifying demo-scenario generator recipes (`scenarioId`, `mapId`, `seed`, `ticksToAdvance`, scripted commands/debug injections, pause tick) and screenshot entries (`id`, `categoryFolder`, `filename`, `demoScenarioId`, `captureTarget` [`MAIN_WINDOW` | `DIALOG` | `ELEMENT`], `tabKey`/`dialogKey`/`elementName`, `width`, `height`, `description`, `promoTags`).
  - **Headless Demo-Save Generator (`src/headless/` or `tools/demo-screenshots/`):** Reuse `MapPresetLoader`, `SimulationOrchestrator`, and `SaveSlotRepository`/`SaveGameDocument` serialization (strictly honoring `src/headless/` boundaries and deterministic per-engine PRNG substreams) to emit fresh demo save files into a local staging directory (e.g., `dist/demo-saves/`) prior to UI capture.
  - **CLI & App Bootstrap (`src/app/App.xaml.cs`, `LaunchOptions`):** Extend `LaunchOptions.Parse(e.Args)` with `--demo-mode`, `--save <path>`, `--capture-screenshots`, `--manifest <path>`, `--out <dir>`, and `--scale <1|2>` (or `--dpi <96|192>`). In `--demo-mode`, bypass `GameMenuWindow`, start `SimulationSessionHost` paused with autosave disabled and `DebugTag.SetEnabled(false)`, and never expose `ChaosInternalState` (preserving the Chaos Visibility Firewall).
  - **In-App WPF Capture Harness (`src/ui/Capture/ScreenshotCaptureHarness.cs`):** Use `Dispatcher.InvokeAsync(..., DispatcherPriority.Render)` + `RenderTargetBitmap` (`PixelFormats.Pbgra32`) + `PngBitmapEncoder` to render full windows, modal dialogs (opened non-blockingly for layout/render and closed cleanly), and named `FrameworkElement` subtrees without external UI Automation dependencies. Write UTF-8 `<shot-name>.txt` sidecars and root `INDEX.txt`, then diff against existing files under `--out` to delete stale `.png`/`.txt` files and empty directories not present in the active manifest.
  - **One-Command Orchestrator & Tests:** Add `tools/capture-screenshots.ps1` to validate the manifest, regenerate all demo saves headlessly, invoke `WindPark.App.exe --demo-mode --capture-screenshots`, and verify zero missing/stale assets. Add headless tests verifying manifest schema validity, deterministic demo-save generation, and stale-file pruning logic.

### 🔵 [MEDIUM] [BL-054] Polished Startup Experience: Single-Instance Guard, Audio Splash Screen, Standby SCADA Backdrop & Staggered "Plant Coming Online" Sequence
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Upgrade WindPark's cold launch and slot-loading flow into a cohesive, authentic industrial SCADA control-room startup sequence in 6 ordered stages:
  1. **Single-Instance Guard:** Check for an existing running WindPark process at immediate startup; if launched multiple times by mistake, quickly display a clean, simple UI error dialog, optionally bring the existing WindPark window to the foreground, and exit immediately.
  2. **Immediate Splash Screen + Startup `.wav` Audio Cue:** Display a lightweight splash screen as early as possible to confirm the app is launching (visual polish to be refined during implementation) while playing a custom startup `.wav` sound clip so new players immediately discover the simulation has audio. Honor saved mute/master-volume preferences in `user-settings.json` (audible by default on first launch), dismiss the splash once the standby `MainWindow` is ready (with a brief ~1.5s minimum display floor) while letting the `.wav` finish cleanly into the control room, and automatically bypass the splash under `--demo-mode` / `--capture-screenshots` (`BL-053`).
  3. **Standby Empty SCADA Backdrop:** Load `MainWindow` first into a dedicated UI-only **Standby / Offline** shell state (empty map canvas, `$0` cash, zero equipment, paused clock, zero dummy save files written to disk, and zero engine ticks running).
  4. **Modal Priority Saves / Load Game Dialog:** Open `GameMenuWindow` owned by and strictly modal over `MainWindow` so it always stays on top with priority while all background SCADA elements remain non-clickable until a career action is chosen.
  5. **Save Management & New Game Flow:** Allow the player to resume an existing save slot, manage/delete saves, create a new career via `MapSelectorDialog`, or exit cleanly from standby.
  6. **Realistic Staggered "Plant Coming Online" Hydration Sequence:** Upon loading a save, starting a new game, or switching save slots mid-session, hydrate `MainWindow` through a purely visual UI SCADA Link-Up Sequencer (~2–4 seconds) while holding the simulation paused until online—progressively bringing telemetry and plant layers online in realistic waves (SCADA master link & met mast → 138 kV POI substation & switchyard → MV feeders & BESS → turbine units, controller heartbeats, and sensor tables) with zero simulation-state mutation, zero fake alarms/historian entries, click/Esc skip support, and an optional Settings Console toggle for returning players.
- **Technical Notes:**
  - **Single-Instance Lock (`src/app/SingleInstanceGuard.cs`, `src/app/App.xaml.cs`):** Acquire a named OS `Mutex` (`Local\WindPark.App.SingleInstance`) at the very start of `OnStartup` before creating heavy UI services; on contention, signal/focus the existing top-level window (via Win32 `FindWindow`/`SetForegroundWindow` or lightweight named-pipe wake), show a concise WPF/MessageBox notice, and call `Shutdown(0)`.
  - **Splash Screen & Startup Audio (`src/ui/SplashScreenWindow.xaml(.cs)`, `src/ui/Audio/`):** Add a startup sound ID (e.g., `STARTUP_CHIME`) to `ScadaAudioSoundId.cs` and wire custom `.wav` asset lookup through `ScadaAudioAssetResolver.cs` + `ScadaAudioService.cs` (respecting `UserSettingsStore` mute/master volume and bundling the `.wav` in `WindPark.App.csproj` / `tools/publish-release.ps1`). Enforce a ~1.5s minimum display timer via `Stopwatch` while `MainWindow` initializes, then fade/close smoothly without cutting off playback. Skip splash automatically when `LaunchOptions.DemoMode` (`BL-053`) is active.
  - **Standby Shell & Modal `GameMenuWindow` (`src/app/App.xaml.cs`, `src/ui/MainWindow.xaml(.cs)`, `src/ui/ViewModels/ScadaMainViewModel.cs`):** Allow `MainWindow` / `ScadaMainViewModel` to bind to a read-only `Standby` empty state (`$0`, 0 turbines, empty map/charts, `PAUSED`) with no `ISimulationSessionHost` attached yet, show `MainWindow`, apply an inactive backdrop overlay, and launch `GameMenuWindow` with `Owner = mainWindow` and `ShowDialog()`. Reuse the existing `MainWindow` instance cleanly when attaching or swapping a live `SimulationSessionHost` (simplifying `HandleMenuSelectionFromActiveSession` and eliminating window-close flicker).
  - **UI-Only SCADA Boot Sequencer (`src/ui/Helpers/ScadaBootHydrationSequencer.cs`, `src/ui/Audio/UserSettingsModels.cs`, `src/ui/SettingsWindow.xaml`):** Implement a purely UI-layer staged presentation mask (`DispatcherTimer` / `async` phases over ~2–4s) that keeps `SimulationSessionHost` paused until hydration finishes, reveals map layers/panels/controllers/sensors in staggered deterministic order without touching engine state or leaking `ChaosInternalState`, supports instant skip (`Click`/`Esc`), and adds a persisted `EnableStartupOnlineSequence` toggle in `UserSettingsModels.cs` / `SettingsWindow`. Add UI ViewModel & sequencer unit tests under `tests/WindPark.UI.Tests/`.

### 🔵 [MEDIUM] [BL-056] Map-Specific Chaos Event & Wrench Hold Periods and California Day-1 Opening Challenge
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Add data-driven map-level opening pacing rules to the Hidden Chaos Engine across all **8 US-state maps** (aligned with `BL-059`) so each map matches its intended onboarding curve without breaking immersion:
  - **Map-Specific Hold Periods (`chaosHoldDays`):**
    - **Texas (`texas-high-plains` — Beginner Default):** **7-day hold** where no Chaos Engine Events or Wrenches fire, letting beginners explore SCADA operations, dispatches, and power markets before facing unexpected disruptions.
    - **Virginia (`virginia-atlantic-offshore`):** **3-day hold** so players can acclimate to offshore vessel/helicopter access gates, marine weather, and platform workflows.
    - **All Other Maps (Nebraska, California, Nevada, Michigan, Utah, Colorado):** **0-day hold** (no artificial grace window; on Nevada's 0-turbine start, turbine-targeted wrenches naturally remain ineligible until Turbine #1 is commissioned).
  - **California Day-1 Opening Challenge (`dayOneTrigger`):** On **California (`california-coastal-basin`)**, deterministically schedule and trigger an eligible non-catastrophic California Event or Wrench a few simulated hours into Day 1 (e.g., hours 2–8) so players immediately feel they signed up for a demanding, high-stakes assignment without suffering an unfair Hour-1 catastrophic wipeout.
  - **Authentic Scope & Strict Visibility Firewall:** During a hold period, ONLY Chaos Engine Events and Wrenches are suppressed—normal physics, weather fronts, diurnal power markets, routine maintenance, and operator-caused mistakes run normally, and manual `DebugControlsWindow` triggers bypass the hold for testing and demos. Hold periods and Day-1 trigger configs remain **completely hidden** from both the SCADA UI and `MapSelectorDialog` (strictly honoring the Hidden Chaos Visibility Firewall).
- **Technical Notes:**
  - **Schema & Catalog (`schemas/presets/map.schema.json`, `.agents/skills/schema-tick-save/SKILL.md`, `docs/catalog/maps/*.md`):** Depends on `BL-059` (8-map roster). Add optional/defaulted `chaosHoldDays` (`integer >= 0`, default `0`) and `dayOneTrigger` (`{ enabled, earliestHour, latestHour, excludeCatastrophic }`) to `schemas/presets/map.schema.json` (and update paired skill). Author values across all 8 `docs/catalog/maps/*.md` files (Texas `7`, Virginia `3`, California `0` + `dayOneTrigger.enabled: true`, Nebraska & all others `0`) and regenerate `data/maps/*.json` via `tools/catalog-generator/generate_presets.py`.
  - **Chaos Engine Pacing (`src/engines/chaos-engine/ChaosEngine.cs`, `src/contracts/DomainStates.cs`):** Enforce `tick < chaosHoldDays * TicksPerGameDay` gating on autonomous Event and Wrench rolls inside `ChaosEngine` while allowing explicit debug command injections (`DEBUG_TRIGGER_EVENT` / `DEBUG_TRIGGER_WRENCH`) to bypass the hold. For maps with `dayOneTrigger.enabled`, deterministically pick a target tick within `[earliestHour, latestHour]` on Day 1 and select an eligible non-catastrophic Event or Wrench using the seeded `CHAOS_ENGINE` PRNG substream, tracking one-shot firing in `ChaosInternalState` (`INTERNAL_ONLY`, never projected to `ScadaSnapshot`).
  - **Save Compatibility & Tests:** Provide safe backward-compatible defaults in `SaveGameMigrator.cs` (`dayOneTriggerFired = true` for migrated saves past Day 1 so existing careers don't fire retroactively). Add deterministic headless tests in `tests/` verifying zero Chaos Events/Wrenches during Texas Days 1–7 and Virginia Days 1–3, zero hold on Nebraska, debug-trigger bypass during holds, guaranteed non-catastrophic Day-1 firing on California across multiple seeds, and zero UI/snapshot firewall leakage.

### 🔵 [MEDIUM] [BL-060] Expanded Real-World Utility Turbine Catalog, Phased Turbine Repowering / Upgrade Dialog & Map-Specific Size / Mega-Class Gates
- **Status:** Planned
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Details:** Expand WindPark's buildable wind turbine catalog around popular real-world utility-scale OEM models (from compact early-growth starters up to Tier-4 mega-class machines), introduce phased **repowering / upgrading** of existing turbine pads, and enforce authentic map-specific terrain, access-mode, and substation-tier restrictions across all 8 US-state maps:
  - **Expanded Real-World OEM Turbine Lineup (`0.85 MW` – `18.0 MW`):**
    - **Compact Starter Onshore (Low-CAPEX growth ladder for early-stage or 0-turbine cash-constrained starts):**
      - `Vestas V52-850 kW` (`0.85 MW`, 52m rotor, Geared DFIG, ~$1.1M) — ultra-compact starter for tight corridors and early cash flow.
      - `GE 1.5sle` (`1.5 MW`, 82m rotor, Geared DFIG, ~$2.0M) — classic utility workhorse.
      - `Vestas V110-2.2 MW` (`2.2 MW`, 110m rotor, Geared DFIG, ~$2.8M) — low-wind high-capacity-factor starter.
    - **Mid-Utility Onshore (`3.0 MW` – `6.2 MW`):**
      - `GE 3.0-127` (`3.0 MW`, 127m rotor, Geared DFIG) — baseline US onshore fleet standard.
      - `Vestas V136-3.6 Cold-Climate` (`3.6 MW`, 136m rotor, Geared DFIG, heated-blade anti-icing).
      - `Siemens Gamesa SG 4.0-142 Desert` (`4.0 MW`, 142m rotor, Geared Full-Converter, high-ambient thermal hardening).
      - `Vestas V126-4.2 Class IA` (`4.2 MW`, 126m rotor, Geared Full-Converter, reinforced high-turbulence canyon/mountain class).
      - `GE Cypress 6.1-158` (`6.1 MW`, 158m rotor, Direct-Drive / high-output utility onshore).
    - **Onshore Mega-Construction Class (Requires Maximum Tier-4 Substation Buildout First — Texas & Nebraska Only):**
      - `Vestas V172-7.5 MW` (`7.5 MW`, 172m rotor, Geared Full-Converter, Tier-4 Substation gated).
      - `GE 9.0-185 Plains Mega` (`9.0 MW`, 185m rotor, Direct-Drive Synchronous, Tier-4 Substation gated, wider wake cone & heavy crane mobilization).
    - **Exclusive Offshore Marine Ladder (Virginia Atlantic Offshore Only — Zero Onshore Models Permitted):**
      - `Siemens Gamesa SG 6.0-154 Offshore` (`6.0 MW`, 154m rotor, Direct-Drive marine starter).
      - `MHI Vestas V164-10.0 MW` (`10.0 MW`, 164m rotor, Geared Full-Converter offshore standard).
      - `GE Haliade-X 15.0 MW` (`15.0 MW`, 220m+ rotor, Direct-Drive Offshore Mega-Class, Tier-4 Substation gated).
      - `Siemens Gamesa SG 18-260 Offshore Mega` (`18.0 MW`, 260m rotor, Direct-Drive flagship Offshore Mega-Class, Tier-4 Substation gated).
  - **Map-Specific Terrain, Size & Mega-Tier Restrictions:**
    - **Utah (`utah-redrock-canyon`):** Narrow canyon corridor rotor-diameter cap (`<= 135m` max rotor / up to `Vestas V126-4.2 Class IA`; excludes wide-rotor `6.1 MW` and onshore mega units).
    - **Colorado (`colorado-front-range`):** Mountainous ridge transport & high-turbulence cap (`<= 140m` max rotor / up to `Vestas V126-4.2 Class IA`; excludes oversized mega blades).
    - **California, Michigan & Nevada:** Full onshore starter + biome-matched mid-utility lineup (up to `6.1 MW`; no mega-tier units).
    - **Texas (`texas-high-plains`) & Nebraska (`nebraska-great-plains`):** Full onshore ladder plus **Onshore Mega-Class (`7.5 MW` & `9.0 MW`)** unlocked strictly upon completing **Substation Tier 4**.
    - **Virginia (`virginia-atlantic-offshore`):** Exclusive **Offshore Ladder (`6.0 MW`, `10.0 MW`)** plus **Offshore Mega-Class (`15.0 MW`, `18.0 MW`)** unlocked strictly upon completing **Substation Tier 4**.
  - **Dedicated `Repower / Upgrade Turbine...` Dialog & Phased Repowering Mechanics:**
    - Launch a dedicated **`Repower / Upgrade Turbine...`** modal dialog (`TurbineUpgradeWindow`) from Card 3 (`WP_EXP_MODELS_CARD`) of `FarmExpansionWindow`, plus an optional quick-launch **`Repower / Upgrade...`** button in `TurbineDetailWindow` that pre-selects the inspected unit.
    - Displays every commissioned unit side-by-side (current OEM model, rated MW, overall health %, calculated salvage/trade-in credit, eligible upgrade targets, net CAPEX, and any substation-tier or active-project lockouts).
    - **Phased Repowering Project:** Runs as a real multi-stage construction project reusing the existing pad/feeder (`TUR-XXX`) with faster foundation reinforcement than greenfield, sharing the 1-active-turbine-construction slot (visible in `WP_EXP_ACTIVE_CARD` and CMMS Work Orders), requiring target-unit LOTO plus crane/jack-up vessel mobilization and adjacent safety gates.
    - **Health-Scaled Salvage Credit (`20%–40%`):** Credits `20%–40%` of the retired turbine's baseline CAPEX (scaled by remaining `OverallHealthPct`) toward the new turbine's net CAPEX; upon commissioning, resets pad wear/age and cleanly migrates the unit's 4-tier OT/SCADA controllers and single-value physical sensors if drivetrain archetype changes (e.g., Geared DFIG → Direct-Drive Synchronous).
- **Technical Notes:**
  - **Contract-First Schemas & Data Presets (`schemas/presets/turbine-model.schema.json`, `schemas/presets/map.schema.json`, `data/turbines/*.json`, `docs/catalog/maps/*.md`):** Extend `turbine-model.schema.json` with declarative `siteAccessMode` (`ONSHORE` | `OFFSHORE`), `requiredSubstationTier` (`1..4`, default `1`), `sizeClass` (`COMPACT_STARTER` | `STANDARD_UTILITY` | `HEAVY_UTILITY` | `MEGA_CLASS`), and `repowerFoundationSpeedMultiplier` (keeping legacy model IDs alias-mapped in `SaveGameMigrator` / `MapCatalogAdapter` so existing saves load cleanly). Extend `map.schema.json` with `maxRotorDiameterM` and `allowMegaTurbines` metadata alongside explicit `availableTurbineModels` across all 8 `docs/catalog/maps/*.md` specs and regenerate `data/maps/*.json` via `tools/catalog-generator/generate_presets.py`.
  - **Engine & Command Pipeline (`src/contracts/`, `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.cs`, `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs`):** Add typed `START_TURBINE_REPOWER` command (or `ProjectKind = NEW_PAD | REPOWER_EXISTING` on `ConstructionProjectRecord`), compute health-scaled salvage credit (`20%–40%`) deterministically via `ExpansionPricingPolicy`, enforce `requiredSubstationTier` (`Tier 4` for mega-class), `maxRotorDiameterM`, `siteAccessMode`, and target-unit LOTO gates inside the engine, and on commissioning swap the existing `TurbineUnitState`'s `ModelId`, `Archetype`, `RatedPowerMw`, `RotorDiameterM`, `HubHeightM`, power curve, and `SensorCatalog` / `ControllerModuleCatalog` entries while preserving 100% 4-tier OT/SCADA single-value sensor invariants and zero cross-engine imports.
  - **UI & Style Guide (`src/ui/TurbineUpgradeWindow.xaml(.cs)`, `src/ui/ViewModels/TurbineUpgradeViewModel.cs`, `FarmExpansionWindow.xaml(.cs)`, `TurbineDetailWindow.xaml(.cs)`):** Follow unified SCADA UI style rules (`ConfirmActionDialog` before committing repower CAPEX, `ToolTipService.ShowOnDisabled="True"` explaining Tier-4 Substation or rotor-limit gates, exception-only card borders, pinned bottom-right `CLOSE` footer at `1280×720`, immediate ViewModel pending feedback).
  - **Verification & Tests:** Validate all new turbine/map presets via `uv run tools/schema-validator/validate.py`; add headless tests covering map size/offshore/Tier-4 mega-class gates, repowering LOTO & salvage-credit accounting, drivetrain archetype sensor/controller swap audit, save-game migration compatibility, and UI ViewModel tests for `TurbineUpgradeViewModel` and `FarmExpansionViewModel`.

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
    5. **Module 5 — Individual Turbine Settings:** Inspecting `TurbineDetailWindow`, operating controls (park/restart, derating, feathering, blade heaters, HVAC recirculation, yaw wake steering/untwist, PLC reboot), and reading subsystem telemetry.
    6. **Module 6 — BESS & Switchyard Controls:** Operating `BessGridControlWindow`, PCS modes (`AUTO_PLANT_BALANCE`, charge/discharge/standby), MV feeders, POI/BESS breakers, curtailment limits, and islanded/black-start recovery.
    7. **Module 7 — Finances & Market Forecasts:** Reading `FinancialReportWindow` and the 24-hour Grid Market & Forecast chart (PPA vs. spot LMP, demand curves, curtailment/lost-MWh attribution, and maintenance window hinting).
    8. **Module 8 — Construction Basics, LOTO & Logistics:** Ordering new turbines and substation/BESS upgrades, enforcing Lockout/Tagout (`LOTO`) safety gates, heavy-crane bookings, and major-parts freight/lead times.
    9. **Module 9 — Weather & Wind Basics ("The Raw Materials"):** Wind speed/direction/shear/turbulence/wakes, reading weather alerts, and managing the fleet through adverse conditions (high-wind cut-out, icing, heat waves, wildfire smoke/dust, lightning, wildlife/flicker windows).
    10. **Module 10 — Play Tips & Making Money:** Practical profitability strategies, including real utility-market background on **negative wholesale pricing (negative LMP)**—why grids sometimes pay operators to absorb/charge power instead of supplying it, and how to leverage BESS arbitrage and economic curtailment.
- **Technical Notes:**
  - **Explicit Gate & Dependencies:** Blocked by design until engine/UI features stabilize (including `BL-059` Texas beginner map realignment, `BL-052` wind regimes, `BL-053` automated screenshot manifest & generator, and `BL-054` startup flow) and explicit user go-ahead is given.
  - **Authoring & Voice Tone:** Follow the **Instructional** voice tone in `.agents/skills/copywriter-style-guide/SKILL.md` for all tutorial prose, terminology callouts, and glossary definitions, keeping each module crisp and scannable as a standalone one-page training brief with clear progression/completion across the series.
  - **Screenshot Pipeline Integration (`BL-053`):** Define per-module tutorial shot entries in the `BL-053` screenshot manifest so each page's visual callouts regenerate cleanly alongside UI changes without manual screen-grab drift.
  - **Interactive Practice & Delivery Surface:** Pair the multi-page operator training series (deliverable as a paginated/indexed in-app WPF Training Manual companion to `ControlRoomHelpWindow.xaml` and/or standalone one-page-per-module documentation—confirm exact format with user upon authorization) with curated hands-on trigger recipes using `DebugControlsWindow.xaml` (and/or a safe tutorial trigger panel) while strictly preserving the Chaos Visibility Firewall (`INTERNAL_ONLY` fields never exposed to players).

### ⚪ [LOW] [BL-057] At-Scale Stress-Test Mode, Performance Telemetry Profiler & System-Requirements Benchmark
- **Status:** Planned
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Build a hidden CLI / developer-only stress-test mode (`--stress-test`) designed to uncover at-scale simulation or UI bugs, detect memory leaks, track performance regressions, and establish real minimum/recommended Windows 11 system requirements—never exposed in normal player `GameMenuWindow` or `MapSelectorDialog` menus:
  - **Shared Deterministic Maximum-Scale Generator (Nebraska 48-Turbine Peak Buildout):** Programmatically builds a deterministic full-scale world state on the 48-pad Intermediate storm-track map (`nebraska-great-plains` — matching Texas's 48-pad ceiling while combining `0` Chaos hold days with active Plains storm stress: `48/48` operational turbines across all `8` MV feeders, ~1,500+ live physical sensors & ~390+ tracked OT controllers, Tier-3 Substation upgrade complete, maximum Tier-3 BESS buildout at `80 MW / 320 MWh`, all `16/16` Plant Field Crews hired at `100%` stamina, and `$1,000,000,000,000` (`$1T`) cash budget) so stress states stay 100% schema-current as features evolve.
  - **Full-Spectrum Realistic Peak-Load Stressors:** Immediately seeds concurrent high-load operations without stalling the fleet:
    - Multiple active **non-LOTO work orders** (keeping turbines spinning and generating while crews travel, inspect, and execute tasks in parallel—e.g., perimeter security sweep, grounds/wildlife survey, routine inspections, sensor calibration, drone blade optical/thermal surveys).
    - An active **non-disruptive multi-responder emergency event** (e.g., perimeter intrusion / trespass / security or off-site fire/medical response requiring multiple simultaneous first-responder dispatches without halting plant generation or locking out field crews).
    - Dynamic convective weather/rain front + dense 48-turbine wake-cone overlap, `AUTO_PLANT_BALANCE` BESS cycling into volatile market/curtailment windows, ~25+ custom `USR-*` alerts & Watchlist items continuously evaluated, active historian/alarm ring-buffer churn, and active Chaos Engine pacing (`chaosHoldDays` bypassed) sustained at `100X` speed.
  - **Dual Execution Modes (Headless CLI + Interactive WPF UI):**
    - `WindPark.Headless --stress-test [--ticks N] [--seed S] [--out <dir>]` for fast automated CPU/RAM/GC soak tests (e.g., 7-day / 30-day multi-week runs).
    - `WindPark.App.exe --stress-test [--seed S] [--speed 100]` bypassing `GameMenuWindow` and autosave to profile live WPF UI rendering (2D SCADA map wake geometry across 48 turbines, 1,500+ sensor DataGrid rows, alarm feeds, 24-hour market chart, and `100X` dispatcher responsiveness).
  - **Built-In Lightweight Telemetry & System-Requirements Report:** Collects and exports a structured JSON/CSV report plus concise console summary capturing per-engine tick latency (`p50 / p95 / p99 / max ms`), `ScadaSnapshotProjector` projection cost, WPF UI frame/dispatcher lag (in UI mode), working-set & managed heap memory + GC Gen0/1/2 progression over time (leak detection), ring-buffer memory ceiling checks, and host hardware fingerprint (CPU cores/model, logical processors, total RAM, OS build) to baseline real system requirements.
- **Technical Notes:**
  - **Deterministic Stress-State Builder (`src/core/presets/StressTestWorldBuilder.cs` or `src/headless/`):** Compose purely through `MapPresetLoader`, `DomainStates`, and typed commands (zero cross-engine imports, strictly seeded PRNG substreams, respecting `BL-056` hold bypass only inside `--stress-test`) so both `WindPark.Headless` and `WindPark.App` share one canonical stress generator.
  - **Timing & Telemetry Harness (`src/core/orchestrator/SimulationOrchestrator.cs`, `src/headless/Program.cs`, `src/app/App.xaml.cs`):** Record optional per-engine `Stopwatch` timings and snapshot projection durations with near-zero overhead when `--stress-test` is disabled; in WPF UI mode, sample `CompositionTarget.Rendering` / `Dispatcher` frame delta alongside `Process.WorkingSet64` and `GC.GetTotalMemory(false)` / `GC.CollectionCount(0..2)` into gitignored `dist/stress-reports/`.
  - **Scale Invariant & Leak Checks:** Add an automated headless scale regression test under `tests/` verifying 48-turbine stress-world construction, 4-tier OT/SCADA 100% controller-to-sensor parity at max scale, bounded historian/alarm/wrench ring buffers over sustained ticks, and strict Chaos Visibility Firewall enforcement.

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

<br>
<br>

---
---

> [!NOTE]
> ### ✅ COMPLETED & SHIPPED MILESTONES BELOW
> Everything below this divider has already been **implemented, verified, and committed**. Older completed items are archived to `docs/BACKLOG_ARCHIVE.md` once this list exceeds 25 entries.

---

## ✅ Complete

### ✅ `[BL-058]` Fleet Supervisory Commands Card & Unified Turbine Control Interlock Audit
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added a dedicated **`FLEET SUPERVISORY COMMANDS`** card (`WP_GFEATH_SUPERVISORY_CARD`) directly above `WP_GFEATH_FLEET_CARD` in `GlobalFeatheringWindow` (inside a vertically scrollable 3-row shell preserving the pinned `CLOSE` footer at `1280x720`) and unified supervisory command interlocks across fleet, detail, main SCADA, and engine layers:
  - **8 Fleet Supervisory Controls:** `Derate 70%`, `Full 100%`, `Spin-Down / Park`, explicit **`Engage Fleet LOTO`** (strictly parked units only, never auto-parking spinning rotors) and **`Remove Fleet LOTO`** (neutral crew-safety confirmation targeting all LOTO-locked units), `Restart Fleet`, `Reboot Fleet PLC`, and right-aligned high-risk **`FLEET EMERGENCY`**. Every command opens `ConfirmActionDialog` with exact **Affected vs. Skipped** unit counts and reasons, dispatches strictly to eligible turbine IDs, and provides immediate ViewModel pending/executing visual feedback.
  - **Centralized Supervisory Eligibility & Engine Safety Guards:** Unified `TurbineDetailViewModel`, `ScadaMainViewModel` (including `PLANT EMERGENCY` parity with `FLEET EMERGENCY`), and `GlobalFeatheringViewModel` on one shared `TurbineSupervisoryEligibility` evaluator covering LOTO-only removal, pre-staged derate caps on parked units, proactive `Reboot PLC` on healthy or fault-tripped non-LOTO units (disabled under LOTO/E-Stop/catastrophic/fire), pitch-safety lockout, and under-construction exclusion, paired with defense-in-depth engine-side LOTO guards in `TurbineSubsystemsEngine` for `COMMAND_TURBINE_SPIN_DOWN_PARK`, `EMERGENCY_STOP_TURBINE`, and `PLANT_EMERGENCY_STOP`.
- **Technical Notes:** Added `src/ui/Helpers/TurbineSupervisoryEligibility.cs` and updated `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs`, `src/ui/GlobalFeatheringWindow.xaml(.cs)`, `src/ui/ViewModels/GlobalFeatheringViewModel.cs`, `src/ui/TurbineDetailWindow.xaml`, `src/ui/ViewModels/TurbineDetailViewModel.cs`, `src/ui/MainWindow.xaml(.cs)`, and `src/ui/ViewModels/ScadaMainViewModel.cs`. Verified by `TurbineSupervisoryInterlocksAndFleetTests` (`43/43` `WindPark.UI.Tests`), `LotoSafetyAndBreachConsequencesTests` (`187/187` `WindPark.Tests`, `230/230` total), `validate.py`, and build `0w/0e`.

### ✅ `[BL-059]` 8-Map Realignment: West Texas (Southern High Plains) Beginner Default Map, Nebraska Intermediate Repositioning & Real 4-Seasons Climate Engine
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Realigned WindPark from 7 to **8 playable US-state maps**, promoting **West Texas (`texas-high-plains`, Southern High Plains / Amarillo–Lubbock Corridor)** to the new default beginner map (`difficulty: "TUTORIAL"`, `MapPresetLoader.DefaultMapId = "texas-high-plains"`, NWS WFO `AMA`) and repositioning **Nebraska (`nebraska-great-plains`)** as the Intermediate (`STANDARD`) Central Plains storm-track career while keeping legacy Nebraska saves 100% compatible:
  - **Purpose-Built `210°` S/SW Dual-Feeder Starter & 48-Pad Layout:** 6 starter turbines (`4 × geared-dfig-3mw`, `2 × direct-drive-6mw`) split across **2 live MV feeders (`FDR-001` & `FDR-002`)** so both `FDR-001-IED` and `FDR-002-IED` report live power/current on Shift 1; upwind `TUR-001..003` and staggered `TUR-006` sit in clean freestream while `TUR-004` & `TUR-005` exhibit teachable `~9.5%` grazing wakes steerable cleanly to `0%` via `-15°` Yaw Wake Steering, expanding to 48 pads (6 per feeder across `FDR-001..FDR-008`) and 15 modular BESS rack slots (`4.0 MW / 16.0 MWh` starter).
  - **Real 4-Seasons Annual Temperature & Market Progression (`SeasonalClimateMath`):** Wired `baselineAmbientTempC`, `seasonalTempAmplitudeC`, and `seasonStartDayOfYear` (`91` = April 1 Spring start) into `WeatherSiteEngine`, `PlantBessGridEngine`, `MapPresetLoader`, `SaveGameMigrator`, and `ScadaMainViewModel` (`SPRING` → `SUMMER PEAK` → `AUTUMN` → `WINTER`) so every map experiences authentic 365-day seasonal temperature swings synchronized with market curves and wildlife migrations.
  - **Full Event, Wrench & UI Parity:** Audited and aligned all 41 Events and 34 Wrenches (balanced 4-season High Plains mix including heat domes, haboob dust, derechos, brush fire, hail, and low-weight winter icing; excluding offshore, seismic, PSPS, blizzard, canyon, Santa Ana, mountain hiker, and hunter hazards), added friendly `BEGINNER` (emerald) / `INTERMEDIATE` (teal) badges and canonical `TUTORIAL → STANDARD → CHALLENGE → EXTREME` sorting in `MapSelectorViewModel` / `MapPresetLoader`, and fixed `LostMwhByCurtailment` sub-bucket rounding drift in `PlantBessGridEngine`.
- **Technical Notes:** Updated `schemas/domains/weather-site.schema.json` + `.agents/skills/schema-weather-site/SKILL.md` (`0.13.0`), `docs/catalog/maps/texas-high-plains.md`, `docs/catalog/maps/nebraska-great-plains.md`, 35 Event/Wrench markdown specs, `docs/catalog/TAXONOMY.md`, `tools/catalog-generator/generate_presets.py`, `data/**`, `DomainStates.cs`, `NwsWeatherBulletinFormatter.cs`, `WeatherSiteEngine.cs`, `PlantBessGridEngine.cs`, `ChaosEngine.cs`, `MapPresetLoader.cs`, `SimulationSessionHost.cs`, `SaveGameMigrator.cs`, `MapSelectorViewModel.cs`, `MapSelectorDialog.xaml(.cs)`, `GameMenuViewModel.cs`, `ScadaMainViewModel.cs`, and `README.md`. Verified by `validate.py` (`16 schemas, 7 schema skills, 91 data presets`), `TexasRealignmentAndFourSeasonsTests` (`186/186` `WindPark.Tests`), `40/40` `WindPark.UI.Tests`, headless Texas runner (`73/73` modules OK), and build `0w/0e`.

### ✅ `[BL-051]` 4-Tier Hierarchy-First CMMS Ticketing & Dispatch Console Redesign
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Rebuilt the Dispatch Console (`DispatchOrderWindow` / `DispatchOrderViewModel`) and `data/dispatch/dispatch-catalog.json` around an authentic 4-tier hierarchy-first utility CMMS ticketing flow aligned 1:1 with WindPark's **Rigid 4-Tier OT/SCADA Asset-to-Sensor Hierarchy**: (1) **Target Scope & Asset Hierarchy** (`Tier 1: Plant-Wide` → `Tier 2: Asset / Unit` → `Tier 3: Tracked OT Controller` with live `ControllerModuleCatalog` health badges → `Tier 4: Physical Sensor` with live status badges), (2) **Qualified Responder Team** (`On-Site Plant Field Crew`, `Specialist Contractor`, `Survey & Diagnostics Team`, `Compliance & Safety Audit Team`, `Emergency Services (911 / USCG)` mapped cleanly onto the existing 3 underlying crew pools), (3) **Standardized CMMS Job Action** (`INSP`, `ANLZ`, `COMP`, `TEST`, `CALB`, `SERV`, `REPR`, `OVHL`, `PTRL`, `EMRG`), and (4) **Tier-1 Plant-Wide Master + Child Expansion** (`pw-site-security-sweep`, `pw-site-grounds-wildlife-survey`, `pw-fleet-compliance-sweep`, `pw-fleet-faa-beacon-audit`, `ec-fleet-drone-blade-survey`) expanding automatically into 1 live-updating Master ticket plus linked per-unit / per-zone child tickets with cascading cancellation.
- **Technical Notes:** Extended `schemas/domains/work-emergency.schema.json`, `schemas/presets/dispatch-catalog.schema.json`, `.agents/skills/schema-work-emergency/SKILL.md` (`0.13.0`), `DispatchContracts.cs`, `DomainStates.cs`, `WorkFleetEmergencyEngine.cs`, `DispatchOrderViewModel.cs`, and `DispatchOrderWindow.xaml`. Verified by `validate.py`, `ExpansionWorkOrdersTests` (`153/153` core tests), `CmmsDispatchConsoleViewModelTests` (`31/31` UI tests), and Release build `0w/0e`.

### ✅ `[BL-050]` Capital Expansion Master & Per-Phase Work Orders in SCADA Work Orders List
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Wired **Turbine Construction** (`ORDER_NEW_TURBINE`) and **Substation Tier Upgrades** (`ORDER_SUBSTATION_UPGRADE`) in `WorkFleetEmergencyEngine` to automatically spawn a live-updating **Master Capital Work Order** plus linked **per-phase child Work Orders** (4 construction phases `P1..P4` for turbine builds; 2 phases `P1..P2` for `SUB-001` Substation Upgrades) directly in the main SCADA Work Orders list (`★ [MASTER]` / `↳` hierarchy with live `GATE:` blocker callouts). Enforced locked capital priority, surfaced exact LOTO/crane/weather gate blockers in `WorkOrderDetailWindow`, and added pre-Electrical-Tie-In project cancellation with 10% demobilization fee, child cascade, and heavy-crane release.
- **Technical Notes:** Implemented on the shared `0.13.0` CMMS Work Order schema across `WorkFleetEmergencyEngine.cs`, `ScadaMainViewModel.cs`, and `WorkOrderDetailViewModel.cs`. Verified by `ExpansionWorkOrdersTests` (`153/153` core tests), `31/31` UI tests, `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-003]` Packaged Standalone Windows 11 Playtest & Steam-Ready Release Tooling
- **Status:** Complete
- **Priority:** 🟣 **MVP**
- **Approximate Effort:** Medium
- **Details:** Delivered the SteamPipe-aligned Windows 11 release packaging toolchain stamped at default version `0.5.0-playtest` (`src/app/WindPark.App.csproj`, `tools/publish-release.ps1`, `.gitignore` `dist/` exclusion, `docs/release/steampipe-app-build.vdf`, `docs/release/steampipe-depot-win64.vdf`, and `docs/release/RELEASE_PLAYBOOK.md`). `tools/publish-release.ps1` runs schema/preset validation, both xUnit test suites, self-contained multi-file `win-x64` publish (`PublishSingleFile=false`, zero `.pdb`), recursive `data/` bundling, `Launch-Debug-UI.cmd` & `Playtest-QuickStart.txt` generation, optional Authenticode code signing (`-CertThumbprint` / `-PfxPath`), portable `.zip` + SHA-256 packaging, and optional `-SmokeTest` / `-DryRun` verification.
- **Technical Notes:** Per operator preference, `tools/publish-release.ps1` and `docs/release/` SteamPipe templates were authored and dry-run verified (`-Version "0.5.0-playtest" -DryRun`) without publishing into `dist/` yet; run `.\tools\publish-release.ps1` whenever ready to cut `dist/WindPark-win-x64/` and `dist/WindPark-v0.5.0-playtest-win-x64.zip`. Verified by dry-run execution, `validate.py`, 149/149 `WindPark.Tests`, 28/28 `WindPark.UI.Tests`, and Release build 0w/0e.

### ✅ `[BL-013]` Automated UI ViewModel & Dialog State Unit Tests
- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Expanded headless xUnit UI ViewModel coverage (`tests/WindPark.UI.Tests/` — 28 tests across 9 test files) to cover every major shipped and Wave 1–4 SCADA dialog without requiring an interactive desktop session: `GlobalFeatheringViewModel` (consolidated fleet policies, profiles, offshore shadow-flicker disable), `TurbineDetailViewModel` (direct heater/HVAC/yaw/untwist/derate controls, LOTO gating & immediate pending feedback), `GameMenuViewModel` (5-slot save management, custom plant names & deletion), `CrewResourceStatusViewModel` (hire/dismiss gating & immediate pending 24h Crew Rest feedback), `SensorDetailViewModel` & `AlertsManagementViewModel` (watch, reboot guard, OEM silence allow-list & `USR-*` CRUD), `WorkOrderDetailViewModel` (priority pricing, lead-days clamping, freight expedite & cancel commands), alongside `DispatchOrderViewModel`, `BessGridControlViewModel`, `FarmExpansionViewModel`, `FinancialReportViewModel`, `LogisticsStatusViewModel`, `MapSelectorViewModel`, `SettingsViewModel`, and `ScadaAudioService`.
- **Technical Notes:** Added `tests/WindPark.UI.Tests/ComprehensiveDialogViewModelTests.cs` (strictly honoring `src/ui/` architectural separation with zero cross-engine imports). Verified by 28/28 `WindPark.UI.Tests`, 149/149 `WindPark.Tests`, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-043]` Expanded Settings Console (Rename Plant, Configurable Autosave & Operator Preferences)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Expanded the modular `SettingsWindow` console with two new sections alongside Audio & Alerts: **Plant & Career** (`PlantSettingsSection` / `PlantSettingsViewModel` — live plant renaming propagating into the SCADA console header, Operational Log, and `GameMenuWindow` save-slot cards, persisted as `CustomPlantName` in `SaveGameDocument`) and **Autosave & Persistence** (`AutosaveSettingsSection` / `AutosaveSettingsViewModel` — periodic autosave toggle, `3h / 6h / 12h / 24h` interval selector, save-on-exit toggle, and Save Now trigger persisted in `user-settings.json` and wired live into `SimulationSessionHost.ConfigureAutosave`).
- **Technical Notes:** Updated `schemas/runtime/save-game.schema.json` + `.agents/skills/schema-tick-save/SKILL.md` (`0.10.0`), `SaveGameModels.cs`, `SaveSlotRepository.cs`, `ISimulationSessionHost.cs`, `SimulationSessionHost.cs`, `UserSettingsModels.cs`, `SettingsViewModel.cs`, `SettingsWindow.xaml(.cs)`, `GameMenuWindow.xaml.cs`, `ScadaMainViewModel.cs`, `MainWindow.xaml.cs`, and `App.xaml.cs`. Verified by `SettingsConsoleViewModelTests` (22/22 UI tests), 149/149 core tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-044]` Low-Stamina Crew Task Failure & Equipment Damage Risk Curve
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Implemented the exact canonical low-stamina task failure & accidental equipment damage risk curve identically for both **Plant Field Crews** and **External Contractors** (`0%` above `20%` stamina; `2%` at `20%` → `4%` at `10%` → `10%` at `5%` → `12%` at `4%` → `15%` at `3%` → `18%` at `2%` → `20%` at `1%` → `25%` at `0%`) evaluated deterministically via `WORK_FLEET_EMERGENCY` seeded PRNG substreams: failed rolls abort work orders (`ABORTED_FAILED`) as either an incomplete dispatch (`WO-301`, `WORK_ORDER_FAILED_FATIGUE`) or accidental equipment damage (`WO-302`, `CREW_FATIGUE_EQUIPMENT_DAMAGE` → `-10%` turbine health & `+12%` wear in `TurbineSubsystemsEngine`), paired seamlessly with `BL-006`'s fatigued latent maintenance defects.
- **Technical Notes:** Added `WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability`, wired `INTERNAL_FATIGUE_EQUIPMENT_DAMAGE` into `TurbineSubsystemsEngine.cs`, and verified via `Wave4LowStaminaFailureCurveTests` (149/149 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-033]` Shadow Flicker Envelopes & Synchronized FAA Aviation Obstruction Lighting Compliance
- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Implemented onshore clear-sky sunrise/sunset shadow flicker envelopes (strictly disabled on `OFFSHORE` maps), optional **Auto Shadow-Flicker Curtailment** inside the consolidated `GlobalFeatheringWindow`, annual 30-hour residential permit allowance with `FLICK-301` (`\$12,000` fine + `PublicSentimentScore` erosion), 4-tier tracked FAA/ICAO Aviation Obstruction Beacon sensors (`{uid}-AVIA-LGT` under `{uid}-RTU-CMS`, 31 sensors/turbine) with `AVIA-201` burnout warning and **48-hour FAA repair grace window** (`AVIA-401` `\$20,000` fine if overdue), and promoted `aviation-beacon-strobe-burnout.md` & `faa-compliance-audit-sweep.md` to `SHIPPED_READY` achieving **100% live catalog readiness (41/41 Events & 34/34 Wrenches)**!
- **Technical Notes:** Updated `schemas/domains/weather-site.schema.json`, `schemas/domains/turbine.schema.json` + paired skills, `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs`, `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `ChaosEngine.cs`, `PlantBessGridEngine.cs`, and `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`. Verified by `Wave4ShadowFlickerAndFaaBeaconsTests` (146/146 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-006]` Expanded Chaos Engine Multi-Layered Diagnostic Scenarios (Wave 1 Chains & Catalog Promotion)
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Completed all 6 Wave-1 multi-layered hidden diagnostic chains and site crises integrated with the deterministic Chaos Engine & strict Chaos Visibility Firewall: (1) Yaw Brake Drag & Heat Cascade (`yaw-brake-drag-heat-cascade`), (2) Substation Transformer Cooling & DGA Creep (`substation-xfmr-cooling-dga-creep` via `BL-032`), (3) Multi-Trigger Wildfire Front (`brush-wildfire-front`, `FIRE-405`, 730-day regrowth cooldown, and Fire/SAR `HasQualifyingEmergency` qualification cleanly separated from off-site smoke plumes), (4) Perimeter Intrusion & Sabotage (`BL-024` + `community-protest-escalation`), (5) Cold-Mist Asymmetric Rime-Icing Rotor Imbalance (`rime-icing-rotor-imbalance`, deceptive `VIB-401` with nominal oil debris), and (6) Fatigued-Crew Latent Maintenance Defects (`0%` risk for rested crews `> 20%` stamina; exact `2%..25%` curve for `<= 20%` stamina seeding `IMPROPER_TORQUE_ALIGNMENT` / `INCOMPLETE_SEAL` manifesting at `>= 75%` load via `VIB-302`) plus non-spoiling qualitative field crew diagnostic observations (`INSP-105`), utility blackout / PSPS event wiring (`GRID-401`/`PSPS-401`), and catalog promotion bringing **41/41 Events** and **33/34 Wrenches** live (`SHIPPED_READY` / active; leaving only `aviation-beacon-strobe-burnout` for Wave 4 `BL-033`).
- **Technical Notes:** Updated `DomainStates.cs`, `WeatherSiteEngine.cs`, `WorkFleetEmergencyEngine.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `ChaosEngine.cs`, and promoted 6 remaining Phase-C2 catalog Markdowns/JSON presets. Verified by `Wave3ChaosMultiLayeredChainsTests` (144/144 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-028]` Wildlife & Avian/Bat Smart Curtailment (Raptor Radar, Raised Cut-In Speed & Hidden Public Sentiment)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented Avian/Raptor Surveillance Radar (`MET-001-AVIAN-RDR`, `WILD-201`) and Ultrasonic Acoustic Bat Detector (`MET-001-BAT-DET`, `WILD-202`) linked to `MET-001-RTU` with 100% 4-tier OT/SCADA parity, seasonal/diurnal migration & warm-evening bat activity windows, Manual vs. Automated Wildlife Smart Curtailment (`SET_CURTAILMENT_MODE`: `MANUAL | AUTO_SMART`) inside the consolidated `GlobalFeatheringWindow`, realistic fail-open curtailment whenever the avian radar or bat detector is faulted, strictly `INTERNAL_ONLY` latent wildlife strike accumulation & delayed grounds carcass discovery (`WILD-301` USFWS fine settled in `PlantBessGridEngine` + sharp `PublicSentimentScore` erosion chaining into community protests), and promoted `migratory-raptor-peak-window.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/weather-site.schema.json` + `.agents/skills/schema-weather-site/SKILL.md` (`0.10.0`), `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs`, `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `ChaosEngine.cs`, `PlantBessGridEngine.cs`, and `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`. Verified by `Wave3WildlifeCurtailmentAndSentimentTests` (139/139 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-030]` Yaw System Mechanics: Down-Tower Cable-Twist Untwist Cycles & Yaw-Offset Wake Steering
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented automatic & proactive down-tower cable untwist cycles (`YAW_CABLE_UNTWIST`, `COMMAND_YAW_UNTWIST`, `YAW-103`/`YAW-104`, plus `yaw-cable-twist-limit-hang` wrench `YAW-301` recovery), per-turbine intentional yaw-offset wake steering (`-15°..+15°`, `SET_WAKE_STEERING_OFFSET`) with realistic nacelle slewing, $\cos^2\theta$ upstream output trade-off & cyclic wear scaling, shared Jimenez lateral wake-cone deflection (`WakeConeGeometry.ComputeSteeredWakeBasis`) used 1:1 by both `WeatherSiteEngine` wake physics and 2D SCADA map wake rendering (`MainWindow.xaml.cs`), per-turbine yaw steering + `Untwist Now` controls in `TurbineDetailWindow`, per-turbine yaw offset selectors & custom profile persistence (`TurbineYawOffsetsDeg`) in `GlobalFeatheringWindow` / `FeatheringProfileStore`, and promoted `yaw-cable-twist-limit-hang.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.20.0`), `WakeConeGeometry.cs`, `FeatheringProfileStore.cs`, `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, `MainWindow.xaml.cs`, `GlobalFeatheringWindow.xaml`, and `TurbineDetailWindow.xaml`. Verified by `Wave3YawUntwistAndWakeSteeringTests` (138/138 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-029]` Lightning Strike Events, Blade LPS Receptor Health & Grounding Resistance Inspections
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented deterministic convective thunderstorm & lightning-wrench direct strike mechanics: visible strike counting on `{uid}-LPS-CNT` (`{uid}-RTU-CMS`), hidden Blade LPS receptor/down-conductor integrity (`LpsReceptorIntegrityPct`), tiered strike outcomes (`LPS-101` intact shunt → `LPS-201` degraded converter surge trip → `LPS-401` / `FIRE-901` compromised shattered composite blade tip with subsurface delamination & 20% fire risk), automatic LPS continuity verification & refurbishment (`LPS-102`) during 30-day Routine Compliance & `pw-cms-sensor-calibration`, and promoted `atlantic-noreaster-cyclone.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.19.0`), `DomainStates.cs`, and `TurbineSubsystemsEngine.cs`. Verified by `Wave3LightningAndLpsTests` (136/136 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-032]` Thermal & Cooling Loop Management (Heat-Wave Derating, Smoke-Clogged Intakes & Transformer Oil Alerts)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented air-density aerodynamic scaling under heat waves (`AirDensityKgM3 / 1.225`), wildfire smoke plume (`WX-209`) & haboob dust storm (`WX-208`) intake filter fouling (`IntakeFilterFoulingPct`, `IntakeFilterDeltaPPa`, `COOL-201`), per-turbine & fleet-wide **HVAC Smoke/Dust Recirculation** (`SET_TURBINE_HVAC_MODE`: `FRESH_AIR` vs. `SMOKE_RECIRC` cutting particulate clogging by `-80%` at `+6.5°C` internal offset), progressive turbine cooling protection (`THERM-201` warning → automatic PLC soft thermal derating → `THERM-401` over-temp trip & winding wear), main 138 kV substation transformer radiator fouling / DGA H₂ escalation (`XFMR-201`/`XFMR-202` → thermal derate → `XFMR-401` trip), dispatchable `pw-cooling-filter-service` & `pw-substation-cooling`, UI controls inside the consolidated `GlobalFeatheringWindow` and `TurbineDetailWindow`, and promoted `wildfire-regional-smoke-plume.md` & `haboob-dust-storm.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/common/command-envelope.schema.json`, `schemas/domains/turbine.schema.json`, `schemas/domains/weather-site.schema.json`, `schemas/domains/plant-bess-grid.schema.json` + all 4 paired skills, `data/dispatch/dispatch-catalog.json`, `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `GlobalFeatheringWindow.xaml`, and `TurbineDetailWindow.xaml`. Verified by `Wave3ThermalCoolingAndSmokeTests` (135/135 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-031]` Pitch Hydraulic & Electric Actuator Reliability (High-Frequency Faults, Accumulator Pre-Charge & Asymmetry)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented realistic blade pitch hydraulic/electric actuator reliability and overspeed safety mechanics: early `hydraulic-pitch-pressure-dip` faults trip units (`FAULT_TRIP`, `PITCH-201` on `{uid}-PLC-PTCH` / `{uid}-PITCH-RESV`) and allow remote restart while degrading accumulator reserve, blade pitch asymmetry, and seal seepage; repeated trips (`>= 3`), critically low reserve (`<= 50–55%`), or blade asymmetry (`>= 3.0°`) escalate into a hard `PITCH-401` safety lockout blocking remote restart/breaker close until physical `pw-rotor-blade-service` (Park + LOTO) restores `100%` reserve and resets lockout; ignored low pitch backup reserve (`<= 60%`) during a utility blackout or high-wind cut-out (`>= 25 m/s`) triggers **`ROTOR-501`** uncontrolled rotor overspeed emergency (`CatastrophicFailure`, heavy gearbox wear jump), while healthy units ride through cleanly. Promoted `pitch-backup-overspeed-crisis.md`, `hydraulic-pitch-pressure-dip.md`, and `blade-pitch-encoder-noise.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.17.0`), `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, and 3 catalog presets. Verified by `Wave3PitchReliabilityAndOverspeedTests` (133/133 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-027]` Blade Longevity: Leading-Edge Erosion (LEE), Composite Delamination & Drone/Rope-Access Repairs
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Moved exact live `LeadingEdgeErosionPct` and subsurface composite delamination behind `InspectedLeadingEdgeErosionPct` + `LastBladeDroneInspectionDay` in SCADA/UI readouts (`TurbineDetailViewModel`, `ScadaSensorStatusBuilder`) until an External Contractor **Drone Optical/Thermal Blade Inspection** (`ec-blade-drone-inspect`, dry & `< 10 m/s`, Parked, No LOTO) reveals measured LEE % and thermal delamination (`BLD-105`/`BLD-205`). Coupled severe erosion (`> 35%`) to aerodynamic AEP drag (`-2%` to `-12%`) and blade-root strain (`+420 µε` under delamination), added **Rope-Access Blade Composite & LEP Tape Repair** (`ec-blade-rope-access-repair`, dry & `< 8 m/s`, Park + LOTO, `-45%` future erosion via LEP coating) and **Heavy-Crane / WTIV Blade Swap** (`ec-heavy-crane-blade-swap`), cleanly partitioned Plant Workforce `pw-rotor-blade-service` to Pitch Hydraulics/Accumulators/Hub Actuators ONLY, and promoted `blade-delamination-propagation.md` & `brief-hail-squall.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.16.0`), `data/dispatch/dispatch-catalog.json`, `TurbineSubsystemsEngine.cs`, `WorkFleetEmergencyEngine.cs`, `TurbineDetailViewModel.cs`, and `ScadaSensorStatusBuilder.cs`. Verified by `Wave3BladeErosionAndDroneRepairTests` (131/131 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-026]` Blade Icing, Electro-Thermal Anti-Icing/De-Icing & Ice-Throw Safety Exclusion Zones
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Implemented freezing-precipitation blade ice accretion (`BladeIceAccumulationPct`), aerodynamic drag loss, rotor mass-imbalance vibration & blade-root strain spikes, `ICE-201`/`ICE-401` alarms (`{uid}-PLC-PTCH`), per-turbine & fleet-wide electro-thermal blade heater controls (`AUTO` / `MANUAL_ON` / `OFF`, `120 kW` aux draw, in-flight melt for light ice `<= 35%`, rapid parked de-icing for heavy ice `> 35%`), and operator-enforced site-wide Ice-Throw Safety Exclusion Zones (`ENFORCE_EXCLUSION_LOCKOUT`, `ICE-102` from `MET-001-RTU`, holding non-emergency crews clear of spinning/iced rotors). Exposed per-turbine Blade Heater controls inside `TurbineDetailWindow` and unified fleet-wide Blade Heaters + Ice-Throw Exclusion + Prop Feathering inside `GlobalFeatheringWindow` (`"Fleet Policies & Feathering..."`), and promoted `freezing-rain-ice-storm.md` & `lake-effect-blizzard-lockdown.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/common/command-envelope.schema.json`, `schemas/domains/turbine.schema.json` + paired skills (`schema-common` `0.21.0`, `schema-turbine` `0.15.0`), `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `WorkFleetEmergencyEngine.cs`, `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`, and `TurbineDetailWindow.xaml` / `TurbineDetailViewModel.cs`. Verified by `Wave3BladeIcingTests` (130/130 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-040]` Expanded Real-World Utility SCADA Sensor Suite (Phases 1–3 Complete)
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Completed all 3 phases of WindPark's IEC 61400-25 utility SCADA sensor suite: Phase 1 (`ad3b7a4`, 20 BESS Bank/4-Rack & Substation sensors + scalable `WP-TAB-SENSORS` filter bar) plus Phases 2 & 3 (12 new per-turbine sensors raising each unit to 30 tracked sensors: `-CONV-DC`, `-CONV-AC`, `-CONV-COOL`, `-PAD-XFMR`, `-GEN-PHASES`, `-GEN-BRG-DE`, `-OIL-DEBRIS`, `-PITCH-ASYM`, `-PITCH-RESV`, `-BLD-STRAIN`, `-LPS-CNT`, `-AIR-FILT`), all 100% linked to the 8 tracked Tier-3 turbine controllers with automatic legacy save backfilling via `EnsureAllTurbineSensors`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.14.0`), `TurbineComponentTelemetry`, `SensorCatalog`, `TurbineSubsystemsEngine.cs`, and `ScadaSensorStatusBuilder.cs`. Verified by `Wave3ExpandedTurbineSensorsTests` (128/128 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-042]` BESS PCS Automatic Plant-Demand Mode (`AUTO_PLANT_BALANCE`)
- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Added `AUTO_PLANT_BALANCE` PCS mode with live `AutoBalanceSubState` (`CHARGING`, `IDLE`, `DISCHARGING`, `INHIBITED`): automatically charges on excess generation (`< 95%` SoC), holds `IDLE` standby at `>= 95%` SoC, discharges into demand deficits when the full `BES-001` → `SUB-001` electrical path and tracked BMS/PCS/POI controllers are healthy, and immediately inhibits cycling if any breaker, LOTO, fault, thermal lockout, blackout, or controller fault interrupts continuity. Exposed via `[WP-SYS-BESS-AUTO]` in `MainWindow.xaml` (with immediate UI feedback and dynamic rated-MW labels) and `[WP-BESS-AUTO-BALANCE-BTN]` in `BessGridControlWindow`.
- **Technical Notes:** Updated `PlantBessGridEngine.cs`, `MainWindow.xaml`, `ScadaMainViewModel.cs`, `BessGridControlWindow.xaml`, and `BessGridControlViewModel.cs`. Verified by `Wave3AutoPlantBalanceBessTests` (127/127 core tests), `BessGridControlViewModelTests` (21/21 UI tests), `validate.py`, and Release build 0w/0e.

### ✅ `[BL-045]` Realistic Wind-Paired BESS Rebalance & Modular Containerized Capacity Scaling
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added modular containerized LFP BESS expansion (`EXPAND_BESS_BLOCK`: `+2 MW PCS Skid`, `+4 MWh LFP Container`, `+4 MW / 16 MWh Turnkey 4-Hr Block`), Substation Tier yard ceilings (`Tier 1: 10 MW/40 MWh`, `Tier 2: 25 MW/100 MWh`, `Tier 3: 80 MW/320 MWh`), live acreage footprint & use-case classification (`RAMP_STABILIZATION`, `CURTAILMENT_CAPTURE`, `DIURNAL_ARBITRAGE`, `HYBRID_FULL_FIRM`), stored-MWh preservation & capacity-weighted SoH refresh on commissioning (`BESS-108` / `BESS-203` from `BES-001-PLC-BMS`), and the **`WP_BESS_EXPANSION_CARD`** modular expansion controls inside `BessGridControlWindow`.
- **Technical Notes:** Updated `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json` + paired skills (`schema-plant-bess-grid` `0.12.0`, `schema-common` `0.20.0`), `BessSizingCatalog` in `DomainStates.cs`, `MapPresetLoader.cs`, `PlantBessGridEngine.cs`, and `BessGridControlWindow.xaml` / `BessGridControlViewModel.cs`. Verified by `Wave3ModularBessTests` (126/126 core tests), `BessGridControlViewModelTests` (21/21 UI tests), `validate.py`, and Release build 0w/0e.

### ✅ `[BL-049]` 24-Hour Grid Demand, Price & Export Forecast Dashboard, Curtailment Controls & Maintenance Window Hinting
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added the 3rd central tab **`Grid Market & Forecast`** (`WP_MAP_TAB_MARKET_FORECAST`) inside `MainWindow` with vector `GridForecastChartRenderer` plotting 24-hour Demand MW, Wind Available MW, dashed POI `maxExportMW` ceiling, Wholesale Spot `$/MWh` (shading negative-price bands red and optimal off-peak maintenance windows green), live POI export marker, and projected BESS `SoC %` strip—without adding right-drawer clutter. Added `WP_BESS_CURTAILMENT_CARD` (Economic Curtailment toggle + Floor `$/MWh` + Manual POI Cap MW + Clear Cap with immediate ViewModel pending feedback) inside `BessGridControlWindow`, inline Maintenance Window Hinting (`WP_DISP_MAINT_HINT_BOX`) inside `DispatchOrderWindow`, and the expanded 6-bucket Lost-MWh + BESS Captured vs. Spilled excess breakdown inside `FinancialReportWindow`.
- **Technical Notes:** Implemented `GridForecastChartRenderer.cs`, `MainWindow.xaml(.cs)`, `ScadaMainViewModel.cs`, `BessGridControlWindow.xaml` / `BessGridControlViewModel.cs`, `DispatchOrderWindow.xaml` / `DispatchOrderViewModel.cs`, and `FinancialReportWindow.xaml` / `FinancialReportViewModel.cs`. Verified by `MarketForecastAndCurtailmentViewModelTests` (21/21 UI tests), 124/124 core tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-048]` Grid Controller Demand-Cycle SCADA Alarms & Baseload Plant Outage Capacity-Request Events
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Authored 3 durable regional baseload outage capacity-request Event Markdowns (`nuclear-baseload-scram-capacity-call.md`, `hydro-spillway-maintenance-capacity-call.md`, `thermal-peaker-forced-outage-surge.md`) + promoted `negative-pricing-curtailment-wave.md` to `SHIPPED_READY` (41 Events total, 90 validated data presets with 1:1 `docs/catalog/` parity) weighted by US-state nuclear/hydro/coal-gas generation mixes. Wired `ChaosEngine` → `INTERNAL_EVENT_EFFECT` → `PlantBessGridEngine` to lift grid demand & spot LMP and emit `GRID-209` (`ADVISORY`) / `GRID-113` (`INFO`) from `SUB-001-IED-POI`, plus edge-triggered Grid Controller transition alarms (`GRID-110` trough/negative-price entry, `GRID-111` peak ramp, `GRID-206`/`GRID-112` AGC engaged/cleared, `GRID-207` transmission congestion) strictly adhering to the 4-tier OT/SCADA hierarchy with zero per-tick alarm spam.
- **Technical Notes:** Updated `docs/catalog/events/electrical-grid/`, regenerated `data/events/electrical-grid/`, updated `PlantBessGridEngine.cs`, and verified via `validate.py`, `Wave3GridAlarmsAndBaseloadEventsTests` (124/124 core tests), 19/19 UI tests, and Release build 0w/0e.

### ✅ `[BL-047]` Realistic Diurnal/Seasonal Power Demand, External Grid Feed, POI Curtailment, PPC Ramp Control & Expanded Settlement
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Replaced unlimited green-energy demand with regional RTO/ISO 24-hour seasonal demand & wholesale spot price curves (Spring/Fall, Summer, Winter; including overnight negative pricing) persisted durably in all 7 `docs/catalog/maps/*.md` files, multi-month secular demand growth, an External Utility Grid Feed keeping consumers `NOMINAL_STEADY` on the Plant & Grid mimic diagram during calm wind while strictly settling farm-only PPA + Spot revenue (including negative-price exposure), 3-cause POI `maxExportMW` curtailment (`AGC_GRID_ORDER`, `TRANSMISSION_CONGESTION`, `ECONOMIC_FLOOR`, plus `MANUAL_POI_CAP`), PPC smooth pitch-to-feather spinning derating, POI ramp-rate clamping & `GRID-208` penalties, BESS curtailment capture & DoD/C-rate/thermal SoH degradation, 24-hour `Forecast24h` projection, and zero-double-count 6-bucket Lost-MWh attribution (`Wind Deficit`, `Grid Curtailment (AGC)`, `Transmission Congestion`, `Economic Curtailment`, `Faults/Derates`, `Maintenance/LOTO`).
- **Technical Notes:** Updated `schemas/presets/map.schema.json`, `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json` + paired skills (`schema-tick-save`, `schema-plant-bess-grid`, `schema-common`), all 7 `docs/catalog/maps/*.md`, `tools/catalog-generator/generate_presets.py`, `PlantBessGridEngine.cs`, `TurbineSubsystemsEngine.cs`, `ConsumerGridPowerEvaluator.cs`, `PlantGridDiagramRenderer.cs`, and `FinancialLedgerStore.cs`. Verified by `validate.py`, `Wave3MarketDemandCurtailmentTests` (122/122 core tests), 19/19 UI tests, and Release build 0w/0e.

### ✅ `[BL-014]` Core 5-Engine Deterministic Kernel, 4-Stage Loop & Chaos Visibility Firewall
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Built the contract-first JSON Schema suite (`15` schemas, `7` domain skills, zero-dependency `validate.py`), 4-stage deterministic `SimulationOrchestrator`, isolated per-engine seeded PRNG substreams, supervised multi-threaded `ISubsystemModule` watchdogs, and strict Chaos Visibility Firewall.
- **Technical Notes:** Implemented across `schemas/`, `src/contracts/`, `src/core/`, `src/engines/`, `src/adapters/`, and verified by `ChaosFirewallContractTests`, `SimulatedLatencyAndDeterminismTests`, and `SubsystemFaultIsolationTests`.

### ✅ `[BL-015]` Industrial Windows 11 WPF SCADA Console, 2D Site Map, Wake Cones & Consumer Grid Mimic
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Delivered the dark-theme Windows 11 SCADA console with 2D interactive turbine site map, wind compass, wake cones, color-banded wind/export historian chart, Weather Sensors tab, Plant & Consumer Grid Mimic Diagram (steady lights / flickering brownouts / dark outages), and optional `--debug-tags` mode.
- **Technical Notes:** Implemented in `src/ui/` (`MainWindow.xaml`, `SiteMapRenderer.cs`, `PlantGridDiagramRenderer.cs`, `Theme/ScadaTheme.xaml`) and `src/app/`.

### ✅ `[BL-016]` Realistic Physical Delays, Operational Log, Tiered Alarms & Alarms History
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** Medium
- **Details:** Added realistic multi-stage physical spin-down, breaker trip, brake engagement, grid resync, PLC reboot, and posture transitions; vertical left-hand severity-coded SCADA Alarms rail with sensor attribution; two-line Alarms History cards with reactivation; 1X auto-slowdown on WARNING+; and chronological Operational Log with manual `+` operator notes.
- **Technical Notes:** Implemented in `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `SimulationSessionHost.cs`, and `MainWindow.xaml` (`PhysicalDelaysAndOperationalLogTests`, `WeatherAlarmsAndHistoryTests`).

### ✅ `[BL-017]` Operator-Controlled Turbine & Electrical Asset LOTO With Realistic Breach Emergencies
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Implemented two-step isolation & Lock-Out / Tag-Out (LOTO) for both turbines and electrical assets (`bess-01`, `feeder-a`, `feeder-b`, `substation-main`) with grey `[LOTO]` styling, neutral removal confirmations, and realistic subsystem-specific emergencies (`FIRE-903`, `FIRE-904`, `EMS-902`–`911`, injuries, fines, auto-rescue) when LOTO is carelessly removed during active work.
- **Technical Notes:** Implemented in `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `WorkFleetEmergencyEngine.cs`, `PlantGridDiagramRenderer.cs`, and `MainWindow.xaml` (`WP_TAB_PLANT_ISOLATION`, verified in `LotoSafetyAndBreachConsequencesTests`).

### ✅ `[BL-018]` Modular Workforce, Contractor & Emergency Services (911) Dispatch With Fatigue & Authority Fines
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Delivered data-driven modular dispatch (`data/dispatch/dispatch-catalog.json`) across Plant Workforce, External Contractors, 12 local Police/Fire/EMS/SAR station units, and infinite scaling Remote Emergency Services; Schedule/Normal/Emergency tiers; crew fatigue lockouts & emergency preemption; Crew Resource Status Report; and rolling 30-day municipal false-dispatch fines with blocking `AuthorityFineDialog`.
- **Technical Notes:** Implemented in `DispatchContracts.cs`, `DispatchCatalog.cs`, `WorkFleetEmergencyEngine.cs`, `DispatchOrderWindow.xaml`, `CrewResourceStatusWindow.xaml`, and `AuthorityFineDialog.xaml` (`ModularDispatchSystemTests`).

### ✅ `[BL-001]` Versioned Save/Load & Automatic Autosave System
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Implemented versioned local save slots (`slot-1`..`slot-5`) under `%LOCALAPPDATA%\WindPark\saves\` using atomic temp-file writes, forward schema migration (`0.1.0` → `0.2.0`), full 5-engine world persistence (including firewalled `ChaosInternalState` & `HiddenProperties`), bounded session buffers (historian, active/acknowledged alarms, operational log, custom `USR-*` rules, Watchlist, 64-point sensor histories, per-sensor alert counts), automatic periodic autosave (every 6 simulated hours), and automatic exit flush on clean shutdown.
- **Technical Notes:** Updated `schemas/runtime/save-game.schema.json` & `.agents/skills/schema-tick-save/SKILL.md`; implemented `src/persistence/` (`SaveGameModels.cs`, `SaveGameMigrator.cs`, `SaveGameSerializer.cs`, `SaveSlotRepository.cs`) and wired into `SimulationSessionHost.cs` (`AutonomousRoadmapTests`).

### ✅ `[BL-002]` Main Game Menu & 5-Slot Save Manager
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** Medium
- **Details:** Built the dedicated 5-slot **Main Game Menu** (`GameMenuWindow`) shown at application launch and accessible anytime via the top-bar `MENU` button (plus instant `SAVE` button). Displays scenario title, Day/Time, cash balance, fleet availability, and last-saved timestamp for all 5 slots, supports resuming existing slots, starting new careers in blank slots, hot-switching slots mid-session, and confirmed deletion via `ConfirmActionDialog`.
- **Technical Notes:** Implemented `GameMenuWindow.xaml`, `GameMenuWindow.xaml.cs`, `GameMenuViewModel.cs` (with `DialogSizeMemory` and `[WP-MENU-...]` debug tags), and wired startup/slot-switching lifecycle into `src/app/App.xaml.cs` and `MainWindow.xaml`.

### ✅ `[BL-023]` Expanded Scenario Library, Reorganized `data/scenarios/` Folder & Living Chaos Integration
- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Reorganized `data/scenarios/` (`starter/`, `regional/`, `challenges/`, `events/`) and `data/chaos-catalog/` (`electrical/`, `mechanical/`, `environmental/`, `security/`) with recursive discovery preserving backward compatibility for `plains-baseline-starter`; added `scenarioMode` (`CURATED | ENDLESS_RANDOM | CHAOS_GUIDED`), `siteAccessMode` (`ONSHORE | OFFSHORE`), and full site biome `environmentProfile` (`climateZone`, `latitudeDeg`, `vegetationFuelDensity`, `marineSaltExposure`, `coastalTsunamiRisk`, `seasonalTempAmplitudeC`, `baselineAmbientTempC`); added `INTERNAL_ONLY` `publicSentimentScore` and `ScenarioRuntimeTracker` cooldowns (including multi-trigger `sector-north-wildfire-front` with 730-day vegetation regrowth lockout) and organic fleet-scaled Chaos tempo (6→48 turbines).
- **Technical Notes:** Updated `schemas/presets/scenario.schema.json`, `schemas/presets/chaos-rule.schema.json`, `schemas/domains/chaos-engine.schema.json`, paired skills, and `tools/schema-validator/validate.py` (`15` presets validated + extended Chaos Firewall tokens); implemented recursive `ScenarioPresetLoader.DiscoverAllScenarios`, upgraded `ChaosEngine.cs`, and verified via `Wave1LivingChaosTests` (`f023e61`).

### ✅ `[BL-019]` Prop Feathering Algorithms, Custom Fleet Profiles & Unified Wake Geometry
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Added six per-turbine blade pitch/feathering algorithms with live wake-cone depth/width scaling (including 2-turbine depth for Aggressive Over-Boost), saveable custom fleet profiles (`GlobalFeatheringWindow`), renamed states (`NOMINAL`, `POWER_MAX`, `STANDBY`, `HIGH_WIND_WARN`), and Unit/Plant Emergency Stops with 5% high-wind nacelle fire risk and dual inspection+repair lockout.
- **Technical Notes:** Implemented in `WakeConeGeometry.cs`, `PitchAlgorithmCatalog`, `FeatheringProfileStore.cs`, `TurbineSubsystemsEngine.cs`, and `GlobalFeatheringWindow.xaml` (`PropFeatheringAndEmergencyLockoutTests`, `WakeGeometryAndTurbineStatesTests`).

### ✅ `[BL-020]` Progressive Turbine Wear, Gearbox Oil Neglect & 30-Day Routine Compliance
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Added leading-edge vs. trailing-wake wear rates, multi-week gearbox/bearing oil depletion escalating to Low/Critical/Catastrophic/Fire, Turbine Details window with component service buttons, and 30-day clear-weather routine compliance inspections with early-order (+20%), emergency-safety (+50%), and overdue fine mechanics.
- **Technical Notes:** Implemented in `TurbineSubsystemsEngine.cs`, `WorkFleetEmergencyEngine.cs`, and `TurbineDetailWindow.xaml` (`TurbineWearAndGearboxOilTests`, `RoutineMaintenanceComplianceTests`).

### ✅ `[BL-021]` Work Order Management, 3–10d Sliding Discounts, Persistent Sensor Health/History & Universal 4-Grid Double-Click
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Added 3–10 day sliding scheduled discounts (up to -10% extra at 7+ days), session dialog size memory, full `[WP-...]` debug tag audit, `WorkOrderDetailWindow` (details, priority changes, free/10%-fee cancellation & free 911 stand-down), engine-owned persistent SCADA sensor health/lifespans/glitches/reboots/replacements, compact 64-point `SensorHistoryStore`, `SensorDetailWindow`, and mandatory double-click across all four DataGrids.
- **Technical Notes:** Implemented in `SensorHealthContracts.cs`, `SensorHistoryStore.cs`, `DialogSizeMemory.cs`, `WorkOrderDetailWindow.xaml`, `SensorDetailWindow.xaml`, and all 4 engines (`WorkOrderManagementAndSensorHealthTests`, 66/66 tests passing).

### ✅ `[BL-004]` Workforce Expansion, Crew Hiring & Shift Scaling
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Operators can now hire additional on-site plant field crews (Alpha through Foxtrot up to `MaxHireablePlantCrews = 6`) from `CrewResourceStatusWindow` (`\$35,000` onboarding + `+\$145/hr` recurring shift payroll) to run concurrent maintenance/LOTO jobs and rotate fatigue, as well as dismiss idle extra crews to trim OpEx (preserving at least 1 starter crew).
- **Technical Notes:** Added `HIRE_PLANT_CREW` & `DISMISS_PLANT_CREW` to `command-envelope.schema.json`, `.agents/skills/schema-common/SKILL.md`, `UnitsAndIds.cs`, `WorkFleetEmergencyEngine.cs`, payroll settlement in `PlantBessGridEngine.cs`, and confirmed hire/dismiss controls in `CrewResourceStatusWindow.xaml` (`AutonomousRoadmapTests`).

### ✅ `[BL-007]` Financial Ledger, P&L Statements & Lost-MWh Attribution Report
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Clicking the live Cash Balance KPI in the SCADA top bar opens the **Financial Ledger & P&L Report** (`FinancialReportWindow`) showing 60-day cumulative revenue, OpEx & maintenance spend, penalties & fines, net P&L, visual Lost-MWh attribution bars (Curtailment, Fault/Derate, Maintenance/LOTO) with opportunity-cost estimate, and a 60-day daily ledger grid persisted cleanly across save/load.
- **Technical Notes:** Added `DailyFinancialSummary` in `DomainStates.cs`, bounded `FinancialLedgerStore.cs` wired into `SimulationSessionHost` & `SaveSessionBuffers`, and `FinancialReportWindow.xaml` + `FinancialReportViewModel.cs` with `DialogSizeMemory` and `[WP-FIN-...]` debug tags (`AutonomousRoadmapTests`).

### ✅ `[BL-039]` Expanded Debug Controls & Simulation Diagnostics Toolbox (`-debug-ui` Only)
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Upgraded `DebugControlsWindow` (strictly gated behind `-debug-ui`) into a 5-tab diagnostics & playtest toolbox (`Weather & Time`, `Turbines & Sensors`, `Workforce & Dispatch`, `Grid, BESS & Economy`, `Hidden Chaos Inspector`) featuring deterministic Time Jump (`+1h / +1d / +7d`), per-sensor glitch/degrade/fail/heal injection, instant work-order completion & crew fatigue/injury resets, cash/BESS/138kV blackout overrides, read-only hidden Chaos/property/sensor/tracker inspection, and one-click `Export Diagnostic Dump (.json)` to `%LOCALAPPDATA%\WindPark\diagnostics\`.
- **Technical Notes:** Added `CommandIssuer.DEBUG_TOOLS` and `DEBUG_SET_SENSOR_STATE` / `DEBUG_WORKFORCE_OVERRIDE` / `DEBUG_GRID_ECONOMY_OVERRIDE` to `schemas/common/command-envelope.schema.json` + `schema-common`; implemented `-debug-ui`-gated host diagnostics in `DebugDiagnosticsModels.cs` / `SimulationSessionHost.cs`, `DebugControlsViewModel.cs`, and `DebugControlsWindow.xaml` while keeping `ScadaSnapshot` 100% Chaos-firewalled (`Wave1DiagnosticsAndSensorsTests`, `c0f08f5`).

### ✅ `[BL-046]` Map / Event / Wrench Taxonomy, Markdown Spec Catalog (7 Maps · 38 Events · 34 Wrenches) & Clean-Break Refactor
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Unified WindPark's world, challenge, and Chaos disruption architecture under three unambiguous pillars—**Map**, **Event**, and **Wrench**—with a complete human-editable Markdown specification catalog under `docs/catalog/` (YAML frontmatter + standardized sections), deterministic JSON generator (`tools/catalog-generator/generate_presets.py`), 5 new OEM turbine models (`data/turbines/`), and a clean-break refactor of `schemas/`, `.agents/skills/`, `data/`, `src/`, `tests/`, and save format `0.4.0`:
  - **7 US-State Maps (`data/maps/`):** Nebraska (Great Plains, Rectangular Grid, 6 Starter → 48 Pads), Nevada (Mojave Desert, Rectangular Grid, **0-Unit From Scratch** → 42 Pads), Colorado (Front Range Mountain, Tiered Switchback Ridge, 4 Starter → 30 Pads), Utah (Redrock Canyon, Trapezoidal/Triangular Funnel, 4 Starter → 24 Pads), Michigan (Upper Peninsula, Lakeshore Peninsula, 6 Starter → 36 Pads), California (Coastal Basin, **18-Unit Aged Legacy Farm** → 24 Max), and Virginia (Atlantic Offshore, Marine Lease Block, 4 Offshore Starter → 32 Pads).
  - **38 Events (`data/events/**`) & 34 Wrenches (`data/wrenches/**`):** Spanning Weather & Climate, Electrical & Grid, Mechanical & Structural, Environmental Hazards, Security & Community (including NE/UT/CA urban explorer trespass, CO lost mountain hiker, MI hunter mistaken-identity scare, VA wayward sailboat exclusion breach, and universal low-sentiment community protest escalation), Operations & Logistics, Offshore Marine, Sensors & Telemetry, Tier-3 OT Controllers, Mechanical/Electrical Glitches, Weather Pulses, Security/Access Nuisances, and Crew/Ops Friction.
- **Technical Notes:** Replaced `scenario.schema.json` & `chaos-rule.schema.json` with `map.schema.json`, `event.schema.json`, and `wrench.schema.json`; updated `chaos-engine.schema.json` (`eventTrackers`, `wrenchHistory`), `save-game.schema.json` (`0.4.0` `mapId`/`mapTitle`), paired skills, and `validate.py` (enforcing 1:1 `docs/catalog/` ↔ `data/` parity & Chaos Visibility Firewall); refactored C# contracts, `MapPresetLoader`, `ChaosEngine`, `Persistence`, `SessionHost`, `Headless`, `App`, and `UI`. Verified with `16 schemas, 7 skills, 87 presets` + `119/119` xUnit tests green (`WindPark.Tests` 104/104 + `WindPark.UI.Tests` 15/15).

### ✅ `[BL-024]` Industrial Security Sensor Class (PIDS, PACS, Radar, Buried Seismic, Thermal Cameras, Biometric/Glass Break, Lateral OT-IDS & Field Security Reports)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Delivered the full `"Security"` sensor class strictly obeying `.agents/rules/ot-scada-hierarchy.md` (Facility → Asset/Location → Tracked OT Controller → Sensor) with 22 physical security/OT-IDS sensors on the 6-turbine starter park (64 at 48-unit scale): terrain-obscured West/East fence fibre **PIDS + Perimeter Surveillance Radar + Buried Seismic Tunneling Arrays** (`pids-panel-west`, `pids-panel-east`), high foot-traffic South/North Entry Gate PACS (`pacs-panel-gates`), Admin HQ Door/Motion PACS + **Biometric Access Reader** (~95% unauthorized entry block while online) + **Acoustic Glass-Break Array** (`pacs-panel-om`), dual-purpose **HV Switchyard & BESS Motion + Radiometric Thermal Cameras** (`sub-thermal-cam` / `bess-thermal-cam`, firing both `SEC-211/411`/`SEC-212/412` and independent backup `THRM-201/401`/`THRM-202/402`), **Lateral OT-IDS Cybersecurity Probes** (`ot-ids-admin-core` on `ot-sec-gateway`; `ot-ids-substation-bus` & `ot-ids-bess-bus` on `sub-ot-ids`), and 1 combined 4-input turbine PACS (`{uid}-door-pacs` on `{uid}-io-nacelle-env`). Implemented benign wind/wildlife `WARNING` nuisances (1X slowdown, per-sensor silence, Police false-dispatch stakes), the 9-outcome weighted intrusion spectrum (*Simple Trespass, Public Sentiment Leak, Defacement/Graffiti, Theft, Vandalism, Sabotage/Subterfuge, Intruder Injury [EMS+Police], Arson [Fire+Police], Armed Assault [Shelter-In-Place+Police]*), distinct `POLICE_SQUAD`/`POLICE_K9`/`POLICE_INVESTIGATIVE` (~50% forensic recovery + `POL-201`) roles, authorized crew `SEC-101/102`, fatigued `DOOR_HELD_OPEN`, non-sensor `SEC-210` Field Personnel Security Observations, `OFFSHORE` mode gating, and `-debug-ui` Security Injection controls.
- **Technical Notes:** Updated `weather-site.schema.json`, `turbine.schema.json`, `plant-bess-grid.schema.json`, `command-envelope.schema.json`, `dispatch-catalog.schema.json` + paired skills, `dispatch-catalog.json` (adding `workOrderGroup` + Plant Workforce `pw-security-patrol`, non-recallable 3-hour `pw-security-sentry`, and `pw-security-test-inspection`), `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs` (with Tier-3 controller-down `COMMS_LOSS` cascading), `SensorAlertHistoryStore.cs`, `SiteSecurityCoordinator.cs`, all 5 engines (zero cross-engine imports), `TurbineDetailViewModel.cs`, `DispatchOrderWindow.xaml` / `DispatchOrderViewModel.cs` (`Work Order Type` grouping in `WP-DISP-ORDER-CARD`), `WorkOrderDetailViewModel.cs`, and `DebugControlsWindow.xaml` / `DebugControlsViewModel.cs`. Verified by `SecuritySensorsAndPoliceDispatchTests` and `Wave1DiagnosticsAndSensorsTests` (93/93 xUnit tests green).

### ✅ `[BL-041]` Expandable Wind Farm Build-Out (0/6 Starter → Up to 48 Pre-Engineered Pads & Phased Construction)
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Delivered full multi-year wind farm expansion consuming every US-state Map's pre-engineered `expansionPads[]` (including **Nevada 0-Unit From Scratch** commissioning Turbine #1 cleanly): single-unit OEM model ordering with Map-adjusted CapEx (`ORDER_NEW_TURBINE`), 4-stage Phased Construction (`FOUNDATION_STAGING` adjacent LOTO gate → `CRANE_TRANSIT` haul-corridor shutdown gate → `TOWER_ERECTION` shared `BL-011` Heavy Crane / Offshore Jack-Up wind-gated lift → `ELECTRICAL_TIE_IN` full-farm electrical outage gate → `TURBINE_COMMISSIONED` dynamic turbine + full `SensorCatalog` registration + automatic dynamic `FDR-003..FDR-008` provisioning), **Substation Tier Upgrades** (`ORDER_SUBSTATION_UPGRADE` Tier 1→2→3 scaling `MaxHireablePlantCrews` **6 → 10 → 16** with Alpha–Papa crew designations), resizable `FarmExpansionWindow` (`"Farm Expansion..."` in Global Commands), scalable 2D `WP-MAP-CANVAS` navigation (auto-fit on new units, mouse-wheel zoom `50%–400%`, drag-to-pan, `Reset View`, and **Wake Cones toggle `All / Selected / Off`**), and dynamic multi-feeder / multi-column `PlantGridDiagramRenderer`.
- **Technical Notes:** Extended `command-envelope.schema.json` (`ORDER_NEW_TURBINE`, `ORDER_SUBSTATION_UPGRADE`), `work-emergency.schema.json` (`activeConstructionProject`, `activeSubstationUpgrade`), paired skills (`schema-common` `0.18.0`, `schema-work-emergency` `0.12.0`), `ExpansionPricingPolicy`, `WorkFleetEmergencyEngine.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `App.xaml.cs`, `FarmExpansionWindow.xaml(.cs)`, `FarmExpansionViewModel.cs`, `MainWindow.xaml(.cs)`, and `PlantGridDiagramRenderer.cs`. Verified via `Wave2FarmExpansionTests` & `FarmExpansionViewModelTests` (133/133 xUnit tests green, `WindPark.App` Release 0 warnings/0 errors).

### ✅ `[BL-005]` Hands-On BESS Energy Arbitrage, Thermal/SoH Safety, Black-Start Recovery & Dynamic Feeder Switchyard
- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Delivered the full utility BESS & Switchyard operational console (`BessGridControlWindow`, launched via `"BESS & Switchyard..."` in `WP_SYS_GRID_BESS_CARD`): Map-sized BESS capacity & 89% round-trip PCS efficiency, configurable EMS Auto-Arbitrage (`chargeBelowUsdPerMwh`, `dischargeAboveUsdPerMwh`, `reserveSocFloorPct`), rack thermal / C-rate SoH aging & HVAC-fault escalation (`BESS-301` thermal lockout → `BESS-401` off-gas → `FIRE-402` fire), 138 kV utility blackout Aux Bus switching (`UPS_BATTERY` with ATS auto-diesel start, `BACKUP_DIESEL_GENERATOR` fuel burn, `BESS_ISLANDED_PCS` black-start), 10-tick Sequential Ramp-In (`START_SEQUENTIAL_RAMP_IN`), dynamic multi-feeder (`FDR-001..FDR-008`) breaker/LOTO management, and full 4-tier OT/SCADA `COMPONENTS DETAIL, PLCs, RTUs` rows with filtered `Sensors` navigation.
- **Technical Notes:** Extended `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json` (`SET_BESS_EMS_RULES`), paired skills (`schema-plant-bess-grid` `0.10.0`, `schema-common` `0.17.0`), `PlantBessGridState` / `BessEmsRules`, `MapPresetLoader.cs`, `PlantBessGridEngine.cs`, `BessGridControlWindow.xaml(.cs)`, and `BessGridControlViewModel.cs` (with `DialogSizeMemory`, `[WP-BESS-...]` debug tags, and immediate UI pending feedback). Verified via `Wave2BessBlackStartTests` & `BessGridControlViewModelTests` (127/127 xUnit tests green, `WindPark.App` Release 0 warnings/0 errors).

### ✅ `[BL-011]` Major-Component Supply-Chain Lead Times & Heavy Crane / Offshore Jack-Up Vessel Logistics
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Delivered on-demand supply-chain tracking for major capital components (`Main Gearbox`, `Composite Blade`, `Generator Stator`, `138kV Transformer Bushing`, `BESS PCS Power Module`) and shared heavy-lift mobilization (`600-Ton Heavy Crawler Crane` onshore / `Offshore WTIV Jack-Up Vessel` offshore): major swaps automatically enter `WAITING_PARTS_OR_CRANE` until parts arrive and the crane is mobilized in a safe wind window, support upfront or in-transit **Expedited Freight** (`EXPEDITE_WORK_ORDER`, cutting ETA 50% and settling expedite fees via `PlantBessGridEngine` & `FinancialLedgerStore`), and accrue daily **weather-standby fees** (`$9,500/day` onshore, `$38,000/day` offshore) with `LOG-101/102/103/104/201` advisories whenever high winds pause lifting. Built resizable `LogisticsStatusWindow` (`"Logistics & Cranes..."` button in `MainWindow.xaml`) plus inline ETA & Expedite controls in `DispatchOrderWindow` and `WorkOrderDetailWindow`.
- **Technical Notes:** Extended `schemas/domains/work-emergency.schema.json` + `.agents/skills/schema-work-emergency/SKILL.md` (`0.11.0`), added `PartsShipmentRecord` / `CraneBookingRecord` / `MajorComponentLogisticsCatalog`, wired `WorkFleetEmergencyEngine.cs`, `PlantBessGridEngine.cs`, `FinancialLedgerStore.cs`, `LogisticsStatusWindow.xaml(.cs)`, `LogisticsStatusViewModel.cs`, `DispatchOrderViewModel.cs`, and `WorkOrderDetailViewModel.cs`. Verified via `Wave2LogisticsAndCraneTests` & `LogisticsStatusViewModelTests` (130/130 xUnit tests green, `WindPark.App` Release 0 warnings/0 errors).

### ✅ `[BL-008]` 7 US-State Map Selector Menu, `ONSHORE`/`OFFSHORE` Site Modes, Map Economy & 0-Unit / Aged Farm UX
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Built the resizable `MapSelectorDialog` (`DialogSizeMemory`, `[WP-MAPSEL-...]` debug tags) wired into `GameMenuWindow` blank-slot career creation, discovering all 7 US-state Maps via `MapCatalogAdapter` (Starter Careers, 0-Unit Nevada From Scratch, 18-Unit California Aged Legacy Farm, and Virginia Atlantic Offshore) with fresh random world seeds; added `ONSHORE`/`OFFSHORE` dispatch location & agency substitution (Offshore Substation Platform, Metocean Buoy, Onshore O&M Port, US Coast Guard, Marine Fireboat, Offshore Jack-Up Vessel), Map economy wholesale pricing patterns (`SOLAR_DUCK_CURVE`, `COASTAL_CONGESTION`, `WINTER_PEAK`, `OFFSHORE_CAPACITY`, `BALANCED_DIURNAL`) & `CrewPayrollMultiplier`, 0-turbine starter payroll waiver, and the clean `"No Turbines Commissioned Yet"` placeholder card in `WP_DETAIL_CARD`.
- **Technical Notes:** Implemented `MapCatalogAdapter.cs`, `DispatchCatalog` `SiteAccessMode` helpers, `PlantBessGridEngine.ComputeMapSpotPriceUsdPerMwh` + 0-unit payroll waiver, `MapSelectorDialog.xaml` + `MapSelectorViewModel.cs`, and `MainWindow.xaml` / `ScadaMainViewModel.cs` empty-fleet handling; verified via `Wave2MapSelectorAndModesTests` & `MapSelectorViewModelTests` (123/123 xUnit tests green).

### ✅ `[BL-037]` Dedicated Plant-Wide Sensors Tab, Hidden Sensor Health/Strain, Service Intervals & Per-Sensor Alert History
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Moved `WP-SCADA-SENSORS-GRID` into a dedicated `Sensors` tab (`WP-TAB-SENSORS`) in `WP-TABS-CARD` with `Category`, `Location`, `Sensor`, `Status`, and interactive `Watched` columns; confined polling latency strictly to `SensorDetailWindow`; hid raw sensor health % and mechanical strain (`WP-SENSOR-STRAIN-BADGE` visible only with `-debug-ui`) in favor of `Last Service Date` and `Recommended Next Service` intervals; and added a cumulative counter + scrollable per-sensor SCADA Alerts History panel inside `SensorDetailWindow`.
- **Technical Notes:** Updated domain schemas (`turbine.schema.json`, `plant-bess-grid.schema.json`, `weather-site.schema.json`) and paired skills; implemented `SensorAlertHistoryStore.cs` (Chaos-firewalled, bounded at 50 recent alerts + running total), `Watched` tracking on `SimulationSessionHost`, and updated `MainWindow.xaml`, `SensorDetailWindow.xaml`, and `SensorDetailViewModel.cs` (`WorkOrderManagementAndSensorHealthTests`).

### ✅ `[BL-025]` Per-Turbine Acoustic Noise Property (`acousticNoiseDba`)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added live per-turbine A-weighted acoustic noise emission (dBA) scaling deterministically with rotor RPM, local wind speed, blade leading-edge erosion, drivetrain vibration, direct-drive vs. geared architecture, and active prop feathering algorithm (*Aggressive Over-Boost* loudest, *Conservative Low-Demand* & *High-Wind Load Shed* quietest, parked units dropping to ambient floor), surfaced live in `TurbineDetailWindow`.
- **Technical Notes:** Added `DecibelsA` (`_dba`) to `units-and-ids.schema.json`, `acousticNoiseDba` to `turbine.schema.json` + paired skills, `TurbineComponentTelemetry.AcousticNoiseDba`, `TurbineSubsystemsEngine.ComputeAcousticNoiseDba`, and `TurbineDetailViewModel` (`AutonomousRoadmapTests`).

### ✅ `[BL-022]` Hidden Equipment & Sensor Scenario Properties + Nacelle Structure Refactor
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Details:** Implemented extensible typed `INTERNAL_ONLY` hidden scenario properties (`BOOL_FLAG`, `HEALTH_PCT`, `COUNTDOWN_TIMER`, `RATE_MODIFIER`) inside `ChaosInternalState` covering all plant assets and sensors, ticking countdowns deterministically and syncing hidden nacelle weather-seal integrity without ever exposing them in `ScadaSnapshot`. Refactored Turbine Details and Main SCADA telemetry from *"Nacelle Housing & Weather Seal"* to *"Nacelle Structure"*, hiding seal integrity until uncovered by crew inspection.
- **Technical Notes:** Updated `schemas/domains/chaos-engine.schema.json` and `.agents/skills/schema-chaos-engine/SKILL.md`; added `HiddenPropertyKind` & `HiddenPropertyRecord` in `DomainStates.cs`, advancement & helper APIs in `ChaosEngine.cs`, UI refactor in `TurbineDetailViewModel.cs` / `ScadaMainViewModel.cs` / `MainWindow.xaml`, and Chaos Firewall test in `AutonomousRoadmapTests`.

### ✅ `[BL-035]` User-Customized Per-Sensor SCADA Alarms (`USR-1`, `USR-2`, ...)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Operators can create custom threshold alarms (`>=` / `<=`, `INFO` / `WARNING` / `CRITICAL`, optional label) directly inside `SensorDetailWindow` for any tracked SCADA sensor. Triggered rules fire sequentially as `USR-1`, `USR-2`, ... into the SCADA Alarms rail, Per-Sensor Alert History, and Operational Log, honor hysteresis latching to prevent spam, and trigger 1X auto-slowdown on `WARNING+`.
- **Technical Notes:** Added `SensorAlarmComparisonOp` & `UserSensorAlarmRule` in `SensorHealthContracts.cs`, `UserSensorAlarmStore.cs` evaluated inside `SimulationSessionHost.StepOnceAsync`, and `WP_SENSDET_USRALM_CARD` in `SensorDetailWindow.xaml` (`AutonomousRoadmapTests`).

### ✅ `[BL-036]` Central Alerts Management Screen (`AlertsManagementWindow`)
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added an **ALERTS MGT...** console accessible from the SCADA Alarms rail showing every user-defined `USR-*` alarm across the plant in a DataGrid, with inline threshold/severity/label editing, enable/disable toggling, deletion, `DialogSizeMemory`, and double-click navigation straight to the target sensor's diagnostics dialog.
- **Technical Notes:** Implemented `AlertsManagementWindow.xaml`, `AlertsManagementWindow.xaml.cs`, and `AlertsManagementViewModel.cs` with full `[WP-ALRMGMT-...]` debug tags.

### ✅ `[BL-038]` Operator Sensor & Component Watchlist Tab (`WP-TAB-WATCHLIST`) With Pinning From Sensor & Turbine Details
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added the dedicated **Watchlist** tab (`WP-TAB-WATCHLIST`) inside `WP-TABS-CARD` displaying all operator-pinned sensors and turbine components with live readings, status colors, alert counts, inline removal, and double-click navigation to `SensorDetailWindow` or `TurbineDetailWindow`. Added `☆`/`★` pin toggles on every component row in `TurbineDetailWindow`, unified with `WP-TAB-SENSORS` and `SensorDetailWindow`.
- **Technical Notes:** Added `WatchlistEntryKind` & `WatchlistEntry` in `SensorHealthContracts.cs`, unified watchlist tracking in `SimulationSessionHost.cs`, `WP_WATCHLIST_GRID` in `MainWindow.xaml` / `ScadaMainViewModel.cs`, and `WP-TDET-COMP-WATCH-BTN` in `TurbineDetailWindow.xaml` (`AutonomousRoadmapTests`).

### ✅ `[BL-009]` In-Game Control-Room Quick Reference & Operator Handbook
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added a subtle `?` button (`WP_TOP_HELP_BTN`, also bound to `F1`) in the top bar opening `ControlRoomHelpWindow`, a structured Control-Room Quick Reference summarizing keyboard shortcuts, LOTO safety procedures, wake cones & feathering tradeoffs, 3–10d sliding dispatch discounts & crew hiring, SCADA sensors / custom `USR-*` alerts / Watchlist, and 911 municipal fine rules.
- **Technical Notes:** Implemented `ControlRoomHelpWindow.xaml` & `ControlRoomHelpWindow.xaml.cs` with `DialogSizeMemory`, thin dark vertical scrollbar, and `[WP-HELP-...]` debug tags.

### ✅ `[BL-010]` Optional SCADA Audio Cues, Alarm Annunciator & Extensible Settings Console
- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Shipped a 2-channel ISA-18.2 SCADA Alarm Annunciator (monophonic strict-priority Channel A preventing overlapping sirens + independent Channel B mechanical breaker/ACK cues) with **11 distinct procedural 44.1 kHz PCM tones** (Plant Lockdown Klaxon, NFPA 72 Temporal-3 Fire Horn, EMS/LOTO Rescue Yelp, HV Breaker Trip + Relay Buzz, Security/OT-IDS Electronic Growl, Severe Weather Dual-Tone Swell, Critical Equipment Hi/Lo, Warning Long Tone, Info Simple Electronic Bell, Breaker Switch Clunk, and ACK Click). Added Alarms-rail `SILENCE` (`F9`, silences current horns while re-ringing on new alarms) and `MUTE ALARMS` / `AUDIO: MUTED` (`Ctrl+M`, holds Channel A alarms during severe incidents while keeping tactile clicks and resuming active horns when re-established), save-load horn-silenced startup, and an extensible **`SettingsWindow`** launched from **`Settings...`** in `GameMenuWindow` with per-sound **Preview**, **Volume**, **Enable/Disable**, **`Upload WAV...` / `Revert`**, **`Export Built-In WAVs`**, and **`Open Custom Audio Folder`** backed by a distribution-safe 3-tier `.wav` layout (`%LOCALAPPDATA%\WindPark\audio\` → `data/audio/` + `README.txt` → synthesized cache).
- **Technical Notes:** Implemented strictly inside `src/ui/` (`src/ui/Audio/*`, `src/ui/Settings/AudioSettingsSection.xaml(.cs)`, `src/ui/SettingsWindow.xaml(.cs)`, `SettingsViewModel.cs`, `AudioSettingsViewModel.cs`, `GameMenuWindow`, `MainWindow`, `ScadaMainViewModel`, `ControlRoomHelpWindow`) and `src/app/App.xaml.cs` with zero engine/core audio coupling; persisted in multi-section `%LOCALAPPDATA%\WindPark\user-settings.json` ready for `BL-043`. Verified by 6 new unit tests in `tests/WindPark.UI.Tests/ScadaAudioTests.cs` + 99/99 `WindPark.Tests` (105/105 total green, 0 warnings/0 errors).

### ✅ `[BL-012]` Keyboard Shortcuts, Grid Search & Alarm/Log Filtering
- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Added safe power-user shortcuts (`Space` pause/resume, `1`–`4` for `1X`/`10X`/`50X`/`100X`, `Ctrl+D` Dispatch Console, `Ctrl+S` Save Now, `F1` Handbook — safely ignored while typing in text inputs) plus live `ICollectionView` search/filter bars across the Sensors, Operational Log, Work Orders, and Alarms History tabs.
- **Technical Notes:** Implemented `MainWindow_PreviewKeyDown` in `MainWindow.xaml.cs` and `ICollectionView` filters (`ScadaSensorsView`, `OperationalLogView`, `WorkOrdersView`, `AcknowledgedAlarmsView`) in `ScadaMainViewModel.cs` with `[WP-...-FILTER-BOX]` debug tags.

### ✅ `[BL-034]` Polish `README.md` Feature Highlights With Action-Oriented Player Tone
- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Rewrote `README.md` feature highlights into an action-oriented *"What You Do in WindPark"* player tone emphasizing player agency across SCADA control, aerodynamics, LOTO safety, workforce scaling, sensors/Watchlist, financials, and career saves, while preserving the SCADA screenshot, playtest instructions (`-debug-ui`), GitHub Issues CTA, and `ARCHITECTURE.md` link.
- **Technical Notes:** Documentation update in `README.md` reflecting all shipped features through `BL-001`, `BL-002`, `BL-004`, `BL-007`, `BL-009`, `BL-012`, `BL-022`, `BL-025`, `BL-035`, `BL-036`, `BL-037`, and `BL-038`.
