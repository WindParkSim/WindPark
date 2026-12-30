# WindPark Release & Distribution Playbook

WindPark supports two clean, audited standalone Windows 11 (`win-x64`) packaging profiles built from one unified script (`tools/publish-release.ps1`):

1. **Portable GitHub Releases (`-PackageMode Portable`, default):** A minimal, single-file self-contained ZIP (`WindPark.exe` + `Create-Desktop-Shortcut.cmd` + `Collect-WindParkDiagnostics.ps1` + `Playtest-QuickStart.txt` + `RELEASE-MANIFEST.txt` + `LICENSE` + strict-allowlist `data/` presets) designed for frictionless playtester downloads.
2. **SteamPipe Depot Builds (`-PackageMode SteamPipe`):** An unpacked multi-file self-contained layout (`PublishSingleFile=false`, zero `.pdb` symbols) aligned with Steamworks delta-patching recommendations.

---

## 1. Publishing a GitHub Release (Automated via GitHub Actions)

The workflow [`.github/workflows/release.yml`](../../.github/workflows/release.yml) runs exclusively via **`workflow_dispatch`** on `windows-latest` (no tag-push trigger, so publishing a draft release never fires a duplicate build and an accidental local `git push --tags` cannot lock an unintended immutable release). It enforces schema/backlog validation (`tools/schema-validator/validate.py`), locked-mode NuGet restore (`--locked-mode`), both `WindPark.Tests` (including `FsCheck` property-based fuzz tests) and `WindPark.UI.Tests`, portable ZIP packaging with PE64/version/size binary checks, isolated 1:1 SHA-256 manifest verification, live extracted-EXE boot smoke testing (`WindPark.exe --release-smoke-test`), Microsoft Defender (`MpCmdRun.exe`) scanning, SLSA Build Provenance attestation, upload of all four release assets (`WindPark-v<Version>-win-x64.zip`, `WindPark-v<Version>-win-x64.zip.sigstore.json`, `RELEASE-MANIFEST.txt`, and `SHA256SUMS.txt`), and a post-upload GitHub Release round-trip verification that re-downloads the uploaded ZIP, verifies its SHA-256 digest, and confirms `WindPark.exe` is present inside the published archive.

### Recommended Draft-First Immutable Release Flow
0. **Run the Git & Branch Hygiene Pre-Flight Gate** before cutting any release so no forgotten local fixes or open PRs are accidentally omitted:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Check-GitHygiene.ps1 -ReleasePreflight
   ```
   Confirm `HEAD` is on clean, synced `main`, zero open PRs remain unmerged, and zero unmerged or stale local branches need attention (use `-PruneMerged` to safely remove already-merged local branches).
1. **Trigger the release build** from `main`:
   - **GitHub Web UI:** Open **Actions → Build & Publish WindPark Release (Windows 11) → Run workflow**, enter the SemVer string (e.g. `0.6.2-playtest` or `1.0.0`), leave `prerelease: auto` and **`draft: true`** (default), and click **Run workflow**.
   - **GitHub CLI (`gh`):**
     ```powershell
     gh workflow run release.yml --ref main -f version=0.6.2-playtest -f prerelease=auto -f draft=true
     ```
2. **Inspect the draft release** on **GitHub Releases** to verify release notes and all 4 uploaded assets (`.zip`, `.zip.sigstore.json`, `RELEASE-MANIFEST.txt`, `SHA256SUMS.txt`).
3. **Publish & lock immutable:** Click **Publish release** in the GitHub UI (or run `gh release edit v0.6.2-playtest --draft=false`). Because **GitHub Immutable Releases** is enabled, publishing creates the `v*` tag and permanently locks the tag and uploaded assets against tampering.
   - Any version containing a hyphen (such as `0.6.2-playtest` or `1.0.0-rc1`) is automatically marked as a GitHub **Pre-release** under `prerelease: auto`.
   - Stable versions (such as `1.0.0`) are published as full releases.
4. **Update the promotional site (`site/`):** Prepend the new release's sanitized `## What's Changed` summary to `site/changelog.html` (stripping installer boilerplate, `@handles`, internal IDs, and trademarked brand names), then run the version-sync and SEO verification tools:
   ```powershell
   uv run tools/site/sync_release.py --version <Version> --size "<XX.XX MB>" --sha256 <SHA256> --lastmod <YYYY-MM-DD> --touch-changelog
   uv run tools/site/check_site_seo.py
   ```
   `sync_release.py` updates download URLs, structured metadata, checksums, archive size, `site/assets/app.js`, and `site/sitemap.xml` `<lastmod>` dates while preserving historical entries inside `site/changelog.html`.

---

## 2. Building and Verifying a Release Locally

Run from the repository root in Windows PowerShell:

```powershell
# Default Portable GitHub Release ZIP + binary integrity, isolated ZIP/SHA-256 & live boot smoke test
.\tools\publish-release.ps1 -Version "0.6.0-playtest" -SmokeTest

# Dry-run configuration & source path check (writes nothing to dist/)
.\tools\publish-release.ps1 -Version "0.6.0-playtest" -DryRun

# Unpacked multi-file SteamPipe depot build
.\tools\publish-release.ps1 -Version "1.0.0" -PackageMode SteamPipe -SkipZip -SmokeTest
```

> **Note:** If Windows PowerShell has a Restricted execution policy, run with `powershell -ExecutionPolicy Bypass -File .\tools\publish-release.ps1`.

### Portable ZIP Contents (Strict Minimal Allowlist)
Extracting `dist/WindPark-v<Version>-win-x64.zip` creates one top-level folder `WindPark-v<Version>-win-x64/` containing only what is required to run:
- `WindPark.exe` — Self-contained `.NET 10` Windows 11 single-file executable with embedded SCADA icon and English-only resources (zero `.pdb`/`.xml` files, zero loose runtime DLLs)
- `Create-Desktop-Shortcut.cmd` — Optional one-click helper creating a local Windows Desktop `.lnk` shortcut (resolving OneDrive-redirected Desktop folders automatically)
- `Collect-WindParkDiagnostics.ps1` — Auditable 100% offline PowerShell fallback script that collects PII-scrubbed crash logs, rolling session logs, settings, and optional saves into a Desktop `.zip` even if `WindPark.exe` fails to launch
- `Playtest-QuickStart.txt` — Installation, SmartScreen guidance, keyboard shortcuts, in-game Debug & Test mode toggle, offline diagnostic bundle export, bug-reporting instructions (GitHub Issues and `maintainers@windparksim.com`), and `%LOCALAPPDATA%\WindPark\` local paths
- `RELEASE-MANIFEST.txt` — Deterministic inventory of every shipped file with byte sizes and SHA-256 hashes (also copied to `dist/RELEASE-MANIFEST.txt` for release inspection)
- `LICENSE` — MIT license
- `data/` — Runtime `.json` presets (`maps/`, `events/`, `wrenches/`, `turbines/`, `dispatch/`) and `audio/README.txt` (plus any bundled `.wav` assets)

Also emitted in `dist/`:
- `dist/SHA256SUMS.txt` — Standard SHA-256 checksums for the `.zip` archive and `RELEASE-MANIFEST.txt`

---

## 3. Optional Authenticode Code Signing

Early playtest builds ship unsigned by default. When a code-signing certificate is ready, pass either a Windows certificate store thumbprint or a `.pfx` file (signing runs before `RELEASE-MANIFEST.txt` hashing so hashes match the signed binary):

```powershell
# Sign using a certificate installed in the Windows Certificate Store
.\tools\publish-release.ps1 -Version "1.0.0-rc1" -CertThumbprint "<CERT_SHA1_THUMBPRINT>" -SmokeTest

# Sign using a PFX file
.\tools\publish-release.ps1 -Version "1.0.0-rc1" -PfxPath "C:\certs\windpark.pfx" -PfxPassword "<PASSWORD>" -SmokeTest
```

---

## 4. Steamworks SteamPipe Upload Templates

Templates live in `docs/release/`:
- `docs/release/steampipe-app-build.vdf` — Master app build script pointing `ContentRoot` at `..\..\dist\WindPark-win-x64`
- `docs/release/steampipe-depot-win64.vdf` — Windows x64 depot mapping excluding `*.pdb`, `*.log`, `*.dmp`, and `saves/*`

Before your first Steam upload:
1. Build in SteamPipe mode: `.\tools\publish-release.ps1 -Version "1.0.0" -PackageMode SteamPipe -SkipZip -SmokeTest`.
2. Replace the placeholder `"AppID" "480"` and `"DepotID" "481"` in the `.vdf` templates with your real Steamworks IDs.
3. Run a local preview build first (`"Preview" "1"` in `steampipe-app-build.vdf`):
   ```powershell
   steamcmd.exe +login <steam_build_account> +run_app_build "$PWD\docs\release\steampipe-app-build.vdf" +quit
   ```
4. Inspect the generated manifest under `dist/steampipe-output/`, flip `"Preview" "0"`, and re-run to upload to your Steamworks branch.
