---
specType: MAP
mapId: "virginia-atlantic-offshore"
displayName: "Virginia - Atlantic Offshore Wind Array"
usState: "Virginia"
regionCode: "US_VIRGINIA_ATLANTIC_OFFSHORE"
biome: "OFFSHORE_MARINE"
siteAccessMode: "OFFSHORE"
difficulty: "EXTREME"
startingArchetype: "STARTER_CAREER"
defaultSeed: 77108
startingCashUsd: 1850000
startingDieselFuelPct: 88.0
chaosHoldDays: 3
startingTurbineCount: 4
maxPads: 32
maxFeeders: 4
geometryType: "OFFSHORE_LEASE_BLOCK"
environmentProfile:
  climateZone: "OFFSHORE_MARINE"
  latitudeDeg: 36.9
  elevationM: 0
  prevailingWindDeg: 215
  meanWindSpeedMps: 10.4
  turbulenceIntensityRatio: 0.09
  baselineAmbientTempC: 14.5
  seasonalTempAmplitudeC: 11.5
  vegetationFuelDensity: 0.0
  marineSaltExposure: 0.95
  coastalTsunamiRisk: 0.14
windRegimeProfile:
  regimeType: "MARINE_HIGH_CAPACITY"
  secondaryWindDeg: 40
  directionalSpreadDeg: 14.0
  diurnalSpeedAmplitudeMps: 0.9
  diurnalDirectionSwingDeg: 8.0
  gustVariabilityScale: 0.68
  lullProbabilityPerDay: 0.02
  galePersistenceHours: 18.0
  frontalFlipIntervalDays: 7.0
economyProfile:
  turbineBuildCapexMultiplier: 1.25
  foundationCapexMultiplier: 1.45
  crewHiringCostMultiplier: 1.55
  crewPayrollMultiplier: 1.45
  contractorDispatchMultiplier: 1.75
  heavyLiftCostMultiplier: 2.20
  baseWholesalePriceUsdPerMwh: 82.0
  peakEveningPriceMultiplier: 1.60
  electricityPricePattern: "OFFSHORE_CAPACITY"
marketProfile:
  ppaShareRatio: 0.75
  ppaPriceUsdPerMwh: 76.0
  stateRecUsdPerMwh: 24.0
  monthlyDemandGrowthPct: 2.5
  basePeakDemandMw: 44.0
  transmissionLineCapMw: 310.0
  poiRampRateLimitMwPerMin: 16.0
  seasonalDemandMultipliers:
    springFall: 0.92
    summer: 1.24
    winter: 1.18
  hourlyDemandWeights: [0.54, 0.50, 0.48, 0.49, 0.54, 0.66, 0.84, 0.98, 1.02, 1.00, 1.00, 1.02, 1.04, 1.06, 1.10, 1.16, 1.24, 1.30, 1.28, 1.20, 1.08, 0.94, 0.76, 0.62]
  hourlyPriceOffsetsUsdPerMwh: [-64.0, -78.0, -86.0, -84.0, -64.0, -24.0, 4.0, 18.0, 16.0, 10.0, 12.0, 14.0, 18.0, 22.0, 28.0, 36.0, 46.0, 52.0, 48.0, 36.0, 20.0, 4.0, -18.0, -40.0]
  baseloadMix:
    nuclear: 1.6
    hydro: 0.5
    coalGas: 1.3
availableTurbineModels:
  - "offshore-starter-6mw"
  - "offshore-direct-drive-10mw"
  - "offshore-mega-15mw"
  - "offshore-mega-18mw"
maxRotorDiameterM: 280.0
allowMegaTurbines: true
startingBessConfig:
  ratedPowerMw: 12.0
  capacityMwh: 48.0
  initialSocPct: 60.0
  initialSohPct: 99.5
  useCaseProfile: "CURTAILMENT_CAPTURE"
modifierProfile:
  wildfireRisk: 0.0
  icingRisk: 0.05
  heatWaveRisk: 0.30
  dustFoulingRisk: 0.0
  severeStormRisk: 1.45
  windShearTurbulenceRisk: 0.75
  flashFloodRisk: 0.0
  seismicRisk: 0.15
  marineCorrosionRisk: 2.50
  hurricaneNoreasterRisk: 2.40
  wildlifeActivityRisk: 1.25
  communityScrutinyRisk: 0.85
  trespassSecurityRisk: 0.70
  utilityPspsRisk: 0.20
  legacyAgingWearRisk: 1.00
backlogDependencies:
  - "BL-045"
  - "BL-047"
startingPlantCrews:
  - unitCode: "PLT-01"
    tier: "WIND_TECH_2"
    initialStaminaPct: 100.0
    initialBurnoutPct: 0.0
startupConditionProfile:
  cableTwist:
    normalAbsTurnsRange:
      min: 0.20
      max: 1.45
    urgentCountRange:
      min: 0
      max: 0
  complianceWindows:
    dueDayRange:
      min: 10
      max: 30
    overdueProbability: 0.0
    scriptedDueSoonCount: 1
    scriptedDueSoonDayRange:
      min: 5
      max: 8
  equipmentInspections:
    yawBrakeAgeRatioRange:
      min: 0.12
      max: 0.55
    gearboxOilAgeRatioRange:
      min: 0.12
      max: 0.50
    bladeHeaterAgeRatioRange:
      min: 0.10
      max: 0.48
    hvacAgeRatioRange:
      min: 0.12
      max: 0.52
    yawBatteryAgeRatioRange:
      min: 0.10
      max: 0.48
    pitchExerciseAgeRatioRange:
      min: 0.12
      max: 0.55
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.0
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 24.8
      max: 26.3
    lastTestAgeDaysRange:
      min: 15
      max: 62
    hoursSinceServiceRange:
      min: 24.0
      max: 145.0
    totalRuntimeHoursRange:
      min: 22.0
      max: 80.0
    lifespanPctRange:
      min: 92.0
      max: 99.0
engineReadiness: "PARTIAL_SHIPPED"
---

# Map: Virginia - Atlantic Offshore Wind Array (Virginia)

## 1. Overview & State Narrative
Trade gravel roads and perimeter fences for open Atlantic waters off the coast of Virginia. Strong, steady ocean winds drive massive direct-drive offshore turbines linked by subsea export cables to an offshore substation platform. Coordinate crew transfer vessels, helicopters, and jack-up ships around wave-height access windows while navigating salt corrosion, Atlantic nor'easters, subsea cable hazards, and wayward vessels drifting into your exclusion zone.

## 2. Geometry, Terrain & Physical Connections
**Cardinal Offshore Marine Lease Block (`11,550 m × 4,350 m`):** Open ocean array laid out on a real-world USCG/BOEM cardinal **N-S / E-W** maritime transit-corridor grid (modeled after Coastal Virginia Offshore Wind: `1,650 m` E-W × `1,450 m` N-S, `~0.89 nm × 0.78 nm`), serving `215°` SW prevailing and `40°` NE secondary winds. Four 66 kV subsea collector strings (`8` monopiles each) connect to a central **Offshore Substation Platform (`SUB-001`)**, linked by a high-voltage subsea export cable to the **Onshore O&M Port & Grid Tie-In (`ADM-001` / `BES-001`)**.

```text
          ~~~ Open Atlantic Shipping & Exclusion Zone ~~~
     +-------------------------------------------------------+
     |  (MET-001 Metocean Buoy)   [Array Strings FDR-001..4] |
     |                                                       |
     |   (TUR-001)     (TUR-002)     ... up to 32 Monopiles  |
     |        \           /                                  |
     |         [SUB-001 Offshore Substation Platform]        |
     |                 ||  (Subsea HV Export Cable)          |
     |   ~~~ CTV & Helicopter Transit Corridor ~~~           |
     +-----------------||------------------------------------+
     ==== Virginia Coastline: [ADM-001 Port O&M Base] ========
                              [GAT-001 Port Gate] [BES-001]
```

### Physical Node & Access Connections (`siteAccessMode: OFFSHORE`)
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `ADM-001` | Onshore O&M Port & Marine Control Center | `ADMIN_BUILDING` | `GAT-001`, `BES-001`, Marine Corridor | Crew vessel dock, helipad, and onshore BESS/grid landing (`pacs-panel-om`). |
| `GAT-001` | Port Terminal Access Gate | `PERIMETER_SECURITY` | `ADM-001` | Onshore port gate—can still be disrupted by `community-protest-escalation` if public sentiment collapses! |
| `SUB-001` | Offshore Substation Platform (OSP) | `ELECTRICAL_SYSTEM` | `FDR-001..004`, Subsea Export Cable | Multi-deck steel offshore platform with helideck, boat landing PACS, marine exclusion radar (`sub-rtu-xfmr`, `sub-ied-poi`). |
| `BES-001` | Onshore Grid-Landing BESS Yard | `ELECTRICAL_SYSTEM` | `ADM-001`, Export Cable | `12 MW / 48 MWh` onshore coastal storage buffering large offshore output swings. |
| `MET-001` | Metocean Wind & Wave Buoy | `MONITORING_STATION` | Offshore Array | Measures wind, significant wave height (`Hs m`), and sea-surface temp (`met-rtu-01`); gates CTV/Jack-Up dispatch! |
| `ROD-001` | Marine CTV & Vessel Transit Corridor | `GROUNDS_INFRASTRUCTURE` | `ADM-001`, `SUB-001`, Array | Wave height `> 1.8 m` blocks CTV boats; `> 3.5 m` or high wind grounds helicopters & forces Jack-Up Vessel weather standby! |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration
- **4 Starter Offshore Units** (`TUR-001`..`TUR-004`) on `FDR-001`: two `direct-drive-6mw` and two `offshore-direct-drive-10mw` (**32 MW** initial nameplate!).

### Pre-Engineered Expansion Sequence
| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Marine Construction / Exclusion Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter | Pads 1–4 | `FDR-001` (1–4) | Tier 1 (6 crews max) | Initial 66 kV subsea string near OSP. |
| Phase A (Inner Lease Block) | Pads 5–16 | `FDR-001` (5–8), `FDR-002` (9–16) | **Tier 2 OSP Upgrade at Pad 16** (10 crews max) | Jack-Up Vessel replaces overland cranes (`BL-011`/`BL-041`); requires calm sea-state lift windows (`Hs ≤ 1.5 m`). |
| Phase B (Outer Atlantic Block) | Pads 17–32 | `FDR-003` (17–24), `FDR-004` (25–32) | **Tier 3 OSP Upgrade at Pad 24** (16 crews max) | Longer vessel transit; full OSP electrical tie-in outage on commissioning. |

## 4. Economy, Staffing & Equipment Availability
- **Highest CapEx & Marine Logistics (`1.85×` build, `2.10×` monopile foundations, `2.20×` Jack-Up Vessel):** Single component swaps and weather-standby fees are massive—rewarding long-range weather-window planning.
- **Marine Emergency Agencies (`BL-008`):** Replaces land Police/Fire/EMS trucks with **US Coast Guard Patrol**, **Marine Fireboat**, and **Coast Guard Air/Sea SAR Helicopter**.
- **Available Turbine OEM Models:** Strictly marine-rated direct-drive units (`direct-drive-6mw` and `offshore-direct-drive-10mw`; onshore geared 3 MW units are excluded).

## 5. Signature Operational Challenges
1. **Wave-Height Access Gates & Jack-Up Standby Fees:** Rough Atlantic swells lock out CTVs and put `\$150k+/day` Jack-Up Vessels into weather standby even when winds look mild on land.
2. **Severe Salt-Spray Corrosion (`marineCorrosionRisk: 2.50×`):** Accelerated electrical connector, nacelle seal, sensor housing, and blade leading-edge degradation require proactive preventive cycles.
3. **Atlantic Nor'easters, Hurricanes & Subsea Cable Hazards:** Prolonged multi-day marine storms (`atlantic-noreaster-cyclone`) and vessel anchor drags (`subsea-export-cable-anchor-drag`) threaten entire collector strings.
4. **Wayward Sailboat Exclusion Breaches:** Recreational boats drifting into the active offshore array (`wayward-sailboat-exclusion-breach`) require Marine Surveillance Radar tracking, Coast Guard coordination, and temporary local turbine curtailment/feathering for mariner safety.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Map-Specific Events:** `wayward-sailboat-exclusion-breach` *(Virginia signature)*, `atlantic-noreaster-cyclone`, `subsea-export-cable-anchor-drag`, `coastal-tsunami-advisory`.
- **High-Probability Universal Events:** `rain-nacelle-seal-ground-fault` (salt-moisture ingress), `blade-delamination-propagation` (high tip-speed marine rain LEE), `migratory-raptor-peak-window` (offshore seabirds), `community-protest-escalation` (port blockade / fisheries sentiment).
- **Suppressed / Disabled Hazards:** **ALL** `ONSHORE_ONLY` events—zero `brush-wildfire-front`, zero `wildfire-regional-smoke-plume`, zero `canyon-flash-flood-washout`, zero `perimeter-intrusion-sabotage-chain`, zero `copper-theft-collector-raid`, zero `urban-explorer-trespass`, zero `lost-mountain-hiker`, zero `wayward-hunter-false-alarm`, zero `faa-compliance-audit-sweep` shadow flicker, zero `haboob-dust-storm`.

## 7. Implementation & Verification Notes
- Replaces legacy `data/scenarios/regional/offshore-coastal-array.json`.
- Requires `siteAccessMode: OFFSHORE` parameterization across `dispatch-catalog.json`, `SiteMapRenderer`, and `WeatherSiteEngine` (`significantWaveHeightM`).
