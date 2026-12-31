---
specType: MAP
mapId: "california-coastal-basin"
displayName: "California - Coastal Pass Legacy WindPark"
usState: "California"
regionCode: "US_CALIFORNIA_COASTAL_BASIN"
biome: "COASTAL_BASIN"
siteAccessMode: "ONSHORE"
difficulty: "EXTREME"
startingArchetype: "AGED_LEGACY_FARM"
defaultSeed: 84512
startingCashUsd: 750000
startingDieselFuelPct: 25.0
chaosHoldDays: 0
dayOneTrigger:
  enabled: true
  earliestHour: 8
  latestHour: 14
  excludeCatastrophic: true
startingTurbineCount: 18
maxPads: 24
maxFeeders: 4
geometryType: "COASTAL_CONTOUR"
environmentProfile:
  climateZone: "COASTAL_MEDITERRANEAN"
  latitudeDeg: 37.7
  elevationM: 410
  prevailingWindDeg: 280
  meanWindSpeedMps: 8.8
  turbulenceIntensityRatio: 0.18
  baselineAmbientTempC: 18.5
  seasonalTempAmplitudeC: 11.0
  vegetationFuelDensity: 0.92
  marineSaltExposure: 0.25
  coastalTsunamiRisk: 0.08
windRegimeProfile:
  regimeType: "DIURNAL_COASTAL_BREEZE"
  secondaryWindDeg: 95
  directionalSpreadDeg: 16.0
  diurnalSpeedAmplitudeMps: 3.6
  diurnalDirectionSwingDeg: 135.0
  gustVariabilityScale: 1.05
  lullProbabilityPerDay: 0.08
  galePersistenceHours: 8.0
  frontalFlipIntervalDays: 0.0
economyProfile:
  turbineBuildCapexMultiplier: 1.40
  foundationCapexMultiplier: 1.30
  crewHiringCostMultiplier: 1.45
  crewPayrollMultiplier: 1.45
  contractorDispatchMultiplier: 1.40
  heavyLiftCostMultiplier: 1.35
  baseWholesalePriceUsdPerMwh: 74.0
  peakEveningPriceMultiplier: 2.25
  electricityPricePattern: "COASTAL_CONGESTION"
marketProfile:
  ppaShareRatio: 0.40
  ppaPriceUsdPerMwh: 58.0
  stateRecUsdPerMwh: 18.0
  monthlyDemandGrowthPct: 2.2
  basePeakDemandMw: 36.0
  transmissionLineCapMw: 78.0
  poiRampRateLimitMwPerMin: 9.0
  seasonalDemandMultipliers:
    springFall: 0.90
    summer: 1.26
    winter: 0.96
  hourlyDemandWeights: [0.50, 0.46, 0.44, 0.45, 0.50, 0.62, 0.78, 0.84, 0.76, 0.60, 0.46, 0.40, 0.38, 0.42, 0.56, 0.78, 1.06, 1.28, 1.36, 1.28, 1.12, 0.92, 0.72, 0.58]
  hourlyPriceOffsetsUsdPerMwh: [-28.0, -36.0, -40.0, -38.0, -28.0, -10.0, 10.0, 12.0, -12.0, -56.0, -88.0, -96.0, -96.0, -86.0, -54.0, -6.0, 38.0, 68.0, 76.0, 66.0, 42.0, 14.0, -8.0, -20.0]
  baseloadMix:
    nuclear: 1.0
    hydro: 1.3
    coalGas: 1.4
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
  ratedPowerMw: 4.0
  capacityMwh: 12.0
  initialSocPct: 48.0
  initialSohPct: 81.5
  useCaseProfile: "LEGACY_BACKUP"
modifierProfile:
  wildfireRisk: 2.60
  icingRisk: 0.0
  heatWaveRisk: 1.55
  dustFoulingRisk: 1.15
  severeStormRisk: 0.70
  windShearTurbulenceRisk: 1.25
  flashFloodRisk: 0.75
  seismicRisk: 2.10
  marineCorrosionRisk: 0.30
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 1.80
  communityScrutinyRisk: 2.20
  trespassSecurityRisk: 1.65
  utilityPspsRisk: 2.60
  legacyAgingWearRisk: 1.85
backlogDependencies:
  - "BL-005"
  - "BL-006"
  - "BL-008"
  - "BL-011"
  - "BL-027"
  - "BL-028"
  - "BL-032"
  - "BL-033"
  - "BL-041"
startingPlantCrews:
  - unitCode: "PLT-01"
    tier: "WIND_TECH_4"
    initialStaminaPct: 40.0
    initialBurnoutPct: 78.0
  - unitCode: "PLT-02"
    tier: "WIND_TECH_2"
    initialStaminaPct: 75.0
    initialBurnoutPct: 35.0
startingInstalledUpgrades:
  - "BAY_BREAKROOM_BUNKS"
startupConditionProfile:
  totalOverdueInspectionsRange:
    min: 2
    max: 4
  cableTwist:
    normalAbsTurnsRange:
      min: 0.25
      max: 1.85
    urgentCountRange:
      min: 2
      max: 4
    urgentAbsTurnsRange:
      min: 2.25
      max: 2.55
  complianceWindows:
    dueDayRange:
      min: 2
      max: 28
    overdueProbability: 0.0
    overdueDaysRange:
      min: 1
      max: 5
    scriptedDueSoonCount: 0
  equipmentInspections:
    yawBrakeAgeRatioRange:
      min: 0.28
      max: 0.92
    gearboxOilAgeRatioRange:
      min: 0.25
      max: 0.90
    bladeHeaterAgeRatioRange:
      min: 0.28
      max: 0.90
    hvacAgeRatioRange:
      min: 0.28
      max: 0.90
    yawBatteryAgeRatioRange:
      min: 0.28
      max: 0.90
    pitchExerciseAgeRatioRange:
      min: 0.25
      max: 0.92
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.25
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 20.0
      max: 22.2
    lastTestAgeDaysRange:
      min: 130
      max: 240
    hoursSinceServiceRange:
      min: 520.0
      max: 700.0
    totalRuntimeHoursRange:
      min: 180.0
      max: 360.0
    lifespanPctRange:
      min: 42.0
      max: 70.0
engineReadiness: "PARTIAL_SHIPPED"
---

# Map: California - Coastal Pass Legacy WindPark (California)

## 1. Overview & State Narrative
Take over an aging legacy fleet perched along California's coastal passes, surrounded by dry chaparral ridges and neighboring valley homes. Lucrative evening power rates reward smart operations, if you can stay ahead of worn equipment, high labor costs, severe wildfire risk, and utility shutoff blackouts. With strict community scrutiny over wildlife, noise, and shadow flicker, can you modernize this veteran station before it falls behind?

## 2. Geometry, Terrain & Physical Connections
**Rolling Coastal Contour Pass:** Four curved **NNE-SSW** hillside contour ridges stepping inland West to East (`FDR-001` coastal ridge through `FDR-004` upper inland repower ridge), angled broadside to the `280°` WNW Pacific inflow and `95°` ESE offshore reversal (`~460 m` along-ridge spacing, `~920 m` inter-ridge spacing with staggered pads). Nearby residential neighborhoods and county roads border the South perimeter (driving high shadow-flicker, acoustic noise, and community visibility), with dry chaparral ridges on the upper contour.

```text
        ^^^^ Dry Chaparral Wildfire Ridge (North/East Fuel) ^^^^
     +------------------------------------------------------------+
     |  FNC-001 (West)                                            |
     |   (MET-001)                                                |
     |  [FDR-001]  [FDR-002]   [FDR-003]   [FDR-004 Repower]      |
     |   Coastal     Mid 1       Mid 2      Inland Ridge    FNC-002
     |   Ridge     (staggered) (staggered)   (Pads 19-24)   (East)|
     |    6 pads     6 pads      6 pads        6 pads             |
     |                [SUB-001]----[BES-001 (81.5% SoH)]          |
     |                (MET-002)     [ROD-001]                     |
     |         [CLV-001]----------[ADM-001]                       |
     +----------------------------|-------------------------------+
           [GAT-001 South Suburban-Edge Entry Gate]
     ~~~ Nearby Valley Residences (Noise / Flicker Zone) ~~~
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | South Suburban-Edge Gate | `PERIMETER_SECURITY` | `ADM-001`, `ROD-001` | Directly borders county road near valley homes—prime staging point for `community-protest-escalation` & `urban-explorer-trespass`. |
| `GAT-002` | North Firebreak Service Gate | `PERIMETER_SECURITY` | Upper Contour | Fire-engine access into dry chaparral brush ridge (`es-fire-wildfire`). |
| `ADM-001` | Legacy O&M Control Building | `ADMIN_BUILDING` | `GAT-001`, `ROD-001` | Starts with **2 Plant Field Crews** (`PLT-01` Sr. Wind Technician at 40% stamina / elevated workload strain; `PLT-02` Wind Technician II at 75% stamina) and pre-installed `BAY_BREAKROOM_BUNKS`. |
| `SUB-001` | Tier-3 Aging 138 kV Switchyard | `ELECTRICAL_SYSTEM` | `BES-001`, `FDR-001..004` | Pre-upgraded to Tier 3, starting with mildly elevated transformer radiator fouling and oil DGA. |
| `BES-001` | Legacy LFP Storage Yard | `ELECTRICAL_SYSTEM` | `SUB-001` | Starts at **`81.5% SoH`**, `4 MW / 12 MWh`—vital during frequent PSPS outages, yet vulnerable to thermal aging. |
| `FNC-001` / `FNC-002` | West & East Hillside Fences | `PERIMETER_SECURITY` | Urban-wildland interface | High trespass & arson watch during dry Santa Ana wind windows. |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration (`AGED_LEGACY_FARM`)
- **18 Pre-Built Aged Turbines** (`TUR-001`..`TUR-018`) across `FDR-001`..`FDR-003` (`6` units per feeder):
  - **14 × `legacy-geared-1p5mw`** (21.0 MW) with deterministic seeded starting wear overrides: operating hours `65,000–115,000 hr`, gearbox/bearing health `52%–82%`, oil levels `38%–76%`, hidden nacelle seal integrity `40%–85%`, blade leading-edge erosion `22%–55%`, and uneven sensor service ages (some approaching overdue!).
  - **4 × `geared-dfig-3mw`** (12.0 MW) mid-life repower units (`78%–90%` health) already installed on `FDR-003`.
  - **Total Starting Nameplate:** `33.0 MW` — profitable immediately, but demanding relentless maintenance prioritization, strategic derating (`Conservative Low-Demand`), and difficult choices over which dying 1.5 MW units to overhaul vs. keep limping while saving capital!

### Pre-Engineered Expansion / Infill Sequence
| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Pre-Built Legacy Fleet | Pads 1–18 | `FDR-001` (1–6), `FDR-002` (7–12), `FDR-003` (13–18) | Starts at **Tier 3** | Fully built; immediate O&M focus rather than greenfield build-up. |
| Optional Infill / Repower Ridge | Pads 19–24 | `FDR-004` (19–24) | Tier 3 | Expensive permitting & CapEx (`1.40×`); allows adding modern 3–6 MW units along the upper contour once legacy cashflow stabilizes. |

## 4. Economy, Staffing & Equipment Availability
- **Highest Operating Costs (`1.45×` Staffing, `1.40×` Contractors & CapEx):** Every unnecessary emergency dispatch, unplanned crane mobilization, or regulatory fine hurts deeply.
- **High Coastal Congestion Electricity Prices (`\$74/MWh × 2.25×` Evening Peak):** Strong revenue potential—when the grid isn't shut down by PSPS or curtailed for raptors/flicker!
- **Available Turbine OEM Models:** `legacy-geared-1p5mw` (in-fleet legacy units), `geared-dfig-3mw`, and `direct-drive-6mw` (high-CapEx quiet repower option that lowers `BL-025` acoustic noise).

## 5. Signature Operational Challenges
1. **Aging Fleet Maintenance Tradeoffs:** With 18 pre-aged units and expensive labor (`1.45×`), you cannot fix everything at once—you must triage critical gearboxes (`legacy-gearbox-fatigue-cluster`), seal leaks, blade erosion, and overdue sensors while deciding which units to derate vs. shut down.
2. **Extreme Wildfire & Utility PSPS Risk (`2.60×`):** Hot, dry `dry-santa-ana-wind-event` corridors combine with dense chaparral (`vegetationFuelDensity: 0.92`)—a single neglected nacelle fire has a `65%+` chance of igniting `brush-wildfire-front`, while utility `utility-psps-blackout` events repeatedly test BESS/Diesel black-start survival (`BL-005`).
3. **Hair-Trigger Community & Regulatory Scrutiny (`2.20×`):** Proximity to valley neighborhoods and golden-eagle/raptor corridors makes acoustic noise (`BL-025`), shadow flicker (`BL-033`), and avian curtailment (`BL-028`) critical—neglect rapidly tanks `publicSentimentScore` and sparks `community-protest-escalation`.
4. **Seismic Activity & Urban Trespass:** `seismicRisk: 2.10×` triggers periodic `seismic-tremor-inspection-lockout` checks, while easy suburban access fuels `urban-explorer-trespass` and `copper-theft-collector-raid`.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Events:** `legacy-gearbox-fatigue-cluster`, `dry-santa-ana-wind-event`, `utility-psps-blackout`, `brush-wildfire-front`, `urban-explorer-trespass` (shared with NE/UT).
- **High-Probability Universal Events:** `community-protest-escalation`, `migratory-raptor-peak-window`, `wildfire-regional-smoke-plume`, `seismic-tremor-inspection-lockout`, `extreme-heat-dome`, `faa-compliance-audit-sweep`.
- **Suppressed / Disabled Hazards:** `freezing-rain-ice-storm`, `lake-effect-blizzard-lockdown`, `rime-icing-rotor-imbalance`, `spring-frost-road-weight-ban`, `atlantic-noreaster-cyclone`, `subsea-export-cable-anchor-drag`, `wayward-sailboat-exclusion-breach`, `lost-mountain-hiker`, `wayward-hunter-false-alarm`.

## 7. Implementation & Verification Notes
- Requires per-placement initial wear/hours/seal/LEE override support in `schemas/presets/map.schema.json` (`initialConditionOverrides`) plus the new `data/turbines/legacy-geared-1p5mw.json` OEM preset.
- Smoke-test verifies all 18 aged turbines initialize cleanly with realistic spread of health/oil/sensor ages and zero instant day-0 unavoidable fires.
