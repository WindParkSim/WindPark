---
specType: EVENT
eventId: "coastal-tsunami-advisory"
displayName: "Coastal Tsunami Surge Warning & Offshore Vessel Recall"
category: "OFFSHORE_MARINE"
structure: "ONE_SHOT"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "virginia-atlantic-offshore"
  - "california-coastal-basin"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "texas-high-plains"
stressWeight: 5.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 365
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "DISTANT_OCEANIC_MEGAQUAKE"
    baseDailyProbability: 0.0015
    mapModifierKey: "seismicRisk"
    conditionSummary: "Extremely rare distant oceanic earthquake triggers NOAA Tsunami Advisory (gated by coastalTsunamiRisk > 0.05)."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "COASTAL_SEISMIC_TRIGGER"
    baseDailyProbability: 0.08
    mapModifierKey: "seismicRisk"
    conditionSummary: "Rare chain following seismic-tremor-inspection-lockout on California coast."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.40
  california-coastal-basin: 0.80
chainsFrom:
  - "seismic-tremor-inspection-lockout"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["metocean-buoy-01", "offshore-platform", "om-building"]
  tier3Controllers: ["MET-001-RTU", "SUB-001-RTU-AUX"]
  tier4Sensors: ["SUB-001-DC-125V"]
  nonSensorOperationalSignals: ["MAR-405 NOAA Coastal Tsunami Advisory: Immediate Marine Evacuation & Port Securing", "NOAA/NDBC Marine Buoy Swell Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Coastal Tsunami Surge Warning & Offshore Vessel Recall

## 1. Operational Summary & Gameplay Purpose
An extremely rare (`~once per 1–2 simulated years`) distant oceanic earthquake triggers a **NOAA Coastal Tsunami Advisory** along the Virginia Atlantic coast (or California coastal basin). While deep-water monopiles on Virginia survive well, coastal port surges threaten docked CTVs, onshore port BESS yards, and offshore boat-landing crews—requiring immediate recall of vessels to deep water / safe elevation, temporary suspension of all port/offshore dispatches for 6–10 hours, and a quick post-surge inspection of the port/platform!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly maps with `environmentProfile.coastalTsunamiRisk > 0.05` (`virginia-atlantic-offshore` `0.14`, `california-coastal-basin` `0.08`). Zero inland maps.
- **Triggers:** Very rare distant oceanic quake (`0.0015/day`) or `8%` chain after `seismic-tremor-inspection-lockout` on California.
- **Cooldown:** 365 simulated days (at most once per simulated year).

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Tsunami Surge Advisory | 6–10 hr | `MAR-405` EMERGENCY Tsunami Advisory (2 hr advance warning before surge arrival); on Virginia Offshore, all CTV/boat-landing transfers MUST be suspended and active offshore work orders recalled before surge hits; onshore port gate & coastal roads temporarily close; surge wave passes (`+2.5 m` anomalous swell spike on `site-wave-hs-01`); post-advisory `pw-grounds-facility-check` clears port/platform. | Failing to pause offshore boat transfers before surge arrives risks capsized CTV emergency (`USCG SAR` + severe fine + crew injury!). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-wave-hs-01` registers anomalous long-period surge pulse; offshore monopile vibration accelerometers log brief wave-impact blip.
- **Non-Sensor Signals:** `MAR-405` NOAA National Tsunami Warning Center Bulletin & All-Clear Notice.
- **Qualitative Crew Clues:** *"Port terminal storm gates secured ahead of tidal surge; CTV fleet stood safely offshore in deep water and returned undamaged after USCG all-clear."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately recall/hold any active offshore boat dispatches & enforce temporary `STORM_DEFENSIVE` / exclusion hold during the 6–10 hour advisory window; run post-surge `pw-grounds-facility-check` on port/platform once NOAA lifts the advisory.
- **Resolution Criteria:** Tsunami advisory expires cleanly and post-surge safety check confirms no coastal infrastructure damage.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero injuries, zero vessel damage, minimal generation loss (turbines can remain generating on Virginia if winds are nominal!).
- **Neglected Consequences:** Boat-transfer accident during surge (`USCG SAR`, crew injury, OSHA penalty, vessel repair cost).

## 7. Determinism & Verification Checklist
- Strictly gated on `environmentProfile.coastalTsunamiRisk > 0.05` (validated by `BL-023` biome invariants).
