---
specType: EVENT
eventId: "migratory-raptor-peak-window"
displayName: "Seasonal Migratory Raptor & Bat Flyway Peak"
category: "ENVIRONMENTAL_HAZARDS"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 3.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 90
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "SPRING_FALL_MIGRATION_FLYWAY"
    baseDailyProbability: 0.045
    mapModifierKey: "wildlifeActivityRisk"
    conditionSummary: "Spring (Day 80..145) or Autumn (Day 245..310) migratory thermal/calm-evening window."
mapWeightOverrides:
  california-coastal-basin: 1.80
  michigan-upper-peninsula: 1.65
  virginia-atlantic-offshore: 1.25
  nebraska-great-plains: 1.00
  colorado-front-range: 0.95
  utah-redrock-canyon: 0.65
  nevada-mojave-desert: 0.35
  texas-high-plains: 0.85
chainsFrom: []
chainsTo:
  - "community-protest-escalation"
otHierarchyMapping:
  tier2HostTargets: ["avian-radar-pad", "t-XXX"]
  tier3Controllers: ["site-wildlife-rtu"]
  tier4Sensors: ["site-avian-radar-01", "site-bat-det-01"]
  nonSensorOperationalSignals: ["WILD-201 Migratory Flyway Peak Advisory", "Delayed Grounds Wildlife Carcass Discovery", "WILD-301 Protected Species Fine"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-028"
---

# Event: Seasonal Migratory Raptor & Bat Flyway Peak

## 1. Operational Summary & Gameplay Purpose
Dense flocks of migratory raptors (golden eagles/hawks on California/Nebraska/Michigan ridges; offshore pelagic seabirds on Virginia) or warm calm-evening bats pass directly through the wind farm corridor over 3–6 simulated days (`BL-028`). Operators choose between enabling **Automated Wildlife Smart Curtailment** in `SitePoliciesWindow` (modest MWh loss, fails silently open if `site-avian-radar-01` or `site-bat-det-01` is faulted!), manually raising cut-in speeds / feathering ridge units during peak daylight thermals & calm evenings, or chasing maximum MWh—risking delayed grounds carcass discoveries, `WILD-301` protected-species fines, and sharp erosion of `publicSentimentScore`!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (highest on `california-coastal-basin` `1.80×` & `michigan-upper-peninsula` `1.65×`; marine seabird variant on `virginia-atlantic-offshore` `1.25×`; lowest in arid `nevada-mojave-desert` `0.35×`).
- **Triggers:** Spring/Autumn seasonal migration calendar windows.
- **Cooldown:** 90 simulated days (max ~2 major peaks per simulated year).

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Flyway Arrival Advisory | 12–24 hr | `site-avian-radar-01` & `site-bat-det-01` show elevated flock/acoustic counts (`WILD-201`). | Enters Peak Passage window. |
| 2 | Dense Migration Passage | 2–5 days | Daylight thermal updrafts (raptors/seabirds) & calm warm evenings `< 6 m/s` (bats) drive high strike risk on uncurtailed spinning rotors; Automated Smart Curtailment works ONLY while radar/bat sensors are `HEALTHY`! | Uncurtailed strikes are NOT announced immediately—logged internally for delayed Phase 3 discovery. |
| 3 | Delayed Grounds Discovery & Audit | 1–4 days post-passage | Routine grounds/inspection checks discover any uncurtailed protected-species strikes (`WILD-301` fine `\$15k–\$45k` + heavy hidden `publicSentimentScore` drop!). | Severe sentiment drop chains directly into `community-protest-escalation`! |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-avian-radar-01` flock density spike (`WILD-201`), `site-bat-det-01` evening acoustic surge (`WILD-202`); if either sensor is `FAULTED`/`COMMS_LOSS`, Auto Smart Curtailment quietly fails open!
- **Non-Sensor Signals:** Delayed field grounds report (*"Routine pad check discovered two protected raptor carcasses beneath TUR-005; USFWS incident report filed."*).
- **Qualitative Crew Clues:** Field techs note hawks circling updrafts along the western ridge line.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Verify `site-avian-radar-01` & `site-bat-det-01` are healthy (service immediately if faulted via `pw-sensor-service`); enable **Wildlife Auto-Curtailment** in `SitePoliciesWindow` OR manually curtail/feather during active radar/evening windows.
- **Resolution Criteria:** Seasonal migration window passes after 2–5 days; delayed audit clears with zero or resolved compliance findings.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero wildlife strikes, zero fines, and modest boost/preservation of `publicSentimentScore`.
- **Neglected Consequences:** `\$15k–\$45k` USFWS protected-species fines and steep `publicSentimentScore` erosion chaining into `community-protest-escalation`.

## 7. Determinism & Verification Checklist
- Seeded migration flock schedule in `WeatherSiteEngine`; hidden strike/sentiment accounting strictly `INTERNAL_ONLY` in `ChaosEngine`.
