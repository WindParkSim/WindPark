---
specType: EVENT
eventId: "haboob-dust-storm"
displayName: "Haboob Desert Dust Storm"
category: "WEATHER_CLIMATE"
structure: "ONE_SHOT"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "nevada-mojave-desert"
  - "utah-redrock-canyon"
  - "texas-high-plains"
excludedMaps:
  - "nebraska-great-plains"
  - "colorado-front-range"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
stressWeight: 3.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 20
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "CONVECTIVE_DUST_WALL"
    baseDailyProbability: 0.035
    mapModifierKey: "dustFoulingRisk"
    conditionSummary: "Warm dry desert outflow (Day 120..290, ambientTempC >= 22 C, dry soil)."
mapWeightOverrides:
  nevada-mojave-desert: 2.30
  utah-redrock-canyon: 1.55
  texas-high-plains: 0.85
chainsFrom:
  - "localized-gust-front"
chainsTo:
  - "substation-xfmr-cooling-dga-creep"
  - "bess-thermal-runaway-cascade"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "t-XXX", "substation-main", "bess-01", "fence-west"]
  tier3Controllers: ["met-rtu-01", "{uid}-io-nacelle-env", "sub-rtu-xfmr", "bess-rtu-safety", "pids-panel-west"]
  tier4Sensors: ["{uid}-intake-dp", "sub-intake-dp", "bess-hvac-temp", "fence-west-radar", "site-wind-anem-01"]
  nonSensorOperationalSignals: ["WX-208 Severe Dust Storm / Haboob Warning"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-032"
  - "BL-040"
---

# Event: Haboob Desert Dust Storm

## 1. Operational Summary & Gameplay Purpose
A towering wall of desert silt and sand sweeps across Nevada's mesa or Utah's canyon over 60–120 minutes, rapidly clogging turbine nacelle/converter intake filters (`+25–45%` fouling), substation radiator banks, and BESS HVAC intakes while triggering perimeter radar clutter and accelerating blade leading-edge sand abrasion. Operators who quickly engage **HVAC Smoke/Dust Recirculation** (`BL-032`) cut filter fouling by `70%` and avoid subsequent thermal derates!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly `nevada-mojave-desert` (`2.30×`) and `utah-redrock-canyon` (`1.55×`).
- **Triggers:** Warm-season dry convective outflow or escalation from `localized-gust-front`.
- **Cooldown:** 20 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Dust Wall Passage | 60–120 min | Zero visibility halts outdoor dispatches & crane lifts; gust surge `16–24 m/s`; rapid intake filter ΔP climb (`+25–45%` unless `SMOKE_RECIRC` enabled); perimeter radar triggers benign clutter warnings; modest blade LEE abrasion (`+1.5%`). | Uncleaned filters subsequently overheat during the next hot afternoon, chaining into `substation-xfmr-cooling-dga-creep` or `bess-thermal-runaway-cascade`. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-intake-dp` & `sub-intake-dp` climb rapidly (`COOL-201` High Intake Filter ΔP); perimeter radar fires nuisance `WARNING` alerts; `site-wind-anem-01` spikes.
- **Non-Sensor Signals:** `WX-208` Dust Storm Advisory (15–30 minutes advance notice).
- **Qualitative Crew Clues:** Post-storm techs pull packed red/tan silt cakes from nacelle pre-filters and wipe down optical cameras.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately toggle **HVAC Smoke/Dust Recirculation** (`SMOKE_RECIRC`) in `SitePoliciesWindow` (`BL-032`), then return to `FRESH_AIR` once dust clears; avoid dispatching Police on obvious storm radar clutter; schedule `pw-cooling-filter-service` on units with high ΔP.
- **Resolution Criteria:** Dust wall clears after 60–120 minutes; operator restores normal intake airflow and cleans any clogged filters.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Minimal filter fouling (`< 10%`) and zero false-dispatch police fines.
- **Neglected Consequences:** Heavily clogged filters throttle cooling airflow during desert heat, triggering thermal derates, `THERM-401` trips, and substation/BESS overheating.

## 7. Determinism & Verification Checklist
- Deterministic dust-rate integration in `TurbineSubsystemsEngine` & `PlantBessGridEngine` reading `WeatherSiteState` (zero cross-engine imports).
