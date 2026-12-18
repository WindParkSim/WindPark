---
specType: WRENCH
wrenchId: "aviation-beacon-strobe-burnout"
displayName: "FAA Nacelle Aviation Obstruction Strobe Burnout"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.6
cooldownGameDays: 10
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.04
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Nacelle red/white LED obstruction beacon burns out (natural ~300-day lifespan or lightning surge)."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-nacelle-env"
  tier4SensorsAffected: ["{uid}-avia-lgt"]
  nonSensorSignals: ["48-Hour FAA/USCG Lighting Repair Grace Window"]
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo:
  - "faa-compliance-audit-sweep"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-033"
---

# Wrench: FAA Nacelle Aviation Obstruction Strobe Burnout

## 1. Summary & Operational Realism
Every tall turbine carries synchronized red/white aviation obstruction strobes (`{uid}-avia-lgt`, `BL-033`). When a strobe module burns out, generation is 100% unaffected—**but federal aviation rules start a strict 48-hour repair grace clock**! Serviced within 48 hours via `pw-sensor-service`, it's zero penalty; ignored past 48 hours, it triggers an automatic regulatory aviation fine (`\$8,500`) and flags the park during `faa-compliance-audit-sweep`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-nacelle-env → {uid}-avia-lgt`.
- **Map Modifiers:** Scaled by `legacyAgingWearRisk` (on Virginia Offshore, serves as dual marine/aviation obstruction beacon).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `{uid}-avia-lgt` enters `FAULTED` state in `WP-TAB-SENSORS`; turbine continues generating normally.
- **Alarms Emitted:** `AVIA-201` (Aviation Obstruction Strobe Failure — 48h FAA Repair Window Active, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None (physical LED/power-supply burnout).
- **Physical Dispatch:** Dispatch `pw-sensor-service` (`\$3.2k`, Park + LOTO on `t-XXX`) within 48 simulated hours.

## 5. Escalation & Event Chaining
Exceeding the 48-hour grace period levies an automatic `\$8,500` FAA fine and increases citation severity if `faa-compliance-audit-sweep` occurs while unlit.

## 6. Determinism & Verification Checklist
- Deterministic 48-hour (`2,880`-tick) grace countdown persisted cleanly in `SaveGameDocument` (`BL-033`).
