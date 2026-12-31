---
specType: MAP
mapId: "utah-redrock-canyon"
displayName: "Utah - Redrock Wind Canyon"
usState: "Utah"
regionCode: "US_UTAH_REDROCK_CANYON"
biome: "WIND_CANYON"
siteAccessMode: "ONSHORE"
difficulty: "CHALLENGE"
startingArchetype: "STARTER_CAREER"
defaultSeed: 73291
startingCashUsd: 850000
startingDieselFuelPct: 55.0
chaosHoldDays: 0
startingTurbineCount: 4
maxPads: 24
maxFeeders: 4
geometryType: "TRAPEZOIDAL_CANYON"
environmentProfile:
  climateZone: "HIGH_DESERT_CANYON"
  latitudeDeg: 38.5
  elevationM: 1450
  prevailingWindDeg: 255
  meanWindSpeedMps: 9.4
  turbulenceIntensityRatio: 0.21
  baselineAmbientTempC: 15.5
  seasonalTempAmplitudeC: 18.5
  vegetationFuelDensity: 0.24
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
windRegimeProfile:
  regimeType: "CANYON_MONSOON_REVERSAL"
  secondaryWindDeg: 75
  directionalSpreadDeg: 14.0
  diurnalSpeedAmplitudeMps: 2.4
  diurnalDirectionSwingDeg: 16.0
  gustVariabilityScale: 1.28
  lullProbabilityPerDay: 0.10
  galePersistenceHours: 8.0
  frontalFlipIntervalDays: 5.5
economyProfile:
  turbineBuildCapexMultiplier: 1.18
  foundationCapexMultiplier: 1.28
  crewHiringCostMultiplier: 1.08
  crewPayrollMultiplier: 1.05
  contractorDispatchMultiplier: 1.25
  heavyLiftCostMultiplier: 1.30
  baseWholesalePriceUsdPerMwh: 54.0
  peakEveningPriceMultiplier: 1.65
  electricityPricePattern: "SOLAR_DUCK_CURVE"
marketProfile:
  ppaShareRatio: 0.55
  ppaPriceUsdPerMwh: 47.0
  stateRecUsdPerMwh: 8.0
  monthlyDemandGrowthPct: 1.9
  basePeakDemandMw: 18.0
  transmissionLineCapMw: 96.0
  poiRampRateLimitMwPerMin: 7.0
  seasonalDemandMultipliers:
    springFall: 0.92
    summer: 1.24
    winter: 1.06
  hourlyDemandWeights: [0.48, 0.44, 0.42, 0.43, 0.48, 0.60, 0.76, 0.88, 0.86, 0.74, 0.62, 0.56, 0.54, 0.58, 0.68, 0.84, 1.04, 1.20, 1.26, 1.18, 1.04, 0.86, 0.68, 0.54]
  hourlyPriceOffsetsUsdPerMwh: [-32.0, -40.0, -44.0, -42.0, -30.0, -10.0, 6.0, 12.0, 4.0, -22.0, -52.0, -60.0, -60.0, -54.0, -34.0, -2.0, 24.0, 44.0, 50.0, 40.0, 22.0, 4.0, -12.0, -24.0]
  baseloadMix:
    nuclear: 0.2
    hydro: 1.4
    coalGas: 1.3
availableTurbineModels:
  - "compact-starter-0p85mw"
  - "legacy-geared-1p5mw"
  - "starter-low-wind-2p2mw"
  - "geared-dfig-3mw"
  - "high-wind-class1-4p2mw"
maxRotorDiameterM: 135.0
allowMegaTurbines: false
startingBessConfig:
  ratedPowerMw: 5.0
  capacityMwh: 20.0
  initialSocPct: 55.0
  initialSohPct: 99.0
  useCaseProfile: "CURTAILMENT_CAPTURE"
modifierProfile:
  wildfireRisk: 0.35
  icingRisk: 0.45
  heatWaveRisk: 1.35
  dustFoulingRisk: 1.55
  severeStormRisk: 1.05
  windShearTurbulenceRisk: 2.00
  flashFloodRisk: 2.35
  seismicRisk: 0.45
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 0.65
  communityScrutinyRisk: 0.55
  trespassSecurityRisk: 1.10
  utilityPspsRisk: 0.45
  legacyAgingWearRisk: 1.05
backlogDependencies:
  - "BL-008"
  - "BL-030"
  - "BL-032"
  - "BL-041"
startingPlantCrews:
  - unitCode: "PLT-01"
    tier: "WIND_TECH_2"
    initialStaminaPct: 100.0
    initialBurnoutPct: 0.0
startupConditionProfile:
  totalOverdueInspectionsRange:
    min: 0
    max: 1
  cableTwist:
    normalAbsTurnsRange:
      min: 0.40
      max: 2.05
    urgentCountRange:
      min: 0
      max: 0
  complianceWindows:
    dueDayRange:
      min: 5
      max: 28
    overdueProbability: 0.0
    overdueDaysRange:
      min: 1
      max: 3
    scriptedDueSoonCount: 1
    scriptedDueSoonDayRange:
      min: 3
      max: 6
  equipmentInspections:
    yawBrakeAgeRatioRange:
      min: 0.20
      max: 0.72
    gearboxOilAgeRatioRange:
      min: 0.18
      max: 0.68
    bladeHeaterAgeRatioRange:
      min: 0.18
      max: 0.68
    hvacAgeRatioRange:
      min: 0.20
      max: 0.74
    yawBatteryAgeRatioRange:
      min: 0.18
      max: 0.68
    pitchExerciseAgeRatioRange:
      min: 0.18
      max: 0.70
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.18
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 23.8
      max: 25.8
    lastTestAgeDaysRange:
      min: 30
      max: 88
    hoursSinceServiceRange:
      min: 60.0
      max: 260.0
    totalRuntimeHoursRange:
      min: 45.0
      max: 140.0
    lifespanPctRange:
      min: 85.0
      max: 96.5
engineReadiness: "PARTIAL_SHIPPED"
---

# Map: Utah - Redrock Wind Canyon (Utah)

## 1. Overview & State Narrative
Carved through dramatic red-rock mesas, this narrow Utah sandstone canyon funnels prevailing winds into a high-energy corridor. Fast channeled air delivers strong output across a compact footprint, but tight canyon walls stack turbine wakes tightly, flash floods threaten the sole canyon floor haul road, and scenic overlooks occasionally draw curious trespassers toward your perimeter.

## 2. Geometry, Terrain & Physical Connections
**Trapezoidal / Triangular Funnel Topology** (widest at the West canyon mouth `~1,800 m`, narrowing to `~550 m` at the East exit throat). Steep sandstone canyon walls form the North and South boundaries—making perimeter security focus on the **West Canyon Mouth Gate**, **East Rim Overlook Fence**, and **Canyon Floor Choke-Point Road**.

```text
          \\\\\\\ North Sandstone Canyon Wall \\\\\\\
     +-------------------------------------------------/
     |  FNC-001 (West Rim)                            /
     |   (MET-001)                                   /
     |   [Row 1: 6 pads]  [Row 2: 5 pads]           /
     |                                 [Row 3: 4]  /
     |===GAT-001==[CLV-001 Wash]==[ROD-001 Spine]==[Row 4: 3]
     |            [ADM-001]    [SUB-001]-[BES-001] \
     |   [Row 1b]         [Row 2b]     [Row 3b]     \
     |                                               \  FNC-002 (East Throat)
     +-------------------------------------------------\
          /////// South Sandstone Canyon Wall ///////
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | West Canyon Mouth Gate | `PERIMETER_SECURITY` | `ADM-001`, `CLV-001` | Sole vehicular entrance into the canyon (`pacs-panel-gates`). |
| `CLV-001` | Redrock Wash Culvert Crossing | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `ROD-001` | Extreme flash-flood chokepoint (`flashFloodRisk: 2.35×`); washout isolates all pads east of wash! |
| `ROD-001` | Canyon Floor Single Haul Spine | `GROUNDS_INFRASTRUCTURE` | `CLV-001`, `SUB-001`, Pads 1–24 | Narrow canyon floor road: every crane mobilization into deeper tiers shuts down a linear chain of front-canyon units. |
| `ADM-001` | Canyon Mouth O&M Building | `ADMIN_BUILDING` | `GAT-001`, `CLV-001` | Positioned safely on elevated bench west of the flash-flood wash. |
| `SUB-001` / `BES-001` | Mid-Canyon Switchyard & BESS Pad | `ELECTRICAL_SYSTEM` | `ROD-001`, `FDR-001..004` | Carved bench midway down the canyon. |
| `FNC-001` / `FNC-002` | West Rim & East Throat Perimeter Barriers | `PERIMETER_SECURITY` | Canyon mouths & rim trail | Scenic red-rock rim attracts occasional `urban-explorer-trespass` entries. |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration
- **4 Starter Units** (`TUR-001`..`TUR-004`) along the wide West Mouth (`FDR-001`), mixing two `high-wind-class1-4p2mw` and two `geared-dfig-3mw` (14.4 MW initial nameplate).

### Pre-Engineered Expansion Sequence
Pads step progressively eastward into the narrowing throat (`6 → 6 → 5 → 4 → 3` staggered chevron tiers across 24 total pads):

| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter (West Mouth) | Pads 1–4 | `FDR-001` (1–4) | Tier 1 (6 crews max) | Widest section of canyon; open wind approach. |
| Phase A (Outer Funnel) | Pads 5–12 | `FDR-001` (5–6), `FDR-002` (7–12) | Tier 1 (6 crews max) | Crane transit along `ROD-001` temporarily shuts down 2 mouth units. |
| Phase B (Mid Throat) | Pads 13–24 | `FDR-003` (13–18), `FDR-004` (19–24) | **Tier 2 Substation Upgrade at Pad 16** (10 crews max) | Tight canyon walls force 3–4 upstream corridor shutdowns per crane transit and high adjacent-LOTO overlap. |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Sandstone rock-bolted foundations (`1.28×` foundation CapEx, `1.18×` build CapEx) and tight canyon crane staging (`1.30×` heavy lift).
- **Workforce & Dispatch:** Moderate-high remote contractor costs (`1.25×`) due to long canyon approach from regional towns; standard plant crew salaries (`1.05×`).
- **Available Turbine OEM Models:** `high-wind-class1-4p2mw` (ideal for channeled Venturi winds), `desert-high-temp-4mw` (resists red-rock dust & summer heat), and `geared-dfig-3mw`.

## 5. Signature Operational Challenges
1. **Wake-Stacking & Yaw-Offset Wake Steering (`BL-030`):** Because wind channels tightly along the canyon axis (`255°`), downstream rows sit squarely inside upstream wakes—giving operators the highest net-MW payoff in the game for dialing in deliberate `-10°` to `+10°` yaw wake-steering profiles!
2. **Flash-Flood Culvert Washouts (`flashFloodRisk: 2.35×`):** Even a brief intense desert storm upstream can wash out `CLV-001`, severing vehicle access to all turbines until `ec-civil-culvert-earthworks` rebuilds the crossing.
3. **Chokepoint Construction Logistics (`BL-041`):** Every new turbine built deeper in the narrowing throat sends cranes right past active front-row units, testing smart outage scheduling.
4. **Canyon Microbursts & Urban Explorers:** Sudden vertical canyon wind shear (`canyon-microburst-shear`) stresses rotor pitch reserves, while scenic sandstone overlooks bring occasional `urban-explorer-trespass` climbers.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Events:** `canyon-flash-flood-washout`, `canyon-microburst-shear`, `urban-explorer-trespass` (shared with NE/CA), `haboob-dust-storm`.
- **High-Probability Universal Events:** `extreme-heat-dome`, `yaw-brake-drag-heat-cascade`, `seismic-tremor-inspection-lockout`, `blade-delamination-propagation` (red-rock sand erosion).
- **Suppressed / Disabled Hazards:** All `OFFSHORE_ONLY` events, `lake-effect-blizzard-lockdown`, `dry-santa-ana-wind-event`, `lost-mountain-hiker`, `wayward-hunter-false-alarm`; low `brush-wildfire-front` (`0.35×`).

## 7. Implementation & Verification Notes
- `SiteMapRenderer` renders trapezoidal canyon wall contours and a single central wash/road spine rather than a 4-sided rectangular fence grid.
- `WeatherSiteEngine` applies canyon wind-channeling direction bias (`±18°` around `255°`) and Venturi speed-up factor (`+12%`) on inner-throat pads.
