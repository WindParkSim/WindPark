# WindPark — Codebase Navigation Map

Compact index mapping WindPark subsystems to their canonical entry points. See [`ARCHITECTURE.md`](ARCHITECTURE.md) and [`DEVELOPER_TOOLS_AND_FLAGS.md`](DEVELOPER_TOOLS_AND_FLAGS.md).

## 1. Core Loop, State & Determinism (`src/core/`)
- **4-Stage Orchestrator:** `src/core/Orchestrator/SimulationOrchestrator.cs`
- **State Store & PRNG:** `src/core/Store/CanonicalStateStore.cs`, `src/core/Rng/DeterministicRng.cs`
- **OT Supervision & Latency:** `src/core/Supervision/SubsystemSupervisor.cs`, `src/core/Supervision/LatencyDelayQueue.cs`, `src/contracts/Supervision/SupervisionContracts.cs`
- **Presets & Buildout:** `src/core/Presets/MapPresetLoader.cs`, `src/core/Presets/ScenarioBuildoutHelper.cs`

## 2. Five Decoupled Simulation Engines (`src/engines/*`, Zero Cross-Engine Imports)
- **Weather & Site:** `src/engines/weather-site/WeatherSiteEngine.cs`, `.ControllersAndHelpers.cs`, `.QueueAndForecast.cs`, `WindDynamicsSubsystem.cs`, `src/engines/weather-site/SiteSecurityCoordinator.cs`
- **Turbines & Subsystems:** `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs`, `.Commands.cs`, `.ChaosEffects.cs`, `.ServiceCompletions.cs`, `.FleetAutomation.cs`, `.Operations.cs`, `.Transitions.cs`, `.CoolingAndBearings.cs`, `.ThermalAndDiagnostics.cs`, `.Yaw.cs`, `.OtControllers.cs`
- **Plant, BESS & Grid:** `src/engines/plant-bess-grid/PlantBessGridEngine.cs`, `.Commands.cs`, `.FinancialSettlement.cs`, `.Contracts.cs`, `.AuxLoad.cs`, `.BessControl.cs`, `.AuxAndControlPower.cs`, `.Diesel.cs`, `.Emergency.cs`, `.TelemetryAndMarket.cs`, `.Upgrades.cs`, `.OtControllers.cs`
- **Work, LOTO, Crews & Emergency:** `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.cs`, `.ActiveExecution.cs`, `.WorkOrders.cs`, `.WorkOrderLifecycle.cs`, `.WorkOrderLinks.cs`, `.FleetAndCrews.cs`, `.Burnout.cs`, `.EmergencyAndGates.cs`, `.ConstructionAndLogistics.cs`, `.SubstationAndBessExpansion.cs`, `.PlantUpgrades.cs`
- **Hidden Chaos Engine (`INTERNAL_ONLY`):** `src/engines/chaos-engine/ChaosEngine.cs`

## 3. Contracts, 4-Tier OT/SCADA & Snapshot Projection
- **Units, Envelopes & Catalogs:** `src/contracts/Common/UnitsAndIds.cs`, `src/contracts/Common/Envelopes.cs`, `src/contracts/Common/EventCatalog.cs`, `src/contracts/Common/CommandMetadataCatalog.cs`, `src/contracts/Domains/DomainStates.cs`, `.PlantAndInternal.cs`, `src/contracts/Domains/ContractsDomainContracts.cs`, `src/contracts/Domains/TurbineLockoutContracts.cs`, `src/contracts/Presets/PresetModels.cs`, `src/contracts/Presets/UpgradeCatalog.cs`, `src/contracts/Presets/ContractCatalog.cs`
- **4-Tier OT Hierarchy & Sensors:** `src/contracts/Domains/OtIdentifiers.cs`, `OtDisplayNaming.cs`, `OtMetadata.cs`, `SensorHealthContracts.cs`, `OtControllerStateContracts.cs`, `SensorDescriptors.cs` (`.Turbine.cs`, `.TurbineExtended.cs`, `.PlantAndBess.cs`, `.BessRacks.cs`, `.WeatherAndSecurity.cs`), `SensorOemAlertCatalog.cs`, `SensorCatalog.Turbine.cs`, `SensorCatalog.PlantAndSite.cs`
- **Dispatch & Physics Helpers:** `src/contracts/Domains/DispatchCatalog.cs`, `src/contracts/Domains/DispatchContracts.cs`, `src/contracts/Domains/BreakerControlPowerContracts.cs`, `src/contracts/Domains/WakeConeGeometry.cs`, `src/contracts/Domains/NwsWeatherBulletinFormatter.cs`
- **Player-Safe Snapshot Projection:** `src/contracts/Runtime/ScadaSnapshot.cs`, `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs`, `src/adapters/SnapshotProjector/AuxSwitchyardFlowEvaluator.cs`, `src/adapters/SnapshotProjector/ConsumerGridPowerEvaluator.cs`, `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.cs` (`.DescriptorEvaluator.cs`, `.Turbine.cs`, `.PlantAndSite.cs`)

## 4. Session Host, Command Routing & `ACTION_BTN` (`src/adapters/`)
- **Session & Historians:** `src/adapters/Session/ISimulationSessionHost.cs`, `src/adapters/Session/SimulationSessionHost.cs` (`.CommandsAndAlarms.cs`, `.LoopAndHistorian.cs`), `src/adapters/Session/StandbySimulationSessionHost.cs`, `src/adapters/Session/SensorHistoryStore.cs`, `src/adapters/Session/CrewAnalyticsStore.cs`, `src/adapters/Session/FinancialLedgerStore.cs`
- **Routing, `ACTION_BTN` & Monitors:** `src/adapters/CommandRouter/CommandRouter.cs`, `src/adapters/Session/ScadaActionButtonTracker.cs`, `src/contracts/Common/ActionButtonCatalog.cs`, `src/contracts/Common/ActionButtonContracts.cs`, `src/adapters/Session/UserSensorAlarmStore.cs`, `src/adapters/Session/SensorAlertHistoryStore.cs`, `src/adapters/Session/LaunchOptions.cs`

## 5. Persistence & Save Migrations (`src/persistence/WindPark.Persistence.csproj`)
- **Serialization & Migrations:** `src/persistence/SaveGameModels.cs`, `src/persistence/SaveGameSerializer.cs`, `src/persistence/SaveGameMigrator.cs`
- **Local Slot I/O & Offline Diagnostics:** `src/persistence/SaveSlotRepository.cs`, `src/persistence/LocalUserDataCleaner.cs`, `src/persistence/DiagnosticSanitizer.cs`, `src/persistence/DiagnosticLogger.cs`, `src/persistence/DiagnosticBundleExporter.cs`

## 6. WPF SCADA UI, Consoles & Renderers (`src/app/`, `src/ui/`)
- **App Entry & Chrome:** `src/app/App.xaml.cs`, `src/app/SingleInstanceGuard.cs`, `src/ui/MainWindow.xaml(.cs)`, `src/ui/MainWindow.ConsolesAndVisuals.cs`, `src/ui/ReportsDetailWindow.xaml(.cs)`, `src/ui/SensorsSummaryDefaultViewDialog.xaml(.cs)`, `src/ui/Controls/ScadaWindowMenuBar.cs`, `src/ui/Controls/ScadaStatusBar.xaml(.cs)`, `src/ui/Controls/ScadaAlarmLongCard.xaml(.cs)`, `src/ui/ViewModels/ScadaMainViewModel.cs` (`.Rows.cs`, `.FiltersAndViews.cs`, `.SnapshotAndFleet.cs`, `.Commands.cs`, `.AlertsBrowser.cs`, `.ReportsSummary.cs`), `src/ui/ViewModels/ReportsDetailViewModel.cs`
- **Theme & `ACTION_BTN`:** `src/ui/Theme/ScadaTheme.xaml`, `src/ui/Theme/ScadaTheme.Dark.xaml`, `src/ui/Theme/ScadaTheme.Warm.xaml`, `src/ui/Theme/ScadaTheme.Light.xaml`, `src/ui/Theme/ScadaIcons.xaml`, `src/ui/Theme/ScadaThemePalette.cs`, `src/ui/Theme/ScadaThemeManager.cs`, `src/ui/Theme/ActionButton.cs`, `src/ui/Helpers/ActionButtonDispatch.cs`
- **Shared Rev 6 Controls:** `src/ui/Controls/ScadaPriorityBadge.xaml(.cs)`, `src/ui/Controls/ScadaMovingAnalogIndicator.xaml(.cs)`, `src/ui/Controls/ScadaWatchToggleButton.xaml(.cs)`, `src/ui/Controls/ScadaOpenWindowLink.xaml(.cs)`, `src/ui/Controls/ScadaTriageAccordionRow.xaml(.cs)`
- **Turbines & Fleet:** `src/ui/TurbineDetailWindow.xaml(.cs)`, `src/ui/ViewModels/TurbineDetailViewModel.cs` (`.SnapshotAndDiagnostics.cs`, `.FleetAutomation.cs`, `.Controls.cs`, `.Tabs.cs`, `.Bl166.cs`, `.Phase4.cs`), `src/ui/Rendering/TurbineMimicRenderer*.cs`, `src/ui/Rendering/TurbineSwitchingRenderer.cs`, `src/ui/TurbineVisualPopoutWindow.xaml(.cs)`, `src/ui/FleetAutomationWindow.xaml(.cs)`, `src/ui/PlantPoliciesWindow.xaml(.cs)`
- **BESS, Switchyard & Wallboards:** `src/ui/BessGridControlWindow.xaml(.cs)`, `src/ui/BessControlsWindow.xaml(.cs)`, `src/ui/ViewModels/BessGridControlViewModel.cs` (`.Switchyard.cs`, `.ThermalAndRacks.cs`), `src/ui/Rendering/SwitchyardOneLineRenderer.cs`, `src/ui/SwitchyardOneLinePopoutWindow.xaml(.cs)`, `src/ui/PlantMimicWindow.xaml(.cs)`, `src/ui/SiteMapPopoutWindow.xaml(.cs)`, `src/ui/Rendering/SiteWakeMapRenderer.cs`, `src/ui/Rendering/PlantGridDiagramRenderer.cs` (`.Primitives.cs`), `src/ui/Helpers/WallboardWindowHelper.cs`, `src/ui/Helpers/PopoutWindowRegistry.cs`
- **Dispatch, Crews, Sensors & OT:** `src/ui/DispatchOrderWindow.xaml(.cs)`, `src/ui/ViewModels/DispatchOrderViewModel.cs` (`.Preview.cs`), `src/ui/WorkOrderDetailWindow.xaml(.cs)`, `src/ui/Controls/WorkTicketView.xaml(.cs)`, `src/ui/ViewModels/WorkTicketPresentation.cs`, `src/ui/CrewResourceStatusWindow.xaml(.cs)`, `src/ui/CrewDetailWindow.xaml(.cs)`, `src/ui/SensorDetailWindow.xaml(.cs)`, `src/ui/OtControllersWindow.xaml(.cs)`, `src/ui/OtControllerDetailWindow.xaml(.cs)`, `src/ui/AlertsManagementWindow.xaml(.cs)`, `src/ui/PlantDashboardsWindow.xaml(.cs)`, `src/ui/FinancialReportWindow.xaml(.cs)`, `src/ui/ContractsWindow.xaml(.cs)`, `src/ui/ViewModels/ContractsViewModel.cs`
- **Projects, Helpers & Audio:** `src/ui/FarmExpansionWindow.xaml(.cs)`, `src/ui/ViewModels/FarmExpansionViewModel.cs` (`.MatrixAndCatalog.cs`), `src/ui/NewProjectWalkthroughWindow.xaml(.cs)`, `src/ui/ProjectCatalogBrowserWindow.xaml(.cs)`, `src/ui/Helpers/UiDispatcher.cs`, `src/ui/Helpers/ObservableCollectionSync.cs`, `src/ui/Helpers/DialogSizeMemory.cs`, `src/ui/Helpers/TurbineStatusFormatter.cs`, `src/ui/Rendering/LotoVisualHelper.cs`, `src/ui/Rendering/PlantDashboardChartRenderer.cs`, `src/ui/Audio/ScadaAudioService.cs`, `src/ui/Debug/DebugTag.cs`

## 7. Schemas, Catalog, Guardrails & Tooling
- **Schemas & Presets:** `schemas/common/`, `schemas/domains/`, `schemas/presets/`, `schemas/runtime/`, `docs/catalog/{maps,events,wrenches}/`, `tools/catalog-generator/generate_presets.py`, `data/`
- **Backlog & Docs:** `BACKLOG.md`, `docs/backlog/`, `docs/BACKLOG_ARCHIVE.md`, `tools/backlog/backlog.py`, `docs/dev/README.md`, `docs/dev/ECONOMY_BALANCE_GUIDE.md`, `docs/dev/performance-profiling.md`, `docs/dev/PLAYTESTING.md`, `docs/ui/action-btn-reference.html`, `docs/ui/isa101-ui-alignment-reference.html`, `docs/ui/iconography-reference.html`, `tools/export-ui-icon-pack.py`
- **Guardrail Suites & Profiling:** `.editorconfig`, `tests/CodeSmellAndArchitectureHygieneTests.cs`, `tests/Security/ArchitecturalBoundaryGuardrailTests.cs`, `tests/WindPark.UI.Tests/WpfThreadingAuditTests.cs`, `tests/WindPark.UI.Tests/Isa101ComplianceGuardrailTests.cs`, `tools/schema-validator/validate.py`, `tools/copy-audit/scan_copy.py`, `tools/Profile-WindPark.ps1`, `tools/perf/analyze_perf.py`, `tools/Check-GitHygiene.ps1`, `tools/Watch-PrChecks.ps1`, `tools/publish-release.ps1`

## 8. Lean Build & Test Commands
```powershell
# Targeted test loop
dotnet test tests/WindPark.Tests.csproj --no-restore --nologo -v minimal --filter "FullyQualifiedName~<TestClass>"
dotnet test tests/WindPark.UI.Tests/WindPark.UI.Tests.csproj --no-restore --nologo -v minimal --filter "FullyQualifiedName~<TestClass>"

# Full pre-commit gate
uv run tools/schema-validator/validate.py
uv run tools/copy-audit/scan_copy.py
uv run tools/backlog/backlog.py validate
dotnet build WindPark.sln -c Release --nologo
dotnet test WindPark.sln --no-build -c Release --nologo -v minimal
```
