# WindPark

[![License: MIT](https://img.shields.io/badge/License-MIT-teal.svg)](LICENSE)

WindPark is a realistic SCADA simulation based on real-world wind-farm operations. Take charge of a utility-scale generating station where you monitor a fleet of wind turbines, manage power storage and grid demand, direct plant staff in realistic day-to-day operations, and try your hand at turning a profit in this challenging industry. Explore eight distinct US-based locations. Start on the wide-open Southern High Plains of West Texas, where steady south-southwest winds give new operators room to master control-room fundamentals across all four seasons. Step up to Nebraska's shifting Great Plains storm track, or take on the challenging California map with complex regulatory constraints, wildfire risk, and aging infrastructure. Each location offers unique scenarios that help the facility feel alive and vibrant. Built as a Microsoft Windows 11 game, and all generated using Google Antigravity, check out what the latest in frontier AI technology can offer when guided by a passionate and creative director.

![WindPark SCADA Console Overview](docs/images/windpark-scada-overview.jpg)

---

## Primary Simulation Capabilities

### Command an Industrial SCADA Control Room
- **Run Your Entire Station From One Live Console:** Track wind corridors, directional wake cones, and unit status on the live 2D site map. Switch to the animated Plant and Consumer Grid Mimic to see your generation keeping downstream homes and factories lit, or watch the grid flicker when transmission faults hit.
- **Hear Authentic Control-Room Audio:** Distinct industrial annunciator tones immediately signal what just happened, from nacelle fires and high-voltage breaker trips to security lockdowns and routine advisories. Silence active horns without clearing alarms, mute alert channels while managing a major crisis, or customize volumes and custom `.wav` sound packs in Settings.
- **Triage Alarms With Full Accountability:** Nothing auto-clears for you. Active SCADA alerts stay bold until you click to inspect them, helping you track your triage progress without hiding the underlying fault. Jump directly into affected equipment, review Alarms History, log shift notes in the Operational Log, build custom threshold alerts, and pin critical instruments to your Watchlist.

### Navigate Real-Life Modeled Power Markets - Expand Your Station
- **Master Diurnal Demand and Volatile Pricing:** Power demand rises and falls throughout the day and shifts with the seasons. Watch 24-hour wholesale market curves, manage grid curtailment, and decide when to sell power versus when to store it. Will you shut down and park turbines to save wear and tear, or redirect power to the BESS to store it for later? Watch out, operating the plant carelessly can lead to costly repairs or regulatory fines... Or worse!
- **Control Wind Variability Against Demand:** We can't control Mother Nature. What do you do when the wind stops blowing? Your Battery Energy Storage System (BESS) is more than a backup. Charge batteries during cheap off-peak winds, discharge into high-value evening peaks, balance plant output automatically, and rely on islanded black-start capability should a regional transmission failure knock the external grid offline.
- **Build From the Ground Up Across Eight US Locations:** Learn the ropes along West Texas's steady High Plains wind corridor, navigate Nebraska's shifting Central Plains storm track, inherit aging legacy infrastructure in California, build from bare desert ground in Nevada, or operate an Atlantic offshore wind array off the coast of Virginia. Plan phased turbine construction, scale modular battery capacity, upgrade substation tiers, and coordinate heavy-lift cranes or offshore vessels as your wind farm grows into a sprawling multi-turbine operation.

### Manage Crew Resources, Respond to Emergencies, Uncover Hidden Connections
- **Coordinate Human, Technical, and Emergency Resources:** Dispatch plant technicians, specialist contractors, survey teams, and a fleet of first responder resources using hierarchy-driven CMMS work orders and dispatch controls. Keep an eye on crew stamina, scheduling, and mandatory rest to ensure the people running your plant stay well-rested and ready for peak performance. Watch out, push them too hard and real consequences result.
- **Enforce Industrial Safety:** Use realistic safety procedures like Lock-Out / Tag-Out (LOTO) interlocks, high-voltage switchgear isolation, and perimeter security patrols to avoid sending your people into potential hazards. Cutting corners can lead to serious outcomes and life-threatening situations in this high-stakes industrial environment.
- **Troubleshoot Complex Issues:** Not every alarm tells the whole story. Just like real life, hidden connections and failure chains exist, and it is up to your ingenuity to uncover them. Inspect tracked PLCs, RTUs, and I/O modules across a four-tier hardware hierarchy, read live telemetry, set custom watchlists, and create a mental model of the wind-farm facilities to find the real root cause.

### Weather the Seasons, Protect the Environment, Earn Community Trust
- **Operate Through Every Season:** Wind power means working alongside the elements, not hiding from them. Manage winter blade icing with fleet heater controls, inspect leading-edge blade erosion with drone and rope-access specialists, monitor lightning protection and cooling systems through blistering summer heat waves, and time your maintenance windows around incoming storms. When the forecast turns ugly, will you push for peak output or protect your fleet?
- **Balance Production With Environmental Stewardship:** A modern wind farm shares the land and skies with the world around it. Tune prop feathering profiles and yaw wake steering, adjust fleet operations during seasonal wildlife migrations, manage acoustic noise and shadow flicker, and stay ahead of aviation beacon and compliance inspections before small oversights turn into major shutdowns.
- **Be a Good Neighbor:** Real-world energy facilities do not operate in a vacuum. Keep local communities on your side through responsible operations, thoughtful curtailment, and reliable power delivery. Ignore public sentiment for too long, and you might find more than weather testing your perimeter gates...

### Track Your Bottom Line and Manage Your Career
- **Run a Profitable Utility Operation:** Monitor station revenue, operating expenses, crew payroll, maintenance costs, penalties, and Lost-MWh attribution in the Financial Ledger and P&L Report.
- **Manage Multiple Careers Your Way:** Maintain multiple career save slots with configurable autosave intervals, name your generating station, and test your operational instincts across onshore and offshore environments.

---

## Inside the Control-Room Dialogs

### Hierarchy-Driven CMMS Dispatch Console
Target work from the plant-wide level down to a specific asset, tracked controller, or individual physical sensor. Select a qualified responder team, standardized job action, and response tier, then review crew stamina, LOTO requirements, arrival ETA, and cost before dispatching.

![WindPark Modular Dispatch Console](docs/images/windpark-dispatch-console.png)

### Turbine Detail, Supervisory Controls, and Tracked PLC/RTU Diagnostics
Inspect live aerodynamic exposure, command spin-downs, derates, LOTO interlocks, blade heaters, or remote PLC reboots. Tune prop feathering algorithms, monitor compliance inspections, and drill directly into each subsystem's tracked PLC/RTU module and sensors.

![WindPark Turbine Detail and PLC/RTU Diagnostics](docs/images/windpark-turbine-detail.jpg)

---

## Playtesting and How to Run WindPark

Right now WindPark runs directly from source on Windows 11 in under a minute.

### Prerequisites
1. **Windows 11** (64-bit)
2. **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** (official free runtime and SDK from Microsoft)
3. **[Git](https://git-scm.com/downloads)** (or download the repository ZIP from GitHub)

### Installation and Launch
Open **Windows Terminal** or **PowerShell** and run the following commands:

```powershell
# 1. Clone the repository
git clone https://github.com/WindParkSim/WindPark.git
cd WindPark

# 2. Launch WindPark SCADA
dotnet run --project src/app/WindPark.App.csproj
```

### Playtester Debug Mode (Optional)
To inspect interface element tags or trigger weather fronts, security incidents, and equipment faults for testing, launch WindPark with the `-debug-ui` flag:

```powershell
dotnet run --project src/app/WindPark.App.csproj -- -debug-ui
```

Launching with `-debug-ui` unlocks two testing tools in the bottom-right footer bar:
- **Debug Controls (`Debug...`).** Open a dedicated window to trigger or clear weather fronts, high winds, flooding, security incidents, equipment faults, compliance windows, or grid outages.
- **Element ID Tooltips (`Debug Tags`).** Hover over any panel, button, or table column to display its unique `[WP-...]` tag (such as `[WP-SCADA-SENSORS-GRID]`) when reporting layout or control issues.

### Quick Playtesting Tips
- **Open the in-game Control-Room Quick Reference anytime.** Press `F1` (or click `?` in the top bar) to review procedures, Lock-Out / Tag-Out (LOTO) rules, and keyboard shortcuts.
- **Control simulation speed and alarm audio quickly.** Press `Spacebar` to pause or resume, `1` through `4` to switch between 1X, 10X, 50X, and 100X speed (speed drops automatically to 1X on warning or higher alarms), `F9` to silence active alarm horns, and `Ctrl+M` to mute or restore alarm audio.
- **Use shortcuts for frequent control-room actions.** Press `Ctrl+D` to open the Dispatch Console and `Ctrl+S` to save your active career slot immediately.
- **Check your finances and console preferences.** Open the Financial Ledger (accessible by clicking your cash balance in the top bar) to review revenue and Lost-MWh trends, or open `MENU` then `Settings...` to rename your station, adjust autosave intervals, and customize alarm audio.

---

## Ready to Step Into the Control Room?

WindPark is in active playtesting, and we need your help! Your feedback helps shape where the station goes next. Download a build, put your operational instincts to the test, and let us know what works, what trips you up, and what real-world wind or SCADA details you would love to see added.

**[Report a Bug or Request a Feature on GitHub](https://github.com/WindParkSim/WindPark/issues)**

When filing an issue, it helps tremendously to include:
- **What happened versus what you expected** (including approximate in-game day, time, map, and speed setting).
- **Screenshots or `[WP-...]` Debug Tag IDs** (from `-debug-ui` mode) if reporting a layout or control issue.
- **Feature ideas and realism notes.** Real-world wind operations, SCADA, electrical, and safety suggestions are especially welcome.

---

## For Developers and Contributors

Technical architecture, repository layout, the five-engine Event Bus and Chaos Visibility Firewall, JSON Schema contracts, and build or release workflows live in **[`ARCHITECTURE.md`](ARCHITECTURE.md)**.

---

## License

WindPark is licensed under the **[MIT License](LICENSE)**. Copyright © 2026 WindParkSim Contributors.
