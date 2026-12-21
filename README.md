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

## Playtesting and How to Run WindPark

### Download and Run a Playtest Release (Recommended)
The easiest way to playtest WindPark on Windows 11 (or Windows 10 64-bit) is to download a standalone release package. No .NET SDK, Git, or developer tools are required.

1. Open the **[GitHub Releases](https://github.com/WindParkSim/WindPark/releases)** page and download the latest **`WindPark-v<version>-win-x64.zip`** archive (for example, `WindPark-v0.6.2-playtest-win-x64.zip`).
2. Right-click the downloaded ZIP file and choose **Extract All...** to unpack it into a dedicated folder of your choice (such as `C:\Games\WindPark\`). Do not launch the game from inside the ZIP preview window, and keep the bundled `data\` folder next to `WindPark.exe`.
3. Open the extracted folder and double-click **`WindPark.exe`** to launch WindPark.
4. *(Optional)* Double-click **`Create-Desktop-Shortcut.cmd`** once after extracting to create a **WindPark** shortcut on your Windows Desktop pointing to your extracted folder.

> **Windows SmartScreen and Download Verification:** Early playtest builds are distributed unsigned. If Windows Defender SmartScreen shows *"Windows protected your PC"*, click **More info** and then **Run anyway**. Every GitHub Release also includes **`RELEASE-MANIFEST.txt`** (a complete inventory of every shipped file with byte sizes and SHA-256 hashes) and **`SHA256SUMS.txt`** so you can verify your download before running it. Your career saves and settings are stored separately under `%LOCALAPPDATA%\WindPark\`, so upgrading to a newer release ZIP preserves your progress.

### Enabling Playtester Debug and Test Mode (Optional)
If you want to trigger specific scenarios for testing or capture UI element IDs for bug reports, you can turn on **Debug and Test mode** directly inside the game without using any command-line flags:

1. Click **`MENU`** (in the top-left of the console or from the main menu) and open **`Settings...`**.
2. Select **`Plant & Career`** in the left sidebar.
3. Under **Debug and Test Mode**, check **`Enable Debug and Test mode`**.

The setting takes effect immediately and saves automatically for future sessions, unlocking two controls in the **lower-right corner of the main window**:
- **Debug Controls (`Debug...`).** Open the debug test panel to trigger or clear weather fronts, high winds, flooding, security incidents, equipment faults, compliance windows, or grid outages, and export diagnostic reports.
- **UI Overlay Tooltips (`Debug Tags`).** Toggle `[WP-...]` element ID tooltips on or off so hovering over any panel, button, or table column displays its exact identifier (such as `[WP-SCADA-SENSORS-GRID]`) when reporting layout or control issues.

### Exporting Offline Diagnostic Bundles and Crash Logs
WindPark runs 100% offline with zero telemetry and never uploads logs automatically. If you encounter a bug, visual glitch, or crash, you can generate a sanitized `.zip` diagnostic bundle in seconds:

- **While WindPark is running:** Open **`MENU -> Settings... -> Plant & Career`** (or press **`F1`** / click **`?`** in the top bar) and click **`Export Diagnostic Bundle...`**. You can optionally check **`Include active career save slot`** before exporting. WindPark saves a `.zip` containing bounded rolling session logs, crash reports, settings, and non-PII system metadata, then opens the folder in Explorer.
- **If WindPark crashes or will not launch:** Open your extracted WindPark folder, right-click **`Collect-WindParkDiagnostics.ps1`**, and select **Run with PowerShell** (or pass `-IncludeSaves` from PowerShell to attach local save slots). It creates a sanitized `WindPark-Diagnostics-<timestamp>.zip` on your Desktop.
- **Automatic privacy scrubbing:** Local Windows user paths (`C:\Users\<name>`), usernames, and machine names are automatically replaced with placeholders (`%USERPROFILE%`, `<USER>`, `<HOST>`) before zipping.

### Manual Installation: Clone and Run From Source
If you prefer to build and run WindPark directly from the repository instead of downloading a release ZIP:

1. **Prerequisites:** Install **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** and **[Git](https://git-scm.com/downloads)** on Windows 11 (64-bit).
2. Open **Windows Terminal** or **PowerShell** and run:

```powershell
# 1. Clone the repository
git clone https://github.com/WindParkSim/WindPark.git
cd WindPark

# 2. Launch WindPark SCADA
dotnet run --project src/app/WindPark.App.csproj
```

Optional launch flags can be passed after `--` (for example, `dotnet run --project src/app/WindPark.App.csproj -- -debug-ui` to force Debug and Test mode on startup, `--clean-start` to reset local `%LOCALAPPDATA%\WindPark\` saves and settings for a fresh test run, or `--fixed-screen-size=1600x900` to force a specific centered window size on ultrawide or multi-monitor setups).

### Quick Playtesting Tips
- **Follow the built-in spotlight walkthroughs on your first shift.** WindPark opens short interactive walkthroughs the first time you visit the main console or major sub-panels. You can skip, disable, or reset walkthroughs anytime under **MENU → Settings → Plant & Career**.
- **Open the in-game Control-Room Quick Reference anytime.** Press `F1` (or click `?` in the top bar) to review procedures, Lock-Out / Tag-Out (LOTO) rules, and keyboard shortcuts.
- **Control simulation speed and alarm audio quickly.** Press `Spacebar` to pause or resume, `1` through `4` to switch between 1X, 10X, 50X, and 100X speed (speed drops automatically to 1X on warning or higher alarms), `F9` to silence active alarm horns, and `Ctrl+M` to mute or restore alarm audio.
- **Use shortcuts for frequent control-room actions.** Press `Ctrl+D` to open the Dispatch Console and `Ctrl+S` to save your active career slot immediately.
- **Check Plant Dashboards, finances, and console preferences.** Click any Plant-Wide Operations KPI card (or **Dashboards...**) for historical Generation, BESS, Market, and P&L charts, click **Cash Balance** in Plant-Wide Operations for the full Financial Ledger, or open `MENU` then `Settings...` to rename your station, adjust autosave intervals, and customize alarm audio.

---

## Ready to Step Into the Control Room?

WindPark is in active playtesting, and we need your help! Your feedback helps shape where the station goes next. Download a build, put your operational instincts to the test, and let us know what works, what trips you up, and what real-world wind or SCADA details you would love to see added.

**[Report a Bug or Request a Feature on GitHub](https://github.com/WindParkSim/WindPark/issues)**

If you do not have a GitHub account, you can email your bug report and diagnostic bundle directly to **`maintainers@windparksim.com`**.

When submitting a bug report (on GitHub Issues or by email), it helps tremendously to include:
- **Your offline diagnostic `.zip` bundle** (generated via **`Export Diagnostic Bundle...`** in `MENU -> Settings... -> Plant & Career` / `F1` Help, or by running **`Collect-WindParkDiagnostics.ps1`** if WindPark will not launch). On GitHub Issues, drag and drop the `.zip` file directly into the issue description; by email, attach it normally.
- **What happened versus what you expected** (including approximate in-game day, time, map, and speed setting).
- **Screenshots or `[WP-...]` Debug Tag IDs** (from Debug and Test mode under **Settings → Plant & Career**) if reporting a layout or control issue.
- **Feature ideas and realism notes.** Real-world wind operations, SCADA, electrical, and safety suggestions are especially welcome.

---

## For Developers and Contributors

Technical architecture, repository layout, the five-engine Event Bus and Chaos Visibility Firewall, JSON Schema contracts, and build or release workflows live in **[`ARCHITECTURE.md`](ARCHITECTURE.md)**.

---

## Release Verification, Security, and Privacy

WindPark is an offline, zero-telemetry Windows 11 simulation that stores saves and settings strictly locally under `%LOCALAPPDATA%\WindPark\`. The codebase is continuously scanned with **GitHub CodeQL (SAST)**, **Dependabot**, and **OpenSSF Scorecard**. All official releases are built exclusively in GitHub Actions, scanned with **Microsoft Defender**, attested with **GitHub SLSA Build Provenance** (`gh attestation verify`), and published with per-file SHA-256 manifests (`RELEASE-MANIFEST.txt` and `SHA256SUMS.txt`).

For build provenance, future code-signing plans, and privacy details, see **[`docs/release/CODE_SIGNING_POLICY.md`](docs/release/CODE_SIGNING_POLICY.md)**. To report a vulnerability privately, see **[`SECURITY.md`](SECURITY.md)**.

---

## License

WindPark is licensed under the **[MIT License](LICENSE)**. Copyright © 2026 WindParkSim Contributors.
