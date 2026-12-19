# Contributing to WindPark

Thank you for your interest in contributing to **WindPark**! Whether you are reporting a bug, suggesting a wind-operations realism improvement, or submitting a pull request, your help is welcome.

---

## Ways to Contribute

- **Bug Reports & Realism Feedback:** Open an issue on [GitHub Issues](https://github.com/WindParkSim/WindPark/issues). Include your build version (e.g., `v0.6.0-playtest`), map name, world seed, approximate in-game day/time, and any `[WP-...]` UI Debug Tag IDs if reporting a layout or control issue.
- **Documentation & Presets:** Improvements to documentation, JSON Schemas under `schemas/`, or catalog entries under `docs/catalog/` are always appreciated.
- **Code & Tests:** Bug fixes, simulation enhancements, and deterministic headless or UI ViewModel tests.

> **Security Vulnerabilities:** Please **do not** report unpatched security vulnerabilities in public issues. Follow the private disclosure instructions in [`SECURITY.md`](SECURITY.md).

---

## Development Setup & Local Verification

### Prerequisites
- **Windows 11 (64-bit)** (or Windows 10 64-bit)
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **Python 3.12+** (or [`uv`](https://docs.astral.sh/uv/)) for schema and preset validation
- **Git**

### Build & Test Commands
Before opening a pull request, run the full local verification suite from the repository root:

```powershell
# 1. Validate JSON schemas, catalog presets, and Chaos Visibility Firewall
python tools/schema-validator/validate.py

# 2. Restore NuGet test packages in locked mode and build Release (0 warnings)
dotnet restore WindPark.sln --locked-mode
dotnet build WindPark.sln --no-restore -c Release

# 3. Run core simulation, fuzzing, and headless UI ViewModel tests
dotnet test tests/WindPark.Tests.csproj --no-build -c Release
dotnet test tests/WindPark.UI.Tests/WindPark.UI.Tests.csproj --no-build -c Release
```

---

## Architectural Guardrails

Please review [`ARCHITECTURE.md`](ARCHITECTURE.md) before making structural changes and keep these core invariants intact:

- **Contract-First Schemas:** Update schemas under `schemas/` and regenerate presets via `tools/catalog-generator/generate_presets.py` before changing engine or UI models.
- **Zero Cross-Engine Imports:** Engines under `src/engines/*` communicate strictly through typed state snapshots, commands, and events—never by importing sibling engines or UI code.
- **Hidden Chaos Visibility Firewall:** Never expose `INTERNAL_ONLY` Chaos Engine diagnostics or root-cause fields in player-facing snapshots or UI views.
- **Deterministic Simulation:** Route all simulation randomness through seeded per-engine PRNG substreams (`src/core/rng/`).
- **Offline & Zero-Telemetry Guarantee:** Keep runtime projects under `src/` completely offline with zero telemetry, analytics, or unapproved runtime NuGet dependencies.
- **Locked NuGet Test Dependencies:** If adding or updating a test package under `tests/`, regenerate and commit the affected `packages.lock.json` file so `dotnet restore --locked-mode` passes in CI.

---

## Pull Request Process

1. Fork the repository (or create a topic branch from `main` if you have push access):
   ```powershell
   git checkout -b fix/short-descriptive-name
   ```
2. Make focused, well-tested changes and verify all local commands above pass with **0 warnings and 0 errors**.
3. Sign off your commits under the Developer Certificate of Origin (see below).
4. Open a pull request targeting `main` with a clear summary of what changed and how you verified it.
5. Ensure all required CI checks pass (`validate`, `build-and-test`, `Analyze (csharp)`, and `Analyze (python)`).

---

## Developer Certificate of Origin (DCO)

WindPark uses the **[Developer Certificate of Origin (DCO) v1.1](https://developercertificate.org/)** to confirm that every contributor has the legal right to submit their work under the project's **[MIT License](LICENSE)**.

By adding a `Signed-off-by:` trailer to your commit messages, you certify that your contribution complies with the full terms published at [https://developercertificate.org/](https://developercertificate.org/).

Use Git's `-s` (`--signoff`) flag when committing:

```powershell
git commit -s -m "fix(turbine): clamp pitch rate during emergency feathering"
```

This automatically appends a trailer using your configured Git name and email:

```text
Signed-off-by: Your Name or Handle <your-email@users.noreply.github.com>
```

### AI-Assisted Contributions
AI coding assistants (such as Google Antigravity) are welcome as development tools. Regardless of tooling used, the human contributor submitting and signing off a commit under the DCO remains responsible for reviewing, testing, verifying licensing compliance, and standing behind the submitted changes.

---

## License

By contributing to WindPark, you agree that your contributions will be licensed under the **[MIT License](LICENSE)**.
