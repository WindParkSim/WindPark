---
specType: MAP
mapId: "texas-high-plains"
displayName: "Texas - Southern High Plains Wind Station"
usState: "Texas"
regionCode: "US_TEXAS_HIGH_PLAINS"
biome: "TEMPERATE_PLAINS"
siteAccessMode: "ONSHORE"
difficulty: "TUTORIAL"
startingArchetype: "STARTER_CAREER"
defaultSeed: 41088
startingCashUsd: 850000
startingDieselFuelPct: 82.0
chaosHoldDays: 7
startingTurbineCount: 6
maxPads: 48
maxFeeders: 8
geometryType: "RECTANGULAR_GRID"
environmentProfile:
  climateZone: "TEMPERATE_PLAINS"
  latitudeDeg: 34.4
  elevationM: 1080
  prevailingWindDeg: 210
  meanWindSpeedMps: 8.9
  turbulenceIntensityRatio: 0.11
  baselineAmbientTempC: 15.0
  seasonalTempAmplitudeC: 14.0
  vegetationFuelDensity: 0.44
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
windRegimeProfile:
  regimeType: "PERSISTENT_CORRIDOR"
  secondaryWindDeg: 215
  directionalSpreadDeg: 10.0
  diurnalSpeedAmplitudeMps: 1.4
  diurnalDirectionSwingDeg: 6.0
  gustVariabilityScale: 0.78
  lullProbabilityPerDay: 0.03
  galePersistenceHours: 6.0
  frontalFlipIntervalDays: 0.0
economyProfile:
  turbineBuildCapexMultiplier: 1.00
  foundationCapexMultiplier: 1.00
  crewHiringCostMultiplier: 1.00
  crewPayrollMultiplier: 1.00
  contractorDispatchMultiplier: 1.00
  heavyLiftCostMultiplier: 1.00
  baseWholesalePriceUsdPerMwh: 46.0
  peakEveningPriceMultiplier: 1.65
  electricityPricePattern: "BALANCED_DIURNAL"
marketProfile:
  ppaShareRatio: 0.60
  ppaPriceUsdPerMwh: 45.0
  stateRecUsdPerMwh: 4.0
  monthlyDemandGrowthPct: 2.0
  basePeakDemandMw: 24.0
  transmissionLineCapMw: 155.0
  poiRampRateLimitMwPerMin: 9.0
  seasonalDemandMultipliers:
    springFall: 0.92
    summer: 1.28
    winter: 1.02
  hourlyDemandWeights: [0.46, 0.42, 0.40, 0.41, 0.45, 0.56, 0.69, 0.81, 0.89, 0.94, 0.97, 0.99, 1.00, 1.03, 1.08, 1.15, 1.22, 1.28, 1.26, 1.18, 1.06, 0.89, 0.71, 0.56]
  hourlyPriceOffsetsUsdPerMwh: [-44.0, -52.0, -56.0, -54.0, -44.0, -22.0, -6.0, 2.0, 4.0, 4.0, 6.0, 8.0, 10.0, 14.0, 18.0, 24.0, 32.0, 42.0, 40.0, 28.0, 12.0, -4.0, -20.0, -34.0]
  baseloadMix:
    nuclear: 0.85
    hydro: 0.25
    coalGas: 1.55
availableTurbineModels:
  - "compact-starter-0p85mw"
  - "legacy-geared-1p5mw"
  - "starter-low-wind-2p2mw"
  - "geared-dfig-3mw"
  - "cold-climate-dfig-3p6mw"
  - "desert-high-temp-4mw"
  - "direct-drive-6mw"
  - "mega-onshore-7p5mw"
  - "mega-onshore-9mw"
maxRotorDiameterM: 200.0
allowMegaTurbines: true
startingBessConfig:
  ratedPowerMw: 4.0
  capacityMwh: 16.0
  initialSocPct: 58.0
  initialSohPct: 99.4
  useCaseProfile: "CURTAILMENT_CAPTURE"
modifierProfile:
  wildfireRisk: 0.65
  icingRisk: 0.40
  heatWaveRisk: 1.25
  dustFoulingRisk: 0.85
  severeStormRisk: 0.80
  windShearTurbulenceRisk: 0.65
  flashFloodRisk: 0.35
  seismicRisk: 0.05
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 0.85
  communityScrutinyRisk: 0.55
  trespassSecurityRisk: 0.70
  utilityPspsRisk: 0.15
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
      min: 0.20
      max: 1.65
    urgentCountRange:
      min: 0
      max: 0
  complianceWindows:
    dueDayRange:
      min: 16
      max: 30
    overdueProbability: 0.0
    scriptedDueSoonCount: 1
    scriptedDueSoonDayRange:
      min: 4
      max: 6
  equipmentInspections:
    yawBrakeAgeRatioRange:
      min: 0.08
      max: 0.48
    gearboxOilAgeRatioRange:
      min: 0.08
      max: 0.45
    bladeHeaterAgeRatioRange:
      min: 0.08
      max: 0.50
    hvacAgeRatioRange:
      min: 0.08
      max: 0.48
    yawBatteryAgeRatioRange:
      min: 0.08
      max: 0.45
    pitchExerciseAgeRatioRange:
      min: 0.08
      max: 0.52
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.0
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 25.8
      max: 26.5
    lastTestAgeDaysRange:
      min: 10
      max: 48
    hoursSinceServiceRange:
      min: 8.0
      max: 85.0
    totalRuntimeHoursRange:
      min: 10.0
      max: 35.0
    lifespanPctRange:
      min: 96.0
      max: 99.5
engineReadiness: "SHIPPED_READY"
---

# Map: Texas - Southern High Plains Wind Station (Texas)

## 1. Overview & State Narrative
Set along the wide-open Amarillo-to-Lubbock wind corridor of West Texas, this beginner career station combines steady south-southwest winds, flat caliche roads, and balanced rural economics so new operators can master control-room fundamentals with confidence. Four genuine High Plains seasons keep every shift dynamic, moving from breezy springs with dryline dust and migrating raptors into hot evening air-conditioning peaks, crisp autumns, and occasional winter cold snaps.

## 2. Geometry, Terrain & Physical Connections
Open **rectangular High Plains section grid** (`~3,500 m x 5,600 m` at full 48-pad megafarm build-out) oriented for persistent **210° S/SW prevailing flow**. Wide caliche haul roads run cleanly along East-West collector rows from a central North-South spine, with dual highway/county access gates on the South and North perimeters.

```text
                [GAT-002 North Service Gate]
     +----------------------|----------------------+
     |  FNC-001 (West)      |        FNC-002 (East)|
     |                      |                      |
     |  [FDR-003..008 North Expansion Rows (6x6)]  |
     |                      |                      |
     |   (MET-001)     [SUB-001]----[BES-001]      |
     |                 (MET-002)                   |
     |                      |                      |
     |  [FDR-002 Downwind Row: TUR-004..006]       |
     |  [FDR-001 Upwind Row:   TUR-001..003]       |
     |        [CLV-001]--[ROD-001]--[ADM-001]      |
     +----------------------|----------------------+
                [GAT-001 South Entry Gate]
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | South Ranch-Road Entry Gate & Security Checkpoint | `PERIMETER_SECURITY` | `ADM-001`, `CLV-001`, `ROD-001` | Primary heavy-haul highway entrance (`pacs-panel-gates`). |
| `GAT-002` | North County Service Gate | `PERIMETER_SECURITY` | `ROD-001`, North Rows | Alternate service entry; bypasses `CLV-001` for light trucks. |
| `ADM-001` | Main Administrative & SCADA Control Building | `ADMIN_BUILDING` | `GAT-001`, `ROD-001` | O&M crew bay (`pacs-panel-om`, `ot-sec-gateway`). |
| `SUB-001` | Central Switchyard & 138 kV Main Substation | `ELECTRICAL_SYSTEM` | `ROD-001`, `BES-001`, `FDR-001..008` | Central hub (`sub-rtu-xfmr`, `sub-ied-poi`, `sub-rtu-aux`, `sub-ot-ids`). |
| `BES-001` | BESS Battery Storage Yard | `ELECTRICAL_SYSTEM` | `SUB-001`, `ROD-001` | Expandable adjacent pad (`bess-plc-bms`, `bess-plc-pcs`, `bess-rtu-safety`, `bess-io-rack-1..4`). |
| `CLV-001` | South Playa Drainage Culvert & Access Road | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `FDR-001` | Low playa drainage crossing (`culvert-south-rtu`); heavy cranes cross here. |
| `ROD-001` | Central Caliche Spine Road | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `SUB-001`, `GAT-002` | Main N-S heavy-haul spine. |
| `FNC-001` / `FNC-002` | West & East Perimeter Fences | `PERIMETER_SECURITY` | Full W/E boundary | Fibre PIDS + Perimeter Radar + Buried Seismic (`pids-panel-west`, `pids-panel-east`). |
| `MET-001` / `MET-002` | Upwind Met Mast & Central LiDAR Pad | `MONITORING_STATION` | `ROD-001` | 90 m met tower (`met-rtu-01`) & wind profiler (`lidar-rtu-01`). |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration (Teachable Wake-Shadowing & Dual-Feeder Layout)
- **6 Starter Units** (`TUR-001`..`TUR-006`, 24 MW initial nameplate) split across **2 live MV feeders** (`FDR-001` South Upwind Row `TUR-001..003` and `FDR-002` North Downwind Row `TUR-004..006`): four `geared-dfig-3mw` and two `direct-drive-6mw`, fresh factory condition (~98–100% health).
- **Intentional Day-1 Operational Concepts:**
  - `TUR-001`, `TUR-002`, `TUR-003` (`FDR-001`) sit in clean leading-edge freestream under the `210°` S/SW prevailing flow.
  - `TUR-004` (3 MW) and `TUR-005` (6 MW Direct-Drive) experience a visible, teachable grazing wake (`~9–10%` deficit) from `TUR-001` and `TUR-002`, directly contrasting with staggered freestream `TUR-006` (6 MW Direct-Drive) right next door—and steering completely clear with `-15°` Yaw Wake Steering or Conservative feathering.
  - Two active feeders from Shift 1 let new operators practice isolating `FDR-001` or `FDR-002` independently in the Switchyard without blacking out the entire station.

### Pre-Engineered Expansion Sequence
Pads complete `FDR-001` (Pads 7–9) and `FDR-002` (Pads 10–12) eastward, then expand northward across `FDR-003`..`FDR-008` in six staggered 6-unit East-West rows (`~540 m` cross-wind spacing, `~860 m` downwind row spacing) tuned for the `210°` S/SW corridor:

| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter | Pads 1–6 | `FDR-001` (1–3), `FDR-002` (4–6) | Tier 1 (6 crews max) | Pre-built dual-feeder upwind/downwind starter rows. |
| Phase A (Complete Starter Rows & Row 3) | Pads 7–15 | `FDR-001` (7–9), `FDR-002` (10–12), `FDR-003` (13–15) | Tier 1 (6 crews max) | Adjacent LOTO on 1–2 nearest pads; short East/West lateral crane transit. |
| Phase B (Mid-Field Expansion) | Pads 16–31 | `FDR-003` (16–18), `FDR-004` (19–24), `FDR-005` (25–30), `FDR-006` (31) | **Tier 2 Substation Upgrade at Pad 16** (10 crews max) | Crane transit shuts down 2–3 pads along the feeding spur row. |
| Phase C (Full High Plains Mega-Plant) | Pads 32–48 | `FDR-006` (32–36), `FDR-007` (37–42), `FDR-008` (43–48) | **Tier 3 Substation Upgrade at Pad 32** (16 crews max) | Full N/S spine transit clears 3–4 corridor units; full-plant tie-in outage on commissioning. |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Standard `GRAVITY_BASE` poured-concrete spread footings on flat caliche (`1.00x` CapEx). Flat grade keeps crane mobilization predictable and affordable (`1.00x`).
- **Workforce & Dispatch:** Balanced West Texas rural labor market (`1.00x` hiring/payroll/dispatch). Full local Police, Fire, EMS, and SAR stations within 12–34 simulated minutes.
- **ERCOT-Inspired Power Market:** Steady `60%` PPA base (`$45/MWh`) paired with hot late-afternoon AC peaks (`1.65x` peak multiplier) and mild overnight wind-surplus negative pricing—teaching BESS arbitrage (`AUTO_PLANT_BALANCE`) and economic curtailment cleanly.
- **Available Turbine OEM Models:** `geared-dfig-3mw` (balanced starter workhorse), `desert-high-temp-4mw` (summer heat-resilient upgrade), `direct-drive-6mw` (high-output low-gearbox-wear upgrade), and `cold-climate-dfig-3p6mw` (optional winter cold-snap upgrade).

## 5. Signature Operational Challenges
1. **Steady S/SW Corridor & Teachable Wakes:** Reliable `210°` High Plains flow lets beginners see wake cones, yaw wake steering, and prop feathering trade-offs clearly before tackling volatile frontal maps.
2. **Real 4-Season High Plains Climate:** At `1,080 m` elevation on the Llano Estacado, Spring starts mild and breezy, Summer delivers real `33–38 °C` afternoons and occasional heat domes, Autumn brings crisp migratory windows, and Winter brings crisp nights with occasional Blue Norther freezes (`0.40x` icing risk).
3. **Dryline Dust & ERCOT Evening Peaks:** Spring dryline outflows can send moderate haboob dust across site intakes (teaching HVAC `SMOKE_RECIRC`), while overnight negative wholesale prices vs. late-afternoon AC spikes reward disciplined BESS arbitrage.
4. **Full 48-Unit Growth Runway:** Matches the largest expansion cap in WindPark (`48` pads, `8` feeders, `15` modular BESS rack slots, `1,600+` live sensors)—scaling smoothly from 6 beginner units to a full utility megafarm.

## 6. Map-Specific & Weighted Events / Wrenches
- **Regional / Shared Signature Events:** `extreme-heat-dome` (`1.25x`), `haboob-dust-storm` (`0.85x`), `derecho-squall-line` (`0.80x`), `brush-wildfire-front` (`0.65x`), `wildfire-regional-smoke-plume` (`0.70x`), `migratory-raptor-peak-window` (`0.85x`), `freezing-rain-ice-storm` (`0.40x`), `rime-icing-rotor-imbalance` (`0.40x`), `thermal-peaker-forced-outage-surge` (`1.55x`), `negative-pricing-curtailment-wave` (`1.25x`), `urban-explorer-trespass` (`0.75x`).
- **All Onshore Security, Compliance & Weather Wrenches:** `faa-compliance-audit-sweep`, `copper-theft-collector-raid`, `perimeter-intrusion-sabotage-chain`, `unauthorized-drone-flyover`, `wildlife-fence-pids-false-trigger`, `windblown-debris-radar-clutter`, `brief-hail-squall`.
- **Suppressed / Disabled Hazards:** All `OFFSHORE_ONLY` events/wrenches, `seismic-tremor-inspection-lockout`, `utility-psps-blackout`, `spring-frost-road-weight-ban`, `lake-effect-blizzard-lockdown`, `dry-santa-ana-wind-event`, `canyon-microburst-shear`, `canyon-flash-flood-washout`, `legacy-gearbox-fatigue-cluster`, `lost-mountain-hiker`, `wayward-hunter-false-alarm`.

## 7. Implementation & Verification Notes
- Promoted to WindPark's primary default beginner map (`MapPresetLoader.DefaultMapId = "texas-high-plains"`, NWS WFO `AMA` Amarillo/Lubbock High Plains CWA TX) under `BL-059`.
- Headless tests verify 6-unit dual-feeder starter determinism, `210°` grazing wake & yaw-steering mitigation, 4-season ambient temperature progression, 48-pad expansion bounds, and 100% 4-tier OT/SCADA audit compliance.
