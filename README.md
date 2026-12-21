# WindPark

[![License: MIT](https://img.shields.io/badge/License-MIT-teal?style=flat)](LICENSE)
[![CodeQL](https://img.shields.io/github/actions/workflow/status/WindParkSim/WindPark/codeql.yml?branch=main&label=CodeQL&style=flat)](https://github.com/WindParkSim/WindPark/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://img.shields.io/ossf-scorecard/github.com/WindParkSim/WindPark?label=OpenSSF%20Scorecard&style=flat)](https://scorecard.dev/viewer/?uri=github.com/WindParkSim/WindPark)
[![OpenSSF Best Practices](https://img.shields.io/cii/level/18374?label=OpenSSF%20Best%20Practices&style=flat)](https://www.bestpractices.dev/projects/18374)
[![Build & Test](https://img.shields.io/github/actions/workflow/status/WindParkSim/WindPark/test-simulation.yml?branch=main&label=Build%20%26%20Test&style=flat)](https://github.com/WindParkSim/WindPark/actions/workflows/test-simulation.yml)

WindPark is a realistic SCADA simulation based on real-world wind power plant operations. Take charge of a utility-scale generating station where you monitor a fleet of wind turbines, manage power storage and grid demand, direct plant staff in realistic day-to-day operations, and try your hand at turning a profit in this challenging industry. Explore eight distinct US-based locations. New operators start in Texas, where the wind is inviting and the opportunities are as wide open as the West. Texas is known for its energy production, but this time we are catching wind, not drilling oil. Step up to Nebraska's shifting Great Plains storm track, build from bare desert ground in Nevada, or take on the challenging California map with complex regulatory constraints, wildfire risk, and aging infrastructure. Each location offers unique scenarios that help the facility feel alive and vibrant. Built as a Microsoft Windows 11 game, and all generated using Google Antigravity, check out what the latest in frontier AI technology can offer when guided by a passionate and creative director.

![WindPark SCADA Console Overview](docs/images/windpark-scada-overview.jpg)

---

## Primary Simulation Capabilities

### Command an Industrial SCADA Control Room
- **Monitor Hundreds to Over a Thousand Live Sensors:** Every reading in your plant flows through a realistic four-tier industrial hardware chain: from the overall Facility down to individual Assets, tracked Programmable Logic Controllers (PLCs), Remote Terminal Units (RTUs), and Intelligent Electronic Devices (IEDs), all the way to individual single-value physical sensors. Track temperatures, pressures, vibrations, oil debris, voltages, weather stations, battery racks, and perimeter security across hundreds of live instruments on day one and well over a thousand as your station scales up.
- **Run Your Entire Station From One Live Console:** Follow live wind corridors, directional wake cones, yaw wake steering, and medium-voltage collector feeders on the 2D site map. Keep an eye on the live Plant-Wide Operations Power Balance bar as generation tracks grid demand, or switch to the animated Plant and Consumer Grid Mimic to watch your turbines and battery yard keeping downstream homes and factories lit.
- **Hear Authentic Control-Room Audio and Triage With Accountability:** Distinct industrial annunciator tones immediately signal what just happened, from nacelle fires and high-voltage breaker trips to emergency evacuation klaxons and routine advisories. Nothing auto-clears for you: active SCADA alerts stay bold until you inspect them, backed by Alarms History, the Operational Log, the operator Inspections compliance tracker, custom user threshold alerts, Watchlist pinning, and customizable `.wav` sound packs.

### Master Utility Turbine Capabilities, Volatile Power Markets, and Mega-Scale Construction
- **Operate Capability-Differentiated Utility Turbines:** Every OEM turbine model brings authentic hardware differences to your fleet, from compact starters to offshore mega-class machines. Study live OEM power curves, manage Flexible Power Rating and health-gated Power Boost, engage High-Wind Ride-Through during gales, provide stopped-rotor `WindFREE™` STATCOM reactive voltage support, watch leading-indicator oil debris diagnostics, rely on storm yaw backup batteries during blackouts, and install OEM hardware retrofits as your plant evolves.
- **Predict and Manage Station Finances Across Unified Plant Dashboards:** Power demand rises and falls across a 24-hour cycle and shifts dramatically through all four seasons. Study the 24-hour Grid Market and Forecast chart and open the unified 4-tab Plant Dashboards (Generation and Fleet, Grid Demand and BESS, Market and Prices, Financials and P&L) to plan around wholesale spot swings, Power Purchase Agreement (PPA) splits, negative overnight pricing, grid curtailment orders, and maintenance windows. Track every dollar of revenue, crew payroll, contractor spend, CapEx, regulatory penalties, and Lost-MWh attribution inside the Financial Ledger.
- **Control Wind Variability With Modular BESS and Switchgear:** We can't control Mother Nature. What do you do when the wind stops blowing, or when overnight prices go negative? Charge your Battery Energy Storage System (BESS) during cheap off-peak winds, discharge into lucrative evening peaks, engage automatic plant balancing, isolate individual medium-voltage feeders, and rely on islanded black-start and backup diesel generation if a regional outage knocks the external utility grid offline.
- **Build Multi-Phase Construction Projects Across Eight US States:** Everything is just a little bit bigger in Texas. Take on a mega-scale wind power plant in the state and turn a soft Texas breeze into hard cash, or test your strategy across Nebraska, Nevada, Colorado, Utah, Michigan, California, and Virginia's Atlantic offshore waters. Direct multi-phase construction and repowering projects with master and per-phase work orders: pour foundations, book heavy-lift cranes or offshore jack-up vessels, coordinate major-parts freight logistics, enforce construction corridor Lock-Out / Tag-Out (LOTO) safety gates, upgrade substation tiers, and scale modular battery racks as your station grows.

### Dispatch Workforce, Contractors, and Emergency Services - Uncover Hidden Connections
- **Coordinate Plant Crews, Specialist Contractors, and First Responders:** Issue hierarchy-driven CMMS work orders across three distinct operational resource pools. Hire, schedule, and rest your own on-site plant technicians; bring in specialist external contractors for aerial drone blade surveys, rope-access composite repairs, heavy crane lifts, OEM retrofits, and specialized diagnostics; and coordinate real-world 911 or Coast Guard emergency services (Fire, Police, EMS, and Search & Rescue) when incidents escalate. Keep a close eye on crew stamina and mandatory rest: push the people running your plant too hard, and fatigue leads to failed repairs, equipment damage, or worse!
- **Enforce Industrial Safety, Site Security, and Plant Emergency Procedures:** Apply strict Lock-Out / Tag-Out (LOTO) interlocks, isolate high-voltage switchgear before sending technicians into equipment, monitor perimeter fence intrusion detection and access gates, and initiate security lockdowns or a full Plant Emergency Shutdown (ordered crew evacuation, electrical isolation, natural backup diesel failover, and a 7-area post-incident safety inspection before reset) when serious threats emerge. Cutting corners can lead to severe injuries, fires, major regulatory penalties, and life-threatening situations.
- **Solve Challenging, Multi-Layered Events:** Wrangle the wind in West Texas as you tackle big challenges in a big state, and stay sharp as interconnected events unfold across every region. Not every alarm tells the whole story: from delayed rainwater seal leaks, transformer cooling creep, and asymmetric blade icing to haboob dust walls, derechos, baseload utility outages, and perimeter trespass chains, it is up to your ingenuity to correlate live telemetry, NWS weather bulletins, and field crew observations to uncover the real root cause.

### Weather All Four Seasons, Protect the Environment, Earn Community Trust
- **Operate Through Genuine Four-Season Shifts and Regional Wind Regimes:** Wind power means working alongside the elements across a full 365-day calendar, not hiding from them. Adapt to distinct regional wind regimes across every state, from steady Great Plains corridors and afternoon lulls to mountain gusts, frontal flips, and Atlantic offshore storms. Manage blade anti-icing heaters, active nacelle HVAC cooling and smoke recirculation during wildfires or dust storms, leading-edge blade erosion, and lightning protection systems as incoming fronts approach. When the forecast turns ugly, will you push for peak output or protect your fleet?
- **Balance Production With Environmental Stewardship and Community Trust:** A modern wind farm shares the land and skies with the world around it. Tune prop feathering profiles, yaw wake steering, and per-unit environmental overrides, manage seasonal wildlife migrations, control acoustic noise and shadow flicker, and keep FAA aviation obstruction lighting and recurring inspections current using the Inspections tracker. Ignore public sentiment for too long, and you might find more than weather testing your perimeter gates...
- **Manage Multiple Careers Your Way:** Maintain multiple career save slots with configurable autosave intervals, name your generating station, and put your operational instincts to the test across both onshore and offshore environments.

---

## Inside the Control-Room Dialogs

### Hierarchy-Driven CMMS Dispatch Console
Target work from the plant-wide level down to a specific asset, tracked controller, or individual physical sensor. Select a qualified responder team, standardized job action, and response tier, then review crew stamina, LOTO requirements, arrival ETA, and cost before dispatching.

![WindPark Modular Dispatch Console](docs/images/windpark-dispatch-console.png)

### Six-Tab Turbine Detail, OEM Capabilities, and Tracked PLC/RTU Diagnostics
Examine live OEM power curves, command spin-downs, Flexible Power Rating, High-Wind Ride-Through, `WindFREE™` reactive support, LOTO interlocks, blade heaters, cooling classes, or remote PLC reboots. Track compliance and predictive oil debris diagnostics, install eligible OEM retrofits, and drill directly into each subsystem's tracked PLC/RTU module and dedicated per-turbine sensors.

![WindPark Turbine Detail and PLC/RTU Diagnostics](docs/images/windpark-turbine-detail.jpg)

---

## Quick Start (Windows 11 / Windows 10 64-bit)

Jump straight into the control room with a standalone playtest release. No `.NET` installation, Git, or developer tools are required:

1. Download the latest **`WindPark-v<version>-win-x64.zip`** from **[GitHub Releases](https://github.com/WindParkSim/WindPark/releases)**.
2. Right-click the ZIP file and select **Extract All...** to a folder of your choice (for example, `C:\Games\WindPark\`).
3. Open the extracted folder and double-click **`WindPark.exe`** to launch.

Need Windows SmartScreen notes, keyboard shortcuts, Debug and Test mode instructions, offline diagnostic bundle steps, or instructions to build from source? See the **[Playtester Guide (`PLAYTESTING.md`)](PLAYTESTING.md)**.

---

## Ready to Step Into the Control Room?

WindPark is in active playtesting, and we would love to have you on shift. Download the latest build, start in West Texas or take on a tougher US-state grid, and tell us what works, what trips you up, and what real-world wind or SCADA details you want to see next.

- **Setup notices, playtester tips, debugging, and bug-reporting steps:** **[`PLAYTESTING.md`](PLAYTESTING.md)**
- **Report a bug or request a feature:** **[GitHub Issues](https://github.com/WindParkSim/WindPark/issues)** (or email **`maintainers@windparksim.com`** if you do not have a GitHub account)

---

## For Developers and Contributors

Technical architecture, repository layout, the five-engine Event Bus and Chaos Visibility Firewall, JSON Schema contracts, and build or release workflows live in **[`ARCHITECTURE.md`](ARCHITECTURE.md)**.

---

## Security and Privacy

WindPark is an offline, zero-telemetry Windows 11 simulation that stores saves, logs, and settings strictly locally under `%LOCALAPPDATA%\WindPark\`. All official releases are built in GitHub Actions, scanned with **Microsoft Defender**, attested with **GitHub SLSA Build Provenance**, and published with per-file SHA-256 manifests (`RELEASE-MANIFEST.txt` and `SHA256SUMS.txt`).

For build provenance and privacy details, see **[`docs/release/CODE_SIGNING_POLICY.md`](docs/release/CODE_SIGNING_POLICY.md)**. To report a security vulnerability privately, see **[`SECURITY.md`](SECURITY.md)**.

---

## License

WindPark is licensed under the **[MIT License](LICENSE)**. Copyright © 2026 WindParkSim Contributors.
