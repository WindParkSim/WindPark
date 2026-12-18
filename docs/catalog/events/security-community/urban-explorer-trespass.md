---
specType: EVENT
eventId: "urban-explorer-trespass"
displayName: "Urban Explorer / Thrill-Seeker Trespasser"
category: "SECURITY_COMMUNITY"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "nebraska-great-plains"
  - "utah-redrock-canyon"
  - "california-coastal-basin"
  - "texas-high-plains"
excludedMaps:
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "michigan-upper-peninsula"
  - "virginia-atlantic-offshore"
stressWeight: 3.0
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 35
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "URBAN_EXPLORER_TRESPASS"
    baseDailyProbability: 0.016
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Clear weather dusk/evening/weekend window (windSpeedMps < 14, precip < 1 mm/h) on Nebraska, Utah, or California maps."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "POST_PROTEST_CURIOSITY"
    baseDailyProbability: 0.10
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Elevated curiosity trespass following community-protest-escalation on NE/UT/CA."
mapWeightOverrides:
  california-coastal-basin: 1.50
  utah-redrock-canyon: 1.25
  nebraska-great-plains: 0.90
  texas-high-plains: 0.75
chainsFrom:
  - "community-protest-escalation"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["fence-west", "fence-east", "gate-north", "t-XXX"]
  tier3Controllers: ["pids-panel-west", "pids-panel-east", "pacs-panel-gates", "{uid}-io-nacelle-env"]
  tier4Sensors: ["fence-west-pids", "fence-east-pids", "fence-west-radar", "{uid}-base-door"]
  nonSensorOperationalSignals: ["SEC-210 Field Sighting: Civilian with Camera/Backpack Near Turbine Base", "EMS-910 Climber Fall Injury (if unchecked)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Urban Explorer / Thrill-Seeker Trespasser

## 1. Operational Summary & Gameplay Purpose
Regional human-element security event tailored specifically to **Nebraska, Utah, and California**: an amateur photographer / "urban explorer" hops a rural fence or scenic canyon rim barrier at dusk to take close-up photos of the giant turbines—or worse, attempts to pry open a tower base door or climb an exterior access ladder! Unlike a hostile saboteur, they mean no malice, so prompt **`pw-security-patrol`** or **`es-police-squad`** escorts them off safely with zero equipment damage. Leaving them unchecked risks a minor fence/graffiti nuisance, an embarrassed viral leak, or a dangerous **tower-ladder fall injury** requiring `es-ems-ambulance` + `es-sar-harness` + `es-police-squad`!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly **`nebraska-great-plains`** (`0.90×`), **`utah-redrock-canyon`** (`1.25×` — scenic red-rock overlooks!), and **`california-coastal-basin`** (`1.50×` — suburban-edge coastal pass!).
- **Triggers:** Clear-weather dusk/night roll (`0.016/day`) or slight bump following local attention from `community-protest-escalation`.
- **Cooldown:** 35 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Fence Hop & Pad Photography | 20–40 min | Single perimeter `fence-*-pids` + radar motion near an outer turbine pad (no heavy vehicle at main gate); `SEC-210` if a crew passes nearby (*"Civilian with DSLR camera & tripod spotted walking toward TUR-002 pad."*). | Without `es-police-squad` (or `pw-security-patrol` confrontation), explorer approaches tower door/base. |
| 2 | Tower Base Tamper / Climbing Attempt | 15–30 min | `{uid}-base-door` fires `SEC-405` (Unauthorized Tower Base Door Tamper); explorer tries forcing door latch or climbing exterior maintenance ladder! | Ignoring Phase 2 rolls outcome: `55%` leaves harmlessly after posting viral photos (minor `-4` `publicSentimentScore` safety-lapse leak), `25%` defacement/graffiti (`\$3.5k` cleanup), `20%` **slip/fall injury** (`EMS-910` requiring `es-ems-ambulance` + `es-police-squad` + temporary tower safety shutdown!). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `fence-*-pids` (`SEC-201`) + `fence-*-radar` moving slowly toward a turbine pad (NOT toward substation switchgear—key clue distinguishing urban explorer from copper thief/saboteur!), followed in Phase 2 by `{uid}-base-door` (`SEC-405`).
- **Non-Sensor Signals:** `SEC-210` civilian sighting report if patrolled; `EMS-910` if fall injury occurs.
- **Qualitative Crew Clues:** *"Patrol found footprints and a dropped camera lens cap outside TUR-004 base door; trespasser appears to be an amateur photographer rather than an industrial saboteur."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Dispatch `es-police-squad` (qualified trespass emergency — zero false-alarm fine!) or `pw-security-patrol` to escort/confirm; proactively **Park** the targeted turbine if Phase 2 ladder climbing is suspected to prevent rotor/door injury! If Phase 2 injury occurs, dispatch `es-ems-ambulance` + `es-police-squad` immediately.
- **Resolution Criteria:** Explorer safely escorted off property by Police (or treated & extracted by EMS+Police if injured) and door/fence checked.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero injuries, zero asset damage, zero fines, clean security log.
- **Neglected Consequences:** Viral safety-lapse leak eroding `publicSentimentScore`, minor graffiti cleanup (`\$3.5k`), or serious civilian injury liability (`\$18k` incident/legal fee + mandatory safety inspection).

## 7. Determinism & Verification Checklist
- Strictly gated to `eligibleMaps: [nebraska-great-plains, utah-redrock-canyon, california-coastal-basin]`; wired into `WorkFleetEmergencyEngine.HasQualifyingEmergency` for `es-police-squad` (and `es-ems-ambulance` on Phase 2 injury).
