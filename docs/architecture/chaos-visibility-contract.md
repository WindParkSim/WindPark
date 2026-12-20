# Chaos Engine Visibility Firewall Contract

The **Hidden Chaos Engine** (`src/engines/chaos-engine/`) is the 5th simulation engine. Its job is to balance calm operations against realistic diagnostic challenges, including direct component faults, rushed/low-stamina maintenance latent defects, and **multi-layered cross-system root causes**.

## Hard Firewall Rules

1. **Never Visible in Player UI:**
   - There is no "Chaos meter," pacing slider, `chaosHoldDays` countdown, or `trueRootCause` label anywhere in `src/ui/`.
   - `schemas/runtime/scada-snapshot.schema.json` enforces `"additionalProperties": false` and omits `chaosInternal`.
   - Map opening hold windows (`chaosHoldDays`), California Day-1 triggers (`dayOneTrigger`), hidden wear/failure curves, and `publicSentimentScore` remain strictly `INTERNAL_ONLY`.
2. **Command Prohibition:**
   - `schemas/common/command-envelope.schema.json` forbids `targetEngine == "CHAOS_ENGINE"`.
3. **Event Visibility Tagging:**
   - Every event in `schemas/common/event-envelope.schema.json` carries a `visibility` tag (`PLAYER_SCADA`, `INTERNAL_BUS_ONLY`, `DEV_DIAGNOSTIC_ONLY`).
   - `CHAOS_ENGINE` emits only `INTERNAL_BUS_ONLY` triggers (consumed by operational engines to surface authentic subsystem alarms) and `DEV_DIAGNOSTIC_ONLY` traces (captured exclusively by headless/dev diagnostics when `-debug-ui` is explicitly active).
4. **Fair Diagnostic Solvability:**
   - Every Event and Wrench authored under `docs/catalog/{events,wrenches}/` (and generated to `data/{events,wrenches}/`) MUST surface observable telemetry clues across engines (for example, active rainfall, `nacelleMoistureAlert`, and recurring `ELEC-402` despite controller reboot) so players can diagnose and dispatch the right targeted work order (`NACELLE_HOUSING_SEAL`).
5. **Automated Enforcement:**
   - `tools/schema-validator/validate.py` statically verifies that `scada-snapshot.schema.json` never references `chaos-engine.schema.json` or exposes any `chaosInternal*`, `trueRootCause`, or `pacingBudget` property.
   - Automated contract and integration tests under `tests/` verify the same invariant dynamically on serialized runtime snapshots and operator views (including the Inspections tracker and Plant Dashboards).
