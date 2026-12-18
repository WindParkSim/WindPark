---
specType: EVENT
eventId: "derecho-squall-line"
displayName: "Derecho Severe Squall Line"
category: "WEATHER_CLIMATE"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nebraska-great-plains"
  - "michigan-upper-peninsula"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "texas-high-plains"
excludedMaps:
  - "virginia-atlantic-offshore"
stressWeight: 5.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 45
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "SEVERE_CONVECTIVE_FRONT"
    baseDailyProbability: 0.018
    mapModifierKey: "severeStormRisk"
    conditionSummary: "Warm-season convective instability (Day 110..275, ambientTempC >= 18) rolled via WEATHER_SITE PRNG."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "THUNDERSTORM_ESCALATION"
    baseDailyProbability: 0.08
    mapModifierKey: "severeStormRisk"
    conditionSummary: "An active passing-convective-thunderstorm wrench escalates into an organized bow-echo derecho."
mapWeightOverrides:
  nebraska-great-plains: 1.40
  michigan-upper-peninsula: 1.15
  colorado-front-range: 1.00
  utah-redrock-canyon: 0.70
  texas-high-plains: 0.80
chainsFrom:
  - "passing-convective-thunderstorm"
chainsTo:
  - "brush-wildfire-front"
  - "regional-grid-blackout"
  - "pitch-backup-overspeed-crisis"
  - "blade-delamination-propagation"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "site-lidar-01", "t-XXX", "feeder-a..h"]
  tier3Controllers: ["met-rtu-01", "lidar-rtu-01", "{uid}-plc-pitch", "feeder-a-ied"]
  tier4Sensors: ["site-wind-anem-01", "site-precip-01", "{uid}-lps-cnt", "{uid}-pitch-enc"]
  nonSensorOperationalSignals: ["WX-203 Mesoscale Severe Derecho Watch", "WX-301 Active Squall Line Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-029"
  - "BL-031"
---

# Event: Derecho Severe Squall Line

## 1. Operational Summary & Gameplay Purpose
A fast-moving continental bow-echo derecho sweeps across the wind farm with violent straight-line winds (`24–34 m/s`), torrential rain, intense cloud-to-ground lightning, and wind-driven hail. Operators get a brief advance mesoscale forecast window to switch to **High-Wind Load Shed**, proactively feather vulnerable or degraded-pitch units, recall outdoor field crews, and buffer grid volatility with the BESS before the front hits.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Inland onshore corridors (`nebraska-great-plains` peak `1.40×`, `michigan-upper-peninsula` `1.15×`, `colorado-front-range` `1.00×`, `utah-redrock-canyon` `0.70×`). Excluded offshore (which uses `atlantic-noreaster-cyclone`).
- **Trigger Paths:** Warm-season atmospheric instability (`TIME_SEASONAL` + `WEATHER_CONDITION`) or escalation from `passing-convective-thunderstorm`.
- **Cooldown:** 45 simulated days site-wide.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Squall Line Approach | 45–90 min | `WX-203` forecast warning; barometer drops, wind builds `12 → 19 m/s`, lightning advisory. | Automatic progression when front arrives. |
| 2 | Bow-Echo Core Impact | 60–120 min | Gusts spike `24–34 m/s` (past cut-out), heavy rain (`18–35 mm/h`), multiple LPS lightning rolls, heavy crane standby, outdoor crew weather hold. | Units with ignored `PITCH-201` risk `pitch-backup-overspeed-crisis`; lightning rolls can ignite `brush-wildfire-front` or trigger `regional-grid-blackout`. |
| 3 | Trailing Stratiform Clearing | 60–90 min | Winds subside `16 → 10 m/s`, rain tapers; post-storm inspections & automatic/manual re-cut-in begin. | Event clears once winds fall below `18 m/s` and storm front exits. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-wind-anem-01` spikes past cut-out (`WX-301` / `HIGH_WIND_CUT_OUT`), `site-precip-01` surges, `{uid}-lps-cnt` increments (`LPS-101`/`LPS-201`), nacelle moisture sensors alert if seals are weak (`rain-nacelle-seal-ground-fault`).
- **Non-Sensor Signals:** Mesoscale Severe Derecho Watch (`WX-203`) issued 45–90 minutes ahead of core arrival.
- **Qualitative Crew Clues:** Post-storm rounds note windblown debris on fence lines, tripped reclosers, or hail pitting on leading edges.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Shift fleet posture to `STORM_DEFENSIVE` or apply `High-Wind Load Shed` feathering; park any turbine with degraded pitch backup reserve; charge BESS ahead of possible grid trip; recall outdoor crews before wind exceeds `24 m/s`.
- **Resolution Criteria:** Squall core exits (`windSpeedMps < 18` for 30 continuous ticks) and any resulting trips/fires/lockouts are stabilized.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero overspeed or crew injuries; turbines resume generation smoothly after re-cut-in (`20 m/s`).
- **Neglected Consequences:** Running Aggressive Over-Boost or ignoring `PITCH-201` risks catastrophic overspeed damage; outdoor crews caught in the squall suffer injury (`EMS` required) and OSHA fines; lightning rolls can chain into `brush-wildfire-front`, `regional-grid-blackout`, or `blade-delamination-propagation`.

## 7. Determinism & Verification Checklist
- Seeded via `WEATHER_SITE` and `CHAOS_ENGINE` substreams; zero Chaos internals exposed in `ScadaSnapshot`.
- Regression test verifies Phase 1 advance warning → Phase 2 cut-out & crew lockout → Phase 3 recovery under deterministic seed.
