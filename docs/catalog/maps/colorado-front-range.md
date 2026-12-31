---
specType: MAP
mapId: "colorado-front-range"
displayName: "Colorado - Front Range Alpine Ridge"
usState: "Colorado"
regionCode: "US_COLORADO_FRONT_RANGE"
biome: "ALPINE_MOUNTAIN"
siteAccessMode: "ONSHORE"
difficulty: "CHALLENGE"
startingArchetype: "STARTER_CAREER"
defaultSeed: 61804
startingCashUsd: 950000
startingDieselFuelPct: 74.0
chaosHoldDays: 0
startingTurbineCount: 4
maxPads: 30
maxFeeders: 5
geometryType: "TIERED_RIDGELINE"
environmentProfile:
  climateZone: "ALPINE_MOUNTAIN"
  latitudeDeg: 39.8
  elevationM: 2650
  prevailingWindDeg: 275
  meanWindSpeedMps: 9.8
  turbulenceIntensityRatio: 0.24
  baselineAmbientTempC: 4.5
  seasonalTempAmplitudeC: 19.0
  vegetationFuelDensity: 0.72
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
windRegimeProfile:
  regimeType: "FRONT_RANGE_VARIABLE"
  secondaryWindDeg: 340
  directionalSpreadDeg: 46.0
  diurnalSpeedAmplitudeMps: 2.6
  diurnalDirectionSwingDeg: 38.0
  gustVariabilityScale: 1.48
  lullProbabilityPerDay: 0.08
  galePersistenceHours: 10.0
  frontalFlipIntervalDays: 2.5
economyProfile:
  turbineBuildCapexMultiplier: 1.25
  foundationCapexMultiplier: 1.40
  crewHiringCostMultiplier: 1.15
  crewPayrollMultiplier: 1.15
  contractorDispatchMultiplier: 1.30
  heavyLiftCostMultiplier: 1.35
  baseWholesalePriceUsdPerMwh: 55.0
  peakEveningPriceMultiplier: 1.55
  electricityPricePattern: "WINTER_PEAK"
marketProfile:
  ppaShareRatio: 0.55
  ppaPriceUsdPerMwh: 49.0
  stateRecUsdPerMwh: 11.0
  monthlyDemandGrowthPct: 2.0
  basePeakDemandMw: 20.0
  transmissionLineCapMw: 120.0
  poiRampRateLimitMwPerMin: 7.5
  seasonalDemandMultipliers:
    springFall: 0.94
    summer: 1.15
    winter: 1.14
  hourlyDemandWeights: [0.48, 0.44, 0.42, 0.43, 0.48, 0.60, 0.78, 0.92, 0.96, 0.90, 0.84, 0.82, 0.82, 0.86, 0.92, 1.00, 1.12, 1.22, 1.24, 1.16, 1.02, 0.86, 0.68, 0.55]
  hourlyPriceOffsetsUsdPerMwh: [-48.0, -58.0, -63.0, -60.0, -46.0, -18.0, 4.0, 14.0, 12.0, -2.0, -12.0, -14.0, -12.0, -6.0, 4.0, 16.0, 28.0, 38.0, 40.0, 28.0, 14.0, 0.0, -16.0, -34.0]
  baseloadMix:
    nuclear: 0.3
    hydro: 1.3
    coalGas: 1.3
availableTurbineModels:
  - "compact-starter-0p85mw"
  - "legacy-geared-1p5mw"
  - "starter-low-wind-2p2mw"
  - "geared-dfig-3mw"
  - "cold-climate-dfig-3p6mw"
  - "high-wind-class1-4p2mw"
maxRotorDiameterM: 140.0
allowMegaTurbines: false
startingBessConfig:
  ratedPowerMw: 6.0
  capacityMwh: 18.0
  initialSocPct: 60.0
  initialSohPct: 99.0
  useCaseProfile: "GRID_STABILITY"
modifierProfile:
  wildfireRisk: 1.35
  icingRisk: 1.75
  heatWaveRisk: 0.35
  dustFoulingRisk: 0.40
  severeStormRisk: 1.50
  windShearTurbulenceRisk: 2.25
  flashFloodRisk: 0.90
  seismicRisk: 0.25
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 0.95
  communityScrutinyRisk: 0.90
  trespassSecurityRisk: 0.80
  utilityPspsRisk: 0.85
  legacyAgingWearRisk: 1.15
backlogDependencies:
  - "BL-008"
  - "BL-026"
  - "BL-029"
  - "BL-031"
  - "BL-041"
startingPlantCrews:
  - unitCode: "PLT-01"
    tier: "WIND_TECH_2"
    initialStaminaPct: 100.0
    initialBurnoutPct: 0.0
startupConditionProfile:
  totalOverdueInspectionsRange:
    min: 1
    max: 2
  cableTwist:
    normalAbsTurnsRange:
      min: 0.45
      max: 2.10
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
      min: 0.22
      max: 0.78
    gearboxOilAgeRatioRange:
      min: 0.20
      max: 0.72
    bladeHeaterAgeRatioRange:
      min: 0.20
      max: 0.76
    hvacAgeRatioRange:
      min: 0.18
      max: 0.70
    yawBatteryAgeRatioRange:
      min: 0.22
      max: 0.75
    pitchExerciseAgeRatioRange:
      min: 0.20
      max: 0.78
    overdueProbability: 0.0
    overdueMaxExtraRatio: 0.20
  dieselGenerator:
    starterBatteryVoltageRange:
      min: 23.4
      max: 25.6
    lastTestAgeDaysRange:
      min: 35
      max: 95
    hoursSinceServiceRange:
      min: 80.0
      max: 310.0
    totalRuntimeHoursRange:
      min: 60.0
      max: 180.0
    lifespanPctRange:
      min: 82.0
      max: 95.0
engineReadiness: "PARTIAL_SHIPPED"
---

# Map: Colorado - Front Range Alpine Ridge (Colorado)

## 1. Overview & State Narrative
High along a granite ridgeline on Colorado's Front Range, powerful mountain winds bring serious rewards at a steep operational price. Thin alpine air, violent wind shear, and steep switchback roads test your equipment and your crews year-round. Expect winter blizzards, summer timber-ridge lightning, and the occasional lost hiker wandering onto the perimeter from nearby mountain trails.

## 2. Geometry, Terrain & Physical Connections
**Tiered Ridgeline & Switchback Topology** (non-rectangular): two stepped North-South granite crests (Lower Bench East at `2,550 m` and Upper Alpine Crest West at `2,720 m`) linked by a single hairpin switchback haul road climbing from the valley-floor South Gate. There is **no northern road exit**—the northern perimeter terminates at steep subalpine cliffs and public national-forest trailheads.

```text
          ~~~ Steep Alpine Cliffs & Public Trailhead ~~~
     +---------------------------------------------------+
     |  [Upper Crest: Pads 16..30 along West Ridgeline]  |
     |          \                                        |
     |           \===[Switchback Spine ROD-001]===\      |
     |                                             \     |
     |  (MET-001)   [Lower Bench: Pads 1..15]      |     |
     |                  |                          |     |
     |         [SUB-001]---[BES-001]     [MET-002] |     |
     |                  |                                |
     |         [CLV-001 Ravine Bridge]--[ADM-001]        |
     +------------------|--------------------------------+
                [GAT-001 Valley Switchback Gate]
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `GAT-001` | Valley Switchback Gate | `PERIMETER_SECURITY` | `ADM-001`, `CLV-001` | Single road ingress/egress; snowdrifts or ravine washouts cut off all external trucks. |
| `ADM-001` | Ridge Operations & Snow-Cat Bay | `ADMIN_BUILDING` | `GAT-001`, `ROD-001` | Houses on-site crews & winter staging (`pacs-panel-om`). |
| `CLV-001` | Alpine Ravine Culvert & Switchback | `GROUNDS_INFRASTRUCTURE` | `GAT-001`, `SUB-001` | Steep grade; vulnerable to spring snowmelt washouts & heavy-crane grade surcharges. |
| `ROD-001` | Crest Switchback Haul Spine | `GROUNDS_INFRASTRUCTURE` | `SUB-001`, Lower Bench, Upper Crest | Single corridor climbing to Upper Crest; crane transit shuts down Lower Bench pads along the switchback. |
| `SUB-001` / `BES-001` | Bench Switchyard & Grid-Stability BESS | `ELECTRICAL_SYSTEM` | `ROD-001`, `FDR-001..005` | Positioned on sheltered Lower Bench; BESS stabilizes turbulent alpine ramp swings. |
| `FNC-001` / `FNC-002` | Trailhead Ridge Fence & Ravine Fence | `PERIMETER_SECURITY` | West Trailhead & East Slope | Frequent wildlife & occasional `lost-mountain-hiker` triggers along the West Trailhead boundary. |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
### Starting Fleet Configuration
- **4 Starter Units** (`TUR-001`..`TUR-004`) on `FDR-001` along the Lower Bench: two `high-wind-class1-4p2mw` and two `cold-climate-dfig-3p6mw` (15.6 MW initial nameplate), engineered for mountain gusts and icing.

### Pre-Engineered Expansion Sequence
| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter | Pads 1–4 | `FDR-001` (1–4) | Tier 1 (6 crews max) | Lower Bench south cluster. |
| Phase A (Complete Lower Bench) | Pads 5–15 | `FDR-001` (5–6), `FDR-002` (7–12), `FDR-003` (13–15) | Tier 1 (6 crews max) | Tight ridge spacing requires 2 adjacent pads under LOTO during lifts. |
| Phase B (Upper Alpine Crest) | Pads 16–30 | `FDR-003` (16–18), `FDR-004` (19–24), `FDR-005` (25–30) | **Tier 2 Substation Upgrade at Pad 16** (10 crews max) | Climbing the switchback closes 3–4 Lower Bench pads along `ROD-001` during heavy-crane transit. |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Blasted granite **`ROCK_ANCHORED`** foundations (`1.40×` foundation CapEx, `1.25×` build CapEx) and steep alpine crane mobilization (`1.35×`). High-altitude air density (~`0.94 kg/m³` vs. `1.225 kg/m³` sea level) reduces raw MW per wind speed, offset by higher mean winds (`9.8 m/s`) and strong winter power prices.
- **Workforce & Dispatch:** Elevated mountain labor & contractor rates (`1.15×` staff, `1.30×` contractors). High-angle SAR (`es-sar-harness`) and Aerial Helicopter Rescue (`es-sar-helicopter`) are crucial—though helicopters ground during severe mountain gusts.
- **Available Turbine OEM Models:** `high-wind-class1-4p2mw` (IEC Class IA reinforced blades/pitch for extreme turbulence), `cold-climate-dfig-3p6mw` (integrated blade de-icing heaters), and `geared-dfig-3mw` (budget option with higher alpine wear).

## 5. Signature Operational Challenges
1. **Severe Turbulence & Pitch Actuator Fatigue (`BL-031`):** `windShearTurbulenceRisk: 2.25×` relentlessly cycles blade pitch hydraulics, accumulators, and yaw drives—making preventive pitch maintenance critical.
2. **Dual Winter/Summer Extremes:** Heavy winter icing + snow road lockouts (`BL-026`) flip into summer dry-lightning alpine timber wildfire risk (`wildfireRisk: 1.35×`, `severeStormRisk: 1.50×`).
3. **Single Switchback Bottleneck:** Snowdrifts, culvert washouts, or crane climbs cut off the Upper Crest and delay emergency/contractor response.
4. **Lost Mountain Hiker Emergencies:** Trailhead proximity causes `lost-mountain-hiker` events requiring accurate distinction between a trespasser (Police) and a hypothermic hiker needing **SAR / EMS** before exposure turns fatal.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Map-Specific Events:** `lost-mountain-hiker` *(Colorado signature)*, `canyon-microburst-shear`, `lake-effect-blizzard-lockdown` (alpine blizzard), `freezing-rain-ice-storm`.
- **High-Probability Universal Events:** `brush-wildfire-front`, `rime-icing-rotor-imbalance`, `pitch-backup-overspeed-crisis`, `utility-psps-blackout`, `blade-delamination-propagation` (hail & lightning).
- **Suppressed / Disabled Hazards:** All `OFFSHORE_ONLY` events, `haboob-dust-storm`, `extreme-heat-dome`, `dry-santa-ana-wind-event`, `urban-explorer-trespass`, `wayward-hunter-false-alarm`.

## 7. Implementation & Verification Notes
- `WeatherSiteEngine` applies altitude-adjusted baseline air density (`~0.94 kg/m³` at `2,650 m`) from `environmentProfile.elevationM`.
- `SiteMapRenderer` draws a contoured ridgeline silhouette and switchback road polyline rather than a rectangular box.
