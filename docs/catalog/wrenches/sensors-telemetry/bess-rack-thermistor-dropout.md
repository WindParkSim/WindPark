---
specType: WRENCH
wrenchId: "bess-rack-thermistor-dropout"
displayName: "BESS Rack Cell-Temperature Thermistor Dropout"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.1
cooldownGameDays: 6
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.05
  mapModifierKey: "heatWaveRisk"
  conditionSummary: "One of the 4 BESS rack thermistor buses drops signal or reads flatline during thermal cycling."
targetSelection: "BESS_OR_SUBSTATION"
otHierarchyMapping:
  tier2HostTarget: "bess-01"
  tier3Controller: "bess-io-rack-1..4"
  tier4SensorsAffected: ["bess-rack-1..4-temp"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo:
  - "bess-thermal-runaway-cascade"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
  - "BL-040"
---

# Wrench: BESS Rack Cell-Temperature Thermistor Dropout

## 1. Summary & Operational Realism
One of the four containerized LFP BESS rack I/O thermistor channels (`bess-rack-1..4-temp`) drops out or reports a stale constant value (`BL-040` Phase 1). While a single-rack thermistor reboot often restores telemetry, running high-C arbitrage cycles with a blind rack temperature probe risks missing real cell overheating!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → bess-01 → bess-io-rack-X → bess-rack-X-temp`.
- **Map Modifiers:** Scaled by `heatWaveRisk` (elevated on Nevada and California).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Affected BESS rack temp freezes flat or reports `N/A` / `SOFT_GLITCH` in `WP-TAB-SENSORS` while sibling racks track live cycling heat normally.
- **Alarms Emitted:** `BESS-204` (Rack Cell Thermistor Signal Dropout, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Click **Reboot Sensor** in `SensorDetailWindow` (`65%` remote recovery rate).
- **Physical Dispatch (If Persistent):** Switch BESS PCS to `IDLE`, apply Electrical LOTO on `BES-001`, and dispatch `pw-sensor-service` (`\$3.2k`).

## 5. Escalation & Event Chaining
Continuing aggressive BESS charge/discharge while a rack thermistor is blind carries a `16%` escalation chance during hot weather into **`bess-thermal-runaway-cascade`**.

## 6. Determinism & Verification Checklist
- Strictly enforces BESS parent-component grouping (`bess-01 → bess-io-rack-X → sensor`) per `.agents/rules/ot-scada-hierarchy.md`.
