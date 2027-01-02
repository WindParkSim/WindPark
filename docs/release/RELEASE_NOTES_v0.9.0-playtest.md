## Quick Install (Windows 11 / Windows 10 x64, No .NET Install Required)

1. Download [**`WindPark-v0.9.0-playtest-win-x64.zip`** (71.33 MB)](https://github.com/WindParkSim/WindPark/releases/download/v0.9.0-playtest/WindPark-v0.9.0-playtest-win-x64.zip) (or select it under **Assets** at the bottom of this page; do **not** download `Source code (zip)`, which only contains developer source code and has no `WindPark.exe`).
2. Right-click the ZIP file and select **Extract All...** to any folder (for example `C:\Games\WindPark\`). Do not run directly from inside the ZIP preview window.
3. Open the extracted folder and double-click **`WindPark.exe`** to launch.
4. *(Optional)* Double-click **`Create-Desktop-Shortcut.cmd`** once after extracting to place a **WindPark** shortcut with icon on your Desktop.

> **Windows SmartScreen Note (Unsigned Playtest Builds):**
> Early playtest builds are unsigned. If Windows Defender SmartScreen shows *"Windows protected your PC"*, click **More info** and then **Run anyway**.

> **Missing `WindPark.exe` after extracting?** Confirm you downloaded **`WindPark-v0.9.0-playtest-win-x64.zip`** rather than `Source code (zip)`, and check your local antivirus quarantine history if a security scanner removed the unsigned executable on extraction.

### Playtester Debug and Test Mode
To test specific events, weather fronts, faults, or inspect `[WP-...]` UI element IDs without launch flags:
- Open **MENU -> Settings... -> Plant & Career** and enable **Debug and Test mode**.
- Manage the **Debug...** panel and **Debug Tags** overlay tooltips directly in the lower-right corner of the main window.

### Security & Build Verification
- **Microsoft Defender Scan (`MpCmdRun`):** **PASSED (0 threats found)** (scanned both `WindPark.exe` and `WindPark-v0.9.0-playtest-win-x64.zip` on a clean GitHub `windows-latest` runner; Antivirus Signatures `1.469.85.0`, Engine `1.1.26110.12`, scanned `2027-01-02 11:21:13 UTC`).
- **Public CI Build & Scan Log:** [View GitHub Actions run](https://github.com/WindParkSim/WindPark/actions/runs/53289335281) (built from commit `96fc54eaf906`, passing schema validation, CodeQL SAST, and all unit/fuzz tests).
- **SLSA Build Provenance & Immutable Release:** Cryptographically attested in CI and locked immutable on GitHub Releases. Verify online with `gh attestation verify WindPark-v0.9.0-playtest-win-x64.zip -R WindParkSim/WindPark` or offline with the attached `WindPark-v0.9.0-playtest-win-x64.zip.sigstore.json` bundle.
- **Manifest:** 120 files (plus RELEASE-MANIFEST.txt). Inspect **`RELEASE-MANIFEST.txt`** in the release assets below for the complete per-file SHA-256 inventory before downloading.
- **Archive SHA-256 (`WindPark-v0.9.0-playtest-win-x64.zip`):**
  ```text
  c0b62f79259635268b88caeb7c089eb84893b4b7c4160bb53c494c2d73cbf579
  ```
- WindPark is 100% offline with zero telemetry. Career saves and settings are stored locally under `%LOCALAPPDATA%\WindPark\` so upgrading to a newer release ZIP keeps your existing careers intact.

### Feedback and Bug Reports
Found a bug, crash, or realism issue in **`v0.9.0-playtest`**? You can capture a sanitized offline diagnostic `.zip` bundle in two ways (WindPark never uploads logs automatically, and local Windows usernames and profile paths are scrubbed automatically):
- **In-App:** Open **MENU -> Settings... -> Plant & Career** (or press **F1** / click **`?`**) and click **Export Diagnostic Bundle...** (optionally check *Include active career save slot*).
- **If WindPark crashes or will not launch:** Right-click **`Collect-WindParkDiagnostics.ps1`** in your extracted WindPark folder and choose **Run with PowerShell** to generate a diagnostic `.zip` on your Desktop.

**Where to submit your report:**
- **GitHub Issues (Primary):** Open an issue at https://github.com/WindParkSim/WindPark/issues and drag-and-drop the generated `.zip` file into the description along with your map name, approximate in-game day/time, and what happened.
- **Email (No GitHub Account Required):** Email the `.zip` file and a brief description directly to **`maintainers@windparksim.com`**.

---

## What's Changed

### ISA-101 / ISA-18.2 Control Room Rebuild & Three-Theme Alignment
- **Full High-Performance HMI Overhaul:** Rebuilt over 40 consoles, mimics, pop-outs, and dialogs around calm ISA-101 neutral surfaces, aligned **Dark**, **Warm**, and **Light** themes, unified neutral button chrome with clear executing/confirmed feedback, centralized iconography, and geometric priority badges (`P1` through `P4` plus `LOTO`).
- **Streamlined Main Console & Three-Channel Event Routing:** Added a fixed centered Plant Emergency Stop, compact `911` launcher, single canonical status bar, and separate `ALERTS`, `MESSAGES`, and filterable unified `HISTORY` views with unread-driven tab counters and one-click restore.
- **Reports Summary, Standalone Reports Detail & Wind Trends:** Added a compact Left-Rail `Reports Summary` paired with a non-modal 5-tab `Reports Detail` window, collapsing BESS controls when no battery yard is built, a 24-hour `Wind Spark` overlay on the site map, and a 30-day `Wind Historian` inside Plant Dashboards.

### Realistic Wind Turbine Behavior, Cooling & Bearings
- **Physics-Driven Feathering, Coast-Down & Braking:** Overhauled blade pitch feathering, aerodynamic coast-down, and holding-brake engagement so stopping scales authentically with live rotor RPM, rotational inertia, wind speed, and air density from 0.85 MW legacy machines up to 18 MW offshore titans. Curtailed and slow-spinning rotors park promptly without un-feathering, while emergency stops apply 2x braking with real brake pad wear.
- **Completed 9-Tab Turbine Details Console:** Added custom radial yaw and pitch position gauges, an IEC 60073 backlit unit annunciator faceplate, multi-loop `Cooling & Thermal` controls (gearbox oil, generator, converter glycol, passive CoolerTop radiator, and dual-pump failover), and `Drivetrain & Bearings` condition monitoring (oil ferrous debris, filter differential pressure, vibration, bearing RTDs, and 30-day pitch bearing exercise).
- **New Sensor Retrofits:** Added Spinner LiDAR and Heated Ultrasonic Anemometer hardware upgrades to strengthen wind forecasting and icing resilience.

### Worker Skill Levels, Hiring Pipeline & Workforce Realism
- **Four-Tier Technician Ladder:** Introduced `Wind Technician I`, `Wind Technician II`, `Wind Technician III`, and `Sr. Wind Technician` with distinct work speeds (`0.85x` to `1.30x`), universal hourly payroll, instant on-the-job promotions, and qualitative grade-progress readouts.
- **Escrowed Recruitment & Training Bay:** Added the **Post Open Position** workflow with 3 to 30 day hiring lead times, 100% upfront onboarding escrow (80% refunded if canceled prior to arrival), and an optional **Wind Technician Training & Certification Bay** upgrade to accelerate progression and shorten lead times.
- **Contractor Coverage, Work Quality & Burnout:** Added the global `EXT-04` Wind Technician Contractor, multi-factor field work quality outcomes influenced by skill, fatigue, and urgency, and a smooth continuous stamina and burnout resignation curve.

### Smoother Greenfield Buildout, Regional Balance & Economy
- **Rebalanced Nevada Mojave Greenfield Start:** Adjusted early desert pacing so new greenfield buildouts are not derailed before initial crews arrive, calibrated Mojave rainfall and dust-storm fouling so brand-new transformers and turbines are not ruined within hours, tuned early-life component wear, and realigned wind and layout profiles across five US regions.
- **Financial Rebalance & Contracts Console:** Updated regional economics with authentic 10-year Federal Production Tax Credits (PTC) and state Renewable Energy Certificates (RECs), and added an opt-in **Contracts, Grants & Awards** console letting you pursue up to 3 concurrent milestones for bonus expansion funding.

### Fleet Automation, Multi-Model BESS, Compliance & Security
- **Fleet Automation & Dedicated Plant Policies:** Added fixed-priority plant-wide programs (`1. Wind`, `2. Schedule` with a midnight-centered 24-hour draggable timeline, and `3. Default`) with `REMOTE` overlays and bumpless `Local` transfers, plus a dedicated **Plant Policies** console replacing legacy Global Feathering.
- **Multi-Model BESS Rack Catalog:** Build and expand battery yards with three containerized LFP options: 1 MWh Generac Industrial Energy, 4 MWh Tesla Megapack 2 XL, and 8 MWh Envision Energy racks.
- **Environmental Compliance & Security Contractor (`EXT-05`):** Added per-map shadow flicker curtailment windows, residential acoustic noise permits, nocturnal bat-activity curtailment, and licensed unarmed security contractors (`EXT-05`) for 60-minute perimeter patrols and 3-hour fixed sentry watch.

### Other Control-Room & Player Experience Improvements
- **Tier-3 OT Controllers & Switchgear Clarity:** Added a dedicated **Tier-3 OT Controllers** console (`PLCs`, `RTUs`, `IEDs`, and `PIDS/PACS` panels) with canonical hardware IDs and OEM alert threshold visibility, rendered all seven plant component breakers directly on the Plant & Consumer Grid Mimic, separated green `DERATED` from amber `THERMAL ALERT` states, and replaced the manual Sequential Ramp-In button with automatic PPC POI ramp-rate limiting.
- **Expanded Online Guides:** Updated the `windparksim.com` 17-chapter WindPark Guide, kid- and adult-friendly Core Concepts Basics primers, Glossary, and FAQ alongside refreshed 4K screenshots.

### Refactoring, Bug Fixes & Performance Improvements
- **Major Performance & Memory Gains:** Eliminated child-window memory leaks (including `AlertsManagementWindow` and theme-change listeners, reaching zero retained child windows under 100x stress), cut 48-turbine UI frame times by nearly half (`p50` down ~47%; steady 1x mimic `p95` down ~66% to ~8.5 ms), reduced managed heap growth by 64% to 90%, cut plant cycle times by ~35% to 42%, removed hot-path controller-advance overhead, and replaced full table clears with in-place UI updates.
- **Architecture & Copy Cleanup:** Modularized large source files, extracted a standalone persistence layer, consolidated every player-facing alert, notice, and message into one structured message catalog, and scrubbed internal developer jargon across player-facing text.
- **Key Bug Fixes:** Fixed Pause skipping multi-stage turbine shutdowns and transitions, stopped repeated thermal, converter, and vibration alarm spam and threshold chatter, resolved alarm code collisions (`AUX-403`, `GRID-209`, `YAW-407`), fixed ground-fault restart lockouts and duplicate AGC clear notices, kept active work orders visible past 35 tickets, and fixed Windows 11 taskbar icon persistence.

**Full Changelog**: https://github.com/WindParkSim/WindPark/compare/v0.8.1-playtest...v0.9.0-playtest
