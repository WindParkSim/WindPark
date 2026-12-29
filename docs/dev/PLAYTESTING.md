# WindPark Playtester Guide

Welcome to the WindPark playtest. This guide covers release setup, first-shift shortcuts, in-game Debug and Test mode, offline diagnostic bundles, bug reporting, and optional source builds.

---

## 1. Installing and Upgrading Playtest Releases

No .NET SDK, Git, or developer tools are required to run a standalone Windows 11 (or Windows 10 64-bit) playtest build:

1. Open the **[GitHub Releases](https://github.com/WindParkSim/WindPark/releases)** page and download **`WindPark-v<version>-win-x64.zip`** from **Assets** (do not download `Source code (zip)` or click `Code -> Download ZIP` on the repository page, because source archives do not contain `WindPark.exe`).
2. Right-click the ZIP file and select **Extract All...** into a dedicated folder (for example, `C:\Games\WindPark\`). Do not launch WindPark from inside the ZIP preview window, and keep the bundled `data\` folder next to `WindPark.exe`.
3. Open the extracted folder and double-click **`WindPark.exe`** to launch.
4. *(Optional)* Double-click **`Create-Desktop-Shortcut.cmd`** once after extracting to add a **WindPark** shortcut on your Windows Desktop.

### Missing `WindPark.exe` After Extracting?
- Confirm you downloaded **`WindPark-v<version>-win-x64.zip`** from **Assets** rather than `Source code (zip)` or `Code -> Download ZIP`.
- Because early playtest builds ship unsigned, check your antivirus quarantine history if a local security scanner removed `WindPark.exe` on extraction, and verify the SHA-256 hash against `RELEASE-MANIFEST.txt`.

### Windows SmartScreen Notice (Unsigned Playtest Builds)
Early playtest builds ship unsigned. If Windows Defender SmartScreen shows *"Windows protected your PC"*:
1. Click **More info**.
2. Click **Run anyway**.

### Verification and Upgrading
- Every GitHub Release includes **`RELEASE-MANIFEST.txt`** (file sizes and SHA-256 hashes), **`SHA256SUMS.txt`**, and a GitHub SLSA Build Provenance bundle (`*.sigstore.json`) so you can verify your download before running it.
- Career saves, rolling logs, custom audio, and settings live separately under `%LOCALAPPDATA%\WindPark\`, so extracting a newer release ZIP preserves your existing careers automatically.

---

## 2. First-Shift Tips and Keyboard Shortcuts

- **Follow the built-in spotlight walkthroughs.** WindPark opens short interactive walkthroughs the first time you visit the main console or major sub-panels. You can skip, disable, or reset walkthroughs anytime under **MENU -> Settings... -> Plant & Career**.
- **Open the Control-Room Quick Reference anytime.** Press **`F1`** (or click **`?`** in the top bar) to review operating procedures, Lock-Out / Tag-Out (LOTO) rules, and keyboard shortcuts.
- **Control shift speed and alarm audio.** Press **`Spacebar`** to pause or resume, **`1`** through **`4`** to switch between `1X`, `10X`, `50X`, and `100X` speed (speed drops automatically to `1X` on Warning or higher alarms), **`F9`** to silence active alarm horns, and **`Ctrl+M`** to mute or restore alarm audio.
- **Use control-room shortcuts.** Press **`Ctrl+D`** for the Dispatch Console and **`Ctrl+S`** to save your active career slot immediately.
- **Inspect dashboards, finances, and preferences.** Click any Plant-Wide Operations KPI card (or **Dashboards...**) for Generation, BESS, Market, and P&L charts, click **Cash Balance** for the Financial Ledger, or open **MENU -> Settings...** to rename your wind power plant, adjust autosave intervals, and customize alarm audio.

---

## 3. Enabling Playtester Debug and Test Mode (Optional)

To trigger specific operational scenarios or inspect UI element IDs for bug reports, enable **Debug and Test mode** directly inside WindPark (no command-line flags required):

1. Click **`MENU`** (top-left of the console or from the main menu) and open **`Settings...`**.
2. Select **`Plant & Career`** in the left sidebar.
3. Under **Debug and Test Mode**, check **`Enable Debug and Test mode`**.

The setting applies immediately and saves automatically, adding two controls in the **lower-right corner of the main window**:
- **Debug Controls (`Debug...`):** Open the debug panel to trigger or clear weather fronts, high winds, flooding, security incidents, equipment faults, compliance windows, or grid outages, and export diagnostic reports.
- **UI Overlay Tooltips (`Debug Tags`):** Toggle `[WP-...]` element ID tooltips on or off so hovering over any panel, button, or table column shows its exact identifier (such as `[WP-SCADA-SENSORS-GRID]`) for bug reports.

---

## 4. Exporting Offline Diagnostic Bundles and Crash Logs

WindPark runs 100% offline with zero telemetry and never uploads logs automatically. To create a sanitized `.zip` diagnostic bundle:

- **While WindPark is running:** Open **`MENU -> Settings... -> Plant & Career`** (or press **`F1`** / click **`?`**) and click **`Export Diagnostic Bundle...`**. Optionally check **`Include active career save slot`** before exporting. WindPark writes bounded rolling logs, crash reports, settings, and non-PII system metadata into a `.zip` and opens its folder in Explorer.
- **If WindPark crashes or will not launch:** Open your extracted WindPark folder, right-click **`Collect-WindParkDiagnostics.ps1`**, and select **Run with PowerShell** (or run `powershell -ExecutionPolicy Bypass -File .\Collect-WindParkDiagnostics.ps1 -IncludeSaves` to include save slots). This creates a sanitized `WindPark-Diagnostics-<timestamp>.zip` on your Desktop.

### Automatic Privacy Scrubbing
Before creating any diagnostic bundle or crash log, WindPark automatically replaces local Windows profile paths (`C:\Users\<name>`), usernames, and machine names with generic placeholders (`%USERPROFILE%`, `<USER>`, `<HOST>`). All local files remain strictly under `%LOCALAPPDATA%\WindPark\` (`saves\`, `logs\`, `diagnostics\`, `audio\`, and `user-settings.json`).

---

## 5. Reporting Bugs and Sharing Feedback

- **GitHub Issues (Primary):** Open a report at **[`https://github.com/WindParkSim/WindPark/issues`](https://github.com/WindParkSim/WindPark/issues)** and drag and drop your `WindPark-Diagnostics-*.zip` into the issue box.
- **Email (No GitHub Account Required):** Send your bug report, screenshots, and diagnostic `.zip` bundle to **`maintainers@windparksim.com`**.

Helpful details to include:
- Your offline diagnostic `.zip` bundle (from **Export Diagnostic Bundle...** or **`Collect-WindParkDiagnostics.ps1`**).
- What happened versus what you expected (version, map name, approximate in-game day/time, and speed setting).
- Screenshots or `[WP-...]` Debug Tag IDs if reporting a layout or control issue.
- Realism suggestions and feature ideas (real-world wind power plant, SCADA, electrical, and safety feedback is always welcome).

*(To report a security vulnerability privately rather than a gameplay bug, follow [`SECURITY.md`](../../SECURITY.md).)*

---

## 6. Running From Source (Optional)

1. Install **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** and **[Git](https://git-scm.com/downloads)** on Windows 11 (64-bit).
2. Clone and launch from **Windows Terminal** or **PowerShell**:

```powershell
git clone https://github.com/WindParkSim/WindPark.git
cd WindPark
dotnet run -c Release --project src/app/WindPark.App.csproj
```

Common startup flags (passed after `--`):
- `--debug-ui` / `--no-debug-ui`: Force Debug and Test mode on or off at startup.
- `--clean-start`: Reset local `%LOCALAPPDATA%\WindPark\` saves and settings for a fresh test run.
- `--fixed-screen-size=1600x900`: Force a centered window size on ultrawide or multi-monitor setups.

For automated headless verification against catalog playtest procedures (`--playtest [filter]`), stress benchmarks, and the complete list of developer flags and build/test commands, see [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md).
