---
specType: EVENT
eventId: "canyon-microburst-shear"
displayName: "Canyon Microburst & Extreme Vertical Shear"
category: "WEATHER_CLIMATE"
structure: "ONE_SHOT"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "utah-redrock-canyon"
  - "colorado-front-range"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 3.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 14
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "OROGRAPHIC_DOWNBURST"
    baseDailyProbability: 0.032
    mapModifierKey: "windShearTurbulenceRisk"
    conditionSummary: "Moderate-to-high ambient wind (>= 9 m/s) in complex canyon or alpine terrain."
mapWeightOverrides:
  utah-redrock-canyon: 2.00
  colorado-front-range: 2.25
chainsFrom:
  - "localized-gust-front"
chainsTo:
  - "pitch-backup-overspeed-crisis"
otHierarchyMapping:
  tier2HostTargets: ["site-lidar-01", "t-XXX"]
  tier3Controllers: ["lidar-rtu-01", "{uid}-plc-pitch", "{uid}-rtu-cms"]
  tier4Sensors: ["site-lidar-shear-01", "{uid}-pitch-enc", "{uid}-blade-strain", "{uid}-tower-accel"]
  nonSensorOperationalSignals: ["WX-206 Extreme Terrain Shear & Microburst Alert"]
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-031"
  - "BL-040"
---

# Event: Canyon Microburst & Extreme Vertical Shear

## 1. Operational Summary & Gameplay Purpose
A sudden downdraft / mountain rotor slams through the canyon or ridge over a 20–45 minute one-shot window, creating violent vertical wind shear across the rotor plane (`+10–14 m/s` gust spikes and `45°` directional snap shifts). It serves as a sharp stress test of blade pitch actuators (`BL-031`), aggressive feathering choices, and heavy-lift crane safety.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly `utah-redrock-canyon` (`2.00×`) and `colorado-front-range` (`2.25×`).
- **Triggers:** Spontaneous orographic downburst roll or escalation from `localized-gust-front`.
- **Cooldown:** 14 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Microburst Pulse | 20–45 min | Instantaneous turbulence & shear spike across 30–60% of active turbines; pitch systems slam to feather; turbines on *Aggressive Over-Boost* suffer heavy structural/pitch wear spike; active crane lifts abort immediately into weather standby. | Any turbine running with unaddressed `PITCH-201` low emergency backup reserve rolls high chance to chain into `pitch-backup-overspeed-crisis`. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-lidar-shear-01` peaks; `{uid}-blade-strain` & `{uid}-tower-accel` spike; `PITCH-401` safety feather trips on stressed units; `HIGH_WIND_CUT_OUT` on ridge/throat pads.
- **Non-Sensor Signals:** `WX-206` brief terrain shear advisory (little advance warning—5–10 minutes via upwind LiDAR).
- **Qualitative Crew Clues:** Technicians on site report sudden deafening rotor thump and dust/gravel blown sideways across pads.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately drop units off *Aggressive Over-Boost* into `High-Wind Load Shed` or `Conservative Low-Demand`; reboot transiently tripped PLCs once shear passes; inspect any unit that logs `PITCH-401` or high tower-accel warnings.
- **Resolution Criteria:** Microburst pulse dissipates naturally after 20–45 minutes; operator clears any resulting trips/inspections.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Units running balanced/conservative pitch profiles ride through with zero permanent damage.
- **Neglected Consequences:** Severe cyclic blade/pitch wear on over-boosted units; chains into `pitch-backup-overspeed-crisis` on degraded pitch backups.

## 7. Determinism & Verification Checklist
- Seeded target-pad subset & shear magnitude in `WeatherSiteEngine`; deterministic stress application in `TurbineSubsystemsEngine`.
