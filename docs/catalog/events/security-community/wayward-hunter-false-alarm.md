---
specType: EVENT
eventId: "wayward-hunter-false-alarm"
displayName: "Wayward Forest Hunter (Mistaken Armed-Assailant Scare)"
category: "SECURITY_COMMUNITY"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "michigan-upper-peninsula"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 4.5
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 60
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "AUTUMN_HUNTING_SEASON_STRAY"
    baseDailyProbability: 0.032
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Autumn Upper Peninsula hunting season (Day 265..340, daylight hours 06:00..18:00) near East/South timber perimeter."
mapWeightOverrides:
  michigan-upper-peninsula: 1.50
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["fence-east", "fence-west", "gate-south"]
  tier3Controllers: ["FNC-002-PIDS-PNL", "FNC-001-PIDS-PNL", "GAT-001-PACS-PNL"]
  tier4Sensors: ["fence-east-pids", "fence-east-radar", "fence-west-pids"]
  nonSensorOperationalSignals: ["SEC-210 Staff Report: Armed Individual in Camo Spotted Near Timber Perimeter", "POL-102 Police All-Clear: Licensed Deer Hunter Escorted Back to Public Land"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Wayward Forest Hunter (Mistaken Armed-Assailant Scare)

## 1. Operational Summary & Gameplay Purpose
Michigan's unforgettable Upper Peninsula regional event (`michigan-upper-peninsula`): during autumn deer-hunting season, a lost local hunter carrying a slung hunting rifle in camouflage wanders right along (or briefly hops over) the forested East/South timberline perimeter tracking a deer. **An on-site field staff member spots the camouflage and rifle from a distance and radios in an alarming `SEC-210` report mistaking them for an armed assailant!** This creates a super tense, ultra-realistic security dilemma—looking almost identical to a `BL-024` *Armed Assault* scare—where sending `es-police-squad` resolves the situation swiftly and calmly (with **zero false-alarm fine** because an armed trespass sighting on an industrial site is always a legitimate Police call!), while revealing the relieved all-clear once officers make contact.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly **`michigan-upper-peninsula`**.
- **Triggers:** Daylight autumn hunting season window (`Day 265..340`, `06:00..18:00`).
- **Cooldown:** 60 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Alarming Staff Sighting & Voluntary Shelter-In-Place | 15–35 min | `fence-east-pids` / `fence-east-radar` pings near timber edge, followed seconds later by an urgent non-sensor **`SEC-210` Field Staff Report**: *"URGENT: Field tech spotted armed individual in full camo with long rifle near East Timber Fence! Crew retreating to ADM-001!"* Field crews automatically pause outdoor jobs in that sector (precautionary shelter-in-place) until cleared. | If operator recklessly sends an unarmed `pw-security-patrol` directly into the timberline before Police arrive, crew refuses/retreats safely with extra fatigue spike (zero gunfire—hunter is peaceful, just startled!). |
| 2 | Police Contact & Relieved All-Clear | Upon `es-police-squad` Completion (or 45 min natural wander-off) | `es-police-squad` arrives, makes safe contact, and logs **`POL-102` All-Clear**: *"Suspect confirmed to be a licensed local deer hunter who strayed across unmarked timber property line; escorted peacefully back to public state forest. Zero threat to facility."* Precautionary shelter-in-place lifts immediately and crews resume normal work! | If completely ignored without Police check, crews remain nervous & outdoor work stays paused for `90–120` minutes until perimeter sweep confirms empty (costing maintenance delay, though zero violence occurs). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Brief `fence-east-pids` (`SEC-201`) + `fence-east-radar` tracking near forested edge (stays near fence rather than charging `ADM-001` or `SUB-001`—subtle clue distinguishing stray hunter from an actual `BL-024` Armed Assault!).
- **Non-Sensor Signals:** Urgent `SEC-210` field staff armed-sighting alert → `POL-102` relieved Police clarification upon resolution.
- **Qualitative Crew Clues:** *"Tech who called it in confirmed through binoculars afterward that the individual was wearing blaze-orange cap trim under a hood and following deer tracks—good call having Police verify safely."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately dispatch `es-police-squad` (100% qualified emergency — **zero false-alarm fine**!) to verify safely and lift crew shelter-in-place quickly; do NOT panic and emergency-stop all turbines (no turbine hardware threat exists—keeping turbines spinning preserves full revenue!).
- **Resolution Criteria:** `es-police-squad` completes perimeter verification (instant clear) OR hunter wanders back into public forest and `pw-security-patrol` confirms area clear after 90 min.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero injuries, zero false-alarm fine, minimal crew downtime, and calm handling preserves full generation revenue (plus slight `+2` local goodwill for courteous handling).
- **Neglected Consequences:** Unnecessary emergency-stopping of turbines costs lost MWh + `pw-emergency-safety-inspection` fees; ignoring the sighting leaves field crews pinned indoors for ~2 hours.

## 7. Determinism & Verification Checklist
- Strictly gated to `michigan-upper-peninsula` during autumn hunting calendar; `HasQualifyingEmergency` returns `true` for `es-police-squad` so legitimate safety calls are NEVER penalized as false alarms.
