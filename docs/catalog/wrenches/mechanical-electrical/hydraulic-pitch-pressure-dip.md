---
specType: WRENCH
wrenchId: "hydraulic-pitch-pressure-dip"
displayName: "Pitch Hydraulic Pressure Dip & Accumulator Seep"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.2
cooldownGameDays: 4
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.08
  mapModifierKey: "windShearTurbulenceRisk"
  conditionSummary: "Industry #1 highest-frequency turbine fault (BL-031): transient hydraulic pitch pressure dip under heavy gust cycling or Aggressive Over-Boost."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-plc-pitch"
  tier4SensorsAffected: ["{uid}-pitch-backup-v", "{uid}-pitch-enc"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo:
  - "pitch-backup-overspeed-crisis"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-031"
---

# Wrench: Pitch Hydraulic Pressure Dip & Accumulator Seep

## 1. Summary & Operational Realism
Based on real NREL/ONYX wind reliability statistics (`BL-031`), **pitch actuator pressure dips are the single most common everyday nuisance fault in utility wind farms**. Early dips clear cleanly with a remote **Restart Unit / Reboot PLC**—but each unserviced recurrence chips away at hidden `pitchSealSeepageRate` and emergency backup reserve (`PITCH-201`), eventually escalating into a hard `PITCH-401` safety feather lockout or `pitch-backup-overspeed-crisis` if a blackout hits!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-plc-pitch → {uid}-pitch-backup-v, {uid}-pitch-enc`.
- **Map Modifiers:** Scaled by `windShearTurbulenceRisk` (most frequent on Colorado `2.25×` and Utah `2.00×`, and on units running *Aggressive Over-Boost*).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Turbine momentarily trips to `FAULTED (PITCH_PRESSURE_DIP)`; emergency pitch reserve drops `-4%` to `-8%`.
- **Alarms Emitted:** `PITCH-201` (Low Hydraulic Pitch Pressure / Emergency Backup Reserve Warning, `WARNING`) → escalates to `PITCH-401` (CRITICAL Lockout) on 3rd+ ignored repeat!

## 4. Operator Remediation Path
- **Quick / Remote Action:** First 1–2 occurrences clear remotely via **Restart Unit / Reboot PLC** (fast, zero cost).
- **Physical Dispatch (Preventive / Persistent):** Once `PITCH-201` recurs or reserve drops `< 60%`, schedule Plant Workforce **`pw-rotor-blade-service`** (`\$7.2k`, Park + LOTO — scoped strictly to pitch hydraulics/accumulators per `BL-027`/`BL-031` split!).

## 5. Escalation & Event Chaining
Repeated remote resets without physical `pw-rotor-blade-service` drain pitch backup reserve below `40%`, exposing the unit to **`pitch-backup-overspeed-crisis`** during any blackout or cut-out gust!

## 6. Determinism & Verification Checklist
- Seeded seepage & repeat-trip escalation inside `TurbineSubsystemsEngine` (`rotor-blades-pitch` submodule).
