# WindPark — Developer Tools, Startup Flags & Workflow Tips

Quick-reference guide to every developer script, CLI startup flag, profiling command, test command, and Windows PowerShell tip in the WindPark repository.

---

## 1. Daily Quick-Start Cheatsheet

```powershell
# Run a fresh Release build of WindPark
dotnet run -c Release --project src/app/WindPark.App.csproj

# Launch 48-turbine stress test directly on the Plant & Grid Mimic at 1x or true sustained 100x
dotnet run -c Release --project src/app/WindPark.App.csproj -- --stress-test --speed 1 --stress-mimic
dotnet run -c Release --project src/app/WindPark.App.csproj -- --stress-test --speed 100 --stress-mimic

# Profile a live WindPark session while performing a manual sequence (adjust -DurationSeconds as needed)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Attach -DurationSeconds 45 -WaitForEnter `
  -Label "manual-check" -Note "Describe what you tested"

# Run a repeatable 20s 48-turbine 100x Mimic benchmark (auto-builds, launches, captures, closes)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Stress -Speed 100 -Mimic -DurationSeconds 20 -Label "mimic-100x-baseline"

# Compare Before vs. After benchmark folders
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Compare -Before "dist/perf-reports/<before>" -After "dist/perf-reports/<after>"
```

---

## 2. `WindPark.exe` Startup CLI Flags & Environment Variables

Defined in `src/adapters/Session/LaunchOptions.cs` and handled in `src/app/App.xaml.cs`.  
When invoking through `dotnet run`, always place `--` before WindPark flags:

```powershell
dotnet run -c Release --project src/app/WindPark.App.csproj -- <flags>
```

### Debug, Reset & Window Layout Flags

| Flag / Alias | Env Var Equivalent | Effect |
| :--- | :--- | :--- |
| `--debug-ui`, `--debug-tags`, `--debug`, `-d` | `WINDPARK_DEBUG_UI=1` | Enables `[WP-...]` debug element ID tooltips and Developer & Debug controls. |
| `--no-debug-ui`, `--no-debug-tags` | — | Explicitly suppresses debug UI mode (overrides saved user settings). |
| `--clean-start`, `--start-clean` | `WINDPARK_CLEAN_START=1` | Purges local `%LOCALAPPDATA%\WindPark\` saves/settings/logs on startup to test fresh first-run onboarding and welcome alarm (ignored in `--demo-mode`). |
| `--no-clean-start`, `--no-start-clean` | — | Cancels a prior `--clean-start` flag. |
| `--fixed-screen-size=WxH` (or `--fixed-screen-size WxH`) | — | Locks initial window size (e.g., `1920x1080` or `1600x900`) without overwriting persisted window bounds on close. |

### Stress-Test & Benchmark Flags (Developer-Only)

| Flag | Default | Effect |
| :--- | :---: | :--- |
| `--stress-test` | off | Bypasses startup menus/autosave and boots the peak-scale 48-turbine Nebraska scenario (8 MV feeders, 420+ controllers, 2,560+ sensors, Tier-4 substation, full BESS, 16 crews, `$1T` cash, active storm weather, work orders, 25 custom `USR-*` alerts, Chaos holds bypassed). Exports `StressTestProfiler` JSON/CSV reports on window close. **Locks requested speed** (`disableAutoSlowdownOnAlert: true`) so `WARNING`/`CRITICAL` alarms do not auto-reset to `1x` during benchmarks. |
| `--speed <1\|10\|50\|100>` | `100` | Sets initial simulation speed multiplier for `--stress-test` (clamped to `1`, `10`, `50`, or `100`). |
| `--stress-mimic` | off | Auto-selects the **Plant & Grid Mimic** tab (`WP_MAP_TAB_PLANT_DIAGRAM`) immediately on `--stress-test` startup. |
| `--seed <ulong>` | `57048` | Deterministic PRNG seed override for `--stress-test`. |
| `--out <dir>` | `dist/stress-reports` | Output folder for `StressTestProfiler` JSON/CSV reports (or screenshot output when capturing screenshots). |
| `--ticks <10..100000>` | `1440` | Tick count used by `WindPark.Headless --stress-test`. |

### Demo Save & Automated Screenshot Capture Flags

| Flag | Default | Effect |
| :--- | :---: | :--- |
| `--demo-mode --save <path>` | — | Opens a read-only demo save file directly without modifying player saves or showing debug tags unless `--debug-ui` is also passed. |
| `--capture-screenshots` | off | Runs automated WPF screenshot capture harness (implies `--demo-mode`, suppresses walkthroughs & audio). |
| `--manifest <path>` | `tools/demo-screenshots/manifests` | Screenshot manifest file or folder. |
| `--saves-dir <dir>` | `dist/demo-saves` | Directory of deterministic demo saves used by the screenshot harness. |
| `--only <filter>` | all | Runs only screenshot targets matching `<filter>`. |
| `--scale <1\|2>` / `--dpi <N>` | `1` | Screenshot capture scale factor (`--dpi >= 144` selects `2`). |
| `--list-targets` | off | Lists all supported screenshot dialog keys and discovered `WP_*` element names on `MainWindow`, then exits. |

---

## 3. `WindPark.Headless` CLI Modes

Run headless simulation, stress benchmarks, or deterministic demo-save generation without opening WPF:

```powershell
# Quick headless run: <ticks> <seed> <mapId>
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- 60 12345 texas-high-plains

# Headless 48-turbine stress benchmark (writes JSON/CSV to dist/stress-reports/)
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- --stress-test --ticks 1440 --seed 57048 --out dist/stress-reports

# Generate deterministic demo saves from tools/demo-screenshots/scenarios/
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- --generate-demo-saves --out dist/demo-saves
```

---

## 4. Performance Profiling & Benchmark Harness

Full runbook: [docs/dev/performance-profiling.md](performance-profiling.md).

### One-Time `.NET` Diagnostics Setup

```powershell
dotnet tool install -g dotnet-trace
dotnet tool install -g dotnet-counters
dotnet tool install -g dotnet-gcdump
```

*(You can also pass `-InstallTools` to `tools/Profile-WindPark.ps1` to auto-install missing tools.)*

### `tools/Profile-WindPark.ps1` Modes & Key Options

| Option | Default | Description |
| :--- | :---: | :--- |
| `-Mode` | `Attach` | `Attach` (live running `WindPark` PID), `Launch` (build & launch with `-AppArgs`), `Stress` (48-turbine speed-locked benchmark), or `Compare` (diff two runs). |
| `-DurationSeconds` | `25` | Capture length (`5`–`3600` seconds). Increase when manually walking through a longer UI or gameplay sequence. |
| `-WaitForEnter` | off | Pauses before starting the capture timer so you can load a save or arrange windows first. |
| `-WarmupSeconds` | `5` | Startup hydration delay for `Launch`/`Stress` when `-WaitForEnter` is off. |
| `-TargetPid` | auto | Explicit PID for `-Mode Attach` (auto-discovers running `WindPark` process when omitted). |
| `-Speed` / `-Mimic` | `100` / off | Stress-test speed (`1`, `10`, `50`, `100`) and `--stress-mimic` tab switch. |
| `-IncludeMemory` | off | Captures an end-of-run `dotnet-gcdump` managed heap snapshot (`mem.gcdump` + `mem.gcdump.txt`). |
| `-MemoryDiff` | off | Captures both before and after `dotnet-gcdump` snapshots across the capture window and reports top growing retained types. |
| `-Label` / `-Note` | auto / `""` | Friendly run label and developer scenario description stamped into `summary.md` and `report.json`. |
| `-NoBuild` / `-KeepOpen` | off | Skip `dotnet build` or keep launched `WindPark.exe` open after capture finishes. |
| `-DiscardRaw` | off | Prune bulky `.nettrace` and `.gcdump` binaries after generating `summary.md` and `report.json`. |
| `-Before` / `-After` / `-CompareOut` | — | Inputs and optional output file path for `-Mode Compare`. |

### Standalone Analyzer CLI (`tools/perf/analyze_perf.py`)

```powershell
# Re-analyze any existing capture directory
uv run tools/perf/analyze_perf.py analyze --dir dist/perf-reports/<folder> --duration 25 --label "recheck"

# Compare two report.json files or capture directories
uv run tools/perf/analyze_perf.py compare --before dist/perf-reports/<before> --after dist/perf-reports/<after> --out dist/perf-reports/diff.md
```

### Viewing Captures & Working With AI Agents
- **AI Agent Analysis:** Point an agent directly at `dist/perf-reports/<folder>/summary.md` (~3–8 KB, PII/path-sanitized, idle wait stacks filtered, includes automated triage signals).
- **Interactive Flamegraph (Local, Zero Upload):** Drag `trace.speedscope.json` onto https://www.speedscope.app/ and open the **Left Heavy** tab.
- **Deep Windows Inspection:** Open `trace.nettrace` or `*.gcdump` directly in **PerfView** or **Visual Studio**.

### Ad-Hoc Manual CLI One-Liners (If Running Tools Directly)

```powershell
$env:Path = "$env:USERPROFILE\.dotnet\tools;$env:Path"
$wpPid = (Get-Process -Name WindPark | Select-Object -First 1).Id

# Live 1-second CPU / GC / Heap monitor (press q to stop)
dotnet-counters monitor --process-id $wpPid --refresh-interval 1

# 25-second CPU trace (note 4-part dd:hh:mm:ss duration format)
dotnet-trace collect --process-id $wpPid --duration 00:00:00:25 --format speedscope -o dist/perf-trial/cpu.nettrace

# Instant managed heap summary
dotnet-gcdump collect -p $wpPid -o dist/perf-trial/mem.gcdump
dotnet-gcdump report dist/perf-trial/mem.gcdump | Select-Object -First 35
```

---

## 5. Repository Tooling Reference (`tools/`)

| Tool | Purpose | Common Invocation |
| :--- | :--- | :--- |
| `tools/Profile-WindPark.ps1` | Live & stress performance profiling harness | `powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 100 -Mimic -DurationSeconds 20` |
| `tools/perf/analyze_perf.py` | Trace, counter, gcdump & stress report analyzer/diff | `uv run tools/perf/analyze_perf.py compare --before <dirA> --after <dirB>` |
| `tools/backlog/backlog.py` | Modular backlog CLI (`BACKLOG.md` + `docs/backlog/`) | `uv run tools/backlog/backlog.py list --status Planned --no-hold` |
| `tools/schema-validator/validate.py` | Validates JSON schemas, presets, catalog parity, Chaos Firewall & `CODEBASE_MAP.md` | `uv run tools/schema-validator/validate.py` |
| `tools/catalog-generator/generate_presets.py` | Regenerates `data/` JSON presets from Markdown catalogs in `docs/catalog/` | `uv run tools/catalog-generator/generate_presets.py` |
| `tools/capture-screenshots.ps1` | Generates demo saves and captures release/promo/help screenshots | `powershell -ExecutionPolicy Bypass -File .\tools\capture-screenshots.ps1` |
| `tools/Collect-WindParkDiagnostics.ps1` | Offline player diagnostic ZIP collector (shipped in releases) | `powershell -ExecutionPolicy Bypass -File .\tools\Collect-WindParkDiagnostics.ps1` |
| `tools/publish-release.ps1` | Audited minimal Windows 11 release packager (Portable ZIP / SteamPipe) | `powershell -ExecutionPolicy Bypass -File .\tools\publish-release.ps1 -DryRun` |

---

## 6. Build, Test & Pre-Commit Verification Commands

### Fast Targeted Inner Loop

```powershell
dotnet test tests/WindPark.Tests.csproj --no-restore --nologo -v minimal --filter "FullyQualifiedName~<TestClass>"
dotnet test tests/WindPark.UI.Tests/WindPark.UI.Tests.csproj --no-restore --nologo -v minimal --filter "FullyQualifiedName~<TestClass>"
```

### Full Pre-Commit Verification Gate

```powershell
uv run tools/schema-validator/validate.py
uv run tools/backlog/backlog.py validate
uv run python -m unittest discover -s tests/backlog -v
uv run python -m unittest discover -s tests/perf -v
dotnet build WindPark.sln -c Release --nologo
dotnet test WindPark.sln --no-build -c Release --nologo -v minimal
```

---

## 7. Practical Tips & Windows PowerShell Gotchas

1. **Always profile `Release` builds:** `Debug` builds disable JIT optimizations and distort CPU/allocation numbers dramatically.
2. **Process name is `WindPark`, not `WindPark.App`:** `src/app/WindPark.App.csproj` sets `<AssemblyName>WindPark</AssemblyName>`, so use `Get-Process -Name WindPark`.
3. **PowerShell execution policy:** On systems with restricted script execution, invoke `.ps1` tools via `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\<script>.ps1 ...`.
4. **Refresh `.dotnet\tools` PATH after first tool install:** Existing VS Code terminals won't see global `.NET` tools until you run `$env:Path = "$env:USERPROFILE\.dotnet\tools;$env:Path"` or open a new terminal (`Profile-WindPark.ps1` handles this automatically).
5. **Avoid reserved PowerShell variable names:** Never name custom variables `$pid`, `$args`, `$host`, or `$input` in PowerShell scripts — use `$wpPid` or `$cliArgs`.
6. **Close running `WindPark.exe` before building `Release`:** An open `WindPark.exe` locks DLLs in `src\app\bin\Release\net10.0-windows\` and causes MSBuild copy retries.
7. **`dotnet-trace` duration format:** `--duration` requires 4 fields (`dd:hh:mm:ss`, e.g., `00:00:00:30` for 30 seconds).
8. **Stress-test speed vs. normal gameplay:** In normal gameplay, any SCADA `WARNING` or `CRITICAL` alarm automatically resets speed to `1x` for operator safety. In `--stress-test` mode, auto-slowdown is intentionally suppressed so `100x` benchmarks measure true sustained load.
9. **Clean git working tree & release isolation:** All `dist/perf-reports/`, `dist/perf-trial/`, and `dist/stress-reports/` outputs are gitignored, and `tools/publish-release.ps1` uses a strict runtime allowlist so developer profiling scripts and docs never ship in player release ZIPs.
10. **Local app data location:** Saves, user settings, and offline crash/debug logs live strictly under `%LOCALAPPDATA%\WindPark\`.
