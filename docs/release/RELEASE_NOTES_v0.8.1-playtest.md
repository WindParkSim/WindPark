## Quick Install (Windows 11 / Windows 10 x64, No .NET Install Required)

1. Download [**`WindPark-v0.8.1-playtest-win-x64.zip`** (<FILLED_BY_CI: ZIP_SIZE_MB> MB)](https://github.com/WindParkSim/WindPark/releases/download/v0.8.1-playtest/WindPark-v0.8.1-playtest-win-x64.zip) (or select it under **Assets** at the bottom of this page; do **not** download `Source code (zip)`, which only contains developer source code and has no `WindPark.exe`).
2. Right-click the ZIP file and select **Extract All...** to any folder (for example `C:\Games\WindPark\`). Do not run directly from inside the ZIP preview window.
3. Open the extracted folder and double-click **`WindPark.exe`** to launch.
4. *(Optional)* Double-click **`Create-Desktop-Shortcut.cmd`** once after extracting to place a **WindPark** shortcut with icon on your Desktop.

> **Windows SmartScreen Note (Unsigned Playtest Builds):**
> Early playtest builds are unsigned. If Windows Defender SmartScreen shows *"Windows protected your PC"*, click **More info** and then **Run anyway**.

> **Missing `WindPark.exe` after extracting?** Confirm you downloaded **`WindPark-v0.8.1-playtest-win-x64.zip`** rather than `Source code (zip)`, and check your local antivirus quarantine history if a security scanner removed the unsigned executable on extraction.

### Playtester Debug and Test Mode
To test specific events, weather fronts, faults, or inspect `[WP-...]` UI element IDs without launch flags:
- Open **MENU -> Settings... -> Plant & Career** and enable **Debug and Test mode**.
- Manage the **Debug...** panel and **Debug Tags** overlay tooltips directly in the lower-right corner of the main window.

### Security & Build Verification
- **Microsoft Defender Scan (`MpCmdRun`):** **<FILLED_BY_CI: DEFENDER_STATUS>** (scanned both `WindPark.exe` and `WindPark-v0.8.1-playtest-win-x64.zip` on a clean GitHub `windows-latest` runner; Antivirus Signatures `<FILLED_BY_CI: DEFENDER_SIG>`, Engine `<FILLED_BY_CI: DEFENDER_ENGINE>`, scanned `<FILLED_BY_CI: DEFENDER_SCANNED_AT_UTC>`).
- **Public CI Build & Scan Log:** [View GitHub Actions run](<FILLED_BY_CI: CI_RUN_URL>) (built from commit `<FILLED_BY_CI: COMMIT_SHORT>`, passing schema validation, CodeQL SAST, and all unit/fuzz tests).
- **SLSA Build Provenance & Immutable Release:** Cryptographically attested in CI and locked immutable on GitHub Releases. Verify online with `gh attestation verify WindPark-v0.8.1-playtest-win-x64.zip -R WindParkSim/WindPark` or offline with the attached `WindPark-v0.8.1-playtest-win-x64.zip.sigstore.json` bundle.
- **Manifest:** <FILLED_BY_CI: FILE_COUNT> (plus RELEASE-MANIFEST.txt). Inspect **`RELEASE-MANIFEST.txt`** in the release assets below for the complete per-file SHA-256 inventory before downloading.
- **Archive SHA-256 (`WindPark-v0.8.1-playtest-win-x64.zip`):**
  ```text
  <FILLED_BY_CI: ZIP_SHA256>
  ```
- WindPark is 100% offline with zero telemetry. Career saves and settings are stored locally under `%LOCALAPPDATA%\WindPark\` so upgrading to a newer release ZIP keeps your existing careers intact.

### Feedback and Bug Reports
Found a bug, crash, or realism issue in **`v0.8.1-playtest`**? You can capture a sanitized offline diagnostic `.zip` bundle in two ways (WindPark never uploads logs automatically, and local Windows usernames and profile paths are scrubbed automatically):
- **In-App:** Open **MENU -> Settings... -> Plant & Career** (or press **F1** / click **`?`**) and click **Export Diagnostic Bundle...** (optionally check *Include active career save slot*).
- **If WindPark crashes or will not launch:** Right-click **`Collect-WindParkDiagnostics.ps1`** in your extracted WindPark folder and choose **Run with PowerShell** to generate a diagnostic `.zip` on your Desktop.

**Where to submit your report:**
- **GitHub Issues (Primary):** Open an issue at https://github.com/WindParkSim/WindPark/issues and drag-and-drop the generated `.zip` file into the description along with your map name, approximate in-game day/time, and what happened.
- **Email (No GitHub Account Required):** Email the `.zip` file and a brief description directly to **`maintainers@windparksim.com`**.

---

## What's Changed

### Turbine Details Panel Redesign (Phase 1)
> **Note:** The Turbine Details panel updates in this release are a **Phase 1** redesign, with more layout and interactive changes coming soon.

- **New 9-Tab Console Shell:** Locked 9-tab Turbine Details layout (`Overview`, `Switching`, `Power & Aero`, `Position`, `Cooling & Thermal`, `Drivetrain & Bearings`, `Controllers`, `Maintenance`, and `Alarms`) with a persistent right-hand **Status Readout** rail, integrated menu bar, and locked header chrome for faster scanning during active shifts.
- **Orthographic 2D Turbine Mimic & Switching Tab:** Live orthographic cutaway mimic and dedicated **Switching** tab across all 9 OEM turbine models.
- **Yaw Compass & Streamlined Sub-Tabs:** Added an anemometer yaw compass, a BESS-matched **Controllers** tab, a compact two-card **Maintenance** layout, and relocated hardware retrofits for cleaner control-room grouping.
- **Six Pop-Out Views & Hazard Styling:** Added 6 pop-out views for multi-monitor setups and updated the **Construction** button with a high-visibility chunky hazard zebra pattern.

### Physical Yaw Systems, Brake Wear & Pre-Start Alignment
- **Rate-Limited Yaw Slew & Cable Untwist:** Added physical yaw slew rates, unified yaw heading error geometry, and full cable untwist cycles that return smoothly to zero before automatically re-aligning into the wind.
- **Pre-Start Yaw Alignment Gate:** Turbines now align with the wind prior to rotor start-up, displaying live alignment ETA feedback on the primary action button.
- **Yaw Brake & Motor Physics:** Modeled yaw brake pad wear, motor thermal holds, dedicated yaw physical sensors, targeted repair dispatch templates, and a 180-day compliance inspection row.

### Post-Incident Inspections, Fire Response & BESS Recovery
- **Realistic Multi-Stage Fire Response:** Extended Fire Department active suppression durations (60 to 90 minutes), followed by multi-hour overhaul and smoke clearing, gear demobilization, and scene release so emergency scenes unfold realistically.
- **Off-Gas Clearing & Safe Re-Entry:** Cleared residual BESS hydrogen and carbon monoxide off-gas readings at the completion of fire intervention and scene stabilization, while holding affected Power Conversion System (PCS) gear in `FAULT_ISOLATED` until repaired.
- **Post-Incident Safety & Service Inspection (`INS-SAFE`):** Renamed and hardened post-incident inspections to target the specific affected asset (or plant-wide after a plant-wide emergency). This job is locked to **IMMEDIATE** priority, costs `$0`, and is guaranteed to complete with a structured inspection report.
- **Operator-Approved Repair Queuing:** Post-incident inspections now queue follow-up repair work orders in `Pending Operator Approval` state with a dedicated SCADA alarm and an **Approve & Dispatch** workflow inside Work Order Detail.
- **Damage-Tiered BESS Recovery, Upfront Overhaul Billing & 2x Overhaul Durations:** Tied required BESS recovery work directly to damage severity (`$4,000` pre-fire service versus `$650,000` 6-day major overhaul that rebuilds and equalizes all racks to 45% storage state of charge). Major BESS overhaul costs are now deducted upfront when approved or dispatched (with insufficient-funds protection, zero double-charging on completion, and an automatic refund if canceled before work begins), and major overhauls across BESS (6 days), UPS (8 hours), and backup diesel (12 hours) now take twice as long as initial construction.
- **Fire Alarm Horn & Message Fixes:** Corrected annunciator audio classification so non-emergency follow-up actions no longer re-trigger the repeating fire alarm horn, tightened `FIRE-402` alert text, removed the obsolete free-service note from `WO-100`, and cleaned up stray metadata text in completed `WO-200` summaries.
- **Unified Emergency & Fire Status Bar Priority:** Standardized status bar and banner precedence across the main console, overview rail, turbine panels, and BESS/Switchyard screens so **Plant Emergency**, **Unit Emergency**, and **Active Fire** alerts always take priority over blackouts, grid outages, lockouts, and weather advisories.

### Sensor Diagnostics, BESS Controls & Substation Alignment
- **Redesigned Sensor Detail Window:** Taller no-scroll trend chart with explicit `COMMS_LOSS` / `UNKN` null gaps, jitter-free dual-metric hover tooltips, **Reset History**, **Copy-to-All** preview, and three dedicated sensor field-service dispatch jobs.
- **`COMMS_LOSS` Telemetry & BESS Dash Masking:** Timed-out and `COMMS_LOSS` sensors now record `NaN` gaps instead of stale values, and offline BESS racks and faulted safety sensors display clean `---` placeholders across the BESS management console until communications are restored.
- **Expanded BESS Master Controls & Thermal Loop:** Added expanded EMS wholesale arbitrage rules, improved bidirectional thermal cooling behavior (including a standby coolant-flow warning threshold fix), and aligned substation transformer thermal warnings and mimic thresholds with live physical sensors (`XFMR-401` and ONAF cooling offsets).

### Playtester Debug Tools & Simulation Reliability
- **Map-Matched Debug Triggers:** Updated Debug and Test mode so operators can trigger any scenario or ambient condition matching the currently loaded map, removed duplicate controls, and added a history readout.
- **Lifecycle & Walkthrough Polish:** Hardened simulation lifecycle invariants so quenched fires stay extinguished and LOTO/shutdown interlocks stay consistent across engines, refined first-shift walkthrough spotlight targets, and refreshed documentation and website screenshots.

**Full Changelog**: https://github.com/WindParkSim/WindPark/compare/v0.8.0-playtest...v0.8.1-playtest
