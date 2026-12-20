# WindPark Extension & Maintenance Guide

This guide explains how to extend WindPark without breaking existing engines, schemas, or UI screens.

## 1. Adding a New Turbine Model (Zero Code Changes)
1. Copy an existing preset under `data/turbines/` (for example, `data/turbines/geared-dfig-3mw.json`).
2. Set a unique `modelId`, choose `archetype`, declare the explicit `capabilities` block (cooling class, blade heaters, flexible rating/boost bounds, HWRT envelope, reactive/STATCOM tier, yaw backup battery, oil debris CMS, ambient operating envelope, and eligible retrofits), configure `enabledSubsystems` (omit `"drivetrainGearbox"` for `DIRECT_DRIVE_SYNCHRONOUS`), and supply `powerCurvePoints`.
3. `SensorCatalog` and `TurbineDetailWindow` automatically adapt installed 4-tier single-value sensors and control gating from `capabilities`.
4. Run `uv run --no-project tools/schema-validator/validate.py`.

## 2. Adding or Editing a Map, Event, or Wrench (Markdown-First Pipeline)
1. Author or edit the canonical Markdown spec with YAML frontmatter under `docs/catalog/maps/`, `docs/catalog/events/`, or `docs/catalog/wrenches/` (never hand-edit generated JSON under `data/{maps,events,wrenches}/`).
2. For Events and Wrenches, define `triggerConditions`, `hiddenRootCause` (`INTERNAL_ONLY`), observable SCADA symptoms/clues, map compatibility, and `resolutionCriteria`.
3. Regenerate runtime JSON presets:
   ```powershell
   uv run --no-project tools/catalog-generator/generate_presets.py
   ```
4. Validate 1:1 Markdown-to-JSON parity, schema conformance, and the Chaos Visibility Firewall:
   ```powershell
   uv run --no-project tools/schema-validator/validate.py
   ```

## 3. Adding a New Turbine Subsystem Module
1. Update `schemas/domains/turbine.schema.json` and `schemas/presets/turbine-model.schema.json` first.
2. Implement `ISubsystemModule` under `src/engines/turbine-subsystems/` and register any single-value sensors under a tracked Tier-3 controller in `SensorCatalog` / `ControllerModuleCatalog`.
3. Wire the module in `src/core/` and add deterministic unit and OT/SCADA hierarchy tests under `tests/`.

## 4. Adding a New Simulation Engine (e.g., 6th Engine)
1. Add its `EngineId` to `schemas/common/units-and-ids.schema.json` and update `schemas/runtime/tick-contract.schema.json`.
2. Create `schemas/domains/<new-engine>.schema.json`.
3. Implement `ISimulationEngine` under `src/engines/<new-engine>/` (zero horizontal imports to sibling engines).
4. Register it in `src/core/` and project any player-safe fields through `src/adapters/SnapshotProjector/`.

## 5. Adding or Editing a SCADA Screen or Dialog
1. Bind strictly to read-only fields in `ScadaSnapshot` (or operator session buffers in `ISimulationSessionHost`).
2. Dispatch state-changing actions exclusively as typed `CommandEnvelope` messages via `ISimulationSessionHost.SubmitCommand(...)`, using ViewModel-local immediate visual feedback without mutating engine state directly.
3. Follow the Dark-Board HMI color, button, DataGrid, and 3-row pinned-footer dialog standards in [`docs/ui/scada-design-system.md`](../ui/scada-design-system.md), attach `[WP-...]` `debug:DebugTag.Info` tags, and add ViewModel + STA WPF construction tests under `tests/WindPark.UI.Tests/`.
