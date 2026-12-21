# WindPark Playtester Guide

Welcome to the WindPark playtest. This guide covers release setup notices, first-shift keyboard tips, Debug and Test mode, offline diagnostic bundles, bug reporting, and optional source builds.

---

## 1. Installing and Upgrading Playtest Releases

No .NET SDK, Git, or developer tools are required to run a standalone Windows 11 (or Windows 10 64-bit) playtest build:

1. Open the **[GitHub Releases](https://github.com/WindParkSim/WindPark/releases)** page and download the latest **`WindPark-v<version>-win-x64.zip`** archive.
2. Right-click the downloaded ZIP file and choose **Extract All...** to unpack it into a dedicated folder (such as `C:\Games\WindPark\`). Do not launch WindPark from inside the ZIP preview window, and keep the bundled `data\` folder next to `WindPark.exe`.
3. Open the extracted folder and double-click **`WindPark.exe`** to launch.
4. *(Optional)* Double-click **`Create-Desktop-Shortcut.cmd`** once after extracting to add a **WindPark** shortcut to your Windows Desktop pointing to your extracted folder.

### Windows SmartScreen Notice (Unsigned Playtest Builds)
Early playtest builds are distributed unsigned. If Windows Defender SmartScreen displays *"Windows protected your PC"*:
1. Click **More info**.
2. Click **Run anyway**.

### Download Verification and Upgrading
- Every GitHub Release includes **`RELEASE-MANIFEST.txt`** (a complete inventory of every shipped file with byte sizes and SHA-256 hashes), **`SHA256SUMS.txt`**, and a GitHub SLSA Build Provenance bundle (`*.sigstore.json`) so you can verify your download before running it.
- Career saves, rolling logs, custom audio, and settings live separately under `%LOCALAPPDATA%\WindPark\`, so extracting a newer release ZIP preserves your existing careers automatically.

---

## 2. First-Shift Tips and Keyboard Shortcuts

- **Follow the built-in spotlight walkthroughs on your first shift.** WindPark opens short interactive walkthroughs the first time you visit the main console or major sub-panels. You can skip, disable, or reset walkthroughs anytime under **MENU -> Settings... -> Plant & Career**.
- **Open the in-game Control-Room Quick Reference anytime.** Press **`F1`** (or click **`?`** in the top bar) to review procedures, Lock-Out / Tag-Out (LOTO) rules, and keyboard shortcuts.
- **Control simulation speed and alarm audio quickly.** Press **`Spacebar`** to pause or resume, **`1`** through **`4`** to switch between `1X`, `10X`, `50X`, and `100X` speed (speed drops automatically to `1X` on Warning or higher alarms), **`F9`** to silence active alarm horns, and **`Ctrl+M`** to mute or restore alarm audio.
- **Use shortcuts for frequent control-room actions.** Press **`Ctrl+D`** to open the Dispatch Console and **`Ctrl+S`** to save your active career slot immediately.
- **Inspect Plant Dashboards, finances, and console preferences.** Click any Plant-Wide Operations KPI card (or **Dashboards...**) for historical Generation, BESS, Market, and P&L charts, click **Cash Balance** in Plant-Wide Operations for the Financial Ledger, or open **MENU -> Settings...** to rename your plant, adjust autosave intervals, and customize alarm audio.

---

## 3. Enabling Playtester Debug and Test Mode (Optional)

If you want to trigger specific scenarios for testing or inspect UI element IDs for bug reports, turn on **Debug and Test mode** directly inside WindPark without using command-line flags:

1. Click **`MENU`** (top-left of the console or from the main menu) and open **`Settings...`**.
2. Select **`Plant & Career`** in the left sidebar.
3. Under **Debug and Test Mode**, check **`Enable Debug and Test mode`**.

The setting applies immediately and saves automatically for future sessions, unlocking two controls in the **lower-right corner of the main window**:
- **Debug Controls (`Debug...`).** Open the debug test panel to trigger or clear weather fronts, high winds, flooding, security incidents, equipment faults, compliance windows, or grid outages, and export diagnostic reports.
- **UI Overlay Tooltips (`Debug Tags`).** Toggle `[WP-...]` element ID tooltips on or off so hovering over any panel, button, or table column shows its exact identifier (such as `[WP-SCADA-SENSORS-GRID]`) when reporting layout or control issues.

---

## 4. Exporting Offline Diagnostic Bundles and Crash Logs

WindPark runs 100% offline with zero telemetry and never uploads logs automatically. If you encounter a bug, UI glitch, or crash, you can create a sanitized `.zip` diagnostic bundle in two ways:

- **While WindPark is running:** Open **`MENU -> Settings... -> Plant & Career`** (or press **`F1`** / click **`?`** in the top bar) and click **`Export Diagnostic Bundle...`**. You can optionally check **`Include active career save slot`** before exporting. WindPark creates a `.zip` containing bounded rolling session logs, crash reports, settings, and non-PII system metadata, then opens the folder in Explorer.
- **If WindPark crashes or will not launch:** Open your extracted WindPark folder, right-click **`Collect-WindParkDiagnostics.ps1`**, and select **Run with PowerShell** (or run `powershell -ExecutionPolicy Bypass -File .\Collect-WindParkDiagnostics.ps1 -IncludeSaves` to also attach local save slots). It creates a sanitized `WindPark-Diagnostics-<timestamp>.zip` on your Desktop.

### Automatic Privacy Scrubbing
Before creating any diagnostic bundle or crash log, WindPark automatically replaces local Windows profile paths (`C:\Users\<name>`), usernames, and machine names with generic placeholders (`%USERPROFILE%`, `<USER>`, `<HOST>`). All local files remain strictly under `%LOCALAPPDATA%\WindPark\` (`saves\`, `logs\`, `diagnostics\`, `audio\`, and `user-settings.json`).

---

## 5. How to Report Bugs and Share Feedback

Choose whichever path is easiest for you:

- **GitHub Issues (Primary):** Open a report at **[`https://github.com/WindParkSim/WindPark/issues`](https://github.com/WindParkSim/WindPark/issues)** and drag and drop your `WindPark-Diagnostics-*.zip` file directly into the issue box.
- **Email (No GitHub Account Required):** Email your bug report, screenshots, and diagnostic `.zip` bundle directly to **`maintainers@windparksim.com`**.

When submitting a bug report or feedback, it helps to include:
- **Your offline diagnostic `.zip` bundle** (generated via **Export Diagnostic Bundle...** or **`Collect-WindParkDiagnostics.ps1`**).
- **What happened versus what you expected** (including version, map name, approximate in-game day/time, and speed setting).
- **Screenshots or `[WP-...]` Debug Tag IDs** (from Debug and Test mode) if reporting a layout or control issue.
- **Realism suggestions and feature ideas.** Real-world wind power plant, SCADA, electrical, and safety feedback is always welcome.

*(To report a security vulnerability privately rather than a gameplay bug, please follow [`SECURITY.md`](SECURITY.md).)*

---

## 6. Running From Source (Optional)

If you prefer to build and launch WindPark directly from the repository:

1. **Prerequisites:** Install **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** and **[Git](https://git-scm.com/downloads)** on Windows 11 (64-bit).
2. Open **Windows Terminal** or **PowerShell** and run:

```powershell
# 1. Clone the repository
git clone https://github.com/WindParkSim/WindPark.git
cd WindPark

# 2. Launch WindPark SCADA
dotnet run --project src/app/WindPark.App.csproj
```

Optional launch flags can be passed after `--`:
- `-debug-ui` / `--no-debug-ui`: Force Debug and Test mode on or off at startup.
- `--clean-start`: Reset local `%LOCALAPPDATA%\WindPark\` saves and settings for a fresh test run.
- `--fixed-screen-size=1600x900`: Force a specific centered window size on ultrawide or multi-monitor setups.
