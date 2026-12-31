---
specType: MAP
mapId: "nebraska-great-plains"
displayName: "Nebraska - Great Plains Wind Station"
usState: "Nebraska"
regionCode: "US_NEBRASKA_GREAT_PLAINS"
biome: "TEMPERATE_PLAINS"
siteAccessMode: "ONSHORE"
difficulty: "STANDARD"
startingArchetype: "STARTER_CAREER"
defaultSeed: 42019
startingCashUsd: 800000
startingDieselFuelPct: 92.0
chaosHoldDays: 0
startingTurbineCount: 6
maxPads: 48
maxFeeders: 8
geometryType: "RECTANGULAR_GRID"
environmentProfile:
  climateZone: "TEMPERATE_PLAINS"
  latitudeDeg: 41.2
  elevationM: 640
  prevailingWindDeg: 190
  meanWindSpeedMps: 8.6
  turbulenceIntensityRatio: 0.13
  baselineAmbientTempC: 12.5
  seasonalTempAmplitudeC: 19.5
  vegetationFuelDensity: 0.62
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
windRegimeProfile:
  regimeType: "SYNOPTIC_FRONTAL_BIMODAL"
  secondaryWindDeg: 335
  directionalSpreadDeg: 18.0
  diurnalSpeedAmplitudeMps: 1.9
  diurnalDirectionSwingDeg: 10.0
  gustVariabilityScale: 1.10
  lullProbabilityPerDay: 0.05
  galePersistenceHours: 12.0
  frontalFlipIntervalDays: 4.5
economyProfile:
  turbineBuildCapexMultiplier: 1.00
  foundationCapexMultiplier: 1.00
  crewHiringCostMultiplier: 1.00
  crewPayrollMultiplier: 1.00
  contractorDispatchMultiplier: 1.00
  heavyLiftCostMultiplier: 1.00
  baseWholesalePriceUsdPerMwh: 48.0
  peakEveningPriceMultiplier: 1.40
  electricityPricePattern: "BALANCED_DIURNAL"
marketProfile:
  ppaShareRatio: 0.60
  ppaPriceUsdPerMwh: 44.0
  stateRecUsdPerMwh: 4.5
  monthlyDemandGrowthPct: 1.8
  basePeakDemandMw: 22.0
  transmissionLineCapMw: 145.0
  poiRampRateLimitMwPerMin: 8.0
  seasonalDemandMultipliers:
    springFall: 0.92
    summer: 1.18
    winter: 1.05
  hourlyDemandWeights: [0.46, 0.42, 0.40, 0.41, 0.45, 0.56, 0.70, 0.84, 0.92, 0.95, 0.96, 0.97, 0.96, 0.98, 1.00, 1.04, 1.10, 1.18, 1.22, 1.16, 1.04, 0.88, 0.70, 0.56]
  hourlyPriceOffsetsUsdPerMwh: [-46.0, -56.0, -60.0, -58.0, -48.0, -24.0, -8.0, 2.0, 6.0, 4.0, 2.0, 4.0, 6.0, 8.0, 10.0, 14.0, 22.0, 30.0, 34.0, 26.0, 12.0, -2.0, -18.0, -32.0]
  baseloadMix:
    nuclear: 0.7
    hydro: 0.4
    coalGas: 1.4
availableTurbineModels:
  - "compact-starter-0p85mw"
  - "legacy-geared-1p5mw"
  - "starter-low-wind-2p2mw"
  - "geared-dfig-3mw"
  - "cold-climate-dfig-3p6mw"
  - "direct-drive-6mw"
  - "mega-onshore-7p5mw"
  - "mega-onshore-9mw"
maxRotorDiameterM: 200.0
allowMegaTurbines: true
startingBessConfig:
  ratedPowerMw: 4.0
  capacityMwh: 16.0
  initialSocPct: 55.0
  initialSohPct: 99.2
  useCaseProfile: "CURTAILMENT_CAPTURE"
modifierProfile:
  wildfireRisk: 0.90
  icingRisk: 0.85
  heatWaveRisk: 0.85
  dustFoulingRisk: 0.55
  severeStormRisk: 1.35
  windShearTurbulenceRisk: 0.80
  flashFloodRisk: 0.60
  seismicRisk: 0.05
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 1.00
  communityScrutinyRisk: 0.75
  trespassSecurityRisk: 0.85
  utilityPspsRisk: 0.25
  legacyAgingWearRisk: 1.00
backlogDependencies: []
startingPlantCrews:
  - unitCode: "PLT-01"
    tier: "WIND_TECH_2"
    initialStaminaPct: 100.0
    initialBurnoutPct: 0.0
startupConditionProfile:
  cableTwist:
    normalAbsTurnsRange:
      min: 0.25
      max: 1.75
    urgentCountRange:
      min: 0
      max: 0
  complianceWindows:
    dueDayRange:
      min: 8
      max: 29
    overdueProbability: 0.0
    scriptedDueSoonCount: 1
    scriptedDueSoonDayRange:
      min: 4
      max: 7
  equipmentInspections:
    yawBrakeAgeRatioRange:
      min: 0.12
      max: 0.58
    gearboxOilAgeRatioRange:
      min: 0.12
      max: 0.55
    bladeHeaterAgeRatioRange:
      min: 0.12
      max: 0.58
    hvacAgeRatioRange:
      min: 0.12
      max: 0.55
    yawBatteryAgeRatioRange:
      min: 0.12
      max: 0.55
    pitchExerciseAgeRatioRange:
      min: 0.12
      max: 0.62
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.0
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 25.0
      max: 26.4
    lastTestAgeDaysRange:
      min: 18
      max: 68
    hoursSinceServiceRange:
      min: 20.0
      max: 160.0
    totalRuntimeHoursRange:
      min: 18.0
      max: 90.0
    lifespanPctRange:
      min: 92.0
      max: 99.0
engineReadiness: "SHIPPED_READY"
---

# Map: Nebraska - Great Plains Wind Station (Nebraska)

## 1. Overview & State Narrative
Set across the open farmland and rolling prairie of central Nebraska, this intermediate Great Plains career station sits directly beneath an active central-US storm track where turbines grow like the corn and shifting weather fronts keep operators sharp. Straightforward road layouts and balanced regional economics support full megafarm expansion while four distinct Plains seasons bring frequent frontal wind swings, summer supercells and grass fires, spring raptor migrations, and winter freezing rain.

## 2. Geometry, Terrain & Physical Connections
Classic **rectangular N/S/E/W prairie section layout** (`~3,200 m × 2,800 m` at full 48-pad build-out). Dual county-road access gates on the South and North boundaries prevent single-point road isolation unless both gates or the central spine are blocked. Straight gravel haul roads branch East and West along tidy collector rows.

```text
                [GAT-002 North Service Gate]
     +----------------------|----------------------+
     |  FNC-001 (West)      |        FNC-002 (East)|
     |                      |                      |
     |  [FDR-002..008 North Expansion Rows (6x6)]  |
     |                      |                      |
     |   (MET-001)     [SUB-001]----[BES-001]      |
     |                 (MET-002)                   |
     |                      |                      |
     |  [FDR-001 South Starter Row: TUR-001..003]  |
     |        [CLV-001]--[ROD-001]--[ADM-001]      |
     +----------------------|----------------------+
                [GAT-001 South Entry Gate]
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | South Entry Gate & Security Checkpoint | `PERIMETER_SECURITY` | `ADM-001`, `CLV-001`, `ROD-001` | Primary highway heavy-haul entrance (`pacs-panel-gates`). |
| `GAT-002` | North Service Gate | `PERIMETER_SECURITY` | `ROD-001`, North Rows | Alternate service entry; bypasses `CLV-001` for light trucks. |
| `ADM-001` | Main Administrative & SCADA Control Building | `ADMIN_BUILDING` | `GAT-001`, `ROD-001` | O&M crew bay (`pacs-panel-om`, `ot-sec-gateway`). |
| `SUB-001` | Central Switchyard & 138 kV Main Substation | `ELECTRICAL_SYSTEM` | `ROD-001`, `BES-001`, `FDR-001..008` | Central hub (`sub-rtu-xfmr`, `sub-ied-poi`, `sub-rtu-aux`, `sub-ot-ids`). |
| `BES-001` | BESS Battery Storage Yard | `ELECTRICAL_SYSTEM` | `SUB-001`, `ROD-001` | Expandable adjacent pad (`bess-plc-bms`, `bess-plc-pcs`, `bess-rtu-safety`, `bess-io-rack-1..4`). |
| `CLV-001` | South Heavy-Haul Culvert & Access Road | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `FDR-001` | Low prairie creek crossing (`culvert-south-rtu`); heavy cranes must cross here. |
| `ROD-001` | Central Ridge Access Road | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `SUB-001`, `GAT-002` | Main N-S gravel spine. |
| `FNC-001` / `FNC-002` | West & East Perimeter Fences | `PERIMETER_SECURITY` | Full W/E boundary | Fibre PIDS + Perimeter Radar + Buried Seismic (`pids-panel-west`, `pids-panel-east`). |
| `MET-001` / `MET-002` | Upwind Met Mast & Central LiDAR Pad | `MONITORING_STATION` | `ROD-001` | 90 m met tower (`met-rtu-01`) & wind profiler (`lidar-rtu-01`). |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration
- **6 Starter Units** (`TUR-001`..`TUR-006`) across 2 feeders (`FDR-001` South Row, `FDR-002` North Row): four `geared-dfig-3mw` and two `direct-drive-6mw` (24 MW initial nameplate), fresh factory condition (~98–100% health).

### Pre-Engineered Expansion Sequence
Pads fill outward in orderly East-West staggered rows (`~520 m` cross-wind spacing, `~1,080 m` downwind row spacing) along flat section lines to minimize wake overlap under the `190°` S/SSW prevailing wind and `335°` NNW winter fronts:

| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter | Pads 1–6 | `FDR-001` (1–3), `FDR-002` (4–6) | Tier 1 (6 crews max) | Pre-built baseline rows. |
| Phase A (Fill Starter Rows) | Pads 7–15 | `FDR-001` (7–9), `FDR-002` (10–12), `FDR-003` (13–15) | Tier 1 (6 crews max) | Adjacent LOTO on 1–2 nearest pads; short East/West lateral crane transit. |
| Phase B (Mid-Field Expansion) | Pads 16–31 | `FDR-003` (16–18), `FDR-004` (19–24), `FDR-005` (25–30), `FDR-006` (31) | **Tier 2 Substation Upgrade at Pad 16** (10 crews max) | Crane transit shuts down 2–3 pads along the feeding spur row. |
| Phase C (Full Prairie Array) | Pads 32–48 | `FDR-006` (32–36), `FDR-007` (37–42), `FDR-008` (43–48) | **Tier 3 Substation Upgrade at Pad 32** (16 crews max) | Full N/S spine transit clears 3–4 corridor units; full-plant tie-in outage on commissioning. |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Standard `GRAVITY_BASE` poured-concrete spread footings (`1.00×` CapEx). Flat grade makes crane mobilization predictable and affordable (`1.00×`).
- **Workforce & Dispatch:** Standard rural Midwest labor market (`1.00×` hiring/payroll/dispatch). Full local municipal Police, Fire (Brush/Pumper/Ladder/Aerial), EMS, and SAR stations within 12–34 simulated minutes.
- **Available Turbine OEM Models:** `geared-dfig-3mw` (affordable workhorse), `direct-drive-6mw` (high-output low-gearbox-wear upgrade), and `cold-climate-dfig-3p6mw` (optional heated-blade winter upgrade).

## 5. Signature Operational Challenges
1. **Summer Convective Supercells & Derechos:** High `severeStormRisk` (`1.35×`) brings sudden cut-out gusts, lightning LPS hits (`BL-029`), and hail bursts accelerating blade leading-edge erosion (`BL-027`).
2. **All-Four-Seasons Balance:** Operators must manage occasional winter freezing rain, summer afternoon heat, autumn dry-grass fire windows, and spring/fall Sandhills migratory bird corridors (`BL-028`).
3. **48-Unit Growth Curve:** The largest expansion cap in the game (`48` pads, `8` feeders, `1,600+` sensors)—teaching phased construction logistics (`BL-041`), BESS modular scaling (`BL-045`), and substation tier planning.
4. **Wide Rural Perimeter:** Open county roads invite occasional curious `urban-explorer-trespass` visitors and nighttime copper thieves if perimeter PIDS/cameras go unserviced.

## 6. Map-Specific & Weighted Events / Wrenches
- **Regional / Shared Signature Events:** `derecho-squall-line`, `urban-explorer-trespass` (shared with UT/CA), `brush-wildfire-front`, `migratory-raptor-peak-window`.
- **High-Probability Universal Events:** `passing-convective-thunderstorm` chains, `rain-nacelle-seal-ground-fault`, `negative-pricing-curtailment-wave`, `community-protest-escalation` (if sentiment neglected).
- **Suppressed / Disabled Hazards:** All `OFFSHORE_ONLY` events (`atlantic-noreaster-cyclone`, `subsea-export-cable-anchor-drag`, `coastal-tsunami-advisory`, `wayward-sailboat-exclusion-breach`), `haboob-dust-storm`, `dry-santa-ana-wind-event`, `lost-mountain-hiker`, `wayward-hunter-false-alarm`.

## 7. Implementation & Verification Notes
- Repositioned under `BL-059` as WindPark's Intermediate (`STANDARD`) Central Plains megafarm career while preserving 100% save compatibility and exact 48-pad geometry in `data/maps/nebraska-great-plains.json`.
- Headless tests verify 6-unit starter determinism, 48-pad expansion geometry bounds, and 100% 4-tier OT/SCADA audit compliance.
