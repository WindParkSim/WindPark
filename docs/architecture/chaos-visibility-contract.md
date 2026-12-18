# Chaos Engine Visibility Firewall Contract

The **Hidden Chaos Engine** (`src/engines/chaos-engine/`) is the 5th simulation engine. Its job is to balance calm operations against realistic diagnostic challenges—including direct component faults, rushed/high-fatigue maintenance latent defects, and **multi-layered cross-system root causes**.

## Hard Firewall Rules

1. **Never Visible in Player UI:**
   - There is no "Chaos meter," pacing slider, or `trueRootCause` label anywhere in `src/ui/`.
   - `schemas/runtime/scada-snapshot.schema.json` enforces `"additionalProperties": false` and omits `chaosInternal`.
2. **Command Prohibition:**
   - `schemas/common/command-envelope.schema.json` forbids `targetEngine == "CHAOS_ENGINE"`.
3. **Event Visibility Tagging:**
   - Every event in `schemas/common/event-envelope.schema.json` carries a `visibility` tag (`PLAYER_SCADA`, `INTERNAL_BUS_ONLY`, `DEV_DIAGNOSTIC_ONLY`).
   - `CHAOS_ENGINE` emits only `INTERNAL_BUS_ONLY` triggers (consumed by `TURBINE_SUBSYSTEMS` / `PLANT_BESS_GRID` to surface authentic subsystem alarms) and `DEV_DIAGNOSTIC_ONLY` traces (captured exclusively by `src/headless/diagnostics/`).
4. **Fair Diagnostic Solvability:**
   - Every rule under `data/chaos-catalog/` MUST provide observable `corroboratingClues[]` across engines (e.g., active rainfall + `nacelleMoistureAlert` + recurring `ELEC-402` despite controller reboot) so players can diagnose and dispatch the right targeted work order (`NACELLE_HOUSING_SEAL`).
5. **Automated Enforcement:**
   - `tools/schema-validator/validate.py` verifies statically that `scada-snapshot.schema.json` never references `chaos-engine.schema.json` or exposes any `chaosInternal*` / `trueRootCause` property.
   - Phase 2+ contract tests (`tests/contracts/`) verify the same invariant dynamically on serialized runtime snapshots.
