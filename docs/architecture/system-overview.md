# WindPark System Overview

WindPark models a utility-scale US wind power plant as a **decoupled, deterministic 5-engine simulation** behind a **non-3D Windows 11 SCADA dashboard**.

## 4-Stage Core Tick Loop

Every simulation tick executes four logical stages in fixed order (`schemas/runtime/tick-contract.schema.json`):

1. **Stage 1 (Observe Conditions & Telemetry):** Snapshot live site wind regimes, wakes, hazards, capability-driven turbine subsystem telemetry, BESS SoC/SoH, POI export/import, cash balance, and prioritized alarms.
2. **Stage 2 (Decide & Dispatch Controls):** Drain validated operator and PPC/EMS commands from the Command Queue (auxiliary/black-start bus, unit spin-down/restart/derate/boost/HWRT/STATCOM/LOTO/PLC reboot, Plant Emergency Shutdown V2, 4-tier CMMS work orders, capital construction and repowering, OEM retrofits, compliance inspections, and 911/USCG emergency dispatch).
3. **Stage 3 (Simulate Physics, Wear & Grid Settlement):** Execute the 5 discrete engines in deterministic order:
   1. `WEATHER_SITE`: Regional wind regimes, gusts, shear, directional wakes, 4-season ambient temperature curves, icing/smoke/flood hazards, and road or marine access gates.
   2. `CHAOS_ENGINE` *(hidden)*: Workload pacing, map opening hold windows (`chaosHoldDays`), latent maintenance defect activation, and cross-system causal fault injection.
   3. `TURBINE_SUBSYSTEMS`: Operational state machine, capability-driven OEM power curves, pluggable `ISubsystemModule` wear/faults, 4-tier per-turbine sensor lifecycles, and environmental overrides/retrofits.
   4. `WORK_FLEET_EMERGENCY`: 4-tier Master/Child CMMS work-order progress, plain-English blocker diagnostics (`WorkOrderStatusReason`), LOTO/weather/crane gates, crew stamina and mandatory rest, 7-area post-emergency safety inspections, and emergency agency response.
   5. `PLANT_BESS_GRID`: PPC/EMS/BMS/PCS control, dynamic MV collector feeders (`FDR-001`..`FDR-008`), modular BESS racks (`BES-001`), 125 V DC UPS/ATS/backup diesel failover (`SUB-001`), 8-step Plant Emergency Shutdown coordination, seasonal power markets, POI curtailment, and revenue/OpEx/Lost-MWh settlement.
4. **Stage 4 (Review & Adapt Metrics):** Append bounded multi-resolution historian samples (`1m`, `15m`, `60m`), update session buffers (alarms, operational log, financial ledger, watchlist, custom `USR-*` alerts, and custom inspection trackers), compute KPIs, and emit a Chaos-firewalled `ScadaSnapshot` to the UI.

## Strict Decoupling Rules

- Engines communicate **only** via canonical State Store slices and typed Event Bus messages, never via direct horizontal imports.
- Every physical sensor obeys the 4-tier chain (**Facility -> Asset/Location -> Tracked OT Controller -> Single-Value Physical Sensor**), with controller `COMMS_LOSS` cascading authentically to child sensors.
- Routine daily housekeeping and shift handoffs run automatically in the background so player attention stays on high-leverage supervisory, scheduling, emergency, and financial decisions.
- Geotechnical foundation engineering, raw OT wire protocols (IEC 61850 / DNP3 / Modbus), and regulatory filing paperwork remain background data presets rather than per-tick UI clutter.
