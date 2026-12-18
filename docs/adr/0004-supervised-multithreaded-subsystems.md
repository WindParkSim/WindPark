# ADR-0004: Supervised Multi-Threaded Subsystems, Simulated Latency & Fault Isolation

- **Status:** Accepted
- **Date:** 2026-12-14

## Context

In a real utility-scale wind power station, turbine PLCs, Condition Monitoring Systems (CMS), met masts, BESS BMS/PCS controllers, protection relays, and SCADA servers operate independently over industrial networks with distinct polling/response latencies. When a single PLC or telemetry module fails or hangs, the rest of the wind farm does not halt—instead, SCADA flags a communications loss or watchdog fault for that specific subsystem.

WindPark requires:
1. **Multi-threaded independent execution** of engines and subsystems with clean, testable input/output contracts.
2. **Per-subsystem simulated latency** so telemetry, commands, and faults reflect realistic control-room timing (and scale cleanly under fast-forward).
3. **Bulkhead fault isolation** so an unhandled exception or timeout in a non-critical subsystem **never crashes the simulation**—it trips only that subsystem and surfaces as an authentic SCADA systems failure (`WATCHDOG_FAULT` / `COMMS_LOSS`), while **only Tier-0 Critical Kernel failures** halt/crash the application.
4. **Deterministic replayability** so multi-threaded execution still reproduces bugs identically given `(masterSeed, scenario, commandJournal)`.

## Decision

### 1. Three Criticality Tiers

| Tier | Enum | Examples | Failure Behavior |
| :--- | :--- | :--- | :--- |
| **Tier 0** | `TIER_0_KERNEL_CRITICAL` | Master Simulation Clock, Canonical State Store, Persistence Writer, SCADA UI Host | Unrecoverable fatal error — safely flushes crash log/recovery state and closes application. |
| **Tier 1** | `TIER_1_ENGINE_SUPERVISED` | Weather & Site, Turbine & Subsystems, Plant/BESS/Grid, Work/Fleet/Emergency, Chaos Engine | Isolated by `SubsystemSupervisor`. Exception or watchdog timeout trips module to `WATCHDOG_FAULT` / `COMMS_LOSS`, holds last known good state, emits `PLAYER_SCADA` alarm (except Chaos, which logs `DEV_DIAGNOSTIC_ONLY`), and attempts controlled recovery on operator reboot or next clean cycle. |
| **Tier 2** | `TIER_2_SUBSYSTEM_SUPERVISED` | Individual turbine `ISubsystemModule` workers (`rotorBladesPitch`, `drivetrainGearbox`, `generatorStator`, `brakingSpeed`, `yawTowerNacelle`, `converterElectrical`, `cmsAncillary`) | Isolated per-subsystem bulkhead. Failure marks only that subsystem offline/faulted in SCADA telemetry (`plcHeartbeatOk = false` / `COMMS_LOSS`) without stopping sibling subsystems or other turbines. |

### 2. Channel-Based I/O & Virtual-Clock Simulated Latency

- Every supervised module owns a typed **Input Mailbox** (`Channel<ModuleInputEnvelope>`) and **Output Mailbox** (`Channel<ModuleOutputEnvelope>`), allowing isolated unit tests to feed inputs directly and assert outputs without spinning up the full plant.
- Each module configures `SimulatedLatencyTicks` (integer `>= 0`). Outputs produced during tick `T` are stamped with `DeliverAtTick = T + SimulatedLatencyTicks` and held in a deterministic virtual-clock delay queue (never `Thread.Sleep`), ensuring latency scales smoothly at `1x`, `10x`, and `30x` fast-forward.

### 3. Deterministic Parallel Barrier Execution

- Inside Stage 3 of each tick, independent modules execute **concurrently on worker tasks/threads** over immutable read-only input snapshots and isolated per-module seeded PRNG substreams (`(masterSeed, moduleId, tick)`).
- The `SubsystemSupervisor` awaits completion within a per-module **Watchdog Timeout**. If a module throws an exception or exceeds its watchdog timeout:
  - The supervisor catches/isolates the fault, increments `consecutiveFaultCount`, marks `healthState = WATCHDOG_FAULT` (or `COMMS_LOSS` on timeout), and emits a standardized SCADA alarm (`SYS-901` / `SYS-902`) for player-visible modules.
- Valid outputs ready at `DeliverAtTick <= T` are sorted deterministically by `(moduleId, sequenceId)` before patching the Canonical State Store.

### 4. Chaos Engine Isolation Rule

- If `CHAOS_ENGINE` experiences an internal software fault, the supervisor isolates it and records a `DEV_DIAGNOSTIC_ONLY` trace—it **never** leaks a "Chaos Engine offline" alarm into player SCADA telemetry.

## Consequences

- **Positive:** Real multi-core concurrency, genuine SCADA comms/watchdog failure realism, trivial single-subsystem unit testing via input/output envelopes, and 100% deterministic headless replay.
- **Trade-off:** Watchdog timeouts triggered by host CPU starvation can cause non-deterministic trips during real-time play; headless replay mode supports disabling wall-clock watchdog cancellation (or using explicit fault-injection hooks) so deterministic regression tests never flake on slow CI runners.
