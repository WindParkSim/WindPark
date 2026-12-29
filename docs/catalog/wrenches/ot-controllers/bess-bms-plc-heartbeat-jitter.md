---
specType: WRENCH
wrenchId: "bess-bms-plc-heartbeat-jitter"
displayName: "BESS BMS Master PLC Heartbeat Jitter & Auto-Idle"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.3
cooldownGameDays: 8
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.04
  mapModifierKey: "heatWaveRisk"
  conditionSummary: "CAN-bus packet jitter between BESS rack I/O and master BMS PLC forces precautionary PCS idle."
targetSelection: "BESS_OR_SUBSTATION"
otHierarchyMapping:
  tier2HostTarget: "bess-01"
  tier3Controller: "BES-001-PLC-BMS"
  tier4SensorsAffected: ["ALL_CHILD_SENSORS_COMMS_LOSS"]
  nonSensorSignals: ["SYS-206 BESS BMS PLC Heartbeat Timeout — PCS Forced Idle"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
  - "BL-042"
---

# Wrench: BESS BMS Master PLC Heartbeat Jitter & Auto-Idle

## 1. Summary & Operational Realism
High-voltage LFP BESS yards enforce strict sub-second heartbeat supervision between the Battery Management System (`bess-plc-bms`) and the Power Conversion System (`bess-plc-pcs`). When a noisy CAN-bus packet burst drops `bess-plc-bms` into `DEGRADED` / `COMMS_LOSS`, the PCS safely forces itself to **`IDLE`** (blocking `AUTO_PLANT_BALANCE` / arbitrage discharge per `BL-042` safety rules) until the operator reboots the BMS controller!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → bess-01 → bess-plc-bms → ALL_CHILD_SENSORS_COMMS_LOSS` (bank DC voltage/current & BMS status).
- **Map Modifiers:** Slightly elevated under hot BESS cabinet temps (`heatWaveRisk`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** BESS immediately drops from `CHARGE` / `DISCHARGE` / `AUTO` into safe `IDLE`; `[bess-plc-bms • COMMS_LOSS]` badge highlights in `BessGridControlWindow` / `SystemHealth`; child BMS sensors display `COMMS LOSS`.
- **Alarms Emitted:** `SYS-206` (BESS BMS Heartbeat Lost — PCS Inhibited to IDLE, `WARNING`, non-silenciable).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Trigger remote **Reboot Controller** on `bess-plc-bms` (`85%` instant recovery), then re-enable desired PCS mode.
- **Physical Dispatch (If Persistent):** Apply Electrical LOTO on `BES-001` and dispatch `ec-bess-oem-service` (or `pw-sensor-service` for comms harness).

## 5. Escalation & Event Chaining
Zero fire hazard (fail-safe idle), but pauses evening peak arbitrage (`BL-005`) and disables `BESS_ISLANDED_PCS` black-start readiness until cleared!

## 6. Determinism & Verification Checklist
- Directly tests `BL-042` safety interlock (automatic discharge inhibited whenever `bess-plc-bms` is unhealthy).
