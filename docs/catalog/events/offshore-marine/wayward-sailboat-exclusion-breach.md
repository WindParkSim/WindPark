---
specType: EVENT
eventId: "wayward-sailboat-exclusion-breach"
displayName: "Wayward Sailboat Entering Offshore Turbine Exclusion Zone"
category: "OFFSHORE_MARINE"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "virginia-atlantic-offshore"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "texas-high-plains"
stressWeight: 3.5
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 30
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "RECREATIONAL_VESSEL_DRIFT"
    baseDailyProbability: 0.022
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Moderate Atlantic weather (windSpeedMps 5..16, waveHeightM < 2.2) during boating season (Day 100..300) on Virginia Offshore."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.40
chainsFrom: []
chainsTo:
  - "subsea-export-cable-anchor-drag"
otHierarchyMapping:
  tier2HostTargets: ["offshore-platform", "t-XXX"]
  tier3Controllers: ["MET-001-RTU", "SUB-001-RTU-AUX"]
  tier4Sensors: ["SUB-001-THRM-CAM"]
  nonSensorOperationalSignals: ["MAR-205 Unidentified Sailing Vessel Inside 500m Turbine Safety Exclusion Zone", "USCG-102 Coast Guard Escort & Mariner Safety Clearance", "USCG AIS / Marine Exclusion Radar Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Wayward Sailboat Entering Offshore Turbine Exclusion Zone

## 1. Operational Summary & Gameplay Purpose
Virginia Offshore's signature human-element marine security event (`virginia-atlantic-offshore`): a recreational 38-foot sailboat—either sight-seeing too closely, fighting a fouled jib, or experiencing dead-engine drift—enters the **500-meter offshore turbine safety exclusion zone**! The Offshore Substation Platform's Marine Surveillance Radar (`osp-marine-radar-01`) and AIS receiver detect the slow-moving small craft weaving near active monopiles. Operators must coordinate **US Coast Guard Patrol (`es-police-squad` offshore equivalent)** (or **Coast Guard SAR** if the vessel reports distress/dismasting!) and proactively **Park/Feather the nearest turbine(s)** if the boat drifts underneath a spinning rotor or approaches a monopile boat-landing!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly **`virginia-atlantic-offshore`**.
- **Triggers:** Boating-season moderate-weather roll (`Day 100..300`, `Hs < 2.2 m`, `0.022/day`).
- **Cooldown:** 30 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Exclusion Zone Radar Entry | 20–40 min | `osp-marine-radar-01` & `osp-ais-rx-01` raise `MAR-205` WARNING (*"Small sailing vessel without commercial clearance entered active array near TUR-002; VHF hailing unanswered"*). | Without Coast Guard Patrol dispatch (`es-police-squad` marine mode), sailboat continues drifting deeper between monopiles. |
| 2 | Monopile Close-Approach / Disabled Drift | 20–45 min | Vessel loses steering or drifts within `50 m` of an active monopile boat-landing (`sub-thermal-cam` / radar CRITICAL `MAR-402`). **Proactively parking the threatened turbine prevents rotor-wash/ice/debris hazard!** | If completely ignored: `60%` boat bumps monopile fender causing minor mariner injury requiring **USCG SAR (`es-sar-helicopter` / marine EMS)** + `\$15k` fender inspection; `25%` skipper panics and drops anchor inside array (**15% chance to chain into `subsea-export-cable-anchor-drag`!**); `15%` catches breeze and clears zone safely. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `osp-marine-radar-01` (`MAR-205` WARNING → `MAR-402` CRITICAL), `osp-ais-rx-01` non-commercial vessel tag, `sub-thermal-cam` optical/IR confirmation near platform/monopile.
- **Non-Sensor Signals:** USCG VHF Channel 16 traffic advisory & `USCG-102` Coast Guard escort all-clear in Operational Log.
- **Qualitative Crew Clues:** *"USCG Patrol Cutter made visual contact with disabled 38-ft sloop near TUR-002; crew had dead auxiliary diesel and drifted into array. Towed safely outside 500m boundary—no anchor dropped."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Dispatch **US Coast Guard Patrol** (`es-police-squad` offshore mapping — qualified maritime safety emergency, zero false-alarm fine!) immediately on `MAR-205`; proactively **Park** the closest threatened turbine during Phase 2 close approach; add **USCG SAR** if mariner distress/collision occurs.
- **Resolution Criteria:** USCG Patrol completes tow/escort outside the exclusion zone (`USCG-102`) and any bumped monopile clears inspection.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Mariners escorted safely out of danger, zero subsea anchor drag, zero fines, and a **positive `+5` hidden `publicSentimentScore` boost** among coastal boaters/fisheries!
- **Neglected Consequences:** Monopile collision & mariner injury rescue, negative coastal press (`-8` sentiment), or panicked anchor-drop chaining into `subsea-export-cable-anchor-drag`!

## 7. Determinism & Verification Checklist
- Strictly gated to `virginia-atlantic-offshore`; obeys offshore 4-tier OT/SCADA parity (`offshore-platform → osp-marine-radar-rtu → osp-marine-radar-01`); `HasQualifyingEmergency` authorizes USCG Patrol & SAR cleanly.
