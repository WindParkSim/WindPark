---
specType: MAP
mapId: "nevada-mojave-desert"
displayName: "Nevada - Mojave High Desert Mesa"
usState: "Nevada"
regionCode: "US_NEVADA_MOJAVE_DESERT"
biome: "ARID_DESERT"
siteAccessMode: "ONSHORE"
difficulty: "CHALLENGE"
startingArchetype: "FROM_SCRATCH"
defaultSeed: 58411
startingCashUsd: 6800000
startingDieselFuelPct: 60.0
chaosHoldDays: 10
startingTurbineCount: 0
maxPads: 42
maxFeeders: 7
geometryType: "RECTANGULAR_GRID"
environmentProfile:
  climateZone: "ARID_DESERT"
  latitudeDeg: 36.1
  elevationM: 920
  prevailingWindDeg: 225
  meanWindSpeedMps: 8.2
  turbulenceIntensityRatio: 0.16
  baselineAmbientTempC: 24.5
  seasonalTempAmplitudeC: 16.0
  vegetationFuelDensity: 0.04
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
windRegimeProfile:
  regimeType: "GUSTY_DESERT_LULLS"
  secondaryWindDeg: 255
  directionalSpreadDeg: 28.0
  diurnalSpeedAmplitudeMps: 2.8
  diurnalDirectionSwingDeg: 22.0
  gustVariabilityScale: 1.68
  lullProbabilityPerDay: 0.30
  galePersistenceHours: 6.0
  frontalFlipIntervalDays: 0.0
economyProfile:
  turbineBuildCapexMultiplier: 0.92
  foundationCapexMultiplier: 0.90
  crewHiringCostMultiplier: 1.12
  crewPayrollMultiplier: 1.08
  contractorDispatchMultiplier: 1.20
  heavyLiftCostMultiplier: 1.15
  baseWholesalePriceUsdPerMwh: 56.0
  peakEveningPriceMultiplier: 2.10
  electricityPricePattern: "SOLAR_DUCK_CURVE"
marketProfile:
  ppaShareRatio: 0.40
  ppaPriceUsdPerMwh: 50.0
  stateRecUsdPerMwh: 10.0
  monthlyDemandGrowthPct: 2.4
  basePeakDemandMw: 26.0
  transmissionLineCapMw: 165.0
  poiRampRateLimitMwPerMin: 10.0
  seasonalDemandMultipliers:
    springFall: 0.90
    summer: 1.35
    winter: 0.88
  hourlyDemandWeights: [0.50, 0.46, 0.44, 0.45, 0.50, 0.62, 0.76, 0.82, 0.78, 0.64, 0.50, 0.44, 0.42, 0.46, 0.58, 0.78, 1.02, 1.24, 1.32, 1.26, 1.10, 0.90, 0.72, 0.58]
  hourlyPriceOffsetsUsdPerMwh: [-22.0, -28.0, -30.0, -28.0, -20.0, -6.0, 8.0, 10.0, -4.0, -34.0, -64.0, -72.0, -74.0, -68.0, -44.0, -8.0, 28.0, 58.0, 68.0, 62.0, 38.0, 12.0, -6.0, -16.0]
  baseloadMix:
    nuclear: 0.5
    hydro: 1.1
    coalGas: 1.5
availableTurbineModels:
  - "compact-starter-0p85mw"
  - "legacy-geared-1p5mw"
  - "starter-low-wind-2p2mw"
  - "geared-dfig-3mw"
  - "desert-high-temp-4mw"
  - "direct-drive-6mw"
maxRotorDiameterM: 165.0
allowMegaTurbines: false
startingBessConfig:
  ratedPowerMw: 0.0
  capacityMwh: 0.0
  initialSocPct: 0.0
  initialSohPct: 100.0
  useCaseProfile: "ENERGY_ARBITRAGE"
modifierProfile:
  wildfireRisk: 0.05
  icingRisk: 0.02
  heatWaveRisk: 2.20
  dustFoulingRisk: 2.30
  severeStormRisk: 0.20
  windShearTurbulenceRisk: 1.15
  flashFloodRisk: 0.25
  seismicRisk: 0.65
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 0.35
  communityScrutinyRisk: 0.45
  trespassSecurityRisk: 0.60
  utilityPspsRisk: 0.70
  legacyAgingWearRisk: 1.00
backlogDependencies:
  - "BL-032"
  - "BL-045"
  - "BL-047"
startingPlantCrews: []
engineReadiness: "PARTIAL_SHIPPED"
---

# Map: Nevada - Mojave High Desert Mesa (Nevada)

## 1. Overview & State Narrative
Build a utility-scale wind power plant completely from scratch on an arid southern Nevada plateau. You arrive at an undeveloped Tier 0 greenfield site with serious development capital, ready to commission your Tier 1 substation, expand modular battery storage, hire your field crew, and erect turbines pad by pad. Pick the right fleet mix, manage blistering summer heat and dust, and capture dramatic evening price spikes as regional solar output fades at sunset.

## 2. Geometry, Terrain & Physical Connections
Open **rectangular desert mesa grid** (`42` pads across `7` staggered rows) tilted **NW-SE (`142°`)** stepping northeast so rows sit broadside to both `225°` SW prevailing and `255°` WSW secondary desert winds (`500 m` along-row, `900 m` downwind inter-row spacing). Surrounded by flat caliche hardpan and desert scrub, a single long highway spur enters from the South Gate, crossing a dry desert arroyo culvert (`CLV-001`) that stays bone-dry 98% of the year until a rare monsoon cloudburst turns it into a flash-flood torrent.

```text
               [GAT-002 North Patrol Gate]
     +----------------------|----------------------+
     |  FNC-001 (West)      |        FNC-002 (East)|
     |                      |                      |
     |  [Unbuilt Mesa Pads 1..42: 7 NW-SE Rows x 6]|
     |                      |                      |
     |   (MET-001)     [SUB-001]----[BES-001]      |
     |                 (MET-002)   (0MW / unbuilt) |
     |                      |                      |
     |        [CLV-001 Arroyo]--[ROD-001]          |
     |                      |   [ADM-001]          |
     +----------------------|----------------------+
          [GAT-001 South Highway Spur Gate]
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | South Highway Spur Gate | `PERIMETER_SECURITY` | `ADM-001`, `CLV-001` | Remote highway heavy-haul spur (`+20%` external contractor travel surcharge). |
| `GAT-002` | North Desert Patrol Gate | `PERIMETER_SECURITY` | `ROD-001` | Unpaved BLM service track; light patrol/emergency egress only. |
| `ADM-001` | Desert O&M & SCADA Control Building | `ADMIN_BUILDING` | `GAT-001`, `ROD-001` | Starter crew payroll waived until Turbine #1 is ordered (`BL-008`/`BL-041`). |
| `SUB-001` | 138 kV Mesa Switchyard | `ELECTRICAL_SYSTEM` | `BES-001`, `FDR-001..007` | High-ambient radiator bank vulnerable to afternoon heat domes & dust clogging. |
| `BES-001` | Arbitrage LFP BESS Yard | `ELECTRICAL_SYSTEM` | `SUB-001` | Greenfield unbuilt (`0 MW / 0 MWh` starting); heavy HVAC chiller load during `42°C+` afternoons once racks are installed. |
| `CLV-001` | Dry Arroyo Heavy-Haul Crossing | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `ROD-001` | Dry most of the year; severe flash-flood washout risk during late-summer monsoon storms. |
| `FNC-001` / `FNC-002` | West & East Caliche Perimeter | `PERIMETER_SECURITY` | Full W/E boundary | High sand/wind radar clutter during dust storms (`windblown-debris-radar-clutter`). |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration
- **0 Starting Turbines (`FROM_SCRATCH`):** `WP_DETAIL_CARD` displays *"No Turbines Commissioned Yet — Open Construction..."* and waives fixed starter crew payroll until the operator orders Turbine #1.
- Initial `\$6,800,000` capital covers core greenfield infrastructure (aux triad, Substation Tier 1, initial BESS rack) plus multiple starter turbines and working-capital runway, letting operators weigh cheaper `geared-dfig-3mw` units vs. `desert-high-temp-4mw` or `direct-drive-6mw` units.

### Pre-Engineered Expansion Sequence
| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Initial Build-Out | Pads 1–12 | `FDR-001` (1–6), `FDR-002` (7–12) | Tier 1 (6 crews max) | South-to-North row fill along `ROD-001`; minimal early corridor shutdowns. |
| Mid Expansion | Pads 13–28 | `FDR-003` (13–18), `FDR-004` (19–24), `FDR-005` (25–28) | **Tier 2 Substation Upgrade at Pad 16** (10 crews max) | East/West spur transit requires 1–2 adjacent pads locked out. |
| Full Mesa Array | Pads 29–42 | `FDR-005` (29–30), `FDR-006` (31–36), `FDR-007` (37–42) | **Tier 3 Substation Upgrade at Pad 32** (16 crews max) | North mesa spine transit clears 2–3 units; full tie-in shutdown on commissioning. |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Firm caliche desert soils allow lower excavation/foundation CapEx (`0.90×` foundation, `0.92×` turbine build), offset by remote desert freight/contractor mobilization (`1.20×` contractors, `1.15×` heavy cranes).
- **Electricity Market (`SOLAR_DUCK_CURVE`):** Midday wholesale prices sag sharply (and occasionally go negative) due to regional solar saturation, then surge **`2.10×`** during 17:00–21:00 evening ramps—making BESS arbitrage (`BL-005`/`BL-045`) extraordinarily profitable if battery HVAC stays healthy.
- **Available Turbine OEM Models:** `geared-dfig-3mw`, `desert-high-temp-4mw` (upgraded glycol cooling & heavy-duty dust filtration), and `direct-drive-6mw`.

## 5. Signature Operational Challenges
1. **0-Unit Capital & Construction Sequencing:** Balancing CapEx burn, construction tie-in outages, and OEM model choice from day one.
2. **Extreme Heat Waves & Thin Hot Air (`BL-032`):** Ambient `40–47°C` summer afternoons lower air density (`ρ`), trigger PLC thermal derating, overheat substation transformer oil, and push BESS racks toward thermal lockout if HVAC chillers fault.
3. **Relentless Dust & Haboobs:** Fine desert silt rapidly clogs nacelle/converter/substation air intake filters (`dustFoulingRisk: 2.30×`), rewarding proactive filter maintenance and HVAC recirculation during dust walls.
4. **Low Wildfire / Near-Zero Icing:** Sparse vegetation (`0.04`) makes brush wildfires nearly impossible and eliminates winter icing—letting operators focus squarely on thermal management, BESS arbitrage, and dust control.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Events:** `extreme-heat-dome`, `haboob-dust-storm`, `negative-pricing-curtailment-wave`, `bess-thermal-runaway-cascade`.
- **High-Probability Universal Events:** `substation-xfmr-cooling-dga-creep`, `canyon-flash-flood-washout` (rare monsoon arroyo flood), `seismic-tremor-inspection-lockout`, `utility-psps-blackout`.
- **Suppressed / Disabled Hazards:** `freezing-rain-ice-storm`, `lake-effect-blizzard-lockdown`, `rime-icing-rotor-imbalance`, `spring-frost-road-weight-ban`, all `OFFSHORE_ONLY` events, `urban-explorer-trespass`, `lost-mountain-hiker`, `wayward-hunter-false-alarm`; `brush-wildfire-front` virtually suppressed (`0.05×` / gated by `vegetationFuelDensity`).

## 7. Implementation & Verification Notes
- Requires `BL-008`/`BL-041` 0-unit startup safety (zero divide-by-zero across engines/UI when `Turbines.Count == 0`, waived starter crew payroll until first build order).
- Replaces legacy `data/scenarios/regional/arid-desert-mesa.json`.
