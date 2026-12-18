---
specType: EVENT
eventId: "spring-frost-road-weight-ban"
displayName: "Seasonal Spring Frost-Law Heavy-Haul Road Ban"
category: "OPERATIONS_LOGISTICS"
structure: "ONE_SHOT"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "michigan-upper-peninsula"
  - "colorado-front-range"
  - "nebraska-great-plains"
excludedMaps:
  - "nevada-mojave-desert"
  - "utah-redrock-canyon"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 2.5
zoneScope: "main-haul-road"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 300
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "SPRING_THAW_FROST_LAW"
    baseDailyProbability: 0.08
    mapModifierKey: "icingRisk"
    conditionSummary: "Spring thaw transition (Day 75..120) when mean ambient temp climbs above +3 C after winter freeze."
mapWeightOverrides:
  michigan-upper-peninsula: 2.00
  colorado-front-range: 1.40
  nebraska-great-plains: 0.70
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["gate-south", "culvert-south"]
  tier3Controllers: []
  tier4Sensors: []
  nonSensorOperationalSignals: ["ROAD-205 County Spring Frost-Law Weight Restriction Active (Heavy Cranes / Overweight Blades Deferred)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Seasonal Spring Frost-Law Heavy-Haul Road Ban

## 1. Operational Summary & Gameplay Purpose
Authentic northern US utility constraint (especially Michigan's Upper Peninsula & Colorado mountain county roads): as frozen roadbeds thaw in early spring, county DOTs enforce **Seasonal Weight Restrictions ("Frost Laws")** for 5–10 simulated days. Standard Plant Crew pickups, bucket trucks, and emergency services operate normally, **but overweight heavy cranes and new turbine tower/blade deliveries (`BL-011`/`BL-041`) are temporarily barred from county highways**—rewarding operators who finish winter major overhauls or stage construction cleanly around spring thaw!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly cold-winter onshore maps (`michigan-upper-peninsula` `2.00×`, `colorado-front-range` `1.40×`, `nebraska-great-plains` `0.70×`).
- **Triggers:** Once-per-spring thaw window (`Day 75..120`, 300-day cooldown so it triggers at most once per simulated year).
- **Cooldown:** 300 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Spring Thaw Weight Ban | 5–10 days | `ROAD-205` county DOT bulletin active; Plant Workforce trucks, External light contractors, Drone/Rope-Access teams, and all 911 agencies remain `100% OPEN`; overweight Heavy Crane mobilizations & `BL-041` blade/tower deliveries pause cleanly (without accusing operator of weather-standby fees if not yet mobilized, or holding existing mobilized site crane on site). | None; expires automatically once roadbeds dry out. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** None (municipal road regulation).
- **Non-Sensor Signals:** `ROAD-205` County DOT Seasonal Frost-Law Notice in Operational Log & `LogisticsStatusWindow` / `FarmExpansionWindow`.
- **Qualitative Crew Clues:** *"County road commission posted 35% axle-load frost restrictions on Highway 28 through the thaw; light maintenance trucks unaffected, heavy crane transports paused."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Schedule routine `pw-*` preventive work, drone blade surveys, and rope-access repairs during the frost ban; derate any turbine showing early gearbox wear until heavy-crane transit reopens; defer new `BL-041` pad orders until county weight restriction lifts.
- **Resolution Criteria:** Seasonal thaw restriction lifts automatically after 5–10 simulated days.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero wasted downtime—light maintenance catches up smoothly while heavy lifts wait out the thaw.
- **Neglected Consequences:** Any turbine that suffers a catastrophic gearbox/blade collapse during the frost ban sits offline until roadbeds firm up.

## 7. Determinism & Verification Checklist
- Deterministic seasonal flag in `WeatherSiteEngine` consumed read-only by `WorkFleetEmergencyEngine` (`BL-011`/`BL-041`).
