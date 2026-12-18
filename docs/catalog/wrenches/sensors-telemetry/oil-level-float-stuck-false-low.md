---
specType: WRENCH
wrenchId: "oil-level-float-stuck-false-low"
displayName: "Gearbox Oil-Sump Float Switch Stuck False-Low"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.8
cooldownGameDays: 7
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.045
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Sticky magnetic float switch in gearbox oil sump reports falsely low oil (12%) while oil pressure and temperature remain healthy."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-drivetrain"
  tier4SensorsAffected: ["{uid}-oil-lvl"]
  nonSensorSignals: []
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Gearbox Oil-Sump Float Switch Stuck False-Low

## 1. Summary & Operational Realism
A classic industrial red herring: a sticky float switch inside a geared turbine's lubrication sump suddenly drops from `88%` to `12%`, firing a scary low-oil warning—yet gearbox oil temperature, lube filter ΔP, and bearing vibration are completely normal! Operators who blindly dispatch `pw-gearbox-oil-service` (`\$6.5k`) spend double what a targeted `pw-sensor-service` (`\$3.2k`) float-switch replacement costs (and catch the fake reading immediately by checking the instantaneous vertical drop on the 64-point sparkline!).

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-drivetrain → {uid}-oil-lvl`.
- **Map Modifiers:** Scaled by `legacyAgingWearRisk` (only targets geared turbines; direct-drive models exempt).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Instant step-drop on `{uid}-oil-lvl` sparkline (`88% → 12%` in 1 tick, unlike real gradual multi-week oil depletion!), while `{uid}-gbx-temp` stays completely flat and cool.
- **Alarms Emitted:** `GEAR-201` (Low Gearbox Oil Sump Level — Verify Sensor/Sump, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Remote reboot does NOT unstick a mechanically jammed float switch (`10%` lucky unstick rate).
- **Physical Dispatch:** Dispatch `pw-sensor-service` (`\$3.2k`, Park + LOTO on `t-XXX`) to replace the float switch (cheaper than a full `\$6.5k` oil flush; either clears the fault, with `pw-sensor-service` rewarding sharp sparkline diagnosis!).

## 5. Escalation & Event Chaining
If ignored, the turbine PLC's low-oil interlock may force a precautionary trip during high-load ramps even though physical oil is healthy.

## 6. Determinism & Verification Checklist
- Targets only `GEARED_DFIG` / `LEGACY_GEARED` turbines; preserves genuine physical oil level in `TurbineComponentTelemetry` while injecting sensor readout bias.
