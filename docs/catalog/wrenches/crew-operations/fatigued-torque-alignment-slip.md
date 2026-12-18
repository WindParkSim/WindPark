---
specType: WRENCH
wrenchId: "fatigued-torque-alignment-slip"
displayName: "Fatigued Maintenance Latent Torque / Alignment Defect"
category: "CREW_OPERATIONS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.5
cooldownGameDays: 7
trigger:
  triggerKind: "CREW_FATIGUE_ROLL"
  baseDailyProbability: 0.0
  mapModifierKey: "NONE"
  conditionSummary: "Strictly 0% when crew stamina > 20%; follows exact BL-044 curve (2% at 20% -> 25% at 0% stamina) on mechanical/drivetrain/yaw work completion."
targetSelection: "COMPLETING_WORK_ORDER"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-rtu-cms"
  tier4SensorsAffected: ["{uid}-vib-main", "{uid}-gbx-temp"]
  nonSensorSignals: ["Qualitative Follow-Up Inspection Clue (Misaligned Coupling Shims)"]
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-044"
---

# Wrench: Fatigued Maintenance Latent Torque / Alignment Defect

## 1. Summary & Operational Realism
Directly implements WindPark's `BL-006` + `BL-044` human-factors contract (`LatentMaintenanceDefectType.IMPROPER_TORQUE_ALIGNMENT`): **well-rested crews (`> 20%` stamina) have strictly `0%` error risk**, whereas pushing exhausted plant crews or external contractors (`<= 20%` stamina) rolls the exact `BL-044` failure curve (`2%` at `20%` → `25%` at `0%`) to seed a hidden coupling misalignment or under-torqued fastener! Everything looks fine in light wind—then 1–4 days later under high wind load (`surfaceUnderLoadRatio >= 0.75`), vibration spikes and trips the unit!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-rtu-cms → {uid}-vib-main, {uid}-gbx-temp`.
- **Map Modifiers:** Universal across all 7 maps (`1.0×` — governed 100% by operator crew-rest discipline!).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Silent immediately after work completion (`INTERNAL_ONLY` `LatentMaintenanceDefect`); surfaces days later ONLY when turbine exceeds `75%` rated load, spiking `{uid}-vib-main` and bearing temp.
- **Alarms Emitted:** `VIB-302` (High-Load Drivetrain Alignment / Coupling Vibration Trip, `CRITICAL`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Derating unit below `65%` temporarily avoids tripping while scheduling repair, but remote reboot cannot fix physical misalignment.
- **Physical Dispatch:** Park + LOTO on `t-XXX` and dispatch a **rested** crew (`pw-gearbox-oil-service` or `pw-generator-service` matching the origin subsystem) to re-laser-align and re-torque the coupling!

## 5. Escalation & Event Chaining
Running repeatedly into `VIB-302` trips accelerates real gearbox/bearing wear `3×`; proactively resting crews via 24-hour `CREW_REST` keeps probability strictly `0%`.

## 6. Determinism & Verification Checklist
- Strictly enforces `0%` defect rate above `20%` crew stamina (`BL-044`/`BL-006`); defect record stays `INTERNAL_ONLY` inside `ChaosInternalState` until physically manifested.
