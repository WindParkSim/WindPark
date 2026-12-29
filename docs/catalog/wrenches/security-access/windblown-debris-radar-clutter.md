---
specType: WRENCH
wrenchId: "windblown-debris-radar-clutter"
displayName: "High-Wind Debris / Tumbleweed Perimeter Radar Clutter"
category: "SECURITY_ACCESS"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "texas-high-plains"
stressWeight: 0.6
cooldownGameDays: 4
trigger:
  triggerKind: "WEATHER_CONDITION"
  baseDailyProbability: 0.09
  mapModifierKey: "dustFoulingRisk"
  conditionSummary: "Wind >= 14 m/s blows tumbleweeds, snowdrifts, or brush debris across perimeter surveillance radar sweep."
targetSelection: "PERIMETER_ZONE"
otHierarchyMapping:
  tier2HostTarget: "fence-east"
  tier3Controller: "FNC-002-PIDS-PNL"
  tier4SensorsAffected: ["fence-east-radar"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
surfaceAlarmText: "PERIMETER RADAR MOTION RETURN DETECTED"
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: High-Wind Debris / Tumbleweed Perimeter Radar Clutter

## 1. Summary & Operational Realism
During gusty winds (`>= 14 m/s`), tumbleweeds (Nevada/Utah/Nebraska), windblown branches (California/Michigan), or blowing snow (Colorado) create intermittent clutter returns on `fence-west-radar` or `fence-east-radar` (`BL-024`). Like `wildlife-fence-pids-false-trigger`, it teaches operators to verify weather context and look for multi-sensor correlation before calling 911 Police!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → fence-east` (or `fence-west`) → `pids-panel-east` (`pids-panel-west`) → `fence-east-radar` (`fence-west-radar`).
- **Map Modifiers:** Scaled by `dustFoulingRisk` (peak Nevada/Utah) and high-wind frequency. Disabled offshore.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Single perimeter radar logs fleeting, fast-moving erratic returns aligned with downwind vector while PIDS fence cable and buried seismic arrays stay quiet.
- **Alarms Emitted:** `SEC-202` (Perimeter Surveillance Radar Clutter / Transient Motion, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Verify high wind & silent fence/seismic sensors, then **Acknowledge** (or run **Reboot Sensor** if radar gain drifts sticky).
- **Physical Dispatch (Optional):** Send `pw-grounds-facility-check` after storm to clear tangled brush/tumbleweeds off the fence line if radar remains noisy.

## 5. Escalation & Event Chaining
Zero direct damage; false-alarm Police calls risk municipal fines (`AuthorityFineDialog`), while leaving radar muted long-term creates blind spots for real intruders.

## 6. Determinism & Verification Checklist
- Gated on live `windSpeedMps >= 14` in `WeatherSiteState`; verified against `HasQualifyingEmergency == false` in `SecuritySensorsAndPoliceDispatchTests`.
