---
specType: WRENCH
wrenchId: "anemometer-bearing-drift"
displayName: "Nacelle Anemometer Cup-Bearing Calibration Drift"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.9
cooldownGameDays: 5
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.07
  mapModifierKey: "dustFoulingRisk"
  conditionSummary: "Random ambient wear roll on any active turbine's nacelle anemometer (elevated in dusty/salty/aging environments)."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-nacelle-env"
  tier4SensorsAffected: ["{uid}-anem-01"]
  nonSensorSignals: []
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Nacelle Anemometer Cup-Bearing Calibration Drift

## 1. Summary & Operational Realism
Gritty bearings or salt crust cause a turbine's roof-mounted nacelle anemometer to read `2.5–4.5 m/s` lower (or sluggishly lag) compared to neighboring units and `MET-001`. Because the turbine PLC uses local wind readings to decide cut-in, pitch schedules, and cut-out protection, a dragging anemometer quietly steals AEP or delays high-wind protection until caught!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-nacelle-env → {uid}-anem-01`.
- **Map Modifiers:** Scaled by `dustFoulingRisk` (peak Nevada/Utah) and secondary aging/salt wear on California/Virginia.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Affected turbine's reported wind speed diverges noticeably from `MET-001` and sibling pads on the same row; `SensorDetailWindow` shows flat/depressed 64-point sparkline and `DEGRADED` status.
- **Alarms Emitted:** `SENS-201` (Anemometer Plausibility / Cross-Check Drift, `WARNING`, triggers 1X auto-slowdown).

## 4. Operator Remediation Path
- **Quick / Remote Action:** **Reboot Sensor** clears transient software flags only `20%` of the time (physical bearing friction persists and returns within hours).
- **Physical Dispatch:** Dispatch Plant Workforce `pw-sensor-service` (`CMS_ANCILLARY`, Park + LOTO on `t-XXX`) to replace/recalibrate the anemometer head cleanly (`\$3.2k`).

## 5. Escalation & Event Chaining
If ignored during high winds, a depressed wind reading delays `HIGH_WIND_CUT_OUT`, accelerating rotor/drivetrain mechanical wear until a secondary vibration or overspeed trip intervenes.

## 6. Determinism & Verification Checklist
- Seeded via `CHAOS_ENGINE` / `TURBINE_SUBSYSTEMS` PRNG; uses shipped `SensorHealthRecord` lifecycle (`BL-021`/`BL-037`).
