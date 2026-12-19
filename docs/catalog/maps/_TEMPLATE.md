---
specType: MAP
mapId: "<kebab-case-id>"
displayName: "<Display Name>"
usState: "<US State>"
regionCode: "<SCREAMING_SNAKE_CASE>"
biome: "<TEMPERATE_PLAINS | ARID_DESERT | ALPINE_MOUNTAIN | WIND_CANYON | NORTHERN_SUBARCTIC | COASTAL_BASIN | OFFSHORE_MARINE>"
siteAccessMode: "<ONSHORE | OFFSHORE>"
difficulty: "<TUTORIAL | STANDARD | CHALLENGE | EXTREME>"
startingArchetype: "<STARTER_CAREER | FROM_SCRATCH | AGED_LEGACY_FARM>"
defaultSeed: 42000
startingCashUsd: 2500000
startingDieselFuelPct: 80.0
startingTurbineCount: 6
maxPads: 48
maxFeeders: 8
geometryType: "<RECTANGULAR_GRID | TRAPEZOIDAL_CANYON | TIERED_RIDGELINE | LAKESHORE_PENINSULA | COASTAL_CONTOUR | OFFSHORE_LEASE_BLOCK>"
environmentProfile:
  climateZone: "<TEMPERATE_PLAINS | ARID_DESERT | ALPINE_MOUNTAIN | HIGH_DESERT_CANYON | NORTHERN_SUBARCTIC | COASTAL_MEDITERRANEAN | OFFSHORE_MARINE>"
  latitudeDeg: 41.2
  elevationM: 600
  prevailingWindDeg: 240
  meanWindSpeedMps: 8.5
  turbulenceIntensityRatio: 0.14
  baselineAmbientTempC: 15.0
  seasonalTempAmplitudeC: 18.0
  vegetationFuelDensity: 0.50
  marineSaltExposure: 0.0
  coastalTsunamiRisk: 0.0
economyProfile:
  turbineBuildCapexMultiplier: 1.0
  foundationCapexMultiplier: 1.0
  crewHiringCostMultiplier: 1.0
  crewPayrollMultiplier: 1.0
  contractorDispatchMultiplier: 1.0
  heavyLiftCostMultiplier: 1.0
  baseWholesalePriceUsdPerMwh: 52.0
  peakEveningPriceMultiplier: 1.45
  electricityPricePattern: "<BALANCED_DIURNAL | SOLAR_DUCK_CURVE | WINTER_PEAK | COASTAL_CONGESTION | OFFSHORE_CAPACITY>"
availableTurbineModels:
  - "geared-dfig-3mw"
  - "direct-drive-6mw"
startingBessConfig:
  ratedPowerMw: 4.0
  capacityMwh: 16.0
  initialSocPct: 55.0
  initialSohPct: 99.0
  useCaseProfile: "<CURTAILMENT_CAPTURE | GRID_STABILITY | ENERGY_ARBITRAGE | LEGACY_BACKUP>"
modifierProfile:
  wildfireRisk: 1.0
  icingRisk: 1.0
  heatWaveRisk: 1.0
  dustFoulingRisk: 1.0
  severeStormRisk: 1.0
  windShearTurbulenceRisk: 1.0
  flashFloodRisk: 1.0
  seismicRisk: 0.2
  marineCorrosionRisk: 0.0
  hurricaneNoreasterRisk: 0.0
  wildlifeActivityRisk: 1.0
  communityScrutinyRisk: 1.0
  trespassSecurityRisk: 1.0
  utilityPspsRisk: 0.3
  legacyAgingWearRisk: 1.0
backlogDependencies: []
engineReadiness: "<SHIPPED_READY | PARTIAL_SHIPPED | PLANNED_GATE>"
---

# Map: <Display Name> (<US State>)

## 1. Overview & State Narrative
Describe the real-world US state setting, regional wind corridor inspiration, operator mission, and strategic feel of running this site.

## 2. Geometry, Terrain & Physical Connections
Describe the site boundary shape, cardinal/terrain orientation, physical roads/haul corridors (or marine port/subsea cable routes), perimeter security zones/gates, and bottlenecks.

```text
[ASCII Topology Diagram showing HQ, Substation, BESS, Gates/Dock, Road/Haul Spine, Perimeter/Coast, and Pad Zones]
```

### Physical Node & Access Connections
| Location ID | Display Name | Category | Connected To | Bottleneck / Access Notes |
| :--- | :--- | :--- | :--- | :--- |
| `ADM-001` | ... | `ADMIN_BUILDING` | ... | ... |

## 3. Pre-Engineered Turbine Build-Out Pattern (`BL-041`)
Describe the fixed pre-surveyed engineering sequence: starting pads, expansion order (`Pad 1..N`), feeder grouping (`FDR-001..FDR-00N`), substation tier gates, nearby LOTO safety radii, and crane transit corridors.

### Starting Fleet Configuration
*(Detail starting units, OEM models, initial operating hours / wear overrides if `AGED_LEGACY_FARM`, or 0-unit From Scratch waiver rules.)*

### Pre-Engineered Expansion Sequence
| Build Tier | Pad Range | Assigned Feeders | Substation Tier / Crew Cap | Haul Corridor / Adjacent LOTO Pattern |
| :--- | :--- | :--- | :--- | :--- |
| Starter | ... | ... | Tier 1 (6 crews) | ... |

## 4. Economy, Staffing & Equipment Availability
- **Construction & Foundations:** Explain foundation type (`GRAVITY_BASE` / `ROCK_ANCHORED` / `PILED_CAISSON` / `MONOPILE`), CapEx multiplier, and crane/vessel logistics.
- **Workforce & Dispatch:** Explain local labor costs, remote mobilization surcharges, and emergency agency mapping (local municipal vs. Coast Guard / Marine SAR / Fireboat).
- **Available Turbine OEM Models:** List which turbine models from `data/turbines/` can be ordered on this map and why.

## 5. Signature Operational Challenges
Bullet list of the 4–6 defining day-to-day and career-long challenges that make this map play distinctly from every other map.

## 6. Map-Specific & Weighted Events / Wrenches
- **Signature Map-Specific Events:** List Events uniquely tailored to this state/biome.
- **High-Probability Universal Events:** List Events strongly amplified by this map's `modifierProfile`.
- **Suppressed / Disabled Hazards:** List Events/Wrenches disabled or near-zero here (`0.0`).

## 7. Implementation & Verification Notes
- Required schemas, renderer geometry notes, and deterministic headless test checks for this map.
