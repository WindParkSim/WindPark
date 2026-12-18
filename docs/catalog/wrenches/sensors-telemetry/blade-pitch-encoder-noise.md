---
specType: WRENCH
wrenchId: "blade-pitch-encoder-noise"
displayName: "Single-Blade Pitch Angle Encoder Jitter"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.9
cooldownGameDays: 4
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.06
  mapModifierKey: "windShearTurbulenceRisk"
  conditionSummary: "High-vibration hub slip-ring noise creates spurious +/- 2.5 deg jitter on one blade's pitch angle encoder."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-plc-pitch"
  tier4SensorsAffected: ["{uid}-pitch-enc"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-031"
  - "BL-040"
---

# Wrench: Single-Blade Pitch Angle Encoder Jitter

## 1. Summary & Operational Realism
Slip-ring vibration inside the spinning rotor hub introduces intermittent `±2.5°` noise into Blade 1/2/3's pitch angle encoder (`BL-040` Phase 3). Because the pitch PLC monitors inter-blade asymmetry tightly (`BL-031`), encoder jitter can trigger false pitch-asymmetry warnings or nuisance soft trips—testing whether the operator cleans it via a quick sensor/PLC reboot or dispatches `pw-sensor-service` when noise recurs.

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-plc-pitch → {uid}-pitch-enc`.
- **Map Modifiers:** Scaled by `windShearTurbulenceRisk` (highest in Colorado and Utah).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Single blade pitch reading oscillates erratically on sparkline while rotor RPM and vibration remain smooth (proving mechanical blades are actually aligned!).
- **Alarms Emitted:** `SENS-205` (Blade Pitch Encoder Signal Noise / False Asymmetry, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** **Reboot Sensor** or **Reboot PLC** clears transient slip-ring noise `70%` of the time.
- **Physical Dispatch (If Persistent):** Dispatch `pw-sensor-service` (Park + LOTO on `t-XXX`) to clean hub slip rings / replace encoder (`\$3.2k`).

## 5. Escalation & Event Chaining
Leaving noisy encoder unserviced causes nuisance `PITCH-401` safety feather trips during gusty winds (lost MWh, no catastrophic failure since physical hydraulics remain intact).

## 6. Determinism & Verification Checklist
- Seeded noise amplitude & recovery roll via `TURBINE_SUBSYSTEMS` PRNG; zero overlap with real hydraulic `PITCH-201` low reserve.
