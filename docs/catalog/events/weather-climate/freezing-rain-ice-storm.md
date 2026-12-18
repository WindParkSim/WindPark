---
specType: EVENT
eventId: "freezing-rain-ice-storm"
displayName: "Freezing Rain & Heavy Glaze Ice Storm"
category: "WEATHER_CLIMATE"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "michigan-upper-peninsula"
  - "colorado-front-range"
  - "nebraska-great-plains"
  - "utah-redrock-canyon"
  - "texas-high-plains"
excludedMaps:
  - "nevada-mojave-desert"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
stressWeight: 5.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 25
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "FREEZING_PRECIP_BAND"
    baseDailyProbability: 0.030
    mapModifierKey: "icingRisk"
    conditionSummary: "Cold season (ambientTempC between -8 and +1 C) with active moisture front."
mapWeightOverrides:
  michigan-upper-peninsula: 2.50
  colorado-front-range: 1.75
  nebraska-great-plains: 0.85
  utah-redrock-canyon: 0.45
  texas-high-plains: 0.40
chainsFrom: []
chainsTo:
  - "rime-icing-rotor-imbalance"
  - "regional-grid-blackout"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "t-XXX", "substation-main"]
  tier3Controllers: ["met-rtu-01", "{uid}-io-nacelle-env", "{uid}-rtu-cms"]
  tier4Sensors: ["site-ice-det-01", "site-temp-01", "{uid}-anem-01", "{uid}-vib-main"]
  nonSensorOperationalSignals: ["WX-205 Freezing Rain & Ice-Throw Warning", "OSHA Ice-Throw Safety Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-026"
---

# Event: Freezing Rain & Heavy Glaze Ice Storm

## 1. Operational Summary & Gameplay Purpose
Supercooled freezing rain coats turbine blades, unheated anemometers, access roads, and substation busbars in heavy glaze ice (`BL-026`). Operators must decide how aggressively to run electro-thermal blade heaters (burning real auxiliary MW), when to park unheated units for controlled de-icing, and whether to enforce an **Ice-Throw Safety Exclusion Zone** before dispatching any field crews near spinning iced rotors.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Dominant in `michigan-upper-peninsula` (`2.50×`) and `colorado-front-range` (`1.75×`), periodic in `nebraska-great-plains` (`0.85×`), occasional in `utah-redrock-canyon` (`0.45×`). Disabled in NV/CA/VA.
- **Triggers:** Cold-season moisture front with ambient temperatures in the `-8°C` to `+1°C` glaze band.
- **Cooldown:** 25 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Freezing Mist Onset | 3–6 hr | `site-ice-det-01` alarms; light blade ice accrues (`10–30%`); `WX-205` advisory issued. | Unheated units begin losing aerodynamic lift. |
| 2 | Heavy Glaze Accretion | 6–18 hr | Heavy ice (`45–90%`) coats unheated blades; unheated anemometers freeze low; high **Ice-Throw Risk** active around spinning rotors; icy roads slow dispatches `+40%`. | Asymmetric shedding triggers `rime-icing-rotor-imbalance`; dispatching crews without Exclusion Zone risks worker strike injury; utility line gallop can chain into `regional-grid-blackout`. |
| 3 | Thaw & Shedding Window | 4–10 hr | Precip ends; warming sun/heaters cause active ice chunks to shed off spinning blades (peak ice-throw hazard until ice drops `< 15%`). | Clears once all fleet blade ice `< 10%` and precip ends. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-ice-det-01` triggers `ICE-201` / `ICE-301`; `{uid}-anem-01` freezes flat on unheated units; `{uid}-vib-main` spikes on asymmetric ice load; station aux power rises when heaters engage.
- **Non-Sensor Signals:** `WX-205` Freezing Rain Advisory; SCADA safety banner noting high ice-throw radius.
- **Qualitative Crew Clues:** Field techs report heavy glaze on access gates and audible ice chunks hitting tower bases during thaw.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Enable Fleet Blade Heaters (`AUTO` or `MANUAL_ON`) in `SitePoliciesWindow` (`BL-026`); park heavily iced unheated turbines; engage **Ice-Throw Safety Exclusion Zone** (`ENFORCE_EXCLUSION_LOCKOUT`) until shedding finishes.
- **Resolution Criteria:** Storm passes and fleet blade ice clears below safe threshold (`< 10%`) with exclusion zone safely released.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero worker injuries, minimal vibration trips, rapid return to high-density cold-air generation.
- **Neglected Consequences:** Dispatching crews under spinning iced blades without Exclusion Zone triggers worker strike injury (`EMS` rescue + OSHA fine); unmitigated glaze causes vibration lockouts or chains into `rime-icing-rotor-imbalance` / `regional-grid-blackout`.

## 7. Determinism & Verification Checklist
- Owned by `WeatherSiteEngine` (ice accretion), `TurbineSubsystemsEngine` (lift loss/heaters), `PlantBessGridEngine` (aux draw), and `WorkFleetEmergencyEngine` (exclusion zone / injury roll) via seeded PRNGs.
