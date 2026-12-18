---
specType: EVENT
eventId: "canyon-flash-flood-washout"
displayName: "Flash Flood & Heavy-Haul Culvert Washout"
category: "ENVIRONMENTAL_HAZARDS"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "utah-redrock-canyon"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "nebraska-great-plains"
  - "california-coastal-basin"
excludedMaps:
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 4.5
zoneScope: "main-haul-road"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 40
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "HEAVY_RUNOFF_CLOUDBURST"
    baseDailyProbability: 0.025
    mapModifierKey: "flashFloodRisk"
    conditionSummary: "Heavy precipitation (>= 14 mm/h) or upstream canyon/arroyo monsoon storm overwhelms CLV-001 culvert."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "THUNDERSTORM_WASH_SURGE"
    baseDailyProbability: 0.22
    mapModifierKey: "flashFloodRisk"
    conditionSummary: "Chained from passing-convective-thunderstorm on canyon/desert maps."
mapWeightOverrides:
  utah-redrock-canyon: 2.35
  nevada-mojave-desert: 0.95
  colorado-front-range: 0.90
  california-coastal-basin: 0.75
  nebraska-great-plains: 0.60
chainsFrom:
  - "passing-convective-thunderstorm"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["culvert-south"]
  tier3Controllers: ["culvert-south-rtu", "met-rtu-01"]
  tier4Sensors: ["culvert-water-lvl-01", "site-precip-01"]
  nonSensorOperationalSignals: ["ROAD-401 Main Haul Culvert Washed Out: Heavy Access Severed"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-011"
  - "BL-041"
---

# Event: Flash Flood & Heavy-Haul Culvert Washout

## 1. Operational Summary & Gameplay Purpose
Signature terrain hazard of `utah-redrock-canyon` (`2.35×`) and monsoon-hit desert/mountain crossings: torrential runoff rushes down the dry wash and undercuts `CLV-001` (the main heavy-haul culvert crossing). On dual-gate plains maps (Nebraska), light trucks can detour via North Gate while heavy cranes wait—but on **single-corridor maps (Utah Canyon, Colorado Switchback)**, a washed-out culvert **completely severs vehicle access** to every turbine past the wash until `ec-civil-culvert-earthworks` reconstructs the crossing!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Onshore maps with culvert drainage (`utah-redrock-canyon` `2.35×` peak, `nevada-mojave-desert` `0.95×`, `colorado-front-range` `0.90×`, `california-coastal-basin` `0.75×`, `nebraska-great-plains` `0.60×`). Excluded offshore.
- **Triggers:** Heavy rainfall (`>= 14 mm/h`) or chained from `passing-convective-thunderstorm`.
- **Cooldown:** 40 simulated days on `main-haul-road`.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Rising Wash Water Level | 30–60 min | `culvert-water-lvl-01` crosses warning threshold (`ROAD-201`); crews advised to clear low crossing immediately. | Continued runoff undercuts gravel roadbed. |
| 2 | Culvert Structural Washout | Until Civil Repair | `ROAD-401` (CRITICAL: Heavy-Haul Road Severed); heavy cranes & construction transit blocked (`BL-011`/`BL-041` put on standby); on single-access maps (Utah/Colorado), ALL truck dispatches beyond `CLV-001` are blocked (only Aerial Helicopter SAR can reach isolated pads in an emergency!). | Any crew caught crossing during surge risks vehicle entrapment requiring `es-sar-helicopter` / `es-ems-ambulance`. |
| 3 | Civil Reconstruction | Upon `ec-civil-culvert-earthworks` | Heavy civil contractor re-grades wash and sets reinforced concrete culvert (`\$14.5k` base × map multiplier); road reopens. | Clean resolution. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `culvert-water-lvl-01` spikes (`ROAD-201` WARNING → `ROAD-401` CRITICAL); `site-precip-01` elevated.
- **Non-Sensor Signals:** Road Access Closed status flag in Dispatch Console.
- **Qualitative Crew Clues:** *"Flash-flood torrent scoured a 4-meter gap under the west wing-wall of CLV-001; heavy-haul road impassable until civil earthworks rebuilds the crossing."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Hold non-essential truck dispatches during `ROAD-201`; once flood recedes, immediately dispatch `ec-civil-culvert-earthworks` (`CIVIL_REPAIR`, No LOTO) to `CLV-001` to restore access before turbine faults pile up behind the broken road.
- **Resolution Criteria:** `ec-civil-culvert-earthworks` completes on `CLV-001` and road status returns to `OPEN`.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Rapid civil repair (`\$14.5k–\$18k`) restores road access within 18–36 hours with zero stranded crews.
- **Neglected Consequences:** Multi-day inability to service tripped turbines or move cranes; booked cranes incur heavy daily standby fees (`BL-011`).

## 7. Determinism & Verification Checklist
- Leverages existing `culvert-south-rtu` & `ec-civil-culvert-earthworks`; deterministic water-level threshold in `WeatherSiteEngine` read by `WorkFleetEmergencyEngine`.
