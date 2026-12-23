# Contributing to WindPark

Thank you for your interest in contributing to **WindPark**. Whether you are reporting a bug, sharing wind power plant realism feedback, or opening a pull request, your help is welcome.

For architecture, codebase navigation, CLI flags, profiling, and playtesting guides, start at the **[Developer Documentation Hub](docs/dev/README.md)**.

---

## Ways to Contribute

- **Bug Reports & Realism Feedback:** Open an issue on [GitHub Issues](https://github.com/WindParkSim/WindPark/issues). Include your build version (e.g., `v0.6.0-playtest`), map name, world seed, approximate in-game day/time, and any `[WP-...]` UI Debug Tag IDs for layout or control issues.
- **Documentation & Presets:** Improvements to docs, JSON Schemas under `schemas/`, or Markdown catalog specs under `docs/catalog/` are always appreciated.
- **Code & Tests:** Bug fixes, simulation enhancements, and deterministic core or UI tests.

> **Security Vulnerabilities:** Do not report unpatched security vulnerabilities in public issues. Follow [`SECURITY.md`](SECURITY.md).

---

## Local Setup & Pre-PR Verification

Prerequisites: **Windows 11 (64-bit)** (or Windows 10 64-bit), **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**, **Python 3.12+** (or [`uv`](https://docs.astral.sh/uv/)), and **Git**.

Run the verification suite from the repository root before opening a pull request:

```powershell
# 1. Validate JSON schemas, generated presets, Chaos Firewall, and backlog
uv run tools/schema-validator/validate.py
uv run tools/backlog/backlog.py validate

# 2. Restore NuGet packages in locked mode and build Release (0 warnings, 0 errors)
dotnet restore WindPark.sln --locked-mode
dotnet build WindPark.sln --no-restore -c Release --nologo

# 3. Run core simulation, fuzzing, and UI tests
dotnet test WindPark.sln --no-build -c Release --nologo -v minimal
```

For fast filtered test loops, CLI startup flags, and profiling scripts, see [`docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md`](docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md).

---

## Architectural Guardrails

Review [`docs/dev/ARCHITECTURE.md`](docs/dev/ARCHITECTURE.md) before making structural changes and keep these invariants intact:

- **Contract-First Schemas:** Update `schemas/` and regenerate presets via `uv run tools/catalog-generator/generate_presets.py` before changing engine or UI models.
- **Zero Cross-Engine Imports:** Engines under `src/engines/*` communicate strictly through typed state slices, commands, and events.
- **Hidden Chaos Visibility Firewall:** Never expose `INTERNAL_ONLY` Chaos Engine diagnostics or root-cause fields in player-facing snapshots or UI views.
- **Deterministic Simulation:** Route all simulation randomness through seeded per-engine PRNG substreams (`src/core/Rng/DeterministicRng.cs`).
- **Offline & Zero-Telemetry Guarantee:** Keep runtime projects under `src/` offline with zero telemetry, analytics, or unapproved runtime NuGet dependencies.
- **Locked NuGet Test Dependencies:** When changing packages under `tests/`, regenerate and commit the affected `packages.lock.json` so `dotnet restore --locked-mode` passes in CI.

---

## Pull Request Process

1. Fork the repository or create a topic branch from `main`:
   ```powershell
   git checkout -b fix/short-descriptive-name
   ```
2. Keep changes focused and verified with **0 warnings and 0 errors**.
3. Sign off every commit under the Developer Certificate of Origin (`git commit -s`).
4. Open a pull request targeting `main` with a clear summary of changes and verification results.
5. Confirm all required CI checks pass (`validate`, `build-and-test`, `Analyze (csharp)`, and `Analyze (python)`).

---

## Developer Certificate of Origin (DCO)

WindPark uses the **[Developer Certificate of Origin (DCO) v1.1](https://developercertificate.org/)** to confirm that every contributor has the legal right to submit their work under the project's **[MIT License](LICENSE)**.

Use Git's `-s` (`--signoff`) flag when committing:

```powershell
git commit -s -m "fix(turbine): clamp pitch rate during emergency feathering"
```

This appends the required trailer using your configured Git identity:

```text
Signed-off-by: Your Name or Handle <your-email@users.noreply.github.com>
```

### AI-Assisted Contributions
AI coding assistants are welcome as development tools. Regardless of tooling used, the human contributor signing off a commit under the DCO remains responsible for reviewing, testing, verifying licensing compliance, and standing behind the submitted changes.

---

## License

By contributing to WindPark, you agree that your contributions are licensed under the **[MIT License](LICENSE)**.
