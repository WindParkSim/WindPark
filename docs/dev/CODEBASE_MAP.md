# WindPark — Codebase Navigation Map

Compact lookup mapping major WindPark subsystems and features to their canonical files. For architecture rationale see [`ARCHITECTURE.md`](ARCHITECTURE.md); for CLI flags and tooling see [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md).

## 1. Core Simulation Loop, State & Determinism
- **4-Stage Orchestrator:** `src/core/Orchestrator/SimulationOrchestrator.cs`
- **Canonical State Store & PRNG:** `src/core/Store/CanonicalStateStore.cs`, `src/core/Rng/DeterministicRng.cs`
- **OT Supervision & Latency:** `src/core/Supervision/SubsystemSupervisor.cs`, `src/core/Supervision/LatencyDelayQueue.cs`, `src/contracts/Supervision/SupervisionContracts.cs`
- **Map Loading & Scaled Buildout:** `src/core/Presets/MapPresetLoader.cs`, `src/core/Presets/ScenarioBuildoutHelper.cs`

## 2. Five Decoupled Simulation Engines (Zero Cross-Engine Imports)
- **Engine 1 — Weather & Site / Security:** `src/engines/weather-site/WeatherSiteEngine.cs`, `.QueueAndForecast.cs`, `WindDynamicsSubsystem.cs`, `src/engines/weather-site/SiteSecurityCoordinator.cs`, `src/contracts/Domains/NwsWeatherBulletinFormatter.cs`
- **Engine 2 — Turbines & 7 Subsystems:** `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs` (Core/Modules), `.Commands.cs`, `.FleetAutomation.cs`, `.Operations.cs`, `.CoolingAndBearings.cs`, `.ThermalAndDiagnostics.cs`, `.Yaw.cs`, `.OtControllers.cs`; `src/contracts/Domains/WakeConeGeometry.cs`
- **Engine 3 — Plant, BESS, Switchyard & POI Grid:** `src/engines/plant-bess-grid/PlantBessGridEngine.cs` (Core/Commands/Physics), `.AuxLoad.cs`, `.BessControl.cs`, `.AuxAndControlPower.cs`, `.Diesel.cs`, `.Emergency.cs`, `.TelemetryAndMarket.cs`, `.Upgrades.cs`, `.OtControllers.cs`; `src/contracts/Domains/BreakerControlPowerContracts.cs`; `src/adapters/SnapshotProjector/ConsumerGridPowerEvaluator.cs`
- **Engine 4 — Work Orders, LOTO, Crews & Emergency:** `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.cs` (Core), `.WorkOrders.cs`, `.WorkOrderLinks.cs`, `.FleetAndCrews.cs`, `.Burnout.cs`, `.EmergencyAndGates.cs`, `.ConstructionAndLogistics.cs`, `.PlantUpgrades.cs`; `src/contracts/Domains/DispatchCatalog.cs`, `src/contracts/Domains/DispatchContracts.cs`, `src/contracts/Presets/UpgradeCatalog.cs`
- **Engine 5 — Hidden Chaos Engine (`INTERNAL_ONLY`):** `src/engines/chaos-engine/ChaosEngine.cs`

## 3. Contracts, 4-Tier OT/SCADA Sensors & Chaos Firewall
- **Canonical Units, IDs & Envelopes:** `src/contracts/Common/UnitsAndIds.cs`, `src/contracts/Common/Envelopes.cs`, `src/contracts/Domains/DomainStates.cs`, `src/contracts/Domains/TurbineLockoutContracts.cs`, `src/contracts/Presets/PresetModels.cs`
- **4-Tier Controllers, Sensors & OEM Alerts:** `src/contracts/Domains/OtIdentifiers.cs`, `OtDisplayNaming.cs`, `OtMetadata.cs`, `SensorHealthContracts.cs` (Records & `ControllerModuleCatalog`), `OtControllerStateContracts.cs`, `SensorDescriptors.cs` (`.Turbine.cs`, `.PlantAndBess.cs`, `.WeatherAndSecurity.cs`), `SensorOemAlertCatalog.cs`, `SensorCatalog.Turbine.cs`, `SensorCatalog.PlantAndSite.cs`
- **Player-Safe Snapshot & Sensor Projection (Chaos Firewall):** `src/contracts/Runtime/ScadaSnapshot.cs`, `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs`, `src/adapters/SnapshotProjector/AuxSwitchyardFlowEvaluator.cs`, `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.cs` (Core), `.DescriptorEvaluator.cs`, `.Turbine.cs`, `.PlantAndSite.cs`

## 4. Session Host, Command Routing & `ACTION_BTN` Lifecycle
- **Session Lifecycle & Historians:** `src/adapters/Session/ISimulationSessionHost.cs`, `src/adapters/Session/SimulationSessionHost.cs`, `src/adapters/Session/StandbySimulationSessionHost.cs`, `src/adapters/Session/SensorHistoryStore.cs`, `src/adapters/Session/CrewAnalyticsStore.cs`, `src/adapters/Session/FinancialLedgerStore.cs`
- **Command Routing & `ACTION_BTN` Feedback:** `src/adapters/CommandRouter/CommandRouter.cs`, `src/adapters/Session/ScadaActionButtonTracker.cs`, `src/contracts/Common/ActionButtonCatalog.cs`, `src/contracts/Common/ActionButtonContracts.cs`, `src/ui/Theme/ActionButton.cs`, `src/ui/Helpers/ActionButtonDispatch.cs`
- **User Sensor Monitors & Launch CLI Flags:** `src/adapters/Session/UserSensorAlarmStore.cs`, `src/adapters/Session/SensorAlertHistoryStore.cs`, `src/adapters/Session/LaunchOptions.cs`

## 5. Persistence & Save Migrations (Offline Zero-Telemetry)
- **Models, Serialization & Migrations:** `src/persistence/SaveGameModels.cs`, `src/persistence/SaveGameSerializer.cs`, `src/persistence/SaveGameMigrator.cs`
- **Contained Local Slot I/O & Offline Diagnostics:** `src/persistence/SaveSlotRepository.cs`, `src/persistence/LocalUserDataCleaner.cs`, `src/persistence/DiagnosticSanitizer.cs`, `src/persistence/DiagnosticLogger.cs`, `src/persistence/DiagnosticBundleExporter.cs`

## 6. WPF SCADA Console, Operational Consoles & Helpers
- **App Entry & Startup Guard:** `src/app/App.xaml.cs`, `src/app/SingleInstanceGuard.cs`, `src/ui/Helpers/MainWindowPlacementHelper.cs`, `src/ui/Helpers/ScadaBootHydrationSequencer.cs`
- **Main Console, Reusable Controls & Theme:** `src/ui/MainWindow.xaml(.cs)`, `src/ui/AlarmStickyNoteWindow.xaml(.cs)`, `src/ui/Controls/ScadaWindowMenuBar.cs`, `src/ui/Controls/ScadaStatusBar.xaml(.cs)`, `src/ui/Controls/ScadaAlarmLongCard.xaml(.cs)`, `src/ui/ViewModels/ScadaAlarmPresentation.cs`, `src/ui/ViewModels/ScadaMainViewModel.cs` (Core), `.FiltersAndViews.cs`, `.SnapshotAndFleet.cs`, `.Commands.cs`, `src/ui/Theme/ScadaTheme.xaml`, `src/ui/Theme/ScadaTheme.Dark.xaml`, `src/ui/Theme/ScadaTheme.Light.xaml`, `src/ui/Theme/ScadaThemePalette.cs`, `src/ui/Theme/ScadaThemeManager.cs`, `src/ui/Theme/ScadaMenu.cs`, `src/ui/Theme/ScadaAlarmPalette.cs`
- **Key Operational Consoles:**
  - Turbines & Fleet: `src/ui/TurbineDetailWindow.xaml(.cs)`, `src/ui/ViewModels/TurbineDetailViewModel.cs` (Core), `.SnapshotAndDiagnostics.cs`, `.FleetAutomation.cs`, `.Controls.cs`, `.Tabs.cs`, `.Bl166.cs`, `.Phase4.cs`, `src/ui/Controls/TurbineStatusGaugesControl.cs`, `src/ui/Controls/TurbinePositionDialsControl.cs`, `src/ui/Controls/ScheduleWindowBarControl.cs`, `src/ui/Rendering/TurbineModelVisualCatalog.cs`, `src/ui/Rendering/TurbineMimicModel.cs`, `src/ui/Rendering/TurbineMimicRenderer*.cs`, `src/ui/Rendering/TurbineSwitchingRenderer.cs`, `src/ui/TurbineVisualPopoutWindow.xaml(.cs)`, `src/ui/FleetAutomationWindow.xaml(.cs)`, `src/ui/ViewModels/FleetAutomationViewModel.cs`, `src/ui/GlobalFeatheringWindow.xaml(.cs)`, `src/ui/ViewModels/GlobalFeatheringViewModel.cs`, `.Curtailment.cs`
  - BESS, Switchyard & Pop-Outs: `src/ui/BessGridControlWindow.xaml(.cs)`, `src/ui/BessControlsWindow.xaml(.cs)`, `src/ui/ViewModels/BessGridControlViewModel.cs`, `.Switchyard.cs`, `.ThermalAndRacks.cs`, `src/ui/Rendering/SwitchyardOneLineRenderer.cs`, `src/ui/SwitchyardOneLinePopoutWindow.xaml(.cs)`, `src/ui/PlantMimicWindow.xaml(.cs)`, `src/ui/Controls/PlantMimicLegendBar.xaml(.cs)`, `src/ui/SiteMapPopoutWindow.xaml(.cs)`, `src/ui/Rendering/SiteWakeMapRenderer.cs`, `src/ui/Rendering/PlantGridDiagramRenderer.cs`, `src/ui/Rendering/PlantGridMimicModel.cs`, `src/ui/Helpers/PopoutWindowRegistry.cs`
  - Dispatch, Crews & Inspections: `src/ui/DispatchOrderWindow.xaml(.cs)`, `src/ui/ViewModels/DispatchOrderViewModel.cs`, `.Preview.cs`, `src/ui/WorkOrderDetailWindow.xaml(.cs)`, `src/ui/ViewModels/WorkOrderDetailViewModel.cs`, `src/ui/Controls/WorkTicketView.xaml(.cs)`, `src/ui/ViewModels/WorkTicketPresentation.cs`, `src/ui/LinkWorkOrderDialog.xaml(.cs)`, `src/ui/Helpers/DispatchPriorityFormatter.cs`, `src/ui/CrewResourceStatusWindow.xaml(.cs)`, `src/ui/CrewDetailWindow.xaml(.cs)`, `src/ui/PostOpenPositionDialog.xaml(.cs)`, `src/ui/Helpers/InspectionTrackerCatalog.cs`, `docs/help/dispatch-ticketing-guide.html`
  - Sensors, OT Controllers, Alerts & Dashboards: `src/ui/SensorDetailWindow.xaml(.cs)`, `src/ui/CopyUserRulePreviewDialog.xaml(.cs)`, `src/ui/OtControllersWindow.xaml(.cs)`, `src/ui/ViewModels/OtControllersViewModel.cs`, `src/ui/OtControllerDetailWindow.xaml(.cs)`, `src/ui/ViewModels/OtControllerDetailViewModel.cs`, `src/ui/AlertsManagementWindow.xaml(.cs)`, `src/ui/PlantDashboardsWindow.xaml(.cs)`, `src/ui/FinancialReportWindow.xaml(.cs)`
  - Construction, Projects & Upgrades: `src/ui/FarmExpansionWindow.xaml(.cs)`, `src/ui/ViewModels/FarmExpansionViewModel.cs` + `.MatrixAndCatalog.cs`, `src/ui/NewProjectWalkthroughWindow.xaml(.cs)`, `src/ui/ViewModels/NewProjectWalkthroughViewModel.cs`, `src/ui/ViewModels/NewProjectTicketContext.cs`, `src/ui/ProjectCatalogBrowserWindow.xaml(.cs)`, `docs/help/construction-projects-guide.html`, `data/upgrades/upgrade-catalog.json`
- **Walkthroughs, Audio, Diagnostics, Settings & Dialog Chrome:** `src/ui/Helpers/UiDispatcher.cs`, `src/ui/Helpers/UiWalkthroughCatalog.cs`, `src/ui/Helpers/UiWalkthroughOverlay.cs`, `src/ui/Helpers/StatusBarHintTracker.cs`, `src/ui/Helpers/DiagnosticExportHelper.cs`, `src/ui/Helpers/DialogSizeMemory.cs`, `src/ui/Helpers/ScadaTooltipController.cs`, `src/ui/Helpers/UsStateOutlineCatalog.cs`, `src/ui/Rendering/MapFieldPreviewRenderer.cs`, `src/ui/Audio/ScadaAudioService.cs`, `src/ui/Audio/UserSettingsModels.cs`, `src/ui/Debug/DebugTag.cs`

## 7. Schemas, Data Catalog, Backlog & Developer Tooling
- **JSON Schemas (Source of Truth):** `schemas/common/`, `schemas/domains/`, `schemas/presets/`, `schemas/runtime/`
- **Markdown-First Catalog -> JSON Presets:** `docs/catalog/{maps,events,wrenches}/` -> `uv run tools/catalog-generator/generate_presets.py` -> `data/`
- **Modular Backlog & Archive:** `BACKLOG.md` (generated), `docs/backlog/BL-*.md`, `docs/BACKLOG_ARCHIVE.md`, `uv run tools/backlog/backlog.py`
- **Developer Docs & References:** `docs/dev/README.md`, `docs/dev/ARCHITECTURE.md`, `docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md`, `docs/dev/performance-profiling.md`, `docs/dev/PLAYTESTING.md`, `docs/ui/action-btn-reference.html` (frozen visual reference), `docs/ui/scada-alarm-cards-mockup.html` (locked `BL-093` alarm card reference)
- **Stress-Test & Profiling:** `src/adapters/Demo/StressTestScenarioBuilder.cs`, `src/adapters/Demo/StressTestPhasePlan.cs`, `src/core/Diagnostics/StressTestProfiler.cs`, `src/ui/Helpers/StressTestUiChurnDriver.cs`
- **Validators, Profiling, Visual Capture & Packaging:** `uv run tools/schema-validator/validate.py`, `uv run tools/copy-audit/scan_copy.py`, `uv run tools/site/check_site_seo.py`, `uv run tools/site/sync_release.py`, `.config/dotnet-tools.json`, `src/contracts/Diagnostics/WindParkPerfEventSource.cs`, `src/headless/Playtester/`, `tests/fixtures/playtest-procedures.json`, `tests/WindPark.UI.Tests/WpfThreadingAuditTests.cs`, `tools/Profile-WindPark.ps1`, `tools/perf/analyze_perf.py`, `tests/WindPark.UI.Tests/WpfVisualCaptureHelper.cs`, `tools/Collect-WindParkDiagnostics.ps1`, `tools/Check-GitHygiene.ps1`, `tools/Watch-PrChecks.ps1`, `tools/publish-release.ps1`

## 8. Lean Build & Test Iteration Commands
- **Fast targeted loop during active edits:**
  ```powershell
  dotnet test tests/WindPark.Tests.csproj --no-restore --nologo -v minimal --filter "FullyQualifiedName~<TestClass>"
  dotnet test tests/WindPark.UI.Tests/WindPark.UI.Tests.csproj --no-restore --nologo -v minimal --filter "FullyQualifiedName~<TestClass>"
  ```
- **Pre-commit full verification gate:**
  ```powershell
  uv run tools/schema-validator/validate.py
  uv run tools/backlog/backlog.py validate
  uv run python -m unittest discover -s tests/backlog -v
  uv run python -m unittest discover -s tests/perf -v
  dotnet build WindPark.sln -c Release --nologo
  dotnet test WindPark.sln --no-build -c Release --nologo -v minimal
  ```
