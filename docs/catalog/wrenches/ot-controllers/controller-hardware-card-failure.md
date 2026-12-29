---
specType: WRENCH
wrenchId: "controller-hardware-card-failure"
displayName: "Turbine I/O Controller Hardware Card Failure"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.8
cooldownGameDays: 14
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.025
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Permanent electronics failure on a turbine drivetrain I/O module card requiring physical field replacement."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-IO-DRVT"
  tier4SensorsAffected: ["ALL_CHILD_SENSORS_COMMS_LOSS"]
  nonSensorSignals: ["SYS-410 Tier-3 Controller Hardware Card Failure"]
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-153"
---

# Wrench: Turbine I/O Controller Hardware Card Failure

## 1. Summary & Operational Realism
An aging power-regulation capacitor or backplane transceiver fails permanently inside a turbine drivetrain I/O module (`{uid}-IO-DRVT`). Unlike transient soft hangs, remote **Watchdog Reset / Reboot** completes with `SYS-211` and the hardware fault persists until a crew completes physical field replacement.

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility -> t-XXX -> {uid}-IO-DRVT -> ALL_CHILD_SENSORS_COMMS_LOSS` (all drivetrain vibration, oil level, oil temp, and shaft telemetry on that module).
- **Map Modifiers:** Scaled by `legacyAgingWearRisk`. Never injected onto turbines with active LOTO.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `{uid}-IO-DRVT` enters `WATCHDOG_FAULT` in `ScadaSnapshot.SystemHealth` and `OtControllersWindow`. Every wired child Tier-4 sensor automatically cascades to `COMMS_LOSS`.
- **Alarms Emitted:** `SYS-410` (Tier-3 controller hardware card failure, `WARNING`, non-silenciable).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None. Remote reboot completes with `SYS-211` confirming the hardware fault persists. `Inspect` and `Test` work orders confirm status but do not clear permanent hardware faults.
- **Physical Dispatch (Required):** Dispatch `pw-ot-controller-service` targeting Tier-3 `CONTROLLER_SUBSYSTEM` `{uid}-IO-DRVT` to replace the failed card and restore telemetry.

## 5. Escalation & Event Chaining
Operating with blind drivetrain sensors removes early warning for gearbox oil leaks, bearing overheating, or high vibration until the I/O module is replaced.

## 6. Determinism & Verification Checklist
- Never targets LOTO-locked turbines; verifies `COMMS_LOSS` cascade, reboot persistence (`SYS-211`), non-clearing `Inspect`/`Test` jobs, and full clearing via `pw-ot-controller-service`.
