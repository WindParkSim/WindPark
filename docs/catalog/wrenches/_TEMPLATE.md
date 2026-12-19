---
specType: WRENCH
wrenchId: "<kebab-case-id>"
displayName: "<Display Name>"
category: "<SENSORS_TELEMETRY | OT_CONTROLLERS | MECHANICAL_ELECTRICAL | WEATHER_PULSES | SECURITY_ACCESS | CREW_OPERATIONS>"
scope: "<UNIVERSAL | ONSHORE_ONLY | OFFSHORE_ONLY>"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 3
trigger:
  triggerKind: "<RANDOM_AMBIENT | WEATHER_CONDITION | CREW_FATIGUE_ROLL | EQUIPMENT_STATE>"
  baseDailyProbability: 0.08
  mapModifierKey: "<modifierKey or NONE>"
  conditionSummary: "<Concise deterministic predicate>"
targetSelection: "<RANDOM_ACTIVE_TURBINE | RANDOM_SENSOR | RANDOM_CONTROLLER | SITE_WIDE | BESS_OR_SUBSTATION | PERIMETER_ZONE | COMPLETING_WORK_ORDER>"
otHierarchyMapping:
  tier2HostTarget: "<e.g., t-XXX, bess-01, substation-main, fence-west>"
  tier3Controller: "<e.g., {uid}-plc-pitch, {uid}-io-nacelle-env, sub-rtu-xfmr>"
  tier4SensorsAffected: ["<sensor id pattern or ALL_CHILD_SENSORS_COMMS_LOSS>"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: [] # optional eventIds if ignored or unlucky roll
engineReadiness: "<SHIPPED_READY | PARTIAL_SHIPPED | PLANNED_GATE>"
backlogDependencies: []
---

# Wrench: <Display Name>

## 1. Summary & Operational Realism
Explain this everyday operational problem and how it makes the Wind Power Plant feel alive and unpredictable without overwhelming the player.

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** Exact Tier-2 host, Tier-3 supervised controller, and Tier-4 affected sensors (including `COMMS_LOSS` cascades if Tier-3).
- **Map Modifiers:** Explain whether probability is flat across all maps or scaled by a map modifier.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Exact readings, drift/spike/dropout behavior, or brief weather pulse.
- **Alarms Emitted:** Alarm code(s), severity, and whether 1X auto-slowdown triggers.

## 4. Operator Remediation Path
- **Quick / Remote Action:** Can **Reboot Sensor**, **Reboot PLC**, **Reset/Restart Unit**, or **Acknowledge/Silence** resolve it? What is the remote recovery probability vs. repeat recurrence?
- **Physical Dispatch (If Persistent):** Exact dispatch template (`pw-*`, `ec-*`, `es-*`) and whether LOTO is required.

## 5. Escalation & Event Chaining
Explain what happens if ignored (e.g., persistent repeat faults, hidden wear, false-alarm fines, or rolling into a full Event in `escalationChainsTo`).

## 6. Determinism & Verification Checklist
Seeded PRNG ownership, 4-tier audit compliance, and Chaos Firewall check.
