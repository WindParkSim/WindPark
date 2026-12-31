---
specType: MAP
mapId: "michigan-upper-peninsula"
displayName: "Michigan - Upper Peninsula Northern Lakeshore"
usState: "Michigan"
regionCode: "US_MICHIGAN_UPPER_PENINSULA"
biome: "NORTHERN_SUBARCTIC"
siteAccessMode: "ONSHORE"
difficulty: "CHALLENGE"
startingArchetype: "STARTER_CAREER"
defaultSeed: 49127
startingCashUsd: 850000
startingDieselFuelPct: 68.0
chaosHoldDays: 0
startingTurbineCount: 6
maxPads: 36
maxFeeders: 6
geometryType: "LAKESHORE_PENINSULA"
environmentProfile:
  climateZone: "NORTHERN_SUBARCTIC"
  latitudeDeg: 46.6
  elevationM: 290
  prevailingWindDeg: 295
  meanWindSpeedMps: 8.9
  turbulenceIntensityRatio: 0.16
  baselineAmbientTempC: 4.0
  seasonalTempAmplitudeC: 21.0
  vegetationFuelDensity: 0.68
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
windRegimeProfile:
  regimeType: "SUSTAINED_LAKES_GALES"
  secondaryWindDeg: 320
  directionalSpreadDeg: 15.0
  diurnalSpeedAmplitudeMps: 1.2
  diurnalDirectionSwingDeg: 8.0
  gustVariabilityScale: 1.15
  lullProbabilityPerDay: 0.04
  galePersistenceHours: 30.0
  frontalFlipIntervalDays: 5.5
economyProfile:
  turbineBuildCapexMultiplier: 1.12
  foundationCapexMultiplier: 1.10
  crewHiringCostMultiplier: 1.10
  crewPayrollMultiplier: 1.12
  contractorDispatchMultiplier: 1.18
  heavyLiftCostMultiplier: 1.22
  baseWholesalePriceUsdPerMwh: 54.0
  peakEveningPriceMultiplier: 1.50
  electricityPricePattern: "WINTER_PEAK"
marketProfile:
  ppaShareRatio: 0.65
  ppaPriceUsdPerMwh: 52.0
  stateRecUsdPerMwh: 12.0
  monthlyDemandGrowthPct: 1.5
  basePeakDemandMw: 24.0
  transmissionLineCapMw: 130.0
  poiRampRateLimitMwPerMin: 8.0
  seasonalDemandMultipliers:
    springFall: 0.92
    summer: 1.04
    winter: 1.28
  hourlyDemandWeights: [0.54, 0.50, 0.48, 0.49, 0.54, 0.68, 0.88, 1.04, 1.06, 1.00, 0.96, 0.95, 0.94, 0.95, 0.98, 1.04, 1.14, 1.24, 1.26, 1.18, 1.06, 0.92, 0.74, 0.60]
  hourlyPriceOffsetsUsdPerMwh: [-44.0, -54.0, -59.0, -56.0, -40.0, -12.0, 12.0, 26.0, 24.0, 12.0, 6.0, 4.0, 4.0, 6.0, 10.0, 18.0, 28.0, 38.0, 40.0, 30.0, 16.0, 2.0, -16.0, -30.0]
  baseloadMix:
    nuclear: 1.4
    hydro: 0.7
    coalGas: 1.2
availableTurbineModels:
  - "compact-starter-0p85mw"
  - "legacy-geared-1p5mw"
  - "starter-low-wind-2p2mw"
  - "geared-dfig-3mw"
  - "cold-climate-dfig-3p6mw"
  - "direct-drive-6mw"
maxRotorDiameterM: 165.0
allowMegaTurbines: false
startingBessConfig:
  ratedPowerMw: 5.0
  capacityMwh: 20.0
  initialSocPct: 60.0
  initialSohPct: 99.0
  useCaseProfile: "GRID_STABILITY"
modifierProfile:
  wildfireRisk: 0.45
  icingRisk: 2.50
  heatWaveRisk: 0.25
  dustFoulingRisk: 0.20
  severeStormRisk: 1.15
  windShearTurbulenceRisk: 1.10
  flashFloodRisk: 0.55
  seismicRisk: 0.05
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 1.65
  communityScrutinyRisk: 0.95
  trespassSecurityRisk: 0.90
  utilityPspsRisk: 0.30
  legacyAgingWearRisk: 1.05
backlogDependencies:
  - "BL-008"
  - "BL-026"
  - "BL-028"
  - "BL-041"
startingPlantCrews:
  - unitCode: "PLT-01"
    tier: "WIND_TECH_2"
    initialStaminaPct: 100.0
    initialBurnoutPct: 0.0
startupConditionProfile:
  cableTwist:
    normalAbsTurnsRange:
      min: 0.35
      max: 1.95
    urgentCountRange:
      min: 0
      max: 0
  complianceWindows:
    dueDayRange:
      min: 6
      max: 29
    overdueProbability: 0.0
    scriptedDueSoonCount: 1
    scriptedDueSoonDayRange:
      min: 3
      max: 6
  equipmentInspections:
    yawBrakeAgeRatioRange:
      min: 0.18
      max: 0.70
    gearboxOilAgeRatioRange:
      min: 0.15
      max: 0.65
    bladeHeaterAgeRatioRange:
      min: 0.18
      max: 0.72
    hvacAgeRatioRange:
      min: 0.15
      max: 0.65
    yawBatteryAgeRatioRange:
      min: 0.15
      max: 0.68
    pitchExerciseAgeRatioRange:
      min: 0.18
      max: 0.70
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.0
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 24.0
      max: 26.0
    lastTestAgeDaysRange:
      min: 25
      max: 78
    hoursSinceServiceRange:
      min: 40.0
      max: 220.0
    totalRuntimeHoursRange:
      min: 35.0
      max: 120.0
    lifespanPctRange:
      min: 88.0
      max: 97.5
engineReadiness: "PARTIAL_SHIPPED"
---

# Map: Michigan - Upper Peninsula Northern Lakeshore (Michigan)

## 1. Overview & State Narrative
Perched on a forested Lake Superior headland in Michigan's Upper Peninsula, this northern station harnesses dense, cold Great Lakes winds that pack serious winter punch. Stay sharp through relentless blade icing, heavy lake-effect snowstorms, spring road weight bans, and busy migratory flyways. Watch out during autumn hunting season, when nearby public timberland can send a few surprises toward your perimeter gates.

## 2. Geometry, Terrain & Physical Connections
**Forested Lakeshore Peninsula Topology:** Bounded on the North and West by Lake Superior shoreline cliffs (natural fetch for cold NW winds) and on the South/East by dense mixed pine-birch timberland. The coastal headland arc (`FDR-001..003`, Pads 1-18) traces the NW shoreline cliffs, while the inland timber clearing tiers (`FDR-004..006`, Pads 19-36) run **NNE-SSW (`~32°`)** broadside to the `295°-320°` NW lake fetch. A single timber-corridor county highway enters from the South-East gate, branching into an arched lakeshore road serving 36 pads across 6 feeders.

```text
       ~~~ Lake Superior Shoreline (NW Prevailing Fetch) ~~~
         .--------------------------------------------+
       .'   (MET-001)   [Coastal Arc Pads 1..18]      |
      /                                               | FNC-002
     |     [SUB-001]----[BES-001]    [Timber Pads     | (East Timber
     |     (MET-002)                  19..36]         |  Hunting Edge)
     |            \                                   |
     |             \===[ROD-001]===[CLV-001]          |
     |                                |    [ADM-001]  |
     +--------------------------------|---------------+
            FNC-001 (South Timber) [GAT-001 SE Highway Gate]
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | South-East Timber Highway Gate | `PERIMETER_SECURITY` | `ADM-001`, `CLV-001` | Subject to winter snowdrift closures & spring frost-law heavy-crane bans (`spring-frost-road-weight-ban`). |
| `ADM-001` | Northern O&M Building & Heated Garage | `ADMIN_BUILDING` | `GAT-001`, `ROD-001` | Heated crew bay (`pacs-panel-om`); hosts snow-clearing staging. |
| `CLV-001` | Cedar Creek Culvert | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `ROD-001` | Spring thaw runoff crossing. |
| `ROD-001` | Lakeshore Arc Haul Road | `GROUNDS_INFRASTRUCTURE` | `SUB-001`, Coastal & Timber Pads | Curves along the peninsula; winter snowpack slows transit times. |
| `SUB-001` / `BES-001` | Peninsula Switchyard & Cold-Weather BESS | `ELECTRICAL_SYSTEM` | `ROD-001`, `FDR-001..006` | BESS battery enclosure requires active winter thermal heating at `-20°C` to prevent capacity sag. |
| `FNC-001` / `FNC-002` | South & East Timberline Fences | `PERIMETER_SECURITY` | Public Forest Boundary | Adjacent hunting lands produce wildlife PIDS nuisances and autumn `wayward-hunter-false-alarm` events. |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration
- **6 Starter Units** (`TUR-001`..`TUR-006`) along the prime NW lakeshore ridge (`FDR-001` & `FDR-002`): four `cold-climate-dfig-3p6mw` (with integrated blade heaters) and two `geared-dfig-3mw` (unheated legacy budget units—giving immediate contrast during the first winter icing event!).

### Pre-Engineered Expansion Sequence
| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter | Pads 1–6 | `FDR-001` (1–3), `FDR-002` (4–6) | Tier 1 (6 crews max) | Front coastal bluff row. |
| Phase A (Lakeshore Arc) | Pads 7–18 | `FDR-001` (7–6 fill), `FDR-002` (7–12), `FDR-003` (13–18) | **Tier 2 Substation Upgrade at Pad 16** (10 crews max) | Follows curved shoreline road; 1–2 adjacent LOTO pads. |
| Phase B (Inland Timber Clearing) | Pads 19–36 | `FDR-004` (19–24), `FDR-005` (25–30), `FDR-006` (31–36) | **Tier 3 Substation Upgrade at Pad 32** (16 crews max) | Clears inland timber spurs; construction crane movement pauses during `spring-frost-road-weight-ban`. |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Deep frost-line concrete footings (`1.10×` foundation, `1.12×` build CapEx) and winterized crane surcharges (`1.22×`). Cold dense winter air (`~1.34 kg/m³` at `-10°C`) boosts power-curve output by ~8–10% whenever blades stay ice-free!
- **Workforce & Dispatch:** Remote Upper Peninsula wages & contractor mobilization (`1.12×` payroll, `1.18×` contractors).
- **Available Turbine OEM Models:** `cold-climate-dfig-3p6mw` (electro-thermal blade anti-icing + heated anemometers + cold-oil sump), `geared-dfig-3mw`, and `direct-drive-6mw`.

## 5. Signature Operational Challenges
1. **Heavy Rime & Glaze Icing (`icingRisk: 2.50×`, `BL-026`):** Operators constantly weigh electro-thermal blade heater aux power draw against aerodynamic ice loss, rotor vibration trips (`rime-icing-rotor-imbalance`), and **Ice-Throw Safety Exclusion Zones** (failure to lock out roads under spinning iced blades risks worker strike injuries & OSHA fines).
2. **Lake-Effect Blizzards & Spring Frost-Law Bans:** Multi-day winter whiteouts lock out external contractors, followed by spring thaw county road bans delaying heavy cranes.
3. **Great Lakes Wildlife Flyway (`wildlifeActivityRisk: 1.65×`, `BL-028`):** Dense spring/autumn shoreline raptor & bat migration requires attentive radar maintenance and smart curtailment to protect `publicSentimentScore`.
4. **Autumn Hunter Mistaken-Identity Scares:** Forested perimeter proximity triggers `wayward-hunter-false-alarm`, where field staff spot a camouflaged hunter carrying a rifle and report an apparent armed intruder—testing calm SCADA verification and Police Squad coordination without panicking into unnecessary costly shutdowns.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Map-Specific Events:** `wayward-hunter-false-alarm` *(Michigan signature)*, `freezing-rain-ice-storm`, `lake-effect-blizzard-lockdown`, `spring-frost-road-weight-ban`.
- **High-Probability Universal Events:** `rime-icing-rotor-imbalance`, `migratory-raptor-peak-window`, `regional-grid-blackout` (winter ice transmission lines), `community-protest-escalation`.
- **Suppressed / Disabled Hazards:** All `OFFSHORE_ONLY` events, `extreme-heat-dome`, `haboob-dust-storm`, `dry-santa-ana-wind-event`, `urban-explorer-trespass`, `lost-mountain-hiker`.

## 7. Implementation & Verification Notes
- Replaces legacy `data/scenarios/regional/northern-icing-plains.json` as the cold-climate flagship map.
- Cold air density (`ρ = P / (R * T)`) rewards keeping blade heaters tuned during peak winter pricing (`WINTER_PEAK`).
