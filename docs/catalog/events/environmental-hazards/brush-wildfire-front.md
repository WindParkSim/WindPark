---
specType: EVENT
eventId: "brush-wildfire-front"
displayName: "Site Brush & Ridge Wildfire Front"
category: "ENVIRONMENTAL_HAZARDS"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "california-coastal-basin"
  - "colorado-front-range"
  - "nebraska-great-plains"
  - "michigan-upper-peninsula"
  - "utah-redrock-canyon"
  - "nevada-mojave-desert"
  - "texas-high-plains"
excludedMaps:
  - "virginia-atlantic-offshore"
stressWeight: 6.5
zoneScope: "sector-north"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 730
triggers:
  - triggerKind: "EQUIPMENT_STATE"
    sourceTag: "BURNING_NACELLE"
    baseDailyProbability: 0.65
    mapModifierKey: "wildfireRisk"
    conditionSummary: "Active burning turbine nacelle drops glowing debris onto vegetation (gated by vegetationFuelDensity >= 0.20)."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "LIGHTNING_STRIKE"
    baseDailyProbability: 0.015
    mapModifierKey: "wildfireRisk"
    conditionSummary: "Dry lightning strike during passing-convective-thunderstorm or derecho-squall-line."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "ARSON_TRESPASS"
    baseDailyProbability: 0.001
    mapModifierKey: "wildfireRisk"
    conditionSummary: "Extremely rare malicious arson ignition during an unresolved security intrusion or severe community-protest-escalation."
mapWeightOverrides:
  california-coastal-basin: 2.60
  colorado-front-range: 1.35
  nebraska-great-plains: 0.90
  michigan-upper-peninsula: 0.45
  utah-redrock-canyon: 0.35
  nevada-mojave-desert: 0.05
  texas-high-plains: 0.65
chainsFrom:
  - "dry-santa-ana-wind-event"
  - "passing-convective-thunderstorm"
  - "derecho-squall-line"
  - "yaw-brake-drag-heat-cascade"
  - "legacy-gearbox-fatigue-cluster"
  - "pitch-backup-overspeed-crisis"
  - "perimeter-intrusion-sabotage-chain"
chainsTo:
  - "wildfire-regional-smoke-plume"
otHierarchyMapping:
  tier2HostTargets: ["fence-west", "fence-east", "gate-north", "t-XXX", "substation-main"]
  tier3Controllers: ["met-rtu-01", "sub-rtu-xfmr", "{uid}-io-nacelle-env"]
  tier4Sensors: ["site-temp-01", "{uid}-smoke-01", "{uid}-intake-dp", "sub-thermal-cam", "bess-thermal-cam"]
  nonSensorOperationalSignals: ["FIRE-401 Brush Wildfire Front Active", "Field Crew Firebreak Observation"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-032"
---

# Event: Site Brush & Ridge Wildfire Front

## 1. Operational Summary & Gameplay Purpose
Upgraded from existing `BL-023`/`BL-006` rule `sector-north-wildfire-front`: a multi-trigger brush/grass/timber wildfire ignites along the wind farm's vegetated perimeter or below a burning turbine nacelle. Driven by real map fuel density (`vegetationFuelDensity`), it is **highly probable in California's Coastal Basin** (especially during `dry-santa-ana-wind-event`), **moderate in Colorado and Nebraska**, **virtually impossible in sparse Nevada desert (`0.05×`)**, and **completely disabled on Virginia Offshore (`0.0`)**. Once a sector burns, realistic **2+ simulated year (730-day) vegetation regrowth cooldown** locks out repeat wildfires in that sector!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** All `ONSHORE` maps scaled by `wildfireRisk` and `vegetationFuelDensity >= 0.20` (suppressing Nevada except in extreme freak brush pockets). Excluded on `virginia-atlantic-offshore`.
- **Weighted Multi-Path Triggers:**
  1. `BURNING_NACELLE` (`0.65` base — *likely* whenever an active turbine nacelle fire burns above dry grass/chaparral).
  2. `LIGHTNING_STRIKE` (`0.015` base — *rare* convective/dry lightning strike).
  3. `ARSON_TRESPASS` (`0.001` base — *extremely rare* malicious ignition if an intruder/saboteur goes unchecked).
- **Cooldown:** **730 simulated days** (2+ years) per burned sector (`sector-north`) while natural vegetation regrows.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Spot Ignition & Smoke Onset | 15–45 min | Downwind optical smoke detectors & `sub-thermal-cam` detect heat/smoke; `FIRE-401` EMERGENCY fires; heavy smoke rapidly fouls turbine/substation air intakes unless `HVAC Smoke Recirculation` (`BL-032`) is engaged. | Without Fire Brush Engine dispatch (`es-fire-wildfire`), flame front spreads toward collector lines & pad roads. |
| 2 | Advancing Brush Front | 1–4 hr | Outdoor routine maintenance locked out in threatened sector; feeder trip risk on heat-exposed overhead collector spans; smoke plume clogs unfiltered nacelles (`+40%` ΔP). | Uncontained fire scorches perimeter fences, cables, and tower bases (`\$120k+` civil/electrical damage + regulatory liability fines). |
| 3 | Containment & 2-Year Burn Scar | Upon Fire Dispatch Completion | `es-fire-wildfire` (+ `es-fire-pumper` if near switchyard/BESS) contains & extinguishes the front; `pw-grounds-facility-check` / `ec-civil-culvert-earthworks` repairs scorched fence/firebreak; 730-day sector regrowth cooldown starts. | Cleanly resolved once extinguished and perimeter cleared. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-smoke-01` & `{uid}-intake-dp` surge downwind; `sub-thermal-cam` / `bess-thermal-cam` warn of elevated perimeter IR heat; `FIRE-401` EMERGENCY active.
- **Non-Sensor Signals:** Field crew radio sighting logged in Operational Log; county fire advisory.
- **Qualitative Crew Clues:** *"Field crew reports heavy brush smoke and 10-foot flame front cresting the north ridgeline; requesting Brush Engine wildfire suppression immediately. Post-fire survey confirms northern grass fuel fully consumed—2+ year regrowth cycle ahead."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately dispatch `es-fire-wildfire` (Brush Engine — qualified emergency, zero false-alarm fine!); toggle **HVAC Smoke Recirculation** (`SMOKE_RECIRC`) in `SitePoliciesWindow` (`BL-032`); isolate threatened feeder if flames approach switchyard; dispatch `pw-grounds-facility-check` post-fire for firebreak/fence repair.
- **Resolution Criteria:** Fire Department brush suppression completes containment + scorched civil/perimeter inspection closes out cleanly.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero asset destruction, minimal smoke fouling via `SMOKE_RECIRC`, and 730-day burned-sector fuel immunity.
- **Neglected Consequences:** Feeder/fence/pad destruction (`\$120k–\$350k`), severe turbine cooling clogs, utility liability penalties, and major `publicSentimentScore` hit if caused by an uncontained turbine fire.

## 7. Determinism & Verification Checklist
- Wired into `WorkFleetEmergencyEngine.HasQualifyingEmergency(...)` for `es-fire-wildfire`; verified by 730-day regrowth cooldown test in `Wave1LivingChaosTests` & `BL-006` tests.
