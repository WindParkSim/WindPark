# WindPark: Technical Architecture & Developer Guide

This document describes the technical architecture, repository layout, contract-first schema workflow, build and test commands, and engineering invariants for **WindPark**. For player-facing highlights and playtesting setup, see [`README.md`](README.md).

---

## Technology Stack

- **Runtime & Language:** C# / **.NET 10 (LTS)**
- **Desktop UI:** **WPF** (`net10.0-windows`) with custom dark-board SCADA theme (`src/ui/Theme/ScadaTheme.xaml`), live canvas renderers, procedural PCM annunciator audio (`src/ui/Audio/`), and MVVM ViewModels
- **Contracts & Validation:** JSON Schema Draft 2020-12 (`schemas/`) validated by a zero-dependency Python validator (`tools/schema-validator/validate.py`) alongside a Markdown-first catalog generator (`tools/catalog-generator/generate_presets.py`)
- **Testing:** xUnit (`tests/WindPark.Tests.csproj` + `tests/WindPark.UI.Tests/WindPark.UI.Tests.csproj`) plus `FsCheck.Xunit` property-based fuzzing covering contract invariants, determinism, Chaos firewall enforcement, subsystem fault isolation, LOTO safety, modular dispatch, 4-tier OT/SCADA audits, STA WPF dialog checks, and save migration round-trips

See [`docs/adr/0003-windows-11-tech-stack.md`](docs/adr/0003-windows-11-tech-stack.md) and [`docs/adr/0004-supervised-multithreaded-subsystems.md`](docs/adr/0004-supervised-multithreaded-subsystems.md) for stack and concurrency rationale.

---

## Repository Structure

| Path | Responsibility |
| :--- | :--- |
| `README.md` | Player and playtester overview, feature highlights, and quickstart instructions. |
| `BACKLOG.md` | Canonical product backlog and roadmap (`MVP`, `Critical`, `High`, `Medium`, `Low`), with older shipped milestones archived in `docs/BACKLOG_ARCHIVE.md`. |
| `ARCHITECTURE.md` | Technical architecture, dependency boundaries, and developer workflows (this file). |
| `schemas/` | Canonical JSON Schema (Draft 2020-12) contracts (`common/`, `domains/`, `runtime/`, `presets/`). |
| `docs/catalog/` | Human-editable Markdown source specs (with YAML frontmatter) for all Maps, Events, and Wrenches. |
| `data/` | Generated and declarative runtime presets (`maps/`, `events/`, `wrenches/`, `turbines/`, `dispatch/`, `audio/`). |
| `docs/` | Architecture guides, Chaos visibility contract, extension guide, ADRs, SCADA visual design system, release playbooks, and screenshots (`docs/images/`). |
| `src/contracts/` | Shared immutable domain states, enums, command/event envelopes, pricing policies, capability contracts, and 4-tier sensor catalogs. |
| `src/core/` | Simulation orchestrator, 4-stage tick loop, isolated per-engine seeded PRNG substreams, preset loaders, and supervision. |
| `src/engines/` | 5 completely decoupled simulation engines (`weather-site/`, `turbine-subsystems/`, `plant-bess-grid/`, `work-fleet-emergency/`, `chaos-engine/`). |
| `src/persistence/` | Versioned save-slot repository (`SaveSlotRepository`), forward-compatible save migrations (`SaveGameMigrator`), and local user-data containment. |
| `src/adapters/` | Command router, Chaos-firewalled snapshot projector, SCADA sensor status builder, bounded sensor/financial/historian stores, demo/stress helpers, and live `SimulationSessionHost`. |
| `src/headless/` | Deterministic headless simulation runner, demo-save generator, and 48-turbine stress-test profiler. |
| `src/ui/` | Windows 11 WPF SCADA views, operational dialogs, canvas renderers, audio engine, interactive spotlight walkthroughs, themes, debug tag helpers, and ViewModels. |
| `src/app/` | Windows 11 desktop application host (`WindPark.App.csproj`), single-instance guard, and CLI launch option routing. |
| `tests/` | Core simulation tests (`WindPark.Tests.csproj`) and WPF/ViewModel/STA UI tests (`tests/WindPark.UI.Tests/`). |
| `tools/` | Zero-dependency schema/preset validator (`tools/schema-validator/validate.py`), Markdown catalog generator (`tools/catalog-generator/generate_presets.py`), backlog pruner (`tools/backlog-pruner/prune_backlog.py`), release packager (`tools/publish-release.ps1`), and automated screenshot harness (`tools/capture-screenshots.ps1`). |

---

## Core Architecture & Non-Negotiable Invariants

### 1. Four-Stage Deterministic Core Loop
Every simulation tick runs in a fixed, deterministic order (`schemas/runtime/tick-contract.schema.json`):
1. **Stage 1 (`WEATHER_SITE`):** Regional wind regimes (`BL-052`), gusts, shear, directional wake cones, 4-season ambient temperature progression, rain/flood/ice/wildfire hazards, road/marine access gates, and meteorological sensor wear.
2. **Stage 2 (`CHAOS_ENGINE`, hidden):** Hidden pacing director, map opening hold windows (`chaosHoldDays`), latent maintenance defects, and multi-layered cross-system causal fault graphs.
3. **Stage 3 (`TURBINE_SUBSYSTEMS`, `WORK_FLEET_EMERGENCY`, `PLANT_BESS_GRID`):**
   - `TURBINE_SUBSYSTEMS`: Multi-threaded isolated subsystem evaluation (`ISubsystemModule` watchdogs), capability-driven OEM power curves, Flexible Rating/Boost, HWRT, stopped-rotor STATCOM reactive power, blade heater/HVAC/oil debris CMS/yaw backup battery lifecycles, compliance cycles, and per-turbine 4-tier sensor lifecycles.
   - `WORK_FLEET_EMERGENCY`: 4-tier hierarchy CMMS work orders (including Master/Child fleet sweeps and capital construction/repowering), LOTO/weather/crane gates, crew stamina and mandatory rest, 7-area post-emergency safety inspections, emergency 911/USCG routing, and false-dispatch penalty tracking.
   - `PLANT_BESS_GRID`: Electrical asset isolation and LOTO (`BES-001`, `FDR-001`..`FDR-008`, `SUB-001`), modular BESS racks and PCS modes, 125 V DC UPS/ATS/backup diesel failover, ordered 8-step Plant Emergency Shutdown V2, 24-hour seasonal power markets, POI curtailment, and cash/Lost-MWh settlement.
4. **Stage 4 (Projection & Bounded Session Buffers):** `SimulationSessionHost` appends multi-resolution historians (`1m` / `15m` / `60m`), updates bounded alarm, operational log, financial ledger, watchlist, user alarm (`USR-*`), and custom inspection tracker buffers (`SaveSessionBuffers`), and projects a Chaos-firewalled `ScadaSnapshot` to the UI.

### 2. Strict Unidirectional Dependency Flow (Zero Cross-Engine Imports)
```text
src/app/         --> src/ui/, src/adapters/, src/core/, src/engines/, src/persistence/, src/contracts/
src/ui/          --> src/adapters/, src/persistence/, src/contracts/
src/headless/    --> src/core/, src/engines/, src/adapters/, src/persistence/, src/contracts/
src/adapters/    --> src/core/, src/persistence/, src/contracts/
src/persistence/ --> src/contracts/
src/engines/*    --> src/contracts/   (ONLY: zero imports from sibling engines, UI, or persistence)
src/core/        --> src/contracts/
```
Engines communicate exclusively via immutable `SimulationWorldState` snapshots, typed `CommandEnvelope` queues, and typed `EventEnvelope` messages on the Event Bus.

### 3. Rigid 4-Tier OT/SCADA Hierarchy & Single-Value Sensor Invariant
Every physical measurement or detection signal follows an unbroken 4-tier chain: **Facility -> Asset/Component or Location -> Tracked OT Controller (PLC / RTU / IED / I/O / PACS Panel) -> Physical Sensor**. No sensor ever bundles multiple physical quantities or discrete contacts into one record, and turbine models instantiate only the sensors for hardware actually installed or retrofitted on that unit.

### 4. Supervised Fault Isolation
Subsystems and engines run under explicit criticality tiers (`TIER_0_KERNEL_CRITICAL`, `TIER_1_ENGINE_SUPERVISED`, `TIER_2_SUBSYSTEM_ISOLATED`). Faults or timeouts in Tier 1/2 modules cascade `COMMS_LOSS` to child sensors and surface authentically in the SCADA console without crashing the simulation.

### 5. Hidden Chaos Visibility Firewall
- `src/engines/chaos-engine/` owns `ChaosInternalState`.
- `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs` strictly strips all `chaosInternal*`, `trueRootCause`, `causalGraphId`, `pacingBudget`, and map `chaosHoldDays` fields before producing any `ScadaSnapshot`.
- Players diagnose multi-layered issues strictly through authentic SCADA telemetry, weather/maintenance clues, and field inspections.

### 6. Deterministic Seeded PRNG & Bounded Buffers
- All simulation randomness flows through `(masterSeed, engineId, tick)` PRNG substreams from `src/core/rng/`.
- Multi-resolution historians (`120 × 1m`, `96 × 15m`, `168 × 60m`), alarms, acknowledged archives, operational logs, and per-sensor ring buffers (`SensorHistoryStore`: 64 downsampled points per sensor) enforce strict memory bounds across multi-week fast-forward runs.

---

## Developer Workflow

### Prerequisites
- **Windows 11** (64-bit)
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[uv](https://docs.astral.sh/uv/)** or **Python 3.10+** (for schema validation and Markdown catalog generation)

### Validate Schemas, Presets & Chaos Firewall
Run after any change to `schemas/`, `docs/catalog/`, `data/`, or `BACKLOG.md`:
```powershell
# Regenerate data/{maps,events,wrenches}/ after editing docs/catalog/**/*.md
uv run --no-project tools/catalog-generator/generate_presets.py

# Validate all schemas, presets, 1:1 catalog parity, Chaos Firewall, and backlog pruning limit
uv run --no-project tools/schema-validator/validate.py
```

### Build & Run Tests
```powershell
# Build entire solution in Release mode (zero warnings, zero errors)
dotnet build WindPark.sln -c Release

# Run full core + UI test suites (xUnit + FsCheck property fuzzing + STA WPF tests)
dotnet test WindPark.sln -c Release --no-build
```

### Developer & QA CLI Flags
Pass flags after `--` when running from source (`dotnet run --project src/app/WindPark.App.csproj -- <flags>`):
- `-debug-ui`: Enables Debug and Test mode on startup (unlocks `Debug...` controls window and `[WP-...]` `Debug Tags` hover overlay).
- `--clean-start`: Resets `%LOCALAPPDATA%\WindPark\` saves and settings before startup for clean first-run QA.
- `--fixed-screen-size=WxH`: Forces an exact centered window size (for example, `--fixed-screen-size=1600x900`) without overwriting saved user window preferences.
- `--demo-mode` / `--capture-screenshots` / `--stress-test`: Dev-only read-only automation and 48-turbine profiling harnesses (excluded from player menus and release distributions).

---

## Further Reading

- [`docs/architecture/system-overview.md`](docs/architecture/system-overview.md): Detailed engine and 4-stage tick data-flow overview
- [`docs/architecture/chaos-visibility-contract.md`](docs/architecture/chaos-visibility-contract.md): Hidden Chaos Engine firewall contract
- [`docs/architecture/extension-guide.md`](docs/architecture/extension-guide.md): How to add turbine models, Markdown catalog specs, subsystems, engines, and SCADA views
- [`docs/ui/scada-design-system.md`](docs/ui/scada-design-system.md): Industrial Dark-Board SCADA visual and interaction design standards
- [`docs/adr/`](docs/adr/): Architectural Decision Records
