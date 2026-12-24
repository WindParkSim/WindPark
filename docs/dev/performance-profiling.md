# WindPark Performance Profiling & Benchmark Runbook

WindPark includes an offline, developer-only profiling harness (`tools/Profile-WindPark.ps1` + `tools/perf/analyze_perf.py`) built on Microsoft's official `.NET` CLI diagnostics (`dotnet-trace`, `dotnet-counters`, `dotnet-gcdump`).

Every capture writes compact, path-sanitized, agent-ready **`summary.md`** and **`report.json`** artifacts under gitignored `dist/perf-reports/<timestamp>_<label>/` while keeping raw `.nettrace`, `.speedscope.json`, and optional `.gcdump` files for optional deep inspection in **PerfView**, **Visual Studio**, or **Speedscope**.

Back to the developer hub: [`docs/dev/README.md`](README.md) · CLI flags & scripts: [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md).

---

## 1. One-Time Prerequisites

Install Microsoft's official diagnostic CLIs once (or pass `-InstallTools` on your first run):

```powershell
dotnet tool install -g dotnet-trace
dotnet tool install -g dotnet-counters
dotnet tool install -g dotnet-gcdump
```

*(The script auto-discovers `%USERPROFILE%\.dotnet\tools` even if your current terminal has not refreshed `PATH`.)*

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

### B. Repeatable Automated Stress Benchmarks (`1x` or True Sustained `100x`)
`-Mode Stress` launches a Release build with `--stress-test` (48 turbines, 2,638 sensors, 420 controllers, speed-locked without warning/critical auto-slowdown), captures CPU stacks + runtime counters + `StressTestProfiler` UI frame percentiles, and exits cleanly:

```powershell
# 30 FPS Mimic animation baseline at 1x speed (15s)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 1 -Mimic -DurationSeconds 15 -Label "mimic-1x-before"

# True sustained 100x Mimic + full simulation stress test (20s)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 100 -Mimic -DurationSeconds 20 -Label "mimic-100x-before"
```

*(Pass `-NoBuild` on back-to-back runs if you have not modified code.)*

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
| `-Speed` / `-Mimic` | `100` / off | Stress-test speed (`1`, `10`, `50`, `100`) and `--stress-mimic` tab selection. |
| `-IncludeMemory` | off | Captures an end-of-run `dotnet-gcdump` heap snapshot (`mem.gcdump` + `mem.gcdump.txt`). |
| `-MemoryDiff` | off | Captures before and after `dotnet-gcdump` snapshots and reports top growing retained types. |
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
$env:Path = "$env:USERPROFILE\.dotnet\tools;$env:Path"
$wpPid = (Get-Process -Name WindPark | Select-Object -First 1).Id

dotnet-counters monitor --process-id $wpPid --refresh-interval 1
dotnet-trace collect --process-id $wpPid --duration 00:00:00:25 --format speedscope -o dist/perf-trial/cpu.nettrace
dotnet-gcdump collect -p $wpPid -o dist/perf-trial/mem.gcdump
dotnet-gcdump report dist/perf-trial/mem.gcdump | Select-Object -First 35
```
