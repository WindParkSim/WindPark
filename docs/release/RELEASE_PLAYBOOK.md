# WindPark Release & Distribution Playbook

WindPark supports two clean, audited standalone Windows 11 (`win-x64`) packaging profiles built from one unified script (`tools/publish-release.ps1`):

1. **Portable GitHub Releases (`-PackageMode Portable`, default):** A minimal, single-file self-contained ZIP (`WindPark.exe` + `Create-Desktop-Shortcut.cmd` + `Playtest-QuickStart.txt` + `RELEASE-MANIFEST.txt` + `LICENSE` + strict-allowlist `data/` presets) designed for frictionless playtester downloads.
2. **SteamPipe Depot Builds (`-PackageMode SteamPipe`):** An unpacked multi-file self-contained layout (`PublishSingleFile=false`, zero `.pdb` symbols) aligned with Steamworks delta-patching recommendations.

---

## 1. Publishing a GitHub Release (Automated via GitHub Actions)

The workflow [`.github/workflows/release.yml`](../../.github/workflows/release.yml) runs on `windows-latest`, enforces schema/backlog validation (`tools/schema-validator/validate.py`), runs both `WindPark.Tests` and `WindPark.UI.Tests`, builds the portable ZIP, runs an isolated extraction + 1:1 SHA-256 manifest smoke check, and publishes the release assets (`WindPark-v<Version>-win-x64.zip`, `RELEASE-MANIFEST.txt`, and `SHA256SUMS.txt`).

### Option A: Cut a Release via SemVer Tag Push (Recommended)
```powershell
git tag -a v0.6.0-playtest -m "WindPark v0.6.0-playtest"
git push origin v0.6.0-playtest
```
- Any tag containing a hyphen (such as `v0.6.0-playtest` or `v1.0.0-rc1`) is automatically marked as a GitHub **Pre-release**.
- Stable tags (such as `v1.0.0`) are published as full releases.

### Option B: Cut a Release Manually from GitHub Actions
1. Open **Actions → Build & Publish WindPark Release (Windows 11)** on GitHub.
2. Click **Run workflow**, enter the SemVer string (e.g. `0.6.0-playtest`), choose `prerelease` (`auto` / `true` / `false`) and optional `draft` mode, and click **Run workflow**.

---

## 2. Building and Verifying a Release Locally

Run from the repository root in Windows PowerShell:

```powershell
# Default Portable GitHub Release ZIP + isolated temp-dir ZIP & SHA-256 smoke test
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
- `Playtest-QuickStart.txt` — Installation, SmartScreen guidance, keyboard shortcuts, in-game Debug & Test mode toggle, and `%LOCALAPPDATA%\WindPark\` save paths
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
