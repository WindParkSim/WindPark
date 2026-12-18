---
specType: WRENCH
wrenchId: "nacelle-rtd-spike-glitch"
displayName: "Nacelle / Gearbox RTD Transient Signal Spike"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.7
cooldownGameDays: 3
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.09
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Random electrical noise or loose RTD terminal lug causing momentary temperature spike on a turbine."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-drivetrain"
  tier4SensorsAffected: ["{uid}-gbx-temp"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Nacelle / Gearbox RTD Transient Signal Spike

## 1. Summary & Operational Realism
An intermittent Resistance Temperature Detector (RTD) lead wire or ADC noise glitch spikes a single gearbox/bearing temperature reading to `145°C` for a couple of ticks before oscillating wildly—looking momentarily like an acute thermal trip! Comparing the spike against normal oil level, normal vibration, and adjacent bearing temps lets sharp operators identify a sensor glitch rather than ordering an expensive mechanical repair.

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-drivetrain → {uid}-gbx-temp`.
- **Map Modifiers:** Flat baseline across all maps, amplified `1.85×` on aging California wiring harnesses (`legacyAgingWearRisk`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Sharp vertical needle spike on `{uid}-gbx-temp` 64-point sparkline while neighboring drivetrain sensors stay totally flat; sensor status transitions to `SOFT_GLITCH`.
- **Alarms Emitted:** `SENS-202` (Gearbox RTD Out-of-Range / Signal Glitch, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Click **Reboot Sensor** in `SensorDetailWindow` — resolves cleanly **`80%`** of the time on the first reboot!
- **Physical Dispatch (If Persistent):** If sensor fails to clear after remote reboot (`20%` bad probe), dispatch `pw-sensor-service` (`CMS_ANCILLARY`, Park + LOTO on `t-XXX`).

## 5. Escalation & Event Chaining
If left in `SOFT_GLITCH` without rebooting or servicing, a subsequent persistent false spike can trigger an unnecessary PLC over-temperature trip, costing lost generation MWh.

## 6. Determinism & Verification Checklist
- Uses shipped `SensorHealthContracts` soft-glitch & remote-reboot state machine; zero Chaos leaks.
