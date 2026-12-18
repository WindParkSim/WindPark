---
specType: EVENT
eventId: "extreme-heat-dome"
displayName: "Multi-Day Extreme Heat Dome"
category: "WEATHER_CLIMATE"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nevada-mojave-desert"
  - "california-coastal-basin"
  - "utah-redrock-canyon"
  - "nebraska-great-plains"
  - "texas-high-plains"
excludedMaps:
  - "virginia-atlantic-offshore"
  - "michigan-upper-peninsula"
stressWeight: 4.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 35
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "SUMMER_HIGH_PRESSURE_RIDGE"
    baseDailyProbability: 0.025
    mapModifierKey: "heatWaveRisk"
    conditionSummary: "Summer window (Day 150..255) with baseline ambient temp >= 24 C."
mapWeightOverrides:
  nevada-mojave-desert: 2.20
  california-coastal-basin: 1.55
  utah-redrock-canyon: 1.35
  nebraska-great-plains: 0.85
  texas-high-plains: 1.25
chainsFrom: []
chainsTo:
  - "bess-thermal-runaway-cascade"
  - "substation-xfmr-cooling-dga-creep"
  - "utility-psps-blackout"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "substation-main", "bess-01", "t-XXX"]
  tier3Controllers: ["met-rtu-01", "sub-rtu-xfmr", "bess-plc-bms", "{uid}-io-generator", "{uid}-plc-converter"]
  tier4Sensors: ["site-temp-01", "sub-xfmr-oil-temp", "bess-hvac-temp", "{uid}-conv-temp", "{uid}-gen-stator-temp"]
  nonSensorOperationalSignals: ["WX-204 Multi-Day Heat Advisory", "Peak Utility Load Price Surge"]
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-005"
  - "BL-032"
---

# Event: Multi-Day Extreme Heat Dome

## 1. Operational Summary & Gameplay Purpose
A stagnant upper-level high-pressure ridge traps extreme heat (`40–48°C` daytime peaks) over the site for 2–4 simulated days. Warm air drops air density (`ρ`), reducing aerodynamic yield at the exact moment regional air-conditioning demand drives electricity prices to `2×+` peaks—putting operators in a classic utility dilemma: push turbines, BESS, and the 138 kV transformer hard for huge revenue, or proactively apply `70–85%` thermal derate caps to avoid over-temp trips and winding insulation damage.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Highest weight on `nevada-mojave-desert` (`2.20×`) and `california-coastal-basin` (`1.55×`), moderate on `utah-redrock-canyon` (`1.35×`) and `nebraska-great-plains` (`0.85×`).
- **Triggers:** Summer seasonal roll scaled by `heatWaveRisk`.
- **Cooldown:** 35 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Thermal Buildup | 12–18 hr | Daytime highs climb `+8°C` above seasonal mean; wholesale evening prices surge `+45%`; `WX-204` issued. | Progresses into Peak Heat Dome next afternoon. |
| 2 | Peak Heat Dome | 36–72 hr | Ambient `41–48°C`; air density drops `10–14%`; gearbox/converter/stator/transformer/BESS rack temps climb rapidly under full load; outdoor crew stamina drains `1.4×` faster. | Fouled cooling filters or neglected BESS HVAC escalate into `THERM-401`, `XFMR-401`, or `bess-thermal-runaway-cascade`. |
| 3 | Ridge Breakdown | 12–18 hr | Ambient cools back toward seasonal baseline; wholesale prices normalize. | Clears cleanly when peak ambient drops below heat-dome threshold. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-temp-01` elevated; `sub-xfmr-oil-temp` raises `XFMR-201`; `bess-rack-1..4` cell temps & `bess-hvac-temp` climb; turbine converter/stator sensors trigger PLC soft thermal derating or `THERM-401` trips.
- **Non-Sensor Signals:** `WX-204` Heat Dome Advisory and elevated market clearing prices.
- **Qualitative Crew Clues:** Field techs report blistering nacelle cooling bays and heavy radiator fan duty cycles.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Apply proactive `85%` or `70%` thermal derate caps on hot/fouled turbines; clean dirty cooling filters/radiators (`pw-cooling-filter-service` / `pw-substation-cooling`) before afternoon peaks; monitor BESS C-rate cycling & HVAC; rotate crew rest earlier due to accelerated heat fatigue.
- **Resolution Criteria:** Heat dome breaks naturally at end of Phase 3 without unmitigated transformer/BESS fire lockouts.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Massive peak-price revenue captured via smart derating and well-cooled BESS evening arbitrage.
- **Neglected Consequences:** Forced `THERM-401` / `XFMR-401` trips during peak prices, accelerated transformer/stator winding aging, crew heat exhaustion (`BL-044` defect risk), or chaining into `bess-thermal-runaway-cascade` / `utility-psps-blackout`.

## 7. Determinism & Verification Checklist
- Seeded temperature anomaly curve in `WeatherSiteEngine`; thermal physics evaluated cleanly via `PlantBessGridEngine` & `TurbineSubsystemsEngine` with zero cross-engine imports.
