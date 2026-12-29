---
specType: WRENCH
wrenchId: "yaw-cable-twist-limit-hang"
displayName: "Down-Tower Yaw Cable-Twist Limit Switch Hang"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 6
trigger:
  triggerKind: "EQUIPMENT_STATE"
  baseDailyProbability: 0.05
  mapModifierKey: "windShearTurbulenceRisk"
  conditionSummary: "Turbine hits +/- 2.5 cable-twist turns during shifting wind and limit switch hangs during automatic untwist cycle (BL-030)."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-PLC-YAWN"
  tier4SensorsAffected: ["{uid}-YAW-TWIST"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo:
  - "yaw-brake-drag-heat-cascade"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-030"
---

# Wrench: Down-Tower Yaw Cable-Twist Limit Switch Hang

## 1. Summary & Operational Realism
When wind direction rotates over several days, heavy down-tower power cables coil inside the tower (`BL-030`). Normally the PLC pauses generation for ~15 minutes to unwind cleanly (`YAW_CABLE_UNTWIST`). Occasionally a sticky mechanical twist-counter cam hangs mid-untwist, leaving the turbine stuck offline in `YAW_UNTWIST_FAULT` until the operator issues **`Untwist Now` (`COMMAND_YAW_UNTWIST`) / Reboot Yaw PLC** or dispatches `pw-yaw-nacelle-service`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-plc-yaw → {uid}-yaw-twist`.
- **Map Modifiers:** Scaled by `windShearTurbulenceRisk` and wind-reversal events (`dry-santa-ana-wind-event`, `sudden-wind-direction-veer`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Turbine stalls in `YAW_CABLE_UNTWIST` / `FAULTED` with `CableTwistTurns >= 2.8`; nacelle stops tracking wind direction.
- **Alarms Emitted:** `YAW-301` (Down-Tower Cable Twist Limit Switch Hang, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Trigger **`Untwist Now`** (`COMMAND_YAW_UNTWIST`) or **Reboot Yaw PLC** (`75%` remote recovery).
- **Physical Dispatch (If Persistent):** Park + LOTO and dispatch `pw-yaw-nacelle-service` (`\$9.2k`) to re-index the twist cam and inspect cable loop.

## 5. Escalation & Event Chaining
Ignoring stuck yaw twist or forcing repeated manual slews stresses yaw calipers, carrying a `12%` chance to chain into **`yaw-brake-drag-heat-cascade`**.

## 6. Determinism & Verification Checklist
- Uses canonical `TurbineOperationalState.YAW_CABLE_UNTWIST` & `CommandType.COMMAND_YAW_UNTWIST` (`BL-030`).
