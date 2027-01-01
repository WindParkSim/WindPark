# WindPark Developer Documentation

Welcome to the developer hub for **WindPark**, a standalone Windows 11 industrial SCADA wind power plant simulation built in C# / **.NET 10** and **WPF**, driven by five decoupled simulation engines and JSON Schema (Draft 2020-12) contracts.

All architecture, codebase navigation, CLI tooling, profiling, and playtest guides live here so you can orient yourself quickly without hunting across the repository.

---

## Quickstart (Build & Verify)

Prerequisites: **Windows 11 (64-bit)** (or Windows 10 64-bit), **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**, **Python 3.12+** (or [`uv`](https://docs.astral.sh/uv/)), and **Git**.

```powershell
# 1. Validate JSON schemas, generated presets, Chaos Firewall, and backlog
uv run tools/schema-validator/validate.py

# 2. Build Release (0 warnings, 0 errors) and run core + UI test suites
dotnet restore WindPark.sln --locked-mode
dotnet build WindPark.sln --no-restore -c Release --nologo
dotnet test WindPark.sln --no-build -c Release --nologo -v minimal

# 3. Launch WindPark from source
dotnet run -c Release --project src/app/WindPark.App.csproj
```

---

## Documentation Map

### Developer & Playtest Guides (`docs/dev/`)
| Document | Purpose |
| :--- | :--- |
| [`ARCHITECTURE.md`](ARCHITECTURE.md) | Tech stack, repository layout, 4-stage deterministic tick loop, dependency boundaries, 4-tier OT/SCADA hierarchy, Chaos Visibility Firewall, and how to extend WindPark. |
| [`CODEBASE_MAP.md`](CODEBASE_MAP.md) | Compact subsystem-to-file index for rapid navigation plus lean filtered `dotnet test` commands. |
| [`ECONOMY_BALANCE_GUIDE.md`](ECONOMY_BALANCE_GUIDE.md) | Canonical BL-108 financial balance envelopes, PTC/REC rules, crew payroll tiers, contract anti-exploit bounds, and BL-177 BESS guardrails. |
| [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md) | Canonical reference for `WindPark.exe` & `WindPark.Headless` CLI flags, `tools/` scripts, verification commands, and Windows PowerShell tips. |
| [`performance-profiling.md`](performance-profiling.md) | CPU, GC, and heap profiling runbook using `tools/Profile-WindPark.ps1` and `tools/perf/analyze_perf.py`. |
| [`turbine-physics-lab-report.html`](turbine-physics-lab-report.html) | Self-contained offline interactive curve & invariant report (14 models × 12 scenarios, reference vs. live engine); regenerate via `tools/turbine-physics-lab/`. |
| [`PLAYTESTING.md`](PLAYTESTING.md) | Playtest installation, first-shift shortcuts, in-game Debug and Test mode, offline diagnostic bundles, and bug reporting. |

### Reference Docs & Policies
| Document | Purpose |
| :--- | :--- |
| [`CONTRIBUTING.md`](../../CONTRIBUTING.md) | Contributor guidelines, PR checks, and Developer Certificate of Origin (DCO) sign-off. |
| [`BACKLOG.md`](../../BACKLOG.md) | Compact generated roadmap index (full per-item specs in `docs/backlog/`, archived milestones in [`docs/BACKLOG_ARCHIVE.md`](../BACKLOG_ARCHIVE.md)). |
| [`docs/ui/scada-design-system.md`](../ui/scada-design-system.md) | Industrial Dark-Board SCADA visual, button, DataGrid, and dialog standards. |
| [`docs/catalog/TAXONOMY.md`](../catalog/TAXONOMY.md) | Markdown-first content pipeline for Maps, Events, and Wrenches (`docs/catalog/` -> `data/`). |
| [`docs/adr/`](../adr/) | Architectural Decision Records (schema-first workflow, 5-engine Event Bus, Windows 11 stack, supervised subsystems). |
| [`docs/release/RELEASE_PLAYBOOK.md`](../release/RELEASE_PLAYBOOK.md) | Portable ZIP & SteamPipe packaging, Defender scanning, and immutable GitHub Release flow. |
| [`docs/release/CODE_SIGNING_POLICY.md`](../release/CODE_SIGNING_POLICY.md) | Offline zero-telemetry guarantee, SLSA build provenance, and code-signing status. |
| [`SECURITY.md`](../../SECURITY.md) | Private vulnerability disclosure policy and release security controls. |
