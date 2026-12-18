---
specType: EVENT
eventId: "wildfire-regional-smoke-plume"
displayName: "Regional Wildfire Heavy Smoke Plume"
category: "ENVIRONMENTAL_HAZARDS"
structure: "ONE_SHOT"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "california-coastal-basin"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "nebraska-great-plains"
  - "michigan-upper-peninsula"
  - "nevada-mojave-desert"
  - "texas-high-plains"
excludedMaps:
  - "virginia-atlantic-offshore"
stressWeight: 3.0
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 25
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "OFFSITE_REGIONAL_FIRE_SMOKE"
    baseDailyProbability: 0.025
    mapModifierKey: "wildfireRisk"
    conditionSummary: "Dry summer/autumn window (Day 170..310) when an off-site regional fire drifts heavy ash/PM2.5 smoke across the park."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "POST_SITE_WILDFIRE_SMOKE"
    baseDailyProbability: 0.60
    mapModifierKey: "wildfireRisk"
    conditionSummary: "Chained from dry-santa-ana-wind-event or residual smoke from brush-wildfire-front."
mapWeightOverrides:
  california-coastal-basin: 2.30
  colorado-front-range: 1.45
  utah-redrock-canyon: 1.00
  nebraska-great-plains: 0.80
  nevada-mojave-desert: 0.65
  michigan-upper-peninsula: 0.60
  texas-high-plains: 0.70
chainsFrom:
  - "dry-santa-ana-wind-event"
  - "brush-wildfire-front"
chainsTo:
  - "substation-xfmr-cooling-dga-creep"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "t-XXX", "substation-main", "bess-01"]
  tier3Controllers: ["met-rtu-01", "{uid}-io-nacelle-env", "sub-rtu-xfmr", "bess-rtu-safety"]
  tier4Sensors: ["{uid}-intake-dp", "sub-intake-dp", "{uid}-smoke-01", "bess-hvac-temp"]
  nonSensorOperationalSignals: ["WX-209 Regional Wildfire Air Quality / Heavy Smoke Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-032"
  - "BL-040"
---

# Event: Regional Wildfire Heavy Smoke Plume

## 1. Operational Summary & Gameplay Purpose
An off-site regional wildfire 40 miles upwind blankets the wind park in dense ash and PM2.5 smoke for 12–24 hours (`BL-032`). There is **no direct flame threat on site** (so dispatching Fire Department trucks is unnecessary and risks a false-alarm strike!), but heavy soot clogs unfiltered nacelle, converter, BESS, and substation cooling intakes (`+20–35%` ΔP) and elevates outdoor crew fatigue unless operators switch on **HVAC Smoke Recirculation (`SMOKE_RECIRC`)** in `SitePoliciesWindow`!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** All `ONSHORE` maps (peak on `california-coastal-basin` `2.30×` and `colorado-front-range` `1.45×`; can even drift across Nevada/Michigan during western/Canadian smoke seasons). Excluded offshore.
- **Triggers:** Dry-season regional smoke drift or chained from `dry-santa-ana-wind-event` / `brush-wildfire-front`.
- **Cooldown:** 25 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Smoke Blanket | 12–24 hr | `WX-209` Air Quality Advisory logged; optical nacelle smoke detectors may show mild nuisance haze (`WARNING`, not `FIRE-401` thermal fire); intake filter ΔP climbs rapidly (`+20–35%`) unless `SMOKE_RECIRC` is enabled; outdoor crew stamina drains `1.25×` faster. | Neglected filter fouling leads directly into `substation-xfmr-cooling-dga-creep` or `THERM-401` turbine trips on the next warm day. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-intake-dp` & `sub-intake-dp` trend upward (`COOL-201`); nacelle temps stay normal (confirming no real nacelle fire!).
- **Non-Sensor Signals:** `WX-209` Regional Wildfire Smoke & Ash Advisory (clearly notes off-site regional source—no on-site flames).
- **Qualitative Crew Clues:** *"Thick orange haze and falling white ash across the yard; no fire on property—recommend closing fresh-air intake dampers until wind shifts."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Toggle **HVAC Smoke Recirculation** (`SMOKE_RECIRC`) in `SitePoliciesWindow` (`BL-032`) for the duration of the plume; do NOT dispatch 911 Fire trucks (no qualifying on-site fire); return to `FRESH_AIR` once smoke clears and schedule `pw-cooling-filter-service` on any clogged units.
- **Resolution Criteria:** Smoke plume clears naturally after 12–24 hours; operator returns HVAC policy to `FRESH_AIR`.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Filter fouling reduced `75%`, zero thermal trips, zero false-alarm fire fines.
- **Neglected Consequences:** Clogged intakes cause downstream thermal derating & chains into `substation-xfmr-cooling-dga-creep`; panicking and calling 911 Fire earns a municipal false-dispatch strike.

## 7. Determinism & Verification Checklist
- `HasQualifyingEmergency` returns `false` for off-site smoke plume (no active site fire); deterministic intake fouling rate in `TurbineSubsystemsEngine` & `PlantBessGridEngine`.
