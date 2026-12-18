# ADR-0002: Five-Engine Decoupled Event-Bus Architecture & Hidden Chaos Firewall

- **Status:** Accepted
- **Date:** 2026-12-14

## Context

WindPark simulates tightly interacting real-world domains (weather/wakes, turbine physics & wear, BoP/BESS/grid settlement, work orders/LOTO/emergencies, and hidden multi-layered operational faults). Direct object references between engines would quickly create spaghetti coupling, making it hard to troubleshoot faults, swap models, or test subsystems in isolation.

Additionally, the 5th engine (**Chaos Engine**) must challenge the player with multi-layered cross-system faults (such as a nacelle housing seal leak during rain triggering an electrical ground fault) without ever exposing a "Chaos meter" or hidden root-cause labels in the player UI.

## Decision

1. Partition simulation logic into **five discrete engines** under `src/engines/`, each implementing a uniform `ISimulationEngine` contract:
   1. `weather-site`
   2. `turbine-subsystems` (internally composed of pluggable `ISubsystemModule` units)
   3. `plant-bess-grid`
   4. `work-fleet-emergency`
   5. `chaos-engine` (internal/hidden)
2. Prohibit direct horizontal imports between engines. All coordination flows through `src/core/store/` (Canonical State Store) and `src/core/bus/` (Typed Command Queue & Event Bus) orchestrated deterministically by `src/core/orchestrator/` across the 4-stage loop.
3. Enforce a **Chaos Visibility Firewall** inside `src/adapters/snapshot-projector/`: UI views consume only `ScadaSnapshot` objects conforming to `schemas/runtime/scada-snapshot.schema.json`, which structurally excludes all hidden Chaos internal fields while still writing dev-only traces to `src/headless/diagnostics/`.

## Consequences

- **Positive:** Any engine or turbine subsystem can be unit-tested, mocked, split, or replaced independently; bugs replay deterministically from seed + command log; Chaos puzzles remain genuinely unspoiled in UI code.
- **Trade-off:** Requires explicit event/command contracts for cross-engine interactions rather than ad-hoc method calls.
