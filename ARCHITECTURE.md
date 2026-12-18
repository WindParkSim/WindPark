# WindPark — Technical Architecture & Developer Guide

This document contains the technical architecture, repository layout, contract-first schema workflow, build/test commands, and engineering invariants for **WindPark**. For player-facing highlights and playtesting setup, see [`README.md`](README.md).

---

## Technology Stack

- **Runtime & Language:** C# / **.NET 10 (LTS)**
- **Desktop UI:** **WPF** (`net10.0-windows`) with custom dark SCADA theme (`src/ui/Theme/ScadaTheme.xaml`), live canvas renderers, and MVVM ViewModels
- **Contracts & Validation:** JSON Schema Draft 2020-12 (`schemas/`) validated by a zero-dependency Python validator (`tools/schema-validator/validate.py`)
- **Testing:** xUnit (`tests/WindPark.Tests.csproj`) covering contract invariants, determinism, subsystem fault isolation, LOTO safety, modular dispatch, and sensor lifecycles

See [`docs/adr/0003-windows-11-tech-stack.md`](docs/adr/0003-windows-11-tech-stack.md) and [`docs/adr/0004-supervised-multithreaded-subsystems.md`](docs/adr/0004-supervised-multithreaded-subsystems.md) for stack and concurrency rationale.

---

## Repository Structure

| Path | Responsibility |
| :--- | :--- |
| `README.md` | Player/playtester overview, feature highlights, roadmap, and quickstart instructions. |
| `BACKLOG.md` | Canonical product backlog & roadmap (MVP, Critical, High, Medium, Low) maintained every session. |
| `ARCHITECTURE.md` | Technical architecture, dependency rules, and developer workflows (this file). |
| `schemas/` | Canonical JSON Schema (Draft 2020-12) contracts (`common/`, `domains/`, `runtime/`, `presets/`). |
| `data/` | Declarative, data-driven presets (turbine models, sites, dispatch catalog, Chaos causal rules, scenarios). |
| `docs/` | Architecture guides, Chaos visibility contract, extension guide, ADRs, SCADA UI design system, and screenshots (`docs/images/`). |
| `src/contracts/` | Shared immutable domain states, enums, command/event envelopes, pricing policies, and sensor catalogs. |
| `src/core/` | Simulation orchestrator, 4-stage tick loop, isolated per-engine seeded PRNG substreams, and supervision. |
| `src/engines/` | 5 completely decoupled simulation engines (`weather-site/`, `turbine-subsystems/`, `plant-bess-grid/`, `work-fleet-emergency/`, `chaos-engine/`). |
| `src/adapters/` | Command router, Chaos-firewalled snapshot projector, SCADA sensor status builder, compact sensor history store, and live session host. |
| `src/ui/` | Windows 11 WPF SCADA views, dialogs, renderers, themes, debug tag helpers, and ViewModels. |
| `src/app/` | Windows 11 desktop application host (`WindPark.App.csproj`) and CLI launch option parser. |
| `tests/` | Contract, determinism, Chaos firewall, subsystem fault isolation, weather, LOTO, dispatch, and sensor lifecycle tests. |
| `tools/` | Zero-dependency schema & preset validator (`tools/schema-validator/validate.py`). |

---

## Core Architecture & Non-Negotiable Invariants

### 1. Four-Stage Deterministic Core Loop
Every simulation tick runs in a fixed, deterministic order:
1. **Stage 1 (`WEATHER_SITE`)** — Diurnal wind corridors, gusts, wake velocity deficits, forecasts, rain/flood/ice hazards, road access, and site environmental sensor wear.
2. **Stage 2 (`TURBINE_SUBSYSTEMS`)** — Multi-threaded isolated subsystem evaluation across each turbine (`ISubsystemModule` watchdogs), operational states, power generation, oil/component wear, compliance cycles, and per-turbine sensor lifecycles.
3. **Stage 3 (`PLANT_BESS_GRID` & `WORK_FLEET_EMERGENCY`)** — Electrical asset isolation & LOTO (`bess-01`, `feeder-a`, `feeder-b`, `substation-main`), POI revenue & cost/fine settlement, modular dispatch scheduling, crew fatigue lockouts, emergency routing, and false-dispatch penalty tracking.
4. **Stage 4 (`CHAOS_ENGINE`)** — Hidden pacing director, latent maintenance defects, and multi-layered cross-system causal fault graphs.

### 2. Strict Unidirectional Dependency Flow (Zero Cross-Engine Imports)
```text
src/ui/          --> src/adapters/, src/contracts/
src/app/         --> src/ui/, src/adapters/, src/core/, src/engines/, src/contracts/
src/adapters/    --> src/core/, src/contracts/
src/engines/*    --> src/contracts/   (ONLY — zero imports from sibling engines, UI, or persistence)
src/core/        --> src/contracts/
```
Engines communicate exclusively via immutable `SimulationWorldState` snapshots, typed `CommandEnvelope` queues, and typed `EventEnvelope` messages on the Event Bus.

### 3. Supervised Fault Isolation
Subsystems and engines run under explicit criticality tiers (`TIER_0_KERNEL_CRITICAL`, `TIER_1_ENGINE_SUPERVISED`, `TIER_2_SUBSYSTEM_ISOLATED`). Faults or timeouts in Tier 1/2 modules surface authentically in the SCADA console (comms loss / watchdog fault) without crashing the simulation.

### 4. Hidden Chaos Visibility Firewall
- `src/engines/chaos-engine/` owns `ChaosInternalState`.
- `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs` strictly strips all `chaosInternal*`, `trueRootCause`, `causalGraphId`, and `pacingBudget` fields before producing any `ScadaSnapshot`.
- Players diagnose multi-layered issues strictly through authentic SCADA telemetry, weather/maintenance clues, and field inspections.

### 5. Deterministic Seeded PRNG & Bounded Buffers
- All randomness flows through `(masterSeed, engineId, tick)` PRNG substreams from `src/core/`.
- Historian charts, alarms, acknowledged alarm archives, operational logs, and per-sensor telemetry ring buffers (`SensorHistoryStore`: 64 downsampled points per sensor) enforce strict memory bounds for multi-week fast-forward stability.

---

## Developer Workflow

### Prerequisites
- **Windows 11**
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[uv](https://docs.astral.sh/uv/)** or **Python 3.10+** (for schema & preset validation)

### Validate Schemas, Presets & Chaos Firewall
Run after any change to `schemas/` or `data/`:
```powershell
uv run --no-project tools/schema-validator/validate.py
```

### Build & Run Tests
```powershell
# Run full unit, integration, determinism, and Chaos firewall test suite
dotnet test tests/WindPark.Tests.csproj

# Build the desktop SCADA application
dotnet build src/app/WindPark.App.csproj
```

### Run With Debug Inspection Mode
Launch with `--debug-tags` (or `-d` / `--debug`) to enable `[WP-...]` hover tooltips on every UI element and reveal the **Debug Controls** tab for manually triggering weather events, turbine faults, and watchdog failures:
```powershell
dotnet run --project src/app/WindPark.App.csproj -- --debug-tags
```

---

## Further Reading

- [`docs/architecture/system-overview.md`](docs/architecture/system-overview.md) — Detailed engine and data-flow overview
- [`docs/architecture/chaos-visibility-contract.md`](docs/architecture/chaos-visibility-contract.md) — Hidden Chaos Engine firewall contract
- [`docs/architecture/extension-guide.md`](docs/architecture/extension-guide.md) — How to add turbine models, dispatch templates, locations, and scenarios
- [`docs/ui/scada-design-system.md`](docs/ui/scada-design-system.md) — Industrial SCADA visual design guidelines
- [`docs/adr/`](docs/adr/) — Architectural Decision Records
