---
specType: WRENCH
wrenchId: "substation-rtu-polling-timeout"
displayName: "Substation Auxiliary RTU Polling Timeout"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 8
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.04
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Serial/DNP3 polling buffer lockup on substation auxiliary RTU (sub-rtu-aux)."
targetSelection: "BESS_OR_SUBSTATION"
otHierarchyMapping:
  tier2HostTarget: "substation-main"
  tier3Controller: "SUB-001-RTU-AUX"
  tier4SensorsAffected: ["ALL_CHILD_SENSORS_COMMS_LOSS"]
  nonSensorSignals: ["SYS-207 Substation Aux RTU Polling Timeout"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Substation Auxiliary RTU Polling Timeout

## 1. Summary & Operational Realism
The substation auxiliary station-service RTU (`sub-rtu-aux`) hangs its DNP3 polling queue (`SupervisionHealthState.COMMS_LOSS`). Generation continues uninterrupted, **but SCADA loses live visibility into the 125 V DC Station Battery Bus, Black-Start Diesel Fuel level, and Substation Control House tamper switches** until the operator reboots `sub-rtu-aux`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → substation-main → sub-rtu-aux → ALL_CHILD_SENSORS_COMMS_LOSS` (`sub-dc-bus-125v`, `sub-diesel-fuel`, substation cabinet tamper).
- **Map Modifiers:** Scaled by `legacyAgingWearRisk`.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `[sub-rtu-aux • COMMS_LOSS]` highlights in `SystemHealth` / `BessGridControlWindow`; child aux sensors show `COMMS LOSS` simultaneously.
- **Alarms Emitted:** `SYS-207` (Substation Auxiliary RTU Polling Timeout, `WARNING`, non-silenciable).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Trigger remote **Reboot Controller** on `sub-rtu-aux` (`85%` immediate recovery).
- **Physical Dispatch (If Persistent):** Dispatch `pw-sensor-service` (Electrical LOTO on `SUB-001` NOT needed for aux RTU panel reset, or standard `SUB-001` service) to replace faulty comms board.

## 5. Escalation & Event Chaining
Leaving `sub-rtu-aux` blind creates serious operational risk if a `utility-psps-blackout` or `regional-grid-blackout` hits while you can't see 125 V UPS voltage or diesel fuel reserves!

## 6. Determinism & Verification Checklist
- Full 4-tier `COMMS_LOSS` cascade compliance verified by `Wave1DiagnosticsAndSensorsTests`.
