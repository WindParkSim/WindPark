# WindPark Release Verification, Code Signing & Privacy Policy

## Current Release Signing Status
Early WindPark playtest releases are distributed **unsigned** while the project builds initial community playtest history. Because unsigned executables downloaded from the web trigger Windows Defender SmartScreen, every official release is built exclusively in public GitHub Actions and ships with cryptographic integrity files (`RELEASE-MANIFEST.txt` and `SHA256SUMS.txt`) so players can verify every file before launching.

> **Future Code Signing Placeholder:** Authenticode code signing for official Windows release binaries is planned for future releases once the project completes its early playtest phase. When active, publisher identity and certificate details will be documented in this section.

---

## Release Artifact Integrity & Verification
Only artifacts built deterministically from the public [`WindParkSim/WindPark`](https://github.com/WindParkSim/WindPark) repository by GitHub Actions are published on [GitHub Releases](https://github.com/WindParkSim/WindPark/releases):

- **Primary Executable (Future Signed Target):**
  - `WindPark.exe`: The standalone Windows 11 (`win-x64`) application executable produced by [`.github/workflows/release.yml`](../../.github/workflows/release.yml).
- **Accompanying Runtime & Verification Files:**
  - Declarative runtime data files under `data/` (`.json` presets and `audio/README.txt`)
  - Helper and documentation files (`Create-Desktop-Shortcut.cmd`, `Playtest-QuickStart.txt`, `LICENSE`)
  - `RELEASE-MANIFEST.txt` (complete per-file byte size and SHA-256 hash inventory)
  - `SHA256SUMS.txt` (SHA-256 checksums for the release `.zip` archive and manifest)

---

## Build Provenance & Security Controls
- **Automated CI-Only Builds:** Official release archives are compiled exclusively on clean, ephemeral `windows-latest` GitHub Actions runners directly from tagged commits on `main` (never uploaded from local developer machines).
- **Continuous Static & Supply-Chain Security:**
  - **GitHub CodeQL (SAST):** Scans C# (`.NET 10`) and Python code on every push, pull request, and weekly schedule ([`codeql.yml`](../../.github/workflows/codeql.yml)).
  - **Dependabot:** Monitors NuGet packages and GitHub Actions dependencies weekly ([`dependabot.yml`](../../.github/dependabot.yml)).
  - **OpenSSF Scorecard:** Continuously audits supply-chain security controls and publishes SARIF findings to GitHub Code Scanning ([`scorecard.yml`](../../.github/workflows/scorecard.yml)).
- **Pre-Release Quality & Antivirus Gates:** Every release build must pass:
  1. JSON Schema, data preset parity, and Chaos Visibility Firewall validation (`tools/schema-validator/validate.py`)
  2. Full core simulation test suite (`WindPark.Tests`)
  3. Full headless UI ViewModel test suite (`WindPark.UI.Tests`)
  4. Prohibited-file audit ensuring zero debug symbols, test binaries, or source files enter the package
  5. **Microsoft Defender (`MpCmdRun.exe`) scan** of both `WindPark.exe` and the packaged release ZIP with updated definitions
- **Post-Package Verification & SLSA Provenance:** Every release ZIP is extracted into an isolated temporary directory on the runner to verify 1:1 file parity and SHA-256 match against `RELEASE-MANIFEST.txt`, then signed with a **GitHub SLSA Build Provenance Attestation** (`actions/attest-build-provenance`). Anyone can independently verify a downloaded ZIP using the GitHub CLI:
  ```powershell
  gh attestation verify WindPark-v<version>-win-x64.zip -R WindParkSim/WindPark
  ```

---

## Project Governance
Release tagging and repository administration are managed through the [`WindParkSim`](https://github.com/WindParkSim) GitHub organization:

- **Authors & Contributors:** Submit changes via commits and pull requests to [`WindParkSim/WindPark`](https://github.com/WindParkSim/WindPark).
- **Maintainers & Release Reviewers:** Organization maintainers under `WindParkSim` review changes, automated CI checks, and release tags prior to publication.

---

## Privacy Policy (Zero Telemetry / Offline-First)
WindPark is a standalone, offline Windows desktop simulation:
- **Zero Telemetry or Analytics:** WindPark makes **no** outbound network connections, transmits **no** gameplay telemetry, crash dumps, or personal data, and contains **no** advertisements, trackers, or third-party analytics SDKs.
- **Local-Only Storage:** Career save files, user preferences, and optional custom `.wav` audio files are stored solely on the user's machine under `%LOCALAPPDATA%\WindPark\`.
- **Open-Source Guarantee:** WindPark is licensed under the MIT License ([`LICENSE`](../../LICENSE)), built exclusively from open-source code and standard Microsoft .NET 10 runtime libraries, and contains zero proprietary components or unwanted software.
