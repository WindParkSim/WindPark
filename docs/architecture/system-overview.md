# WindPark System Overview

WindPark models a utility-scale US wind turbine generating station as a **decoupled, deterministic 5-engine simulation** behind a **non-3D Windows 11 SCADA dashboard**.

## 4-Stage Core Tick Loop

Every simulation tick executes four logical stages in fixed order (`schemas/runtime/tick-contract.schema.json`):

1. **Stage 1 — Observe Conditions & Telemetry:** Snapshot live site wind/wakes/hazards, turbine subsystem telemetry, BESS SoC/SoH, POI export, cash balance, and prioritized alarms.
2. **Stage 2 — Decide & Dispatch Controls:** Drain validated operator and PPC/EMS commands from the Command Queue (plant posture, auxiliary/black-start bus, unit derates/parks/reboots/fire suppression, work orders, specialists, inspections, and EMS/Fire/Police dispatch).
3. **Stage 3 — Simulate Physics, Wear & Grid Settlement:** Execute the 5 discrete engines in deterministic order:
   1. `WEATHER_SITE` — Wind, gusts, shear, wakes, icing, hazards, road/crane access.
   2. `CHAOS_ENGINE` *(hidden)* — Workload pacing, latent maintenance defect activation, cross-system causal fault injection.
   3. `TURBINE_SUBSYSTEMS` — Operational state machine, power curve, and pluggable subsystem wear/faults.
   4. `WORK_FLEET_EMERGENCY` — Work-order progress, LOTO/weather/crane gates, workforce fatigue, specialists, inspections, emergency response.
   5. `PLANT_BESS_GRID` — PPC/EMS/BMS/PCS control, collector/substation load, black-start diesel/BESS bus, POI/PCC revenue, OpEx, and lost-MWh attribution.
4. **Stage 4 — Review & Adapt Metrics:** Append bounded historian samples, compute KPIs (availability, capacity factor, lost-MWh breakdown), and emit a Chaos-firewalled `ScadaSnapshot` to the UI.

## Strict Decoupling Rules

- Engines communicate **only** via canonical State Store slices and typed Event Bus messages—never direct imports.
- Routine daily housekeeping and shift handoffs run automatically in the background so player attention stays on high-leverage supervisory, scheduling, emergency, and financial decisions.
- Geotechnical foundation engineering, raw OT wire protocols (IEC 61850 / DNP3 / Modbus), and regulatory filing paperwork remain background scenario presets rather than per-tick UI clutter.
