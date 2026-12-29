---
specType: EVENT
eventId: "seismic-tremor-inspection-lockout"
displayName: "Regional Seismic Tremor & Mandatory Structural Lockout"
category: "ENVIRONMENTAL_HAZARDS"
structure: "ONE_SHOT"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "california-coastal-basin"
  - "nevada-mojave-desert"
  - "utah-redrock-canyon"
  - "colorado-front-range"
excludedMaps:
  - "nebraska-great-plains"
  - "michigan-upper-peninsula"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 4.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 120
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "REGIONAL_FAULT_SLIP"
    baseDailyProbability: 0.009
    mapModifierKey: "seismicRisk"
    conditionSummary: "Unannounced M4.5–M5.8 regional seismic tremor exceeding tower accelerometer trip thresholds."
mapWeightOverrides:
  california-coastal-basin: 2.10
  nevada-mojave-desert: 0.65
  utah-redrock-canyon: 0.45
  colorado-front-range: 0.25
chainsFrom: []
chainsTo:
  - "coastal-tsunami-advisory"
  - "regional-grid-blackout"
otHierarchyMapping:
  tier2HostTargets: ["t-XXX", "substation-main", "fence-west", "fence-east"]
  tier3Controllers: ["{uid}-RTU-CMS", "SUB-001-RTU-XFMR", "FNC-001-PIDS-PNL", "FNC-002-PIDS-PNL"]
  tier4Sensors: ["{uid}-tower-accel", "fence-west-seismic", "fence-east-seismic", "sub-xfmr-buchholz"]
  nonSensorOperationalSignals: ["GEO-401 USGS M5.1 Regional Seismic Event: Mandatory Post-Quake Safety Lockout"]
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-040"
---

# Event: Regional Seismic Tremor & Mandatory Structural Lockout

## 1. Operational Summary & Gameplay Purpose
With zero advance warning, a moderate M4.5–M5.8 regional earthquake rolls through California, Nevada, or Utah. Buried perimeter seismic sensors (`fence-*-seismic`) and every turbine's tower accelerometer (`{uid}-tower-accel`) trip simultaneously—locking out a subset (or all) of the fleet and substation relays under a **mandatory post-seismic safety inspection hold** (`pw-emergency-safety-inspection` / `pw-grounds-facility-check`). Operators must triage crew stamina across multiple simultaneous inspections (and check whether the Buchholz relay tripped the main transformer) to get the park generating again swiftly!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Tectonically active western onshore maps (`california-coastal-basin` `2.10×`, `nevada-mojave-desert` `0.65×`, `utah-redrock-canyon` `0.45×`, `colorado-front-range` `0.25×`).
- **Triggers:** Unannounced seeded random seismic roll scaled by `seismicRisk`.
- **Cooldown:** 120 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Seismic Wave & Fleet Lockout | Instant + Post-Quake Inspection Queue | Simultaneous `SEIS-401` alarms on `fence-*-seismic` & `{uid}-tower-accel`; `40–100%` of turbines automatically enter `SAFETY_LOCKOUT` requiring `pw-emergency-safety-inspection` before restart; `20%` chance main transformer Buchholz slosh trips `SUB-001` (`ec-hv-electrical-contractor` check); `10%` chance a weak foundation/culvert takes minor civil damage; on California coast, `8%` chance to chain into `coastal-tsunami-advisory` or `regional-grid-blackout`. | Rushing exhausted crews (`<= 20%` stamina) across 18 California units triggers `BL-044` failed/botched inspection rolls! |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Simultaneous spikes on `fence-west-seismic`, `fence-east-seismic`, and every `{uid}-tower-accel` (`SEIS-401` CRITICAL); optional `sub-xfmr-buchholz` trip.
- **Non-Sensor Signals:** `GEO-401` USGS Seismic Telemetry Bulletin confirming magnitude & epicenter (immediately clarifying that buried perimeter seismic triggers are an earthquake, NOT a tunneling intruder!).
- **Qualitative Crew Clues:** *"Foundation anchor bolts, tower flanges, and nacelle yaw deck inspected post-tremor on TUR-007—no structural cracking; unit cleared for resync."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Do NOT dispatch Police for the simultaneous perimeter seismic triggers; prioritize BESS discharge to cover grid demand while rotating Plant Crews through `pw-emergency-safety-inspection` (Park + LOTO) starting with highest-MW turbines first, resting crews before stamina falls below `20%`.
- **Resolution Criteria:** All locked-out turbines pass `pw-emergency-safety-inspection` and any tripped substation Buchholz relay is inspected/cleared.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Methodical crew rotation restores fleet quickly with zero false police fines and zero `BL-044` fatigue errors.
- **Neglected Consequences:** Prolonged fleet-wide revenue blackout, or fatiguing crews into `BL-044` botched inspections/accidental damage.

## 7. Determinism & Verification Checklist
- Deterministic magnitude, locked-out turbine subset, and Buchholz slosh roll via `WEATHER_SITE` / `CHAOS_ENGINE` substreams; `HasQualifyingEmergency` returns `false` for Police on seismic triggers.
