---
specType: EVENT
eventId: "lost-mountain-hiker"
displayName: "Lost / Hypothermic Mountain Hiker"
category: "SECURITY_COMMUNITY"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "colorado-front-range"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 4.0
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 45
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "TRAILHEAD_FOG_OR_STORM_STRAY"
    baseDailyProbability: 0.022
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Low visibility, cold twilight, or storm conditions (precip > 0.5 mm/h or ambientTempC <= 6 C) near Colorado trailhead fence."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "BLIZZARD_STRAY_HIKER"
    baseDailyProbability: 0.25
    mapModifierKey: "icingRisk"
    conditionSummary: "Chained during lake-effect-blizzard-lockdown on Colorado Front Range."
mapWeightOverrides:
  colorado-front-range: 1.40
chainsFrom:
  - "lake-effect-blizzard-lockdown"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["fence-west", "gate-south", "om-building", "t-XXX"]
  tier3Controllers: ["pids-panel-west", "pacs-panel-gates", "pacs-panel-om", "{uid}-io-nacelle-env"]
  tier4Sensors: ["fence-west-pids", "fence-west-radar", "om-door-pacs", "{uid}-base-door"]
  nonSensorOperationalSignals: ["SEC-210 Field Sighting: Disoriented Civilian in Hiking Gear Seeking Shelter", "SAR-201 County Search & Rescue Missing Hiker Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Lost / Hypothermic Mountain Hiker

## 1. Operational Summary & Gameplay Purpose
Colorado's signature human-rescue event (`colorado-front-range`): a hiker gets disoriented off the adjacent Front Range national-forest trailhead during sudden mountain fog, dusk, or snow squalls and crosses the West Trailhead fence seeking shelter near a turbine base or the O&M building! Initially it fires a perimeter `fence-west-pids` / radar breach that *could* look like an intruder—until a `pw-security-patrol` sighting, `om-door-pacs` knocking, or County SAR bulletin reveals a **lost, hypothermic hiker** who needs **Search & Rescue (`es-sar-harness` / `es-sar-helicopter`) and/or `es-ems-ambulance`** (and on-site crew warm shelter), rather than an aggressive trespass response!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly **`colorado-front-range`**.
- **Triggers:** Cold/low-visibility alpine roll (`0.022/day`) or chained during Colorado alpine blizzard (`lake-effect-blizzard-lockdown`, `25%`).
- **Cooldown:** 45 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Trailhead Fence Crossing & Erratic Movement | 20–40 min | `fence-west-pids` + `fence-west-radar` trigger erratic slow movement along the West Trailhead ridge (`SEC-201`); County SAR radio advisory (`SAR-201`: *"Overdue hiker reported near Front Range West Trailhead"*) posts to Operational Log 10 minutes later; `pw-security-patrol` immediately identifies hiker in bright jacket waving for help! | In freezing/stormy weather (`<= 4°C`), failure to locate/dispatch SAR/EMS escalates hypothermia risk rapidly. |
| 2 | Shelter-Seeking / Exposure Distress | 25–50 min | Hiker bangs on an outer turbine tower door (`{uid}-base-door` WARNING) or collapses near `MET-001` / ridge bench; **`EMS-305` Medical Exposure Emergency** active. | Failure to dispatch `es-ems-ambulance` or `es-sar-helicopter` / `es-sar-harness` (or `pw-security-patrol` + EMS) within window leads to critical medical emergency, heavy regional news coverage, and `-12` `publicSentimentScore` hit! |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `fence-west-pids` (`SEC-201`), slow erratic radar track on `fence-west-radar`, optional `{uid}-base-door` repeated handle pulls without forced entry.
- **Non-Sensor Signals:** `SAR-201` County Search & Rescue Missing Hiker Bulletin; `SEC-210` crew visual confirmation (*"Spotted shivering hiker in orange shell jacket huddled against TUR-003 windward base—not an intruder, requesting EMS/SAR immediately!"*).
- **Qualitative Crew Clues:** *"On-site crew brought lost hiker blankets and escorted them inside ADM-001 heated bay to await paramedics."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Dispatch `pw-security-patrol` (fast on-site location & warming aid) AND `es-ems-ambulance` or `es-sar-harness` / `es-sar-helicopter` (weather permitting — note helicopter grounds in blizzards/high wind!). All three agencies (`EMS`, `SAR`, and `Police` if called to assist missing person) qualify with **zero false-alarm fine** once event is active.
- **Resolution Criteria:** `es-ems-ambulance`, `es-sar-harness`, or `es-sar-helicopter` completes rescue extraction (assisted by on-site crew if dispatched).

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Hiker safely rescued! Earns a **positive `+10` hidden `publicSentimentScore` boost** (local community goodwill story in Operational Log: *"County SAR commends WindPark operators for rapid rescue of lost Front Range hiker"*).
- **Neglected Consequences:** Severe hypothermia tragedy / medical emergency, negative press, and `-12` `publicSentimentScore` erosion.

## 7. Determinism & Verification Checklist
- Strictly gated to `colorado-front-range`; `HasQualifyingEmergency` authorizes `EMS`, `SAR`, and `POLICE` cleanly; positive community sentiment reward verified in `ChaosEngine` tests.
