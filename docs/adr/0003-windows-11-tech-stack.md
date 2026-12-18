# ADR-0003: Windows 11 Standalone Desktop Tech Stack (C# / .NET 10 LTS + WPF)

- **Status:** Accepted
- **Date:** 2026-12-14

## Context

WindPark targets a standalone **Windows 11** desktop application with a high-density, non-3D industrial SCADA dashboard running over a **multi-threaded, fault-isolated 5-engine simulation core** where independent subsystems operate with simulated latency and clear I/O contracts.

Key evaluation criteria:
- High generative-coding accuracy (Google Antigravity + Gemini) and strong code readability
- First-class **VS Code** workflow on Windows 11 (C# Dev Kit, `dotnet test`, `dotnet watch`)
- Native OS multi-threading with zero-copy immutable messaging and bulkhead fault isolation
- Rich, **\$0 open-source** industrial & game-support library ecosystem (MIT / Apache-2.0)
- Smooth Windows 11 end-user installation and easy version upgrades

## Decision

Adopt **C# / .NET 10 (LTS, supported through Nov 2028) + WPF** (`net10.0` for all pure simulation/headless/test assemblies; `net10.0-windows` only for the WPF SCADA UI host):

| Layer | Technology / Library (License) | Purpose |
| :--- | :--- | :--- |
| **Runtime & Language** | C# 14 / .NET 10 LTS (MIT) | Strongly typed immutable `record` contracts, native OS threads, `System.Threading.Channels` |
| **SCADA UI Shell** | WPF + `CommunityToolkit.Mvvm` (MIT) | Native Windows 11 high-density tables, drawers, tabular numerals, DPI scaling, VS Code support |
| **2D Wake Map & Schematics** | `SkiaSharp` (MIT) | Hardware-accelerated 2D site layout, dynamic wind/wake cones, feeder overlays |
| **Industrial Historian Charts** | `ScottPlot` 5 (MIT) | Real-time 60 FPS time-series wind/power/SoC/CMS curves |
| **Math & Wind Curves** | `MathNet.Numerics` (MIT) | Power-curve spline interpolation, wind shear & statistical distributions |
| **Control-Room Audio** | `NAudio` (MIT) | SCADA alarm chimes, breaker/relay feedback, subtle ambient soundscape |
| **Local Persistence** | `System.Text.Json` + `Microsoft.Data.Sqlite` (MIT) | Versioned save slots and bounded historian ring-buffer storage |
| **Testing & Validation** | `xUnit` (Apache-2.0) + `tools/schema-validator/validate.py` | Unit, subsystem isolation, Chaos Firewall, deterministic replay & contract tests |
| **Installer & Auto-Updates** | `Velopack` (MIT) | Standalone Windows 11 installer + silent binary delta updates via GitHub Releases |

### Compiler-Enforced `.csproj` Dependency Graph

To guarantee zero cross-engine coupling and strict Chaos isolation at **compile time**:

```text
WindPark.Contracts               (net10.0 — zero dependencies; canonical immutable records & interfaces)
  ▲
  ├── WindPark.Core              (net10.0 — clock, store, channels, per-engine RNG, supervisor, orchestrator)
  ├── WindPark.Engines.WeatherSite          (net10.0 — references Contracts ONLY)
  ├── WindPark.Engines.TurbineSubsystems    (net10.0 — references Contracts ONLY)
  ├── WindPark.Engines.PlantBessGrid        (net10.0 — references Contracts ONLY)
  ├── WindPark.Engines.WorkFleetEmergency   (net10.0 — references Contracts ONLY)
  ├── WindPark.Engines.Chaos                (net10.0 — references Contracts ONLY; NEVER referenced by UI)
  ├── WindPark.Adapters          (net10.0 — SnapshotProjector w/ Chaos Firewall, CommandRouter, AlarmEngine)
  ├── WindPark.Persistence       (net10.0 — Save slots, migrations, bounded historian)
  ├── WindPark.Headless          (net10.0 — CLI runner, deterministic replay, dev-only Chaos diagnostics)
  └── WindPark.UI                (net10.0-windows — WPF SCADA dashboard; references Adapters & Contracts ONLY)
```

*(Only `WindPark.Headless` and the composition root wire concrete engine projects together; `WindPark.UI` has **no project reference** to `WindPark.Engines.Chaos` or any engine assembly!)*

## Consequences

- **Positive:** Compiler physically prevents horizontal engine imports and Chaos-to-UI leakage; `System.Threading.Channels` gives zero-copy multi-threaded subsystem isolation; total library licensing cost is **\$0**.
- **Trade-offs:** WPF XAML requires disciplined styling templates (defined once in `src/ui/design-system/`), and public Windows 11 distribution requires an optional code-signing setup (e.g., Microsoft Azure Trusted Signing) to avoid SmartScreen prompts.
