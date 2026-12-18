# WindPark Extension & Maintenance Guide

This guide explains how to extend WindPark without breaking existing engines, schemas, or UI screens.

## 1. Adding a New Turbine Model (Zero Code Changes)
1. Copy an existing preset under `data/turbines/` (e.g., `data/turbines/geared-dfig-3mw.json`).
2. Set a unique `modelId`, choose `archetype`, configure `enabledSubsystems` (omit `"drivetrainGearbox"` for `DIRECT_DRIVE_SYNCHRONOUS`), and supply `powerCurvePoints`.
3. Run `uv run tools/schema-validator/validate.py`.

## 2. Adding a New Chaos Fault or Multi-Layered Puzzle (Zero Code Changes)
1. Create a JSON file under `data/chaos-catalog/<rule-id>.json` conforming to `schemas/presets/chaos-rule.schema.json`.
2. Define `triggerConditions`, `hiddenRootCause` (`INTERNAL_ONLY`), `surfaceSymptom` (authentic SCADA alarm), at least one observable clue in `corroboratingClues[]`, and `resolutionCriteria`.
3. Reference the `ruleId` in any scenario's `enabledChaosRuleIds[]` under `data/scenarios/`.
4. Run `uv run tools/schema-validator/validate.py`.

## 3. Adding a New Turbine Subsystem Module
1. Update `schemas/domains/turbine.schema.json` and `schemas/presets/turbine-model.schema.json` in one focused commit.
2. Implement `ISubsystemModule` in a new folder under `src/engines/turbine-subsystems/subsystems/<new-subsystem>/`.
3. Register the module in `src/core/registry/` and add isolated unit tests under `tests/unit/turbine-subsystems/`.

## 4. Adding a New Simulation Engine (e.g., 6th Engine)
1. Add its `EngineId` to `schemas/common/units-and-ids.schema.json` and update `schemas/runtime/tick-contract.schema.json`.
2. Create `schemas/domains/<new-engine>.schema.json`.
3. Implement `ISimulationEngine` under `src/engines/<new-engine>/` (zero horizontal imports to sibling engines).
4. Register it in `src/core/registry/` and project any player-safe fields through `src/adapters/snapshot-projector/`.

## 5. Adding or Editing a SCADA Screen
1. Bind strictly to read-only fields in `schemas/runtime/scada-snapshot.schema.json`.
2. Emit operator actions only as typed commands matching `schemas/common/command-envelope.schema.json`.
3. Develop and verify visual density against static snapshots via `src/ui/mock-driver/` before connecting live ticks.
