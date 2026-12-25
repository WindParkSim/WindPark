# WindPark Performance Profiling & Benchmark Runbook

WindPark includes an offline, developer-only profiling harness (`tools/Profile-WindPark.ps1` + `tools/perf/analyze_perf.py`) built on Microsoft's official `.NET` CLI diagnostics (`dotnet-trace`, `dotnet-counters`, `dotnet-gcdump`, pinned in `.config/dotnet-tools.json`) paired with WindPark's zero-overhead-when-inactive **`WindPark-Perf`** `EventSource` (`src/contracts/Diagnostics/WindParkPerfEventSource.cs`).

Every capture writes compact, path-sanitized, agent-ready **`summary.md`** and **`report.json`** artifacts under gitignored `dist/perf-reports/<timestamp>_<label>/` while keeping raw `.nettrace`, `.speedscope.json`, and optional `.gcdump` files for optional deep inspection in **PerfView**, **Visual Studio**, or **Speedscope**.

Back to the developer hub: [`docs/dev/README.md`](README.md) · CLI flags & scripts: [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md).

---

## 1. Prerequisites (Pinned Local Manifest)

The official diagnostic CLIs (`dotnet-trace`, `dotnet-counters`, `dotnet-gcdump`) are pinned in repo-local `.config/dotnet-tools.json` with zero global machine pollution. `tools/Profile-WindPark.ps1` restores them automatically on first run (or you can run once manually):

```powershell
dotnet tool restore
```

*(If offline without a local tool cache, `Profile-WindPark.ps1` also falls back to `%USERPROFILE%\.dotnet\tools` automatically.)*

---

## 2. Common Profiling Workflows

### A. Manual Live-Attach Sequence
Use `-Mode Attach` with `-DurationSeconds` sized to your manual UI/gameplay sequence and `-WaitForEnter` so the clock starts when you are ready:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Attach `
  -DurationSeconds 45 `
  -WaitForEnter `
  -Label "manual-mimic-fleet-park" `
  -Note "Opened Plant Mimic + Sensors tab, ran Fleet Spin-Down and Feeder toggle"
```

### B. Repeatable Automated Stress Benchmarks (`Phased` Ultra-Hard or `Steady`)
`-Mode Stress` launches a Release build with `--stress-test` (48 turbines, 2,600+ sensors, 420+ controllers, speed-locked without warning/critical auto-slowdown). By default (`-StressProfile Phased`), it runs the 6-phase ultra-hard harness (fleet feathering/policies, all-sensor Watchlist + 72 calibrated `USR-*` rules, 12-unit `PLC_COMMS_LOSS` + reboot recovery, weather/BESS/16-crew saturation, in-memory save serialization + `SensorHistoryStore` sweeps, continuous 11-console & 2,600+ row filter churn, and a `PLANT_EMERGENCY_STOP` finale), captures before/after `dotnet-gcdump` snapshots for automatic child-window leak detection, and writes `summary.md` + `report.json`:

```powershell
# Default ultra-hard 6-phase stress test at 100x with automatic before/after window-leak check (30s)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 100 -DurationSeconds 30 -Label "phased-100x-baseline"

# Steady 30 FPS Mimic animation baseline at 1x speed (skipping gcdump for fast iteration)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -StressProfile Steady -Speed 1 -Mimic -NoMemoryDiff -DurationSeconds 15 -Label "mimic-1x-steady"
```

*(Pass `-NoBuild` on back-to-back runs if you have not modified code.)*

### B2. Reproducible Real Save-Slot Benchmark (`-Mode Launch -LoadSlot`)
Launch directly into any existing local career save slot hands-free (bypassing `GameMenuWindow` in read-only benchmark mode so repeated captures never overwrite the save slot):

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Launch -LoadSlot slot-1 -Speed 50 -DurationSeconds 25 -Label "slot1-50x-before"
```

### C. Managed Memory & Leak Investigation (`-IncludeMemory` / `-MemoryDiff`)
Capture a before-and-after `dotnet-gcdump` pair across a manual or automated sequence:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Attach `
  -DurationSeconds 60 `
  -MemoryDiff `
  -WaitForEnter `
  -Label "console-leak-check" `
  -Note "Opened and closed Turbine Detail, Sensor Detail, Mimic, and Construction 5x"
```

### D. Before vs. After Comparison (`-Mode Compare`)
Verify whether a change reduced CPU, allocation rate, GC pauses, or UI-thread hotspots:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Compare `
  -Before "dist/perf-reports/20261222-211000_mimic-100x-before" `
  -After  "dist/perf-reports/20261222-212000_mimic-100x-after"
```

---

## 3. Viewing Results & Agent Handoff

- **AI Agent Analysis:** Point an agent at `dist/perf-reports/<folder>/summary.md` (3-8 KB, idle wait stacks filtered, local user paths scrubbed, includes automated triage signals).
- **Interactive Flamegraph (Local, Zero Upload):** Drag `trace.speedscope.json` onto https://www.speedscope.app/ and open the **Left Heavy** tab.
- **Deep Windows Inspection:** Open `trace.nettrace` or `*.gcdump` in **PerfView** or **Visual Studio**.

---

## 4. Parameter Reference (`tools/Profile-WindPark.ps1`)

| Parameter | Default | Purpose |
| :--- | :---: | :--- |
| `-Mode` | `Attach` | `Attach` (live PID), `Launch` (build & launch with `-AppArgs`), `Stress` (48-turbine speed-locked benchmark), or `Compare` (diff two runs). |
| `-DurationSeconds` | `25` | Capture window length (`5`–`3600` seconds). |
| `-WaitForEnter` | off | Pauses before starting the capture timer so you can load a save or arrange windows first. |
| `-WarmupSeconds` | `5` | Startup settle wait for `Launch`/`Stress` when `-WaitForEnter` is off. |
| `-TargetPid` | auto | Explicit PID for `-Mode Attach` (auto-discovers running `WindPark` process when omitted). |
| `-Speed` / `-Mimic` | `100` / off | Simulation speed (`1`, `10`, `50`, `100`) and `--stress-mimic` tab selection (`Stress` and `Launch` modes). |
| `-StressProfile` | `Phased` | `Phased` (default 6-phase ultra-hard harness with all-sensor Watchlist, UI/console churn & plant emergency finale) or `Steady` (steady-state benchmark). |
| `-LoadSlot` | `""` | Dev-only save slot ID (e.g., `slot-1` or `1`) for `-Mode Launch`; passes `--load-slot=<id>` in read-only mode so repeated benchmarks never mutate the save file. |
| `-IncludeMemory` | off | Captures an end-of-run `dotnet-gcdump` heap snapshot (`mem.gcdump` + `mem.gcdump.txt`). |
| `-MemoryDiff` / `-NoMemoryDiff` | auto in `Stress` | Captures before and after `dotnet-gcdump` snapshots, reports top growing retained types, and runs the automatic `WindPark.UI.*Window` leak check. `-Mode Stress` enables this automatically unless `-NoMemoryDiff` is passed. |
| `-Label` / `-Note` | auto / `""` | Run folder label and scenario note stamped into `summary.md` and `report.json`. |
| `-DiscardRaw` | off | Deletes raw `.nettrace` and `.gcdump` binaries after generating `summary.md` and `report.json`. |
| `-NoBuild` / `-KeepOpen` | off | Skips `dotnet build` or leaves launched `WindPark.exe` open after capture finishes. |
| `-Before` / `-After` / `-CompareOut` | — | Inputs and optional Markdown output path for `-Mode Compare`. |

---

## 5. Standalone Analyzer & Ad-Hoc CLI Commands

```powershell
# Re-analyze an existing capture directory
uv run tools/perf/analyze_perf.py analyze --dir dist/perf-reports/<folder> --duration 25 --label "recheck"

# Compare two capture directories directly
uv run tools/perf/analyze_perf.py compare --before dist/perf-reports/<before> --after dist/perf-reports/<after> --out dist/perf-reports/diff.md

# Run analyzer unit tests
uv run python -m unittest discover -s tests/perf -v
```

Ad-hoc `.NET` diagnostic one-liners:

```powershell
$wpPid = (Get-Process -Name WindPark | Select-Object -First 1).Id

dotnet tool run dotnet-counters -- monitor --process-id $wpPid --counters System.Runtime,WindPark-Perf --refresh-interval 1
dotnet tool run dotnet-trace -- collect --process-id $wpPid --duration 00:00:00:25 --format speedscope -o dist/perf-trial/cpu.nettrace
dotnet tool run dotnet-gcdump -- collect -p $wpPid -o dist/perf-trial/mem.gcdump
dotnet tool run dotnet-gcdump -- report dist/perf-trial/mem.gcdump | Select-Object -First 35
```

### In-App `WindPark-Perf` Counters
When unattached, `WindParkPerfEventSource` does zero work and zero allocations (`IsProfilingActive` is a single boolean check). When `dotnet-counters` attaches over EventPipe (no restart required), it automatically activates:
- **Timing buckets (`EventCounter`, ms):** `tick-total-ms`, `engine-weather-ms`, `engine-chaos-ms`, `engine-turbine-ms`, `engine-work-ms`, `engine-plant-ms`, `snapshot-project-ms`, `sensor-builder-ms`, `timer-main-diagram-ms`, `timer-mimic-anim-ms`, `timer-audio-cadence-ms`, `ui-render-frame-ms`, `ui-dispatcher-lag-ms`, `ui-refresh-main-ms`, `ui-refresh-mimic-ms`, `ui-refresh-turbine-detail-ms`, `ui-refresh-sensor-detail-ms`, `ui-refresh-other-consoles-ms`.
- **Session & ring-buffer gauges (`PollingCounter`):** `sim-speed-multiplier`, `sim-paused`, `sim-tick`, `active-turbines`, `active-sensors`, `active-controllers`, `active-alarms`, `open-work-orders`, `open-console-windows`, `historian-samples`, `oplog-entries`.
