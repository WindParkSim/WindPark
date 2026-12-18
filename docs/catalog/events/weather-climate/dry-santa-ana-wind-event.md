---
specType: EVENT
eventId: "dry-santa-ana-wind-event"
displayName: "Santa Ana / Diablo Dry Offshore Wind Event"
category: "WEATHER_CLIMATE"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "california-coastal-basin"
  - "nevada-mojave-desert"
excludedMaps:
  - "nebraska-great-plains"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 5.0
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 30
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "AUTUMN_OFFSHORE_PRESSURE_GRADIENT"
    baseDailyProbability: 0.040
    mapModifierKey: "wildfireRisk"
    conditionSummary: "Late summer/autumn dry window (Day 220..335) with low humidity and warm downslope pressure."
mapWeightOverrides:
  california-coastal-basin: 2.60
  nevada-mojave-desert: 0.55
chainsFrom: []
chainsTo:
  - "brush-wildfire-front"
  - "utility-psps-blackout"
  - "wildfire-regional-smoke-plume"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "substation-main", "t-XXX"]
  tier3Controllers: ["met-rtu-01", "sub-ied-poi", "{uid}-io-nacelle-env"]
  tier4Sensors: ["site-wind-anem-01", "site-temp-01", "{uid}-smoke-01", "{uid}-anem-01"]
  nonSensorOperationalSignals: ["WX-207 Red Flag Fire-Weather Warning", "Utility PSPS Watch Advisory"]
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-005"
  - "BL-006"
---

# Event: Santa Ana / Diablo Dry Offshore Wind Event

## 1. Operational Summary & Gameplay Purpose
Hot, bone-dry downslope winds reverse direction (`NE/E` instead of prevailing `W` coastal flow) and howl across California's dry chaparral ridges for 24–48 hours. This iconic Red Flag Event creates peak wildfire ignition risk (`3×` normal ignition multiplier on any nacelle fire or electrical arc) and frequently precedes a **Utility PSPS Blackout (`utility-psps-blackout`)**—forcing operators to top off the BESS, verify backup diesel fuel, and proactively shut down any overheating legacy turbines before a single spark ignites the hillside.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Primary signature event of `california-coastal-basin` (`2.60×`), secondary dry-wind variant on `nevada-mojave-desert` (`0.55×`, without wildfire ignition).
- **Triggers:** Autumn Red Flag seasonal window (`Day 220..335`).
- **Cooldown:** 30 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Red Flag Watch | 6–12 hr | `WX-207` Red Flag Warning issued; utility issues PSPS Watch; humidity plummets, wind reverses NE/E. | Progresses to Peak Red Flag Gusts. |
| 2 | Peak Red Flag Winds | 18–36 hr | Hot gusting winds (`15–24 m/s`) from reversed NE quadrant (shifting wakes!); any active turbine fire or unserviced high-temp fault carries `3×` ignition chance into `brush-wildfire-front`; `55%` chance utility executes `utility-psps-blackout` on California. | Chains into `utility-psps-blackout`, `brush-wildfire-front`, or `wildfire-regional-smoke-plume`. |
| 3 | Onshore Marine Return | 6–12 hr | Cool moist coastal breeze returns from West; Red Flag lifted; utility clears PSPS hold. | Event resolves cleanly. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Wind compass flips `~180°` (causing down-tower yaw cable twist accumulation!), `site-temp-01` climbs sharply even at night, wind gusts surge.
- **Non-Sensor Signals:** `WX-207` Red Flag Warning & Utility PSPS Watch alert in Operational Log.
- **Qualitative Crew Clues:** Crews report swirling embers/dry brush dust and crackling static near overhead 138 kV transmission lines.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Charge BESS to `90%+` and verify backup diesel fuel in anticipation of PSPS; proactively park/LOTO any aging turbine with high gearbox/yaw/brake temps (eliminating spark/nacelle-fire risk); monitor yaw cable twist during wind reversal.
- **Resolution Criteria:** Red Flag winds subside and onshore flow returns without uncontrolled wildfire.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero ignitions; smooth survival of any triggered PSPS blackout via pre-charged BESS.
- **Neglected Consequences:** Running an overheating legacy turbine during Red Flag winds risks a nacelle fire that immediately ignites `brush-wildfire-front`, scorching the northern ridge for 2+ simulated years and drawing heavy liability fines.

## 7. Determinism & Verification Checklist
- Seeded wind-reversal vector and PSPS/wildfire probability multipliers in `WeatherSiteEngine` & `ChaosEngine`.
