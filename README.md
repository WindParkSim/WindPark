# WindPark

[![Website](https://img.shields.io/badge/Website-windparksim.com-0ea5e9?style=flat)](https://windparksim.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-teal?style=flat)](LICENSE)
[![CodeQL](https://img.shields.io/github/actions/workflow/status/WindParkSim/WindPark/codeql.yml?branch=main&label=CodeQL&style=flat)](https://github.com/WindParkSim/WindPark/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://img.shields.io/ossf-scorecard/github.com/WindParkSim/WindPark?label=OpenSSF%20Scorecard&style=flat)](https://scorecard.dev/viewer/?uri=github.com/WindParkSim/WindPark)
[![OpenSSF Best Practices](https://img.shields.io/cii/level/18374?label=OpenSSF%20Best%20Practices&style=flat)](https://www.bestpractices.dev/projects/18374)
[![Build & Test](https://img.shields.io/github/actions/workflow/status/WindParkSim/WindPark/test-simulation.yml?branch=main&label=Build%20%26%20Test&style=flat)](https://github.com/WindParkSim/WindPark/actions/workflows/test-simulation.yml)
[![Live-Verified in Awesome Games](https://img.shields.io/badge/Live_Verified-Awesome_Games-16a34a?style=flat&logo=github)](https://buttercannfly.github.io/awesome/games/)

**Official Website:** **[https://windparksim.com/](https://windparksim.com/)** (Overview, Region Guides, Field Guide, [Changelog](https://windparksim.com/changelog.html), and [Downloads](https://windparksim.com/download.html))

WindPark is a realistic SCADA simulation based on real-world wind power plant operations. Take charge of a utility-scale generating station where you monitor a fleet of wind turbines, manage power storage and grid demand, direct plant staff in realistic day-to-day operations, and try your hand at turning a profit in this challenging industry. Explore eight distinct US-based locations. New operators start in Texas, where the wind is inviting and the opportunities are as wide open as the West. Step up to Nebraska's shifting Great Plains storm track, build from bare desert ground in Nevada, or take on the challenging California map with complex regulatory constraints, wildfire risk, and aging infrastructure. Built as a Microsoft Windows 11 game, and all generated using Google Antigravity, check out what the latest in frontier AI technology can offer when guided by a passionate and creative director.

![WindPark SCADA Console Overview](docs/images/windpark-scada-overview.jpg)

## Primary Simulation Capabilities

### Command an Industrial SCADA Control Room
- **Monitor Hundreds of Live Sensors With 1:1 Hardware Parity:** Every reading flows through an authentic four-tier hardware chain (Facility, Asset, tracked PLC/RTU/IED controllers, and individual physical sensors) covering temperatures, pressures, vibrations, oil debris, blade ice, yaw heading error, HVAC chillers and dampers, POI and auxiliary bus voltages, weather stations, battery racks, and site security.
- **Run the Plant From One Live Console:** Choose between three aligned ISA-101 control-room themes (`Dark`, `Warm`, and `Light`). Track wind corridors, wake cones, and a borderless Wind Spark trend on the 2D site map, watch smooth 30 FPS directional power flow on the map-adaptive Plant and Consumer Grid Mimic (with all seven plant component breakers and a standalone multi-monitor wallboard pop-out), triage ISA-18.2 `ALERTS` (`P1` through `P4` plus `LOTO`), incoming `MESSAGES`, and unified `HISTORY` alongside the compact Left-Rail Reports Summary and standalone 5-tab `ReportsDetailWindow`, and back it all up with Watchlists, custom threshold alerts, and dual-channel annunciator audio.

### Balance Plant Capabilities Against Realistic Power Markets
- **Operate Wind Turbines Modeled After Real-Life Versions:** Command distinct OEM turbine models with live power curves, physics-driven rotor feathering, coast-down, and mechanical holding-brake engagement scaled to RPM, inertia, wind speed, and air density from 0.85 MW legacy units to 18 MW offshore machines, plus 2x emergency braking with real brake pad wear, multi-loop cooling, five bearing assemblies with condition monitoring, Flexible Power Rating, High-Wind Ride-Through, stopped-rotor STATCOM reactive support, Spinner LiDAR, and Heated Ultrasonic Anemometer retrofits.
- **Manage Finances and Dynamic Power Demands:** Plan around 24-hour load cycles, four-season shifts, wholesale spot swings, Power Purchase Agreements (PPAs), Federal Production Tax Credits (PTC), state Renewable Energy Certificates (RECs), negative overnight pricing, and grid curtailment. Enroll in opt-in Contracts, Grants, and Awards to accelerate plant expansion, and track every dollar and regional wind trend using unified Plant Dashboards (including the pre-seeded 30-day Wind Historian) and a full Financial Ledger with Lost-MWh attribution.
- **Adjust to Realistically Modeled Wind Cycles:** We cannot control Mother Nature. Pair the interactive Switchyard and Auxiliary Power one-line console (`Grid -> BESS -> Diesel -> UPS` automatic transfer priority, starter battery crank-health monitoring, and sensor-verified breaker control power) with a dedicated BESS Controls console featuring three containerized LFP rack models (1 MWh Generac Industrial Energy, 4 MWh Tesla Megapack 2 XL, and 8 MWh Envision Energy) to charge during off-peak lows, discharge into peak demand, and ride through utility outages smoothly.
- **Expand With Unified Construction and 50+ Plant Upgrades:** Scale across eight US states from West Texas to Atlantic offshore waters through the unified Construction hub, 3-step project walkthrough, Fleet Automation programs (`Wind`, `Schedule`, `Default`), and dedicated Plant Policies console, funding substation tiers, modular battery racks, phased turbine pads, aging-pad repowering, and real-world electrical, mechanical, workforce, and site retrofits.

### Manage Human Resources & Emergency Services
- **Coordinate Plant Crews, Contractors, and First-Responders:** Dispatch four-tier salaried plant technicians (`Wind Technician I` through `Sr. Wind Technician` with escrowed 3 to 30 day hiring pipelines, promotions, and continuous stamina/burnout tracking), specialist external contractors (drones, rope-access, heavy cranes, OEM techs, global `EXT-04` wind techs, and licensed unarmed `EXT-05` security patrols), and 911 or Coast Guard emergency services through unified CMMS work tickets with live ticket previews, linked parent/child orders, 7-day crew load analytics, and custom crew naming so fatigue never triggers failed repairs or worse!
- **Put Teams to Work and Meet Stringent Compliance Requirements:** Enforce Lock-Out / Tag-Out (LOTO) interlocks and high-voltage switchgear isolation before crews enter equipment, manage regional shadow flicker, residential noise permit, and nocturnal bat-activity curtailment rules, stay current on recurring safety and FAA inspections, secure perimeter gates, and execute full Plant Emergency Shutdowns when serious threats emerge.
- **Solve Challenging, Multi-Layered Events:** Not every alarm tells the whole story. Correlate live telemetry, NWS weather bulletins, and field crew observations to uncover root causes ranging from seal leaks and blade icing to dust walls, derechos, and regional grid blackouts.

### And More...
- **Complex Multi-System Interactions Model Real Life:** Four-season weather, thermal and mechanical wear, wake turbulence, seasonal wildlife migrations, acoustic noise, and community trust all interact across your plant just like a real utility facility.
- **Online Help and Tutorials (Coming Soon) Guide You:** Get oriented quickly with first-shift interactive spotlight walkthroughs, the built-in `F1` Control-Room Handbook, and upcoming guided operator tutorials.

See a comprehensive list of features on our website at [https://windparksim.com/features.html](https://windparksim.com/features.html).

## Inside the Control-Room Dialogs

### Plant and Consumer Grid One-Line Mimic
Follow real-time energy movement from feeder-grouped turbines and your modular battery yard through the main step-up transformer, station auxiliary bus, and high-voltage POI breaker to downstream homes and industrial loads. Inspect map-adaptive onshore or offshore topologies with cursor zoom, drag pan, shape-coded breaker states, and a standalone multi-monitor wallboard pop-out.

![WindPark Plant and Consumer Grid One-Line Mimic](docs/images/windpark-plant-mimic.jpg)

### Nine-Tab Turbine Details Console and PLC/RTU Diagnostics
Inspect the 9-tab Turbine Details console (`Overview`, `Switching`, `Power & Aero`, `Position`, `Cooling & Thermal`, `Drivetrain & Bearings`, `Controllers`, `Maintenance`, and `Alarms`) featuring an orthographic 2D turbine mimic across all 9 OEM turbine models, a persistent right-hand Status Readout rail with IEC 60073 backlit unit annunciator lamps, custom radial yaw and pitch position gauges, multi-loop cooling controls, bearing condition-monitoring indicators, live OEM power curves, supervisory commands (derate, park, LOTO, blade heaters, HVAC, and remote PLC reboots), and direct drill-down into each subsystem's tracked controller and sensors.

![WindPark Turbine Detail and PLC/RTU Diagnostics](docs/images/windpark-turbine-detail.jpg)

### 24-Hour Grid Market and Export Forecast
Anticipate diurnal consumer demand, Power Purchase Agreement (PPA) splits, and volatile wholesale spot Locational Marginal Pricing (LMP) a full day ahead. Spot overnight negative-pricing troughs before they drain your ledger, charge battery racks during cheap hours, and schedule maintenance during low-price windows.

![WindPark 24-Hour Grid Market and Export Forecast](docs/images/windpark-market-forecast.jpg)

## Ready to Step Into the Control Room?

WindPark is in active playtesting on Windows 11 (and Windows 10 64-bit), and we would love to have you on shift. No `.NET` install, Git, or developer tools are required:

1. Download the latest **`WindPark-v<version>-win-x64.zip`** under **Assets** from **[GitHub Releases](https://github.com/WindParkSim/WindPark/releases)** (do not download `Source code (zip)` or use `Code -> Download ZIP`, which only contain developer source code and have no `WindPark.exe`).
2. Right-click the ZIP file and select **Extract All...** to a folder of your choice (for example, `C:\Games\WindPark\`).
3. Open the extracted folder and double-click **`WindPark.exe`** to launch. If `WindPark.exe` is missing after extracting, confirm you downloaded the `win-x64.zip` release asset and check your antivirus quarantine history for the unsigned executable.

Start in West Texas or take on a tougher US-state grid, and let us know what works, what trips you up, and what real-world wind or SCADA details you want to see next:

- **Playtester setup notices, tips, debugging, diagnostic bundles, and source builds:** **[`docs/dev/PLAYTESTING.md`](docs/dev/PLAYTESTING.md)**
- **Report a bug or request a feature:** **[GitHub Issues](https://github.com/WindParkSim/WindPark/issues)** (or email **`maintainers@windparksim.com`** if you do not have a GitHub account)

## For Developers and Contributors

Start at the **[Developer Documentation Hub](docs/dev/README.md)** for technical architecture ([`docs/dev/ARCHITECTURE.md`](docs/dev/ARCHITECTURE.md)), the codebase map ([`docs/dev/CODEBASE_MAP.md`](docs/dev/CODEBASE_MAP.md)), CLI flags and verification tools ([`docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md`](docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md)), and contributor/DCO guidelines ([`CONTRIBUTING.md`](CONTRIBUTING.md)).

## Security and Privacy

WindPark is an offline, zero-telemetry Windows 11 simulation that stores saves, logs, and settings strictly locally under `%LOCALAPPDATA%\WindPark\`. All official releases are built in GitHub Actions, scanned with **Microsoft Defender**, attested with **GitHub SLSA Build Provenance**, and published with per-file SHA-256 manifests (`RELEASE-MANIFEST.txt` and `SHA256SUMS.txt`).

For build provenance and privacy details, see **[`docs/release/CODE_SIGNING_POLICY.md`](docs/release/CODE_SIGNING_POLICY.md)**. To report a security vulnerability privately, see **[`SECURITY.md`](SECURITY.md)**.

## License

WindPark is licensed under the **[MIT License](LICENSE)**. Copyright © 2026 WindParkSim Contributors.
