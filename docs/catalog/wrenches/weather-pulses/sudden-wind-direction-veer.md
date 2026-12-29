---
specType: WRENCH
wrenchId: "sudden-wind-direction-veer"
displayName: "Frontal Wind-Direction Shift & Wake Re-Alignment"
category: "WEATHER_PULSES"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.7
cooldownGameDays: 3
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.11
  mapModifierKey: "windShearTurbulenceRisk"
  conditionSummary: "Passing weather trough swings wind direction 60–140 degrees over 20–40 minutes."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "met-mast-01"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["site-wind-dir-01", "{uid}-yaw-twist"]
  nonSensorSignals: []
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo:
  - "yaw-brake-drag-heat-cascade"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-030"
---

# Wrench: Frontal Wind-Direction Shift & Wake Re-Alignment

## 1. Summary & Operational Realism
A passing frontal boundary swings the wind compass `60°–140°` over 20–40 minutes. Every turbine slews its nacelle simultaneously—visibly swinging all wake cones across `WP-MAP-CANVAS`, adding real cable-twist turns (`BL-030`), temporarily invalidating directional yaw-offset wake-steering profiles, and testing yaw brake calipers for silent drag!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → met-mast-01 → met-rtu-01 → site-wind-dir-01` + turbine `{uid}-plc-yaw`.
- **Map Modifiers:** Scaled by `windShearTurbulenceRisk` (note: constrained to narrower channel swings inside `utah-redrock-canyon` due to canyon walls!).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Wind compass rotates smoothly `60°–140°`; turbines briefly drop MW while slewing; wake cones sweep across neighboring pads; units near `±2.5` twist turns enter `YAW_CABLE_UNTWIST`.
- **Alarms Emitted:** None (purely organic living weather behavior—only alarms if a unit triggers untwist hang or yaw brake drag!).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Check `WP-MAP-CANVAS` wake overlap and adjust saved **Global Feathering & Wake Profiles** (`BL-019`/`BL-030`) if wind now blows directly down a turbine row; proactively trigger `COMMAND_YAW_UNTWIST` during low-wind moments.
- **Physical Dispatch:** None.

## 5. Escalation & Event Chaining
Heavy fleet-wide slewing exposes sticky calipers (`yaw-brake-drag-heat-cascade`) and can trigger `yaw-cable-twist-limit-hang` on coiled cables.

## 6. Determinism & Verification Checklist
- Seeded wind vector rotation in `WeatherSiteEngine`; deterministic yaw-slew & twist integration in `TurbineSubsystemsEngine`.
