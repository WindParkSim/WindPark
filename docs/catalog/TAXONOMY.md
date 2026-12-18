# WindPark Content Taxonomy & Markdown Specification Contract

This document is the canonical human-readable specification contract for WindPark's three-pillar content architecture: **Maps**, **Events**, and **Wrenches**.

Every playable Map, structured Event, and ambient Chaos Wrench in WindPark is authored first as a single human-readable, human-editable Markdown file under `docs/catalog/` (using structured YAML frontmatter + standardized prose sections). Once reviewed and approved, Antigravity translates each `.md` specification deterministically into JSON Schema contracts (`schemas/presets/`), data presets (`data/{maps,events,wrenches}/`), engine hooks (`src/engines/`), and deterministic headless tests (`tests/`).

---

## 1. The Three-Pillar Taxonomy (Clean Break)

WindPark retires the overloaded term **`Scenario`** across schemas, data folders, and C# models in favor of three unambiguous pillars:

| Pillar | Canonical Name | Markdown Folder | JSON Data Folder | JSON Schema | Role |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **1. World / Site** | **Map** | `docs/catalog/maps/` | `data/maps/` | `schemas/presets/map.schema.json` | Real US-state environment, terrain geometry, physical road/haul topology, pre-engineered turbine build order (`BL-041`), site-specific costs & available OEM equipment, starting fleet archetype, and climate/probability modifiers. |
| **2. Structured Challenge** | **Event** | `docs/catalog/events/<category>/` | `data/events/<category>/` | `schemas/presets/event.schema.json` | Named **One-Shot** (`ONE_SHOT`) or **Multi-Phased** (`MULTI_PHASED`) operational challenge with explicit trigger sources (random, time/seasonal, environmental/state change, or chained from another Event/Wrench), map probability multipliers, escalation phases, and resolution criteria. |
| **3. Random Ambient Disruption** | **Wrench** | `docs/catalog/wrenches/<category>/` | `data/wrenches/<category>/` | `schemas/presets/wrench.schema.json` | Everyday operational friction tossed by the Chaos Engine on any eligible map (sensor faults, PLC/RTU glitches, minor mechanical/electrical trips, passing weather pulses, nuisance security triggers, fatigued-crew errors) to keep operations alive, realistic, and unpredictable. |

### Naming & Identifier Rules
- **IDs:** `kebab-case`, globally unique within each pillar (e.g., `utah-redrock-canyon`, `brush-wildfire-front`, `nacelle-io-module-comms-loss`). Filename matches `<id>.md` and `<id>.json`.
- **Canonical Units:** Strictly follow `.agents/rules/schema-authoring.md` (`_mps`, `_mw`, `_mwh`, `_deg`, `_rpm`, `_c`, `_bar`, `_kg_m3`, `_pct`, `_ratio`, `_usd`, `_min`, `_ticks`, `_dba`).
- **Enum Values:** `SCREAMING_SNAKE_CASE`.

---

## 2. Non-Negotiable Architectural Invariants

1. **Chaos Visibility Firewall (`INTERNAL_ONLY`):**
   - Players NEVER see the terms **"Chaos Engine"**, **"Wrench"**, **"Event Trigger"**, **"pacingBudget"**, or **"publicSentimentScore"** in the SCADA UI.
   - Every Event and Wrench surfaces *only* authentic physical telemetry, OEM/SCADA alarms, weather changes, external advisories, and non-spoiling qualitative field crew reports.
2. **Rigid 4-Tier OT/SCADA Hierarchy (`.agents/rules/ot-scada-hierarchy.md`):**
   - Every physical sensor signal obeys `Facility → Asset/Location → Tracked OT Controller (PLC/RTU/IED/I/O/PIDS-PACS) → Physical Sensor`.
   - When a Tier-3 OT Controller enters `COMMS_LOSS` or `WATCHDOG_FAULT`, all child Tier-4 sensors automatically project `COMMS_LOSS`.
   - Human field observations (`SEC-210`, crew inspection clues), weather forecast feeds (`WX-101`/`WX-203`), LOTO locks/breaches, E-Stops, and regulatory fines are **Non-Sensor Operational Events** and are never faked as sensors or silenciable.
3. **Deterministic Seeded Execution:**
   - Every trigger roll, target selection, escalation timer, and outcome weight uses the owning engine's seeded PRNG substream `(masterSeed, engineId, tick)`.
4. **Zero Cross-Engine Imports:**
   - Events and Wrenches coordinate across Weather, Turbine, Plant/BESS/Grid, Work/Emergency, and Chaos engines exclusively via canonical state store slices, typed commands, and typed event bus messages.

---

## 3. Probability & Map-Modifier Evaluation Model

Each Map defines a `modifierProfile` of normalized risk/activity multipliers (`0.0` = impossible/disabled, `1.0` = baseline Great Plains, `> 1.0` = elevated). Each Event and Wrench declares its `baseDailyProbability` (or conditional `triggerProbability` for state/chain triggers) plus the map modifier key(s) that scale it:

```text
effectiveProbability = baseProbability
                     * map.modifierProfile[modifierKey]
                     * seasonalMultiplier(dayOfYear, map.latitudeDeg)
                     * fleetScaleFactor(activeTurbineCount)
                     * sentimentOrStressFactor(chaosInternalState)
```

### Canonical Map Modifier Keys
| Modifier Key | What It Scales |
| :--- | :--- |
| `wildfireRisk` | Brush/timber wildfire ignition & regional smoke plume events |
| `icingRisk` | Freezing rain, rime icing rotor imbalance, snow road closures |
| `heatWaveRisk` | Extreme heat domes, thermal derating, BESS HVAC thermal cascades |
| `dustFoulingRisk` | Haboob dust storms, intake filter & radiator clogging |
| `severeStormRisk` | Derechos, convective thunderstorms, hail squalls, lightning strikes |
| `windShearTurbulenceRisk` | Canyon microbursts, gust fronts, pitch/yaw cyclic fatigue |
| `flashFloodRisk` | Culvert washouts, road flooding, low-water crossing closures |
| `seismicRisk` | Seismic tremor lockouts & coastal tsunami advisories |
| `marineCorrosionRisk` | Salt-spray seal/connector degradation, marine fog/swell spikes |
| `hurricaneNoreasterRisk` | Atlantic nor'easters, tropical cyclones, prolonged wave-height lockouts |
| `wildlifeActivityRisk` | Migratory raptor/bat/seabird windows, avian radar/bat curtailment |
| `communityScrutinyRisk` | Rate at which noise/wildlife/flicker erodes `publicSentimentScore` & protest risk |
| `trespassSecurityRisk` | Urban explorer trespass, perimeter intrusion, copper theft, sabotage |
| `utilityPspsRisk` | Utility Public Safety Power Shutoffs & regional grid blackouts |
| `legacyAgingWearRisk` | Accelerated baseline bearing, seal, gearbox, and sensor wear |

---

## 4. Trigger Types & Cross-Chaining

Every Event and Wrench specifies one or more `triggers[]` using canonical `triggerKind` values:

| `triggerKind` | Description | Example |
| :--- | :--- | :--- |
| `RANDOM_AMBIENT` | Evaluated daily/periodically by the Chaos Director within stress budget. | `anemometer-bearing-drift`, `copper-theft-collector-raid` |
| `TIME_SEASONAL` | Gated by 365-day calendar season, daylight window, or career day milestone. | `migratory-raptor-peak-window`, `spring-frost-road-weight-ban` |
| `WEATHER_CONDITION` | Fires when live `WeatherSiteState` crosses temp, wind, precip, or wave thresholds. | `freezing-rain-ice-storm`, `canyon-flash-flood-washout` |
| `EQUIPMENT_STATE` | Reacts to active asset faults, fires, low reserves, or unserviced wear. | `BURNING_NACELLE` → `brush-wildfire-front`; `PITCH-201` + blackout → `pitch-backup-overspeed-crisis` |
| `EVENT_OR_WRENCH_CHAIN` | Explicitly chained from another Event or Wrench outcome. | `passing-convective-thunderstorm` → lightning strike → `brush-wildfire-front` or `blade-delamination-propagation` |
| `PUBLIC_SENTIMENT_THRESHOLD` | Fires when `INTERNAL_ONLY` `publicSentimentScore` drops below threshold. | `community-protest-escalation` (universal on all maps) |
| `CREW_FATIGUE_ROLL` | Rolled on work-order completion when crew stamina is ≤ 20% (`BL-044`). | `fatigued-torque-alignment-slip`, `incomplete-hatch-reseal` |
| `SECURITY_GAP` | Elevated when perimeter PIDS/cameras are faulted, comms-lost, or silenced. | `copper-theft-collector-raid`, `perimeter-intrusion-sabotage-chain` |

---

## 5. Engine Readiness & Backlog Dependency Tags

Every Event and Wrench spec declares:
- `engineReadiness`:
  - `SHIPPED_READY` — Can be simulated immediately using currently shipped engines and UI.
  - `PARTIAL_SHIPPED` — Core alarm/dispatch/fault flow works today; secondary physics or policy toggles enhance it when listed `backlogDependencies` land.
  - `PLANNED_GATE` — Remains validated in `data/` but stays dormant until its listed `backlogDependencies` (e.g., `BL-005`, `BL-026`, `BL-041`) are implemented.
- `backlogDependencies`: Explicit list of `BL-XXX` IDs (e.g., `[BL-005, BL-026]`) or `[]` if zero remaining dependencies.

---

## 6. Master Catalog Index (8 Maps · 41 Events · 34 Wrenches)

### Maps (8)
1. `texas-high-plains` — Texas (Southern High Plains, Rectangular Grid, **Beginner Default**, 6 Starter → 48 Pads)
2. `nebraska-great-plains` — Nebraska (Great Plains, Rectangular Grid, Intermediate, 6 Starter → 48 Pads)
3. `nevada-mojave-desert` — Nevada (High Desert Mesa, Rectangular Grid, **0-Unit From Scratch** → 42 Pads)
4. `colorado-front-range` — Colorado (Mountain Ridge, Tiered Switchback, 4 Starter → 30 Pads)
5. `utah-redrock-canyon` — Utah (Wind Canyon, Trapezoidal/Triangular Funnel, 4 Starter → 24 Pads)
6. `michigan-upper-peninsula` — Michigan (Northern Latitude, Forested Lakeshore Peninsula, 6 Starter → 36 Pads)
7. `california-coastal-basin` — California (Coastal Pass & Basin, **18-Unit Aged Legacy Farm** → 24 Max)
8. `virginia-atlantic-offshore` — Virginia (Atlantic Offshore, Marine Lease Block, 4 Offshore Starter → 32 Pads)

### Events (38)
- **Weather & Climate (7):** `derecho-squall-line`, `extreme-heat-dome`, `freezing-rain-ice-storm`, `lake-effect-blizzard-lockdown`, `canyon-microburst-shear`, `dry-santa-ana-wind-event`, `haboob-dust-storm`
- **Electrical & Grid (6):** `utility-psps-blackout`, `regional-grid-blackout`, `substation-xfmr-cooling-dga-creep`, `bess-thermal-runaway-cascade`, `negative-pricing-curtailment-wave`, `substation-sf6-breaker-leak`
- **Mechanical & Structural (6):** `rain-nacelle-seal-ground-fault`, `yaw-brake-drag-heat-cascade`, `rime-icing-rotor-imbalance`, `legacy-gearbox-fatigue-cluster`, `blade-delamination-propagation`, `pitch-backup-overspeed-crisis`
- **Environmental Hazards (5):** `brush-wildfire-front`, `canyon-flash-flood-washout`, `migratory-raptor-peak-window`, `wildfire-regional-smoke-plume`, `seismic-tremor-inspection-lockout`
- **Security & Community (7):** `perimeter-intrusion-sabotage-chain`, `community-protest-escalation` *(universal on any map)*, `ot-network-lateral-probe`, `copper-theft-collector-raid`, `urban-explorer-trespass` *(NE/UT/CA)*, `lost-mountain-hiker` *(CO)*, `wayward-hunter-false-alarm` *(MI)*
- **Operations & Logistics (3):** `heavy-crane-supply-crunch`, `faa-compliance-audit-sweep`, `spring-frost-road-weight-ban`
- **Offshore Marine (4):** `atlantic-noreaster-cyclone`, `subsea-export-cable-anchor-drag`, `coastal-tsunami-advisory`, `wayward-sailboat-exclusion-breach` *(VA)*

### Wrenches (34)
- **Sensors & Telemetry (7):** `anemometer-bearing-drift`, `nacelle-rtd-spike-glitch`, `bess-rack-thermistor-dropout`, `substation-ct-pt-calibration-bias`, `blade-pitch-encoder-noise`, `oil-level-float-stuck-false-low`, `aviation-beacon-strobe-burnout`
- **OT Controllers (6):** `turbine-plc-watchdog-freeze`, `nacelle-io-module-comms-loss`, `bess-bms-plc-heartbeat-jitter`, `feeder-ied-relay-spurious-trip`, `substation-rtu-polling-timeout`, `gps-ptp-time-sync-drift`
- **Mechanical & Electrical (7):** `hydraulic-pitch-pressure-dip`, `yaw-cable-twist-limit-hang`, `converter-igbt-gate-transient`, `gearbox-lube-filter-bypass-clog`, `cooling-fan-contactor-chatter`, `generator-brush-slip-ring-arc`, `pad-transformer-buchholz-gas-bubble`
- **Weather Pulses (6):** `passing-convective-thunderstorm`, `sudden-wind-direction-veer`, `localized-gust-front`, `overnight-radiation-fog-condensation`, `brief-hail-squall`, `marine-fog-swell-spike`
- **Security & Access (4):** `wildlife-fence-pids-false-trigger`, `windblown-debris-radar-clutter`, `fatigued-crew-door-held-open`, `unauthorized-drone-flyover`
- **Crew & Operations (4):** `fatigued-torque-alignment-slip`, `uncalibrated-post-service-sensor`, `incomplete-hatch-reseal`, `service-vehicle-flat-delay`
