# WindPark — Performance Profiling & Benchmark Runbook

WindPark includes a durable, offline, developer-only profiling harness (`tools/Profile-WindPark.ps1` + `tools/perf/analyze_perf.py`) built on Microsoft's official `.NET` CLI diagnostics (`dotnet-trace`, `dotnet-counters`, `dotnet-gcdump`).

Every capture writes compact, PII-sanitized, agent-ready **`summary.md`** and **`report.json`** artifacts under gitignored `dist/perf-reports/<timestamp>_<label>/` while preserving raw `.nettrace`, `.speedscope.json`, and `.gcdump` files for optional deep inspection in **PerfView**, **Visual Studio**, or **Speedscope**.

---

## 1. One-Time Prerequisites

Install Microsoft's official diagnostic CLIs once (or pass `-InstallTools` on your first run):

```powershell
dotnet tool install -g dotnet-trace
dotnet tool install -g dotnet-counters
dotnet tool install -g dotnet-gcdump
```

*(The script auto-discovers `%USERPROFILE%\.dotnet\tools` even if your current terminal hasn't refreshed `PATH`.)*

---

## 2. Common Profiling Workflows

### A. Manual Live-Attach Sequence (Adjustable `-DurationSeconds`)
Use `-Mode Attach` with `-DurationSeconds` sized to whatever time you need to manually click through a UI/gameplay sequence, and `-WaitForEnter` so the clock doesn't start until you're ready:

```powershell
# Example: 45-second manual sequence on an already-running WindPark instance
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Attach `
  -DurationSeconds 45 `
  -WaitForEnter `
  -Label "manual-mimic-fleet-park" `
  -Note "Opened Plant Mimic + Sensors tab, ran Fleet Spin-Down and Feeder toggle"
```

### B. Repeatable Automated Stress Benchmarks (`1x` or True Sustained `100x`)
`-Mode Stress` launches a Release build with `--stress-test` (48 turbines, 2,638 sensors, 420 controllers, **speed-locked without warning/critical auto-slowdown** so `100x` sustains ~8.5–9.5 ticks/sec), captures CPU stacks + counters + `StressTestProfiler` UI frame percentiles, and closes cleanly:

```powershell
# Pure 30 FPS Mimic animation baseline at 1x speed (15s)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 1 -Mimic -DurationSeconds 15 -Label "mimic-1x-before"

# True sustained 100x Mimic + full simulation stress test (20s)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 100 -Mimic -DurationSeconds 20 -Label "mimic-100x-before"
```

*(Pass `-NoBuild` on back-to-back runs if you haven't modified code.)*

### C. Managed Memory & Leak Investigation (`-IncludeMemory` / `-MemoryDiff`)
Capture a before-and-after `dotnet-gcdump` pair across a manual or automated sequence (for example, opening and closing several operational consoles repeatedly):

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Attach `
  -DurationSeconds 60 `
  -MemoryDiff `
  -WaitForEnter `
  -Label "console-leak-check" `
  -Note "Opened and closed Turbine Detail, Sensor Detail, Mimic, and Construction 5x"
```

### D. Before vs. After Optimization Comparison (`-Mode Compare`)
Verify whether an optimization actually reduced CPU, allocation rate, GC pauses, or UI-thread hotspots:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Compare `
  -Before "dist/perf-reports/20261222-211000_mimic-100x-before" `
  -After  "dist/perf-reports/20261222-212000_mimic-100x-after"
```

---

## 3. Handing Results to an AI Agent

Point an agent straight at the generated `summary.md` (typically 3–8 KB, pre-filtered of idle thread waits like `GetMessageW` / `WaitForSignal` and sanitized of local user paths):

> *"Inspect `dist/perf-reports/<folder>/summary.md`, identify the top CPU/allocation/UI bottlenecks, and propose targeted optimizations."*

For visual flamegraphs, drag `trace.speedscope.json` onto https://www.speedscope.app/ (runs locally in your browser with zero upload) and open the **Left Heavy** tab, or open `trace.nettrace` / `*.gcdump` directly in **PerfView** or **Visual Studio**.

---

## 4. Key Parameters Reference (`tools/Profile-WindPark.ps1`)

| Parameter | Default | Purpose |
| :--- | :---: | :--- |
| `-Mode` | `Attach` | `Attach` (live PID), `Launch` (build & launch custom), `Stress` (48-turbine speed-locked benchmark), or `Compare` (diff two runs). |
| `-DurationSeconds` | `25` | Capture window length (`5`–`3600` seconds). Increase when manually executing longer sequences. |
| `-WaitForEnter` | off | Pauses before starting the capture timer so you can position windows/saves first. |
| `-WarmupSeconds` | `5` | Startup settle wait for `Launch`/`Stress` when `-WaitForEnter` is not set. |
| `-Speed` / `-Mimic` | `100` / off | Stress-test speed (`1`, `10`, `50`, `100`) and `--stress-mimic` tab auto-selection. |
| `-IncludeMemory` | off | Captures an end-of-run `dotnet-gcdump` heap snapshot. |
| `-MemoryDiff` | off | Captures both before and after `dotnet-gcdump` snapshots and reports top growing retained types. |
| `-Label` / `-Note` | auto / `""` | Run folder label and developer scenario description stamped into `summary.md` and `report.json`. |
| `-DiscardRaw` | off | Deletes raw `.nettrace` and `.gcdump` binaries after `summary.md` / `report.json` generation. |
| `-NoBuild` / `-KeepOpen` | off | Skips `dotnet build` or leaves launched WindPark open after capture completes. |

---

## 5. Testing the Analyzer

```powershell
uv run python -m unittest discover -s tests/perf -v
```
