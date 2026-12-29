# WindPark Technical Architecture

This document covers WindPark's technology stack, repository layout, 4-stage deterministic simulation loop, architectural invariants, Chaos Visibility Firewall, and extension patterns.

For exact source file lookup, see [`CODEBASE_MAP.md`](CODEBASE_MAP.md). For CLI flags, build/test commands, and developer scripts, see [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md).

---

## 1. Technology Stack

- **Runtime & Language:** C# / **.NET 10 (LTS)**
- **Desktop UI:** **WPF** (`net10.0-windows`) with custom Dark-Board SCADA styling (`src/ui/Theme/ScadaTheme.xaml`), live canvas renderers, procedural PCM annunciator audio (`src/ui/Audio/`), and MVVM ViewModels
- **Contracts & Content Pipeline:** JSON Schema Draft 2020-12 (`schemas/`) validated by a zero-dependency Python validator (`tools/schema-validator/validate.py`) paired with a Markdown-first catalog generator (`tools/catalog-generator/generate_presets.py`)
- **Testing:** xUnit (`tests/WindPark.Tests.csproj` + `tests/WindPark.UI.Tests/WindPark.UI.Tests.csproj`) plus `FsCheck.Xunit` property-based fuzzing covering contracts, determinism, Chaos firewall enforcement, subsystem fault isolation, LOTO safety, 4-tier OT/SCADA audits, STA WPF UI verification, and save migration round-trips

Rationale for stack and concurrency choices lives in [`docs/adr/0003-windows-11-tech-stack.md`](../adr/0003-windows-11-tech-stack.md) and [`docs/adr/0004-supervised-multithreaded-subsystems.md`](../adr/0004-supervised-multithreaded-subsystems.md).

---

## 2. Repository Layout

| Path | Responsibility |
| :--- | :--- |
| `README.md` | Player and playtester landing page, feature overview, and quickstart. |
| `CONTRIBUTING.md` | Contribution workflow, verification gates, and DCO sign-off. |
| `BACKLOG.md` | Generated compact roadmap index (full specs in `docs/backlog/`, history in `docs/BACKLOG_ARCHIVE.md`). |
| `SECURITY.md` | Private security disclosure policy and release security practices. |
| `schemas/` | Canonical JSON Schema (Draft 2020-12) contracts (`common/`, `domains/`, `runtime/`, `presets/`). |
| `docs/dev/` | Consolidated developer hub, architecture, codebase map, CLI/tooling reference, profiling runbook, and playtesting guide. |
| `docs/catalog/` | Human-authored Markdown specs (with YAML frontmatter) for Maps, Events, and Wrenches. |
| `docs/{adr,help,images,release,ui}/` | ADRs, HTML help references, screenshots, release playbooks, and SCADA visual design references. |
| `data/` | Generated and declarative runtime JSON presets (`maps/`, `events/`, `wrenches/`, `turbines/`, `dispatch/`, `upgrades/`, `audio/`). |
| `src/contracts/` | Shared immutable domain states, enums, command/event envelopes, pricing/upgrade policies, and 4-tier sensor/controller catalogs. |
| `src/core/` | Simulation orchestrator, 4-stage tick loop, seeded per-engine PRNG substreams, preset loaders, and supervision. |
| `src/engines/` | Five decoupled simulation engines (`weather-site/`, `turbine-subsystems/`, `plant-bess-grid/`, `work-fleet-emergency/`, `chaos-engine/`). |
| `src/persistence/` | Versioned save slots (`SaveSlotRepository`), forward migrations (`SaveGameMigrator`), local data cleanup, and offline diagnostic logging/export. |
| `src/adapters/` | Command router, Chaos-firewalled snapshot projector, sensor status builder, bounded historian/ledger stores, CLI launch options, and `SimulationSessionHost`. |
| `src/headless/` | Deterministic headless runner, demo-save generator, and 48-turbine stress-test CLI. |
| `src/ui/` | Windows 11 WPF SCADA views, operational consoles, canvas renderers, audio service, walkthroughs, themes, and ViewModels. |
| `src/app/` | Windows 11 desktop application host (`WindPark.App.csproj`), single-instance guard, and CLI mode routing. |
| `tests/` | Core simulation/integration tests (`WindPark.Tests.csproj`), WPF/ViewModel UI tests (`tests/WindPark.UI.Tests/`), and Python unit tests (`tests/backlog/`, `tests/perf/`). |
| `tools/` | Schema/preset validator, Markdown catalog generator, modular backlog CLI, profiling harness, screenshot harness, diagnostic collector, and release packager. |
| `site/` | Promotional static site for `windparksim.com` (deployed from `main` via GitHub Pages). |

---

## 3. 4-Stage Deterministic Core Loop & Five Engines

Every simulation tick executes four logical stages in fixed order (`schemas/runtime/tick-contract.schema.json`):

1. **Observe Conditions & Telemetry:** Capture live site weather, wakes, hazards, turbine subsystem state, BESS SoC/SoH, POI export/import, cash balance, and active alarms.
2. **Drain & Validate Commands:** Process queued operator and PPC/EMS `CommandEnvelope` inputs (breaker/LOTO actions, turbine start/stop/derate/boost/HWRT/STATCOM/PLC reboot, Plant Emergency Shutdown, CMMS work orders, construction/repowering, retrofits, inspections, and emergency dispatch).
3. **Simulate Five Engines (Fixed Deterministic Order):**
   1. `WEATHER_SITE`: Regional wind regimes, gusts, shear, directional wake cones, 4-season ambient temperatures, rain/flood/ice/wildfire/smoke hazards, road or marine access gates, and site security.
   2. `CHAOS_ENGINE` *(hidden)*: Pacing director, map opening hold windows (`chaosHoldDays`), latent maintenance defect activation, and cross-system causal fault injection.
   3. `TURBINE_SUBSYSTEMS`: Operational state machine, capability-driven OEM power curves, pluggable `ISubsystemModule` watchdogs, wear/fault physics, retrofits, and per-turbine 4-tier sensor lifecycles.
   4. `WORK_FLEET_EMERGENCY`: 4-tier Master/Child CMMS work orders, LOTO/weather/crane gates, crew stamina and mandatory rest, 7-area post-emergency safety inspections, capital construction/repowering, and 911/USCG dispatch.
   5. `PLANT_BESS_GRID`: PPC/EMS/BMS/PCS control, MV collector feeders (`FDR-001`..`FDR-008`), modular BESS racks (`BES-001`), 125 V DC UPS/ATS/backup diesel (`GEN-001`, `SUB-001`), 8-step Plant Emergency Shutdown, 24-hour seasonal power markets, POI curtailment, and cash/Lost-MWh settlement.
4. **Project & Update Bounded Session Buffers:** `SimulationSessionHost` appends multi-resolution historians (`1m` / `15m` / `60m`), updates bounded alarm, operational log, financial ledger, watchlist, custom `USR-*` alert, and inspection buffers, and emits a Chaos-firewalled `ScadaSnapshot` to the UI.

Routine daily housekeeping and shift handoffs run automatically in the background so player attention stays on supervisory, scheduling, emergency, and financial decisions.

---

## 4. Non-Negotiable Engineering Invariants

### Strict Unidirectional Dependency Flow
```text
src/app/         --> src/ui/, src/adapters/, src/core/, src/engines/, src/persistence/, src/contracts/
src/ui/          --> src/adapters/, src/persistence/, src/contracts/
src/headless/    --> src/core/, src/engines/, src/adapters/, src/persistence/, src/contracts/
src/adapters/    --> src/core/, src/persistence/, src/contracts/
src/persistence/ --> src/contracts/
src/engines/*    --> src/contracts/   (ONLY: zero imports from sibling engines, UI, or persistence)
src/core/        --> src/contracts/
```
- Engines communicate exclusively via immutable `SimulationWorldState` slices, typed `CommandEnvelope` queues, and typed `EventEnvelope` messages on the Event Bus.
- `src/ui/` never mutates simulation state directly; it reads `ScadaSnapshot` and dispatches typed commands.
- Only composition roots (`src/app/`, `src/headless/`, `src/core/`, and test fixtures) wire concrete engines and subsystem modules together.

### Rigid 4-Tier OT/SCADA Hierarchy & Single-Value Sensors
Every physical measurement or detection signal follows one unbroken 4-tier chain:
**Facility -> Asset/Component or Location -> Tracked OT Controller (PLC / RTU / IED / I/O / PACS Panel) -> Single-Value Physical Sensor**.
- No sensor bundles multiple physical quantities or discrete contacts into one record.
- Every sensor carries `hostEntityId`, `componentKey`, and `controllerModuleId` and maps 1:1 to OEM alerts where applicable.
- Turbine models instantiate only sensors matching hardware actually installed or retrofitted on that unit.
- Non-sensor operational events (crew reports, external weather/market feeds, LOTO, E-Stops, dispatches, fines, core `SENS-*`/`SYS-*` alerts) are never faked as physical sensors.
- **Canonical OT Registry & CI Gates:** All Tier-3 controller IDs, Tier-4 sensor IDs, controller kind/domain/status formatters, and alarm metadata tuples outside `src/contracts/` MUST use `OtIdentifiers.cs`, `OtDisplayNaming.cs`, and `OtMetadata.cs`. Hardcoded one-off IDs, duplicate UI formatters, and unresolvable catalog `tier3`/`tier4` entries are rejected continuously by `tests/OtControllerAndSensorIdHygieneTests.cs` and `tests/Integration/OtLiveEmissionAuditTests.cs`.

### Supervised Fault Isolation
Engines and turbine subsystems run under explicit criticality tiers (`TIER_0_KERNEL_CRITICAL`, `TIER_1_ENGINE_SUPERVISED`, `TIER_2_SUBSYSTEM_ISOLATED`). Faults or timeouts in Tier-1/Tier-2 controllers cascade `COMMS_LOSS` to child sensors and surface authentically in the SCADA console without crashing the simulation.

### Hidden Chaos Visibility Firewall
The Hidden Chaos Engine (`src/engines/chaos-engine/`) owns `ChaosInternalState` and must remain completely invisible to players:
1. **Never Projected to Player UI:** `schemas/runtime/scada-snapshot.schema.json` enforces `"additionalProperties": false` and omits `chaosInternal`. `ScadaSnapshotProjector` strips all `chaosInternal*`, `trueRootCause`, `causalGraphId`, `pacingBudget`, `chaosHoldDays`, `dayOneTrigger`, and `publicSentimentScore` fields.
2. **Command Prohibition:** `schemas/common/command-envelope.schema.json` forbids `targetEngine == "CHAOS_ENGINE"`.
3. **Event Visibility Tagging:** Every `EventEnvelope` carries a `visibility` tag (`PLAYER_SCADA`, `INTERNAL_BUS_ONLY`, `DEV_DIAGNOSTIC_ONLY`). `CHAOS_ENGINE` emits only `INTERNAL_BUS_ONLY` triggers and `DEV_DIAGNOSTIC_ONLY` traces.
4. **Fair Solvability:** Every Event and Wrench must surface observable cross-engine SCADA symptoms and clues so players can diagnose and resolve root causes without hidden knowledge.
5. **Automated Enforcement:** Both `tools/schema-validator/validate.py` (static schema check) and runtime integration tests under `tests/` enforce this firewall continuously.

### Deterministic Seeded PRNG & Bounded Memory
- All stochastic draws flow through isolated `(masterSeed, engineId, tick)` PRNG substreams in `src/core/Rng/DeterministicRng.cs`. Never use wall-clock time or unseeded global RNG inside engines.
- Multi-resolution historians (`120 x 1m`, `96 x 15m`, `168 x 60m`), alarm archives, operational logs, and per-sensor ring buffers (`SensorHistoryStore`: 64 downsampled points per sensor) enforce strict bounds for multi-week fast-forward stability.

### Offline & Zero-Telemetry Guarantee
Runtime projects under `src/` have zero telemetry, zero outbound network calls, and zero unapproved runtime NuGet packages. All player data stays strictly contained under `%LOCALAPPDATA%\WindPark\`.

---

## 5. Extending WindPark

### Adding a New Turbine Model (Data-Only)
1. Copy an existing preset under `data/turbines/` (for example, `data/turbines/geared-dfig-3mw.json`).
2. Set a unique `modelId`, `archetype`, `capabilities` block, `enabledSubsystems` (omit `"drivetrainGearbox"` for `DIRECT_DRIVE_SYNCHRONOUS`), and `powerCurvePoints`. `SensorCatalog` and `TurbineDetailWindow` adapt automatically from `capabilities`.
3. Run `uv run tools/schema-validator/validate.py`.

### Adding or Editing a Map, Event, or Wrench (Markdown-First)
1. Edit or create the canonical Markdown spec with YAML frontmatter under `docs/catalog/{maps,events,wrenches}/` (never hand-edit generated JSON under `data/{maps,events,wrenches}/`).
2. Regenerate presets and verify 1:1 parity + Chaos Firewall:
   ```powershell
   uv run tools/catalog-generator/generate_presets.py
   uv run tools/schema-validator/validate.py
   ```

### Adding a Turbine Subsystem Module
1. Update `schemas/domains/turbine.schema.json` and `schemas/presets/turbine-model.schema.json` first.
2. Implement `ISubsystemModule` under `src/engines/turbine-subsystems/` and register any single-value sensors under a tracked Tier-3 controller in `SensorCatalog` / `ControllerModuleCatalog`.
3. Wire the module in `src/core/` and add deterministic + OT/SCADA audit tests under `tests/`.

### Adding a New Simulation Engine
1. Add its `EngineId` to `schemas/common/units-and-ids.schema.json`, update `schemas/runtime/tick-contract.schema.json`, and create `schemas/domains/<engine>.schema.json`.
2. Implement `ISimulationEngine` under `src/engines/<engine>/` with zero imports from sibling engines.
3. Register it in `src/core/` and project player-safe fields through `src/adapters/SnapshotProjector/`.

### Adding or Editing a SCADA Screen or Dialog
1. Bind strictly to read-only fields in `ScadaSnapshot` or session buffers in `ISimulationSessionHost`.
2. Dispatch all state changes as typed `CommandEnvelope` messages via `ISimulationSessionHost.SubmitCommand(...)`.
3. Follow [`docs/ui/scada-design-system.md`](../ui/scada-design-system.md), attach `[WP-...]` `debug:DebugTag.Info` tags, and add ViewModel + STA WPF tests under `tests/WindPark.UI.Tests/`.
