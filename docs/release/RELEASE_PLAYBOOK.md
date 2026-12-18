# WindPark Release & SteamPipe Playbook (`BL-003`)

WindPark ships as an **unpacked, multi-file, self-contained Windows 11 (`win-x64`)** distribution designed directly around Steamworks SteamPipe delta-patching recommendations (no `.msi`/installer wrapper, no `PublishSingleFile` monolith bloat, and zero `.pdb` symbols).

## 1. Building a Playtest Release Locally

Run from the repository root in Windows PowerShell:

```powershell
# Default playtest build (v0.5.0-playtest)
.\tools\publish-release.ps1

# Custom version + isolated temp-dir manifest verification
.\tools\publish-release.ps1 -Version "0.5.0-playtest" -SmokeTest

# Dry-run configuration & source path check (writes nothing to dist/)
.\tools\publish-release.ps1 -Version "0.5.0-playtest" -DryRun
```

> **Note:** If Windows PowerShell has a Restricted script execution policy on your machine, you can run the script with `powershell -ExecutionPolicy Bypass -File .\tools\publish-release.ps1` (or configure `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`).

### Generated Outputs (under git-ignored `dist/`)
- `dist/WindPark-win-x64/` — Unpacked, SteamPipe-ready self-contained build:
  - `WindPark.App.exe` + self-contained .NET 10 Windows runtime DLLs (zero `.pdb` files)
  - `data/` — Full recursive copy of `maps/`, `events/`, `wrenches/`, `turbines/`, `dispatch/`, and optional `audio/`
  - `Launch-Debug-UI.cmd` — Launches `WindPark.App.exe -debug-ui`
  - `Playtest-QuickStart.txt` — Playtester instructions (including SmartScreen *"More info → Run anyway"* note for unsigned builds and `%LOCALAPPDATA%\WindPark\` save/audio paths)
- `dist/WindPark-v<Version>-win-x64.zip` — Portable archive + printed SHA-256 checksum for pre-Steam playtesters (omit with `-SkipZip`).

## 2. Optional Authenticode Code Signing

Early playtest builds ship unsigned by default. When a code-signing certificate is ready, pass either a Windows certificate store thumbprint or a `.pfx` file:

```powershell
# Sign using a certificate installed in the Windows Certificate Store
.\tools\publish-release.ps1 -Version "1.0.0-rc1" -CertThumbprint "<CERT_SHA1_THUMBPRINT>"

# Sign using a PFX file
.\tools\publish-release.ps1 -Version "1.0.0-rc1" -PfxPath "C:\certs\windpark.pfx" -PfxPassword "<PASSWORD>"
```

## 3. Steamworks SteamPipe Upload Templates

Templates live in `docs/release/`:
- `docs/release/steampipe-app-build.vdf` — Master app build script pointing `ContentRoot` at `..\..\dist\WindPark-win-x64`
- `docs/release/steampipe-depot-win64.vdf` — Windows x64 depot mapping excluding `*.pdb`, `*.log`, `*.dmp`, and `saves/*`

Before your first upload:
1. Replace the placeholder `"AppID" "480"` and `"DepotID" "481"` with your real Steamworks IDs.
2. Run a local preview build first (`"Preview" "1"` in `steampipe-app-build.vdf`):
   ```powershell
   steamcmd.exe +login <steam_build_account> +run_app_build "$PWD\docs\release\steampipe-app-build.vdf" +quit
   ```
3. Inspect the generated manifest under `dist/steampipe-output/`, flip `"Preview" "0"`, and re-run to upload to your Steamworks branch.
