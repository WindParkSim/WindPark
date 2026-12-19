# Security Policy

## Supported Versions

WindPark is currently in active public playtesting. Security fixes are applied to the `main` branch and included in the latest GitHub Release.

| Version | Supported |
| :--- | :--- |
| Latest release (`main`) | Yes |
| Older playtest builds | No (please upgrade to the latest release) |

---

## Reporting a Vulnerability

Please **do not** disclose unpatched security vulnerabilities in public GitHub Issues.

To report a security issue privately:
1. Open the **[Security Advisories](https://github.com/WindParkSim/WindPark/security/advisories/new)** page for `WindParkSim/WindPark` on GitHub and submit a private vulnerability report.
2. Include a clear description of the issue, reproduction steps, affected version or commit SHA, and potential impact.

We aim to acknowledge private security reports within **72 hours** and coordinate a fix and release advisory before public disclosure.

---

## Release Integrity & Security Practices

WindPark is an offline, zero-telemetry Windows 11 desktop application with no network server or outbound telemetry. To maximize transparency and build integrity:
- **Static Analysis (SAST):** Every push, pull request, and weekly scheduled run is scanned with **GitHub CodeQL** across both C# (`.NET 10`) and Python tooling.
- **Supply-Chain Auditing:** Dependencies (`NuGet` and GitHub Actions) are continuously monitored via **Dependabot** and graded via **OpenSSF Scorecard**.
- **Verifiable Builds (SLSA Provenance):** Official GitHub Releases are built exclusively on ephemeral `windows-latest` GitHub Actions runners, scanned with **Microsoft Defender (`MpCmdRun.exe`)**, published with per-file SHA-256 manifests (`RELEASE-MANIFEST.txt` and `SHA256SUMS.txt`), and cryptographically attested with **GitHub Artifact Attestations** (`gh attestation verify`).

See [`docs/release/CODE_SIGNING_POLICY.md`](docs/release/CODE_SIGNING_POLICY.md) for full build provenance and privacy details.
