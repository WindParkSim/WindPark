using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class ImmediateUiFeedbackTests
{
    private sealed class FakeSessionHost : ISimulationSessionHost
    {
        public FakeSessionHost(ScadaSnapshot initial)
        {
            CurrentSnapshot = initial;
        }

        public List<CommandEnvelope> SubmittedCommands { get; } = new();

        public string MapTitle => "UI Feedback Test";
        public string MapId => "nebraska-great-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; set; }
        public int SpeedMultiplier { get; private set; } = 1;
        public bool IsPaused { get; private set; }

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public CommandValidationResult SubmitCommand(CommandEnvelope command)
        {
            SubmittedCommands.Add(command);
            return new CommandValidationResult(true);
        }

        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) =>
            throw new NotSupportedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, string.Empty);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) => SpeedMultiplier = multiplier;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ScadaSnapshot CreateSnapshot(
        long tick = 10,
        BessPcsMode bessMode = BessPcsMode.IDLE,
        PlantPosture posture = PlantPosture.NORMAL_AUTO_DISPATCH,
        PlantPosture? targetPosture = null,
        IReadOnlyList<ElectricalAssetState>? electricalAssets = null,
        TurbineUnitState? turbineOverride = null)
    {
        var turbine = turbineOverride ?? new TurbineUnitState(
            TurbineId: "TUR-001",
            ModelId: "wp-3mw-dfig-v1",
            Archetype: DrivetrainArchetype.GEARED_DFIG,
            FeederId: "FDR-001",
            Position: new Point2D(0, 0),
            OperationalState: TurbineOperationalState.NOMINAL,
            ActivePowerMw: 2.4,
            DerateCapPct: 100.0,
            BreakerClosed: true,
            HousingSealIntegrityPct: 100.0,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false,
            Sensors: SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG));

        var assets = electricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();

        return new ScadaSnapshot(
            SchemaVersion: "0.2.0",
            Tick: tick,
            WeatherSite: new WeatherSiteState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                FreeStreamWindSpeedMps: 9.5,
                GustWindSpeedMps: 11.0,
                WindDirectionDeg: 240.0,
                AirDensityKgM3: 1.225,
                AmbientTempC: 18.0,
                PrecipitationMmph: 0.0,
                CraneMobilizationAllowed: true,
                RoadTransitMultiplier: 1.0,
                TurbineWindSamples: new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.2.0", tick, [turbine]),
            PlantBessGrid: new PlantBessGridState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                PlantPosture: posture,
                AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
                BessPcsMode: bessMode,
                BessSocPct: 72.5,
                BessSohPct: 99.0,
                PoiExportMw: 2.4,
                SpotPriceUsdPerMwh: 55.0,
                CashBalanceUsd: 2_500_000.0,
                TickRevenueUsd: 2.2,
                TickOpexUsd: 0.5,
                TargetPlantPosture: targetPosture,
                ElectricalAssets: assets),
            WorkEmergency: new WorkEmergencyState("0.2.0", tick, 5.0, 1, 0, 0),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(2.4, 100.0, 80.0, 0, 0),
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>());
    }

    [Fact]
    public void BessModeButton_UpdatesUiImmediatelyOnClick_AndReconcilesOnConfirmingSnapshot()
    {
        var session = new FakeSessionHost(CreateSnapshot(tick: 10, bessMode: BessPcsMode.IDLE));
        using var vm = new ScadaMainViewModel(session);

        var initialIdleBorder = vm.BessIdleBorder;
        var initialChargeBorder = vm.BessChargeBorder;
        Assert.Contains("IDLE STANDBY", vm.BessSystemSummaryDisplay);

        // Click Charge: UI must update IMMEDIATELY before any new simulation tick arrives!
        vm.SetBessModeCommand.Execute("CHARGE_ARBITRAGE");

        Assert.Single(session.SubmittedCommands, c => c.CommandType == CommandType.SET_BESS_PCS_MODE);
        Assert.Equal(BessPcsMode.IDLE, session.CurrentSnapshot.PlantBessGrid.BessPcsMode); // Engine state NOT mutated directly!
        Assert.Contains("SWITCHING → CHARGE...", vm.BessSystemSummaryDisplay);
        Assert.NotEqual(initialChargeBorder, vm.BessChargeBorder);
        Assert.NotEqual(initialIdleBorder, vm.BessIdleBorder);

        // Next tick confirms BESS PCS mode switched -> UI reconciles cleanly to confirmed CHARGING state!
        var confirmed = CreateSnapshot(tick: 11, bessMode: BessPcsMode.CHARGE_ARBITRAGE);
        session.CurrentSnapshot = confirmed;
        vm.ApplySnapshot(confirmed);

        Assert.Contains("CHARGING (-4 MW)", vm.BessSystemSummaryDisplay);
    }

    [Fact]
    public void SystemBreaker_ShowsImmediateOpeningState_BlocksDuplicateClicks_AndReconcilesOnSnapshot()
    {
        var session = new FakeSessionHost(CreateSnapshot(tick: 10));
        using var vm = new ScadaMainViewModel(session);

        Assert.Equal("138kV POI: CLOSED", vm.SubstationBreakerLabel);

        // Click POI breaker: immediately updates to OPENING... and blocks duplicate click before engine tick!
        vm.ToggleSystemBreakerCommand.Execute("SUB-001");
        Assert.Equal("138kV POI: OPENING...", vm.SubstationBreakerLabel);
        var subRow = vm.ElectricalAssets.Single(a => a.AssetId == "SUB-001");
        Assert.Equal("OPENING...", subRow.StatusLabel);
        Assert.False(subRow.CanIsolateOrRestore);

        // Second rapid click while opening is ignored (prevents double-toggling!)
        vm.ToggleSystemBreakerCommand.Execute("SUB-001");
        Assert.Single(session.SubmittedCommands, c => c.CommandType == CommandType.ISOLATE_ELECTRICAL_ASSET);

        // Confirming snapshot arrives with SUB-001 breaker open -> reconciles cleanly!
        var updatedAssets = DispatchPricingPolicy.CreateDefaultElectricalAssets()
            .Select(a => a.AssetId == "SUB-001" ? a with { BreakerClosed = false } : a)
            .ToList();
        var confirmed = CreateSnapshot(tick: 11, electricalAssets: updatedAssets);
        session.CurrentSnapshot = confirmed;
        vm.ApplySnapshot(confirmed);

        Assert.Equal("138kV POI: OPEN", vm.SubstationBreakerLabel);
        var confirmedRow = vm.ElectricalAssets.Single(a => a.AssetId == "SUB-001");
        Assert.Equal("ISOLATED", confirmedRow.StatusLabel);
        Assert.True(confirmedRow.CanIsolateOrRestore);
    }

    [Fact]
    public void PlantEmergencyShutdown_ShowsImmediateRedBannerAndReconcilesAcrossPhases()
    {
        var session = new FakeSessionHost(CreateSnapshot(tick: 10, posture: PlantPosture.NORMAL_AUTO_DISPATCH));
        using var vm = new ScadaMainViewModel(session)
        {
            ConfirmFleetEmergencyStop = _ => true
        };

        Assert.Equal("PLANT EMERGENCY", vm.PlantEmergencyButtonLabel);
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.PlantEmergencyBannerVisibility);
        Assert.Equal(WindPark.UI.Controls.ScadaStatusSeverity.Nominal, vm.TopPlantStatusSeverity);
        Assert.Equal("PLANT ONLINE", vm.TopPlantStatusBadgeText);
        Assert.True(vm.PlantEmergencyStopCommand.CanExecute(null));

        vm.PlantEmergencyStopCommand.Execute(null);
        Assert.Equal("ISOLATING PLANT...", vm.PlantEmergencyButtonLabel);
        Assert.Equal(System.Windows.Visibility.Visible, vm.PlantEmergencyBannerVisibility);
        Assert.Equal(WindPark.UI.Controls.ScadaStatusSeverity.Critical, vm.TopPlantStatusSeverity);
        Assert.Equal("GENERAL ALARM", vm.TopPlantStatusBadgeText);
        Assert.Contains("PLANT EMERGENCY TRIP ACTIVE", vm.TopPlantStatusMessageText);
        Assert.Contains("PLANT EMERGENCY TRIP ACTIVE", vm.PlantEmergencyBannerText);
        Assert.False(vm.PlantEmergencyStopCommand.CanExecute(null));

        // Step 8 awaiting safety inspection keeps banner visible and button locked.
        var step8Tick = CreateSnapshot(tick: 18, posture: PlantPosture.EMERGENCY_PLANT_TRIP);
        step8Tick = step8Tick with
        {
            PlantBessGrid = step8Tick.PlantBessGrid with
            {
                PlantEmergencyActive = true,
                PlantEmergencyInitiatedTick = 11,
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                PlantSafetyInspectionPassed = false
            }
        };
        session.CurrentSnapshot = step8Tick;
        vm.ApplySnapshot(step8Tick);
        Assert.Equal("INSPECTION REQ", vm.PlantEmergencyButtonLabel);
        Assert.Equal(System.Windows.Visibility.Visible, vm.PlantEmergencyBannerVisibility);
        Assert.Contains("SAFETY INSPECTION REQUIRED", vm.PlantEmergencyBannerText);
        Assert.False(vm.PlantEmergencyStopCommand.CanExecute(null));

        // Safety inspection passed -> button unlocks as SYS ARM!
        var readyTick = step8Tick with
        {
            Tick = 95,
            PlantBessGrid = step8Tick.PlantBessGrid with
            {
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_READY_FOR_RESET,
                PlantSafetyInspectionPassed = true
            }
        };
        session.CurrentSnapshot = readyTick;
        vm.ApplySnapshot(readyTick);
        Assert.Equal("SYS ARM", vm.PlantEmergencyButtonLabel);
        Assert.Equal(System.Windows.Visibility.Visible, vm.PlantEmergencyBannerVisibility);
        Assert.Contains("SYS ARM", vm.PlantEmergencyBannerText, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.PlantEmergencyStopCommand.CanExecute(null));

        // Reset complete -> banner collapses cleanly!
        var clearedTick = CreateSnapshot(tick: 98, posture: PlantPosture.NORMAL_AUTO_DISPATCH);
        session.CurrentSnapshot = clearedTick;
        vm.ApplySnapshot(clearedTick);
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.PlantEmergencyBannerVisibility);
        Assert.Equal(WindPark.UI.Controls.ScadaStatusSeverity.Nominal, vm.TopPlantStatusSeverity);
        Assert.Equal("PLANT ONLINE", vm.TopPlantStatusBadgeText);
        Assert.Equal("PLANT EMERGENCY", vm.PlantEmergencyButtonLabel);
    }

    [Fact]
    public void TurbineDetailViewModel_ShowsImmediatePendingCommandBanner_AndReconcilesOnTransition()
    {
        var session = new FakeSessionHost(CreateSnapshot(tick: 10));
        using var vm = new TurbineDetailViewModel(session, "TUR-001");

        // Order Spin-Down / Park -> UI immediately updates status bar before next tick!
        vm.ParkCommand.Execute(null);
        Assert.Equal("SPIN-DOWN ORDERED", vm.ActiveCommandBadge);
        Assert.Equal("COMMANDED", vm.UnitControlBadgeText);
        Assert.Single(session.SubmittedCommands, c => c.CommandType == CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK);

        // Confirming tick arrives with real physical TransitionPhase -> hands off seamlessly!
        var baseUnit = session.CurrentSnapshot.TurbineFleet.Turbines[0];
        var spinningDown = baseUnit with { TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH, TransitionTicksRemaining = 3 };
        var confirmed = CreateSnapshot(tick: 11, turbineOverride: spinningDown);
        session.CurrentSnapshot = confirmed;
        vm.ApplySnapshot(confirmed);

        Assert.Equal("IN TRANSITION", vm.UnitControlBadgeText);
        Assert.NotEqual("SPIN-DOWN ORDERED", vm.ActiveCommandBadge);
    }

    [Fact]
    public void SensorDetailViewModel_RebootImmediatelyDisablesButtonAndShowsPendingState()
    {
        var session = new FakeSessionHost(CreateSnapshot(tick: 10));
        var baseUnit = session.CurrentSnapshot.TurbineFleet.Turbines[0];
        string firstSensorId = baseUnit.Sensors![0].SensorId;
        var vm = new SensorDetailViewModel(session, firstSensorId);

        Assert.True(vm.CanReboot);
        Assert.Equal("Reboot Sensor", vm.RebootButtonLabel);

        vm.MarkRebootOrdered();
        Assert.False(vm.CanReboot);
        Assert.Equal("Reboot Ordered...", vm.RebootButtonLabel);
        Assert.Equal(WindPark.Contracts.Common.ActionButtonLifecycleState.EXECUTING, vm.RebootButtonActionState);

        // Confirming tick reports active RTU reboot countdown -> seamlessly hands off to Rebooting (2m)...
        var updatedSensors = baseUnit.Sensors!
            .Select(s => string.Equals(s.SensorId, firstSensorId, StringComparison.OrdinalIgnoreCase)
                ? s with { RebootTicksRemaining = 2 }
                : s)
            .ToList();
        var confirmed = CreateSnapshot(tick: 11, turbineOverride: baseUnit with { Sensors = updatedSensors });
        session.CurrentSnapshot = confirmed;
        vm.RefreshFromSnapshot(confirmed);

        Assert.False(vm.CanReboot);
        Assert.Equal("Rebooting (2m)...", vm.RebootButtonLabel);
    }

    [Fact]
    public void CrewResourceStatusViewModel_CrewRestButton_UpdatesImmediatelyWithGreyedOutStatusAndCountdown()
    {
        var snap = CreateSnapshot(tick: 10);
        var vm = new CrewResourceStatusViewModel(snap);

        // Plant field crew shows CREW REST button; contractors & emergency services hide it.
        var alpha = Assert.Single(vm.PlantCrews);
        Assert.Equal(System.Windows.Visibility.Visible, alpha.CrewRestButtonVisibility);
        Assert.True(alpha.CanOrderCrewRest);
        Assert.Equal("CREW REST", alpha.CrewRestButtonLabel);
        Assert.All(vm.ExternalContractors, c => Assert.Equal(System.Windows.Visibility.Collapsed, c.CrewRestButtonVisibility));
        Assert.All(vm.LocalEmergencyUnits, c => Assert.Equal(System.Windows.Visibility.Collapsed, c.CrewRestButtonVisibility));

        // Immediately on ordering CREW REST: card greys out to CREW REST, shows 24h 00m countdown, disables button, keeps HomeStation!
        vm.MarkCrewRestOrdered(alpha.CrewId, snap);
        var pending = Assert.Single(vm.PlantCrews);
        Assert.Equal("CREW REST", pending.StatusLabel);
        Assert.False(pending.CanOrderCrewRest);
        Assert.Equal("RESTING", pending.CrewRestButtonLabel);
        Assert.Equal(System.Windows.Visibility.Visible, pending.RestCountdownVisibility);
        Assert.Contains("24h 00m", pending.RestCountdownDisplay);
        Assert.Contains("On-Site Maintenance Bay", pending.StationAndEtaDisplay);

        // Confirming snapshot with engine CREW_REST countdown (18h 30m = 1110m) reconciles cleanly!
        var roster = DispatchCatalog.CreateInitialCrewRoster()
            .Select(c => c.CrewId == alpha.CrewId
                ? c with { Status = CrewOperationalStatus.CREW_REST, CooldownTicksRemaining = 1110, FatiguePct = 22.5 }
                : c)
            .ToList();
        var restingSnap = snap with
        {
            Tick = 11,
            WorkEmergency = snap.WorkEmergency with { CrewRoster = roster }
        };
        vm.ApplySnapshot(restingSnap);

        var confirmed = Assert.Single(vm.PlantCrews);
        Assert.Equal("CREW REST", confirmed.StatusLabel);
        Assert.Contains("18h 30m", confirmed.RestCountdownDisplay);
        Assert.Contains("5x Mandatory Rest Recovery", confirmed.FatigueAndCooldownDisplay);
        Assert.False(confirmed.CanOrderCrewRest);
    }

    [Fact]
    public void CrewResourceStatusViewModel_HidesEmergencyDispatchCost_AndDisplaysContractorRestDetails()
    {
        var snap = CreateSnapshot(tick: 10);
        var vm = new CrewResourceStatusViewModel(snap);

        // Emergency vehicle cards and header summary MUST NOT display dispatch costs ("$0 Dispatch Cost" / "free") in Crew Status window!
        Assert.DoesNotContain("$0", vm.EmergencyFalseCallSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("free", vm.EmergencyFalseCallSummary, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(vm.LocalEmergencyUnits);
        Assert.All(vm.LocalEmergencyUnits, u =>
        {
            Assert.DoesNotContain("$0", u.FatigueAndCooldownDisplay, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Dispatch Cost", u.FatigueAndCooldownDisplay, StringComparison.OrdinalIgnoreCase);
        });
        Assert.All(vm.RemoteMutualAidUnits, u =>
        {
            Assert.DoesNotContain("$0", u.FatigueAndCooldownDisplay, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Dispatch Cost", u.FatigueAndCooldownDisplay, StringComparison.OrdinalIgnoreCase);
        });

        // External contractors display 2.5x standby recovery and <= 10% 12h auto-rest on standby.
        Assert.NotEmpty(vm.ExternalContractors);
        Assert.All(vm.ExternalContractors, c =>
        {
            Assert.Contains("Auto 12h Rest <= 10%", c.FatigueAndCooldownDisplay);
            Assert.Contains("2.5x", c.FatigueAndCooldownDisplay);
            Assert.Equal(System.Windows.Visibility.Collapsed, c.CrewRestButtonVisibility);
        });

        // When an external contractor enters automatic 12-hour CREW_REST, card greys out with 12h countdown & 10x recovery details!
        var restingRoster = DispatchCatalog.CreateInitialCrewRoster()
            .Select(c => c.CrewId == "contractor-civil-1"
                ? c with { Status = CrewOperationalStatus.CREW_REST, CooldownTicksRemaining = 720, FatiguePct = 8.0 }
                : c)
            .ToList();
        vm.ApplySnapshot(snap with
        {
            Tick = 11,
            WorkEmergency = snap.WorkEmergency with { CrewRoster = restingRoster }
        });

        var restingContractor = Assert.Single(vm.ExternalContractors, c => c.CrewId == "contractor-civil-1");
        Assert.Equal("CREW REST", restingContractor.StatusLabel);
        Assert.Equal(System.Windows.Visibility.Visible, restingContractor.RestCountdownVisibility);
        Assert.Contains("12h 00m", restingContractor.RestCountdownDisplay);
        Assert.Contains("10x Contractor Rest Recovery", restingContractor.FatigueAndCooldownDisplay);
        Assert.Equal(System.Windows.Visibility.Collapsed, restingContractor.CrewRestButtonVisibility);
    }

    [Fact]
    public void AlarmInspectImpactedUnit_SelectsTurbineUpdatesTelemetry_AndRequestsTurbineDetailDialog()
    {
        var baseSnap = CreateSnapshot(tick: 10);
        var tur1 = baseSnap.TurbineFleet.Turbines[0];
        var tur2 = tur1 with
        {
            TurbineId = "TUR-002",
            ActivePowerMw = 1.1,
            OperationalState = TurbineOperationalState.DERATED,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-002", DrivetrainArchetype.GEARED_DFIG)
        };
        var alarm = TestEventFactory.Create(
            EventId: "evt-tur2-warn",
            Tick: 10,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-002",
            EventType: "GEARBOX_TEMP_WARNING",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-201",
            Summary: "[TUR-002] Gearbox temperature elevated.");

        var snap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with { Turbines = [tur1, tur2] },
            ActiveAlerts = [alarm]
        };

        var session = new FakeSessionHost(snap);
        using var vm = new ScadaMainViewModel(session);
        string? openedDetailTurbineId = null;
        vm.OpenTurbineDetailRequested = id => openedDetailTurbineId = id;

        // Initially TUR-001 is selected in the right-hand telemetry card.
        Assert.Equal("TUR-001", vm.SelectedTurbineId);
        var alarmRow = Assert.Single(vm.ActiveAlarms);
        vm.SelectedAlarm = alarmRow;
        Assert.Equal(System.Windows.Visibility.Visible, vm.SelectedAlarmHasUnitVisibility);

        // Click "Inspect Impacted Unit" -> selects TUR-002, updates telemetry card, AND opens TurbineDetailWindow for TUR-002!
        vm.SelectImpactedUnitCommand.Execute(null);

        Assert.Equal("TUR-002", vm.SelectedTurbineId);
        Assert.Equal("DERATED", vm.SelectedStateDisplay);
        Assert.Equal(WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentInfo, vm.SelectedStateBrush);
        Assert.Equal("TUR-002", openedDetailTurbineId);

        // Verify thermal derate surfaces amber "THERMAL ALERT" instead of amber "DERATED".
        var thermalSnap = snap with
        {
            TurbineFleet = snap.TurbineFleet with
            {
                Turbines = [tur1, tur2 with { ThermalDerateActive = true, AmbientThermalDeratePct = 15.0 }]
            }
        };
        session.CurrentSnapshot = thermalSnap;
        vm.ApplySnapshot(thermalSnap);
        Assert.Equal("THERMAL ALERT", vm.SelectedStateDisplay);
        Assert.Equal(WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentWarn, vm.SelectedStateBrush);
    }

    [Fact]
    public void ScadaAlarm_SwitchesFromBoldToNormalWhenClicked_WithoutAcknowledging_AndPersistsAcrossTicks()
    {
        var baseSnap = CreateSnapshot(tick: 10);
        var alarm1 = TestEventFactory.Create(
            EventId: "evt-read-1",
            Tick: 10,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            EventType: "GEARBOX_TEMP_WARNING",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-201",
            Summary: "[TUR-001] Gearbox temp warning.");
        var alarm2 = TestEventFactory.Create(
            EventId: "evt-unread-2",
            Tick: 10,
            SourceEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            EventType: "GRID_ADVISORY",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GRID-101",
            Summary: "[SUB-001] Grid advisory.");

        var snap = baseSnap with { ActiveAlerts = [alarm1, alarm2] };
        var session = new FakeSessionHost(snap);
        using var vm = new ScadaMainViewModel(session);

        // Both alarms start unread (Bold).
        Assert.Equal(2, vm.ActiveAlarms.Count);
        Assert.All(vm.ActiveAlarms, a =>
        {
            Assert.False(a.IsRead);
            Assert.Equal(System.Windows.FontWeights.Bold, a.RowFontWeight);
        });

        // Clicking alarm1 switches its font immediately to Normal WITHOUT acknowledging it!
        vm.SelectedAlarm = vm.ActiveAlarms[0];
        Assert.True(vm.ActiveAlarms[0].IsRead);
        Assert.Equal(System.Windows.FontWeights.Normal, vm.ActiveAlarms[0].RowFontWeight);
        Assert.False(vm.ActiveAlarms[1].IsRead);
        Assert.Equal(System.Windows.FontWeights.Bold, vm.ActiveAlarms[1].RowFontWeight);
        Assert.DoesNotContain(session.SubmittedCommands, c => c.CommandType == CommandType.ACKNOWLEDGE_ALARM);

        // Closing the detail panel & applying a later snapshot keeps alarm1 Normal and alarm2 Bold!
        vm.CloseAlarmDetailCommand.Execute(null);
        Assert.Null(vm.SelectedAlarm);
        var nextSnap = snap with { Tick = 11 };
        session.CurrentSnapshot = nextSnap;
        vm.ApplySnapshot(nextSnap);

        var row1After = Assert.Single(vm.ActiveAlarms, a => a.EventId == "evt-read-1");
        var row2After = Assert.Single(vm.ActiveAlarms, a => a.EventId == "evt-unread-2");
        Assert.True(row1After.IsRead);
        Assert.Equal(System.Windows.FontWeights.Normal, row1After.RowFontWeight);
        Assert.Equal(1.0, row1After.RowBorderThickness.Left);
        Assert.False(row2After.IsRead);
        Assert.Equal(System.Windows.FontWeights.Bold, row2After.RowFontWeight);
        Assert.Equal(2.0, row2After.RowBorderThickness.Left);
    }

    [Fact]
    public void UnreadAlarms_ShowTypeMatchedOutlineBorder_AndClickingSubstantiallyDimsReadPalette()
    {
        var baseSnap = CreateSnapshot(tick: 10);
        var alarms = new List<EventEnvelope>
        {
            TestEventFactory.Create("evt-crit", 10, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_FIRE", AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "FIRE-901", "[TUR-001] Fire alarm."),
            TestEventFactory.Create("evt-warn", 10, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "GEARBOX_WARNING", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "GEAR-201", "[TUR-001] Gearbox temp warning."),
            TestEventFactory.Create("evt-info", 10, EngineId.WORK_FLEET_EMERGENCY, "PLT-01", "CREW_REPORT", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "CREW-102", "[PLT-01] Crew on site."),
            TestEventFactory.Create("evt-loto", 10, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "LOTO_INTERLOCK", AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202", "[TUR-001] LOTO interlock active.", new Dictionary<string, string> { ["isLoto"] = "true" }),
            TestEventFactory.Create("evt-adv", 10, EngineId.PLANT_BESS_GRID, "SUB-001", "GRID_ADVISORY", AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "GRID-101", "[SUB-001] Grid advisory.")
        };

        var snap = baseSnap with
        {
            ActiveAlerts = alarms.Where(static e => e.Channel == EventChannel.ALERT).ToList(),
            ActiveMessages = alarms.Where(static e => e.Channel == EventChannel.MESSAGE).ToList()
        };
        var session = new FakeSessionHost(snap);
        using var vm = new ScadaMainViewModel(session);

        // Rev 6 3-layer routing: 4 actionable alerts + 1 field message in ActiveMessages.
        Assert.Equal(4, vm.ActiveAlarms.Count);
        Assert.Single(vm.ActiveMessages);

        // Every unread alarm has a clear 2px color-matched outline border distinct by alert type.
        var unreadBorderColors = new HashSet<System.Windows.Media.Color>();
        foreach (var row in vm.ActiveAlarms)
        {
            Assert.False(row.IsRead);
            Assert.Equal(2.0, row.RowBorderThickness.Left);
            var borderColor = ((System.Windows.Media.SolidColorBrush)row.RowBorderBrush).Color;
            unreadBorderColors.Add(borderColor);
        }
        Assert.Equal(4, unreadBorderColors.Count);

        // Clicking each alarm substantially dims its border, background, code, and tick colors immediately!
        static double RelativeLuminance(System.Windows.Media.Brush brush)
        {
            var c = ((System.Windows.Media.SolidColorBrush)brush).Color;
            return (0.2126 * c.R) + (0.7152 * c.G) + (0.0722 * c.B);
        }

        foreach (var row in vm.ActiveAlarms)
        {
            double unreadBorderLum = RelativeLuminance(row.RowBorderBrush);
            double unreadBgLum = RelativeLuminance(row.RowBackgroundBrush);
            double unreadCodeLum = RelativeLuminance(row.CodeForegroundBrush);
            double unreadTickLum = RelativeLuminance(row.TickForegroundBrush);

            var changedProps = new HashSet<string>();
            row.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName))
                {
                    changedProps.Add(e.PropertyName);
                }
            };

            vm.SelectedAlarm = row;

            Assert.True(row.IsRead);
            Assert.Equal(1.0, row.RowBorderThickness.Left);
            Assert.Contains(nameof(AlarmRowItem.RowBorderThickness), changedProps);
            Assert.Contains(nameof(AlarmRowItem.RowBorderBrush), changedProps);
            Assert.Contains(nameof(AlarmRowItem.RowBackgroundBrush), changedProps);
            Assert.Contains(nameof(AlarmRowItem.CodeForegroundBrush), changedProps);
            Assert.Contains(nameof(AlarmRowItem.TickForegroundBrush), changedProps);

            Assert.True(RelativeLuminance(row.RowBorderBrush) < unreadBorderLum * 0.55, $"{row.AlarmCodeDisplay} read border should be substantially dimmed");
            Assert.True(RelativeLuminance(row.RowBackgroundBrush) < unreadBgLum * 0.70, $"{row.AlarmCodeDisplay} read background should be dimmed");
            Assert.True(RelativeLuminance(row.CodeForegroundBrush) < unreadCodeLum * 0.65, $"{row.AlarmCodeDisplay} read code text should be substantially dimmed");
            Assert.True(RelativeLuminance(row.TickForegroundBrush) < unreadTickLum * 0.60, $"{row.AlarmCodeDisplay} read tick text should be substantially dimmed");
        }
    }

    [Fact]
    public void TurbineDetailViewModel_CrossThreadActionButtonStatesChanged_DoesNotThrowOnCollectionView()
    {
        Exception? failure = null;
        var owner = new System.Threading.Thread(() =>
        {
            TurbineDetailViewModel? vm = null;
            try
            {
                // Intentionally no Dispatcher exists on this thread prior to construction.
                Assert.Null(System.Windows.Threading.Dispatcher.FromThread(System.Threading.Thread.CurrentThread));

                var session = new FakeSessionHost(CreateSnapshot(tick: 10));
                vm = new TurbineDetailViewModel(session, "TUR-001");
                vm.ApplySnapshot(session.CurrentSnapshot);

                // InitializeTabViews calls CollectionViewSource.GetDefaultView, which lazily attaches a Dispatcher.
                Assert.NotNull(System.Windows.Threading.Dispatcher.FromThread(System.Threading.Thread.CurrentThread));

                // Seed a tracked button entry so ActionButtons.Reset() raises StatesChanged from a ThreadPool thread.
                vm.ParkCommand.Execute(null);
                Assert.NotEmpty(session.SubmittedCommands);
                var actionButtons = ((ISimulationSessionHost)session).ActionButtons;
                actionButtons.RecordSubmission(session.SubmittedCommands[0], isPaused: false);
                System.Threading.Tasks.Task.Run(() => actionButtons.Reset()).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                vm?.Cleanup();
                System.Windows.Threading.Dispatcher.FromThread(System.Threading.Thread.CurrentThread)?.InvokeShutdown();
            }
        });
        owner.Start();
        owner.Join();

        Assert.Null(failure);
    }
}
