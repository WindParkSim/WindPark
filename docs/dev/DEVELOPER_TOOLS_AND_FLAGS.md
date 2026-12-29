# WindPark Developer Tools, CLI Flags & Verification Commands

Canonical reference for WindPark startup flags, headless CLI modes, repository scripts under `tools/`, build/test verification commands, and Windows PowerShell gotchas.

Back to the developer hub: [`docs/dev/README.md`](README.md).

---

## 1. Daily Quick-Start Cheatsheet

```powershell
# Launch a Release build from source
dotnet run -c Release --project src/app/WindPark.App.csproj

# Launch with Debug UI and clean local app data
dotnet run -c Release --project src/app/WindPark.App.csproj -- --debug-ui --clean-start

# Launch 48-turbine stress test on the Plant & Grid Mimic at 1x or true sustained 100x
dotnet run -c Release --project src/app/WindPark.App.csproj -- --stress-test --speed 1 --stress-mimic
dotnet run -c Release --project src/app/WindPark.App.csproj -- --stress-test --speed 100 --stress-mimic

# Run a repeatable 20s 48-turbine 100x Mimic benchmark (auto-builds, captures, closes)
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Stress -Speed 100 -Mimic -DurationSeconds 20 -Label "mimic-100x-baseline"
```

---

## 2. `WindPark.exe` Startup CLI Flags & Environment Variables

Defined in `src/adapters/Session/LaunchOptions.cs` and handled in `src/app/App.xaml.cs`.
When invoking via `dotnet run`, place `--` before WindPark flags:

```powershell
dotnet run -c Release --project src/app/WindPark.App.csproj -- <flags>
```

### Debug, Reset & Window Layout Flags

| Flag / Alias | Env Var Equivalent | Effect |
| :--- | :--- | :--- |
| `--debug-ui`, `-debug-ui`, `--debug-tags`, `--debug`, `-d` | `WINDPARK_DEBUG_UI=1` | Enables `[WP-...]` debug element ID tooltips and Developer & Debug controls. |
| `--no-debug-ui`, `-no-debug-ui`, `--no-debug-tags` | — | Explicitly disables debug UI mode (overrides saved user settings). |
| `--clean-start`, `--start-clean` | `WINDPARK_CLEAN_START=1` | Purges local `%LOCALAPPDATA%\WindPark\` saves/settings/logs on startup for fresh first-run testing (ignored in `--demo-mode`). |
| `--no-clean-start`, `--no-start-clean` | — | Cancels a prior `--clean-start` flag. |
| `--start-muted`, `-start-muted` | `WINDPARK_START_MUTED=1` | Starts the active session with Master Audio volume at `0%` without overwriting persisted `user-settings.json` (used by default in `Profile-WindPark.ps1` `Stress`/`Launch` runs). |
| `--no-start-muted`, `-no-start-muted` | — | Explicitly disables `--start-muted` (overrides `WINDPARK_START_MUTED=1` or an earlier `--start-muted` flag). |
| `--fixed-screen-size=WxH` (or `--fixed-screen-size WxH`) | — | Locks initial centered window size (e.g., `1920x1080` or `1600x900`) without overwriting saved window bounds on close. |

### Stress-Test & Benchmark Flags (Developer-Only)

| Flag | Default | Effect |
| :--- | :---: | :--- |
| `--stress-test` | off | Bypasses startup menus and autosave, booting the 48-turbine Nebraska peak-scale scenario (8 MV feeders, 420+ controllers, 2,600+ sensors, Tier-4 substation, full BESS, 16 crews, active storm, work orders, Chaos holds bypassed). Exports `StressTestProfiler` JSON/CSV reports on close and **locks requested speed** (`disableAutoSlowdownOnAlert: true`) so alarms do not reset speed to `1x`. |
| `--stress-profile <phased\|steady>` | `phased` | `phased` runs the 6-phase ultra-hard harness (`StressTestPhasePlan`): all-sensor Watchlist, 72 calibrated `USR-*` rules, fleet feathering/policies, 12-unit `PLC_COMMS_LOSS` + reboot recovery, severe weather/BESS/16-crew saturation, in-memory save serialization + `SensorHistoryStore` sweeps, 11-console & 2,600+ row filter churn, and `PLANT_EMERGENCY_STOP` finale. `steady` runs the lighter steady-state benchmark. |
| `--stress-duration <10..3600>` | `30` | Active phase duration (seconds) for interactive phased `--stress-test`. |
| `--stress-warmup <0..120>` | `5` | Warmup delay (seconds) before Phase 1 starts so baseline heap snapshots capture steady initial state. |
| `--speed <1\|10\|50\|100>` / `--speed=<N>` | `100` (`--stress-test`) | Initial simulation speed multiplier for `--stress-test` or `--load-slot`. |
| `--load-slot=<slotId>` / `--load-slot <slotId>` | off | Dev-only reproducible save-slot launch bypassing `GameMenuWindow` in read-only mode (sanitized via `SaveSlotRepository.NormalizeSlotId`; rejects path traversal). |
| `--stress-mimic` | off | Auto-selects the **Plant & Grid Mimic** tab (`WP_MAP_TAB_PLANT_DIAGRAM`) on `--stress-test` startup. |
| `--seed <ulong>` | `57048` | Deterministic PRNG seed override for `--stress-test`. |
| `--out <dir>` | `dist/stress-reports` | Output folder for `StressTestProfiler` JSON/CSV reports, screenshots, or `--release-smoke-test` logs (`release-smoke-test.log`). |
| `--release-smoke-test` | off | Runs the isolated release verification self-check (verifies adjacent `data/` maps, upgrade and dispatch catalogs without parent-directory fallback, steps 5 deterministic ticks, asserts live controllers/sensors, constructs offscreen `MainWindow` layout, emits `RELEASE-SMOKE-OK`, suppresses audio and blocking dialogs, and exits `0`/`1`). |
| `--ticks <10..100000>` | `1440` | Tick count used by `WindPark.Headless --stress-test`. |

### Demo Save & Automated Screenshot Capture Flags

| Flag | Default | Effect |
| :--- | :---: | :--- |
| `--demo-mode --save <path>` | — | Opens a read-only demo save without touching player saves or enabling debug tags unless `--debug-ui` is also passed. |
| `--capture-screenshots` | off | Runs the automated WPF screenshot harness (implies `--demo-mode`, suppresses walkthroughs and audio). |
| `--manifest <path>` | `tools/demo-screenshots/manifests` | Screenshot manifest file or directory. |
| `--saves-dir <dir>` | `dist/demo-saves` | Directory of deterministic demo saves used by the screenshot harness. |
| `--only <filter>` | all | Runs only screenshot targets matching `<filter>`. |
| `--scale <1\|2>` / `--dpi <N>` | `1` | Screenshot capture scale factor (`--dpi >= 144` selects `2`). |
| `--list-targets` | off | Lists supported screenshot dialog keys and discovered `WP_*` element names on `MainWindow`, then exits. |

---

## 3. `WindPark.Headless` CLI Modes

Run deterministic headless simulations, stress benchmarks, or demo-save generation without WPF:

```powershell
# Quick headless run: <ticks> <seed> <mapId>
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- 60 12345 texas-high-plains

# Headless 48-turbine stress benchmark (writes JSON/CSV to dist/stress-reports/)
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- --stress-test --ticks 1440 --seed 57048 --out dist/stress-reports

# Generate deterministic demo saves from tools/demo-screenshots/scenarios/
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- --generate-demo-saves --out dist/demo-saves

# Run automated catalog playtest procedures (optional filter substring, e.g. bess-hvac)
dotnet run -c Release --project src/headless/WindPark.Headless.csproj -- --playtest [filter]
```

---

## 4. Repository Tooling Reference (`tools/`)

| Tool | Purpose | Common Invocation |
| :--- | :--- | :--- |
| `tools/schema-validator/validate.py` | Validates JSON schemas, presets, catalog parity, Chaos Firewall, backlog & `docs/dev/CODEBASE_MAP.md` | `uv run tools/schema-validator/validate.py` |
| `tools/catalog-generator/generate_presets.py` | Regenerates `data/` JSON presets from Markdown specs in `docs/catalog/` | `uv run tools/catalog-generator/generate_presets.py` |
| `tools/backlog/backlog.py` | Modular backlog CLI (`BACKLOG.md` + `docs/backlog/` + archive) | `uv run tools/backlog/backlog.py list --status Planned --no-hold` |
| `tools/Profile-WindPark.ps1` | Live-attach, save-slot launch, stress, memory-diff, and compare performance profiler (`System.Runtime` + `WindPark-Perf`, pinned via `.config/dotnet-tools.json`) | `powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 -Mode Stress -Speed 100 -Mimic -DurationSeconds 20` |
| `tools/perf/analyze_perf.py` | Trace, counter, gcdump & stress report analyzer/diff CLI | `uv run tools/perf/analyze_perf.py compare --before <dirA> --after <dirB>` |
| `tools/capture-screenshots.ps1` | Generates demo saves and captures release/promo/help screenshots | `powershell -ExecutionPolicy Bypass -File .\tools\capture-screenshots.ps1` |
| `tools/Collect-WindParkDiagnostics.ps1` | Offline player diagnostic ZIP collector (shipped in releases) | `powershell -ExecutionPolicy Bypass -File .\tools\Collect-WindParkDiagnostics.ps1` |
| `tools/Check-GitHygiene.ps1` | Audits working tree, local branches, and open GitHub PRs (`-ReleasePreflight`, `-PruneMerged`, `-NoFetch`) | `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Check-GitHygiene.ps1 -NoFetch` |
| `tools/Watch-PrChecks.ps1` | Deterministic GitHub PR CI check watcher (`-FailFast`, `-Once`, `-Json`) exiting on pass, fail, or timeout | `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Watch-PrChecks.ps1 -PrNumber <N> -FailFast` |
| `tools/publish-release.ps1` | Audited minimal Windows 11 release packager (Portable ZIP / SteamPipe) | `powershell -ExecutionPolicy Bypass -File .\tools\publish-release.ps1 -DryRun` |

---

## 5. Build, Test & Pre-Commit Verification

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
dotnet restore WindPark.sln --locked-mode
dotnet build WindPark.sln --no-restore -c Release --nologo
dotnet test WindPark.sln --no-build -c Release --nologo -v minimal
```

---

## 6. Performance Profiling Quick Reference

Full runbook, prerequisites, and parameter table: [`performance-profiling.md`](performance-profiling.md).

```powershell
# Attach to a live WindPark instance for a manual sequence
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Attach -DurationSeconds 45 -WaitForEnter `
  -Label "manual-check" -Note "Describe what you tested"

# Compare Before vs. After capture folders
powershell -ExecutionPolicy Bypass -File .\tools\Profile-WindPark.ps1 `
  -Mode Compare -Before "dist/perf-reports/<before>" -After "dist/perf-reports/<after>"
```

Every capture produces sanitized, agent-ready `summary.md` and `report.json` files alongside raw `.nettrace`, `.speedscope.json`, and optional `.gcdump` artifacts under gitignored `dist/perf-reports/`.

---

## 7. Windows & PowerShell Gotchas

1. **Always profile `Release` builds:** `Debug` builds disable JIT optimizations and distort CPU/allocation metrics.
2. **Process name is `WindPark`, not `WindPark.App`:** `src/app/WindPark.App.csproj` sets `<AssemblyName>WindPark</AssemblyName>`, so use `Get-Process -Name WindPark`.
3. **PowerShell execution policy:** Invoke `.ps1` tools with `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\<script>.ps1 ...` if script execution is restricted.
4. **Refresh `.dotnet\tools` PATH after installing global tools:** Run `$env:Path = "$env:USERPROFILE\.dotnet\tools;$env:Path"` or open a new terminal (`Profile-WindPark.ps1` does this automatically).
5. **Avoid reserved PowerShell variable names:** Never assign `$pid`, `$args`, `$host`, or `$input` in scripts; use `$wpPid` or `$cliArgs`.
6. **Close running `WindPark.exe` before building `Release`:** A running executable locks DLLs under `src\app\bin\Release\net10.0-windows\`.
7. **`dotnet-trace` duration format:** `--duration` requires 4 fields (`dd:hh:mm:ss`, e.g., `00:00:00:30`).
8. **Stress-test speed vs. normal gameplay:** Normal gameplay drops speed to `1x` on `WARNING`/`CRITICAL` alarms; `--stress-test` intentionally suppresses auto-slowdown to measure true sustained `100x` load.
9. **Release isolation:** `dist/perf-reports/`, `dist/perf-trial/`, and `dist/stress-reports/` are gitignored, and `tools/publish-release.ps1` uses a strict runtime allowlist so developer scripts and docs never ship in player ZIPs.
10. **Local app data location:** Saves, user settings, and offline crash/debug logs live strictly under `%LOCALAPPDATA%\WindPark\`.
