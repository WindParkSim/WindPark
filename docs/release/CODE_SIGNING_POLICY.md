# WindPark Code Signing & Privacy Policy

## Attribution & Publisher Identity
Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

When Windows Defender SmartScreen or Windows File Properties displays the digital signature for signed WindPark releases, the verified publisher appears as **SignPath Foundation**.

> **Signing Status:** SignPath Foundation onboarding is in progress. Early unsigned playtest releases are integrity-verified via `RELEASE-MANIFEST.txt` and `SHA256SUMS.txt`; once onboarding completes, official GitHub Releases are signed automatically through our GitHub Actions release pipeline.

---

## Scope of Signed Artifacts
Only binaries built deterministically from the public [`WindParkSim/WindPark`](https://github.com/WindParkSim/WindPark) repository by GitHub Actions are submitted for signing:

- **Signed Artifacts:**
  - `WindPark.exe`: The standalone Windows 11 (`win-x64`) application executable produced by [`.github/workflows/release.yml`](../../.github/workflows/release.yml).
- **Unsigned Artifacts (Integrity-Verified via SHA-256):**
  - Declarative runtime data files under `data/` (`.json` presets and `audio/README.txt`)
  - Plain-text documentation (`Playtest-QuickStart.txt`, `LICENSE`, `RELEASE-MANIFEST.txt`)
  - The distribution archive (`WindPark-v<version>-win-x64.zip`)
  - Every release includes `RELEASE-MANIFEST.txt` (per-file SHA-256 hashes and byte sizes) and `SHA256SUMS.txt` so users can independently verify all files.

---

## Build Provenance & Security Controls
- **Automated CI-Only Builds:** Release executables are compiled exclusively on clean, ephemeral `windows-latest` GitHub Actions runners directly from tagged commits on `main` (never from local developer machines).
- **Pre-Signing Quality Gates:** Every release build must pass:
  1. JSON Schema, data preset parity, and Chaos Visibility Firewall validation (`tools/schema-validator/validate.py`)
  2. Full core simulation test suite (`WindPark.Tests`)
  3. Full headless UI ViewModel test suite (`WindPark.UI.Tests`)
  4. Prohibited-file audit ensuring zero debug symbols, test binaries, or source files enter the package
- **Post-Signing Verification:** After signing, the release workflow hashes the signed binary into `RELEASE-MANIFEST.txt`, packs the portable ZIP, extracts it into an isolated temporary directory, and verifies 1:1 SHA-256 parity before publishing.

---

## Team Roles & Approval Governance
All project governance is managed through the [`WindParkSim`](https://github.com/WindParkSim) GitHub organization:

- **Authors & Contributors:** Submit changes via commits and pull requests to [`WindParkSim/WindPark`](https://github.com/WindParkSim/WindPark).
- **Reviewers:** Organization maintainers under `WindParkSim` review code, schema contracts, and CI checks prior to release tagging.
- **Signing Approvers:** Designated `WindParkSim` maintainers approve SignPath release-signing requests via SignPath.io with multi-factor authentication (MFA) enabled.

---

## Privacy Policy (Zero Telemetry / Offline-First)
WindPark is a standalone, offline Windows desktop simulation:
- **Zero Telemetry or Analytics:** WindPark makes **no** outbound network connections, transmits **no** gameplay telemetry, crash dumps, or personal data, and contains **no** advertisements, trackers, or third-party analytics SDKs.
- **Local-Only Storage:** Career save files, user preferences, and optional custom `.wav` audio files are stored solely on the user's machine under `%LOCALAPPDATA%\WindPark\`.
- **No Unwanted Software:** WindPark is licensed under the MIT License ([`LICENSE`](../../LICENSE)), built exclusively from open-source code and standard Microsoft .NET 10 runtime libraries, and contains zero proprietary components or unwanted software.
