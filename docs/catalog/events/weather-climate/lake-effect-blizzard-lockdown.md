---
specType: EVENT
eventId: "lake-effect-blizzard-lockdown"
displayName: "Multi-Day Blizzard & Snowdrift Access Lockdown"
category: "WEATHER_CLIMATE"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "michigan-upper-peninsula"
  - "colorado-front-range"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "utah-redrock-canyon"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 5.0
zoneScope: "main-haul-road"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 35
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "WINTER_BLIZZARD_BAND"
    baseDailyProbability: 0.028
    mapModifierKey: "icingRisk"
    conditionSummary: "Deep winter (Day 320..75, ambientTempC <= -4 C) with strong NW/W wind >= 14 m/s."
mapWeightOverrides:
  michigan-upper-peninsula: 2.20
  colorado-front-range: 1.60
chainsFrom: []
chainsTo:
  - "lost-mountain-hiker"
  - "rime-icing-rotor-imbalance"
otHierarchyMapping:
  tier2HostTargets: ["met-mast-01", "gate-south", "culvert-south"]
  tier3Controllers: ["met-rtu-01", "pacs-panel-gates", "culvert-south-rtu"]
  tier4Sensors: ["site-wind-anem-01", "site-precip-01", "site-temp-01", "gate-south-pacs"]
  nonSensorOperationalSignals: ["WX-302 Winter Blizzard Road Closure Advisory", "County Highway Snow-Closure Notice"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-026"
  - "BL-011"
---

# Event: Multi-Day Blizzard & Snowdrift Access Lockdown

## 1. Operational Summary & Gameplay Purpose
Intense Great Lakes lake-effect snowbands (Michigan) or alpine upslope blizzards (Colorado) bury county access roads under 3–6 ft drifts for 24–60 simulated hours. External contractors, heavy cranes, and routine municipal highway vehicles are **completely blocked outside the gate**—leaving only on-site Plant Field Crews (managing limited stamina) and remote SCADA controls to keep the farm generating through high winter electricity prices.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly `michigan-upper-peninsula` (`2.20×`) and `colorado-front-range` (`1.60×`).
- **Triggers:** Deep winter cold (`<= -4°C`) + strong wind (`>= 14 m/s`).
- **Cooldown:** 35 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Blizzard Warning | 4–8 hr | `WX-302` issued; snow intensity builds; external dispatch ETAs double. | County highway closes when snow accumulation hits threshold. |
| 2 | Whiteout & Road Lockdown | 18–48 hr | `GAT-001` external access blocked (contractors/cranes put on weather hold/standby); aerial helicopter SAR grounded; on-site crews face `1.5×` travel time & faster fatigue; high cold-air wind yields peak winter power prices. | On Colorado, whiteout can chain into `lost-mountain-hiker`; neglected crew stamina pushes `BL-044` error risk. |
| 3 | Snow-Clearing & Reopening | 6–12 hr | Snow stops; road stays blocked until either county plows clear automatically (12 hr) OR operator dispatches `pw-grounds-facility-check` / `ec-civil-culvert-earthworks` to plow out immediately. | Clears once main road access reopens. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-precip-01` heavy frozen precip, `site-temp-01` `-18°C` to `-6°C`, `site-wind-anem-01` gusting `16–23 m/s`, possible windblown radar clutter on perimeter PIDS.
- **Non-Sensor Signals:** `WX-302` Blizzard & County Highway Closure notice in Operational Log.
- **Qualitative Crew Clues:** On-site crews report zero visibility past 20 meters and waist-deep drifts at South Gate.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Pre-position rested on-site crews before lockdown; defer non-critical LOTO work; use remote PLC reboots/derating; dispatch `pw-grounds-facility-check` once snow eases to reopen the gate early.
- **Resolution Criteria:** Snowstorm exits and `GAT-001`/`ROD-001` road access flag returns to `OPEN`.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Strong winter-peak revenue earned while keeping on-site crews rested and avoiding crane standby traps.
- **Neglected Consequences:** Exhausted on-site crews trigger `BL-044` defects; booked heavy cranes rack up expensive daily standby fees; on Colorado, whiteout raises `lost-mountain-hiker` emergency probability.

## 7. Determinism & Verification Checklist
- Seeded duration and road-closure state in `WeatherSiteEngine` → read by `WorkFleetEmergencyEngine` via read-only snapshot (zero cross-engine imports).
