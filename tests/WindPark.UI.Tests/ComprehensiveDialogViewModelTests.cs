using System.IO;
using System.Windows;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-013 comprehensive headless ViewModel &amp; dialog state tests covering:
/// 1) GlobalFeatheringViewModel (consolidated fleet policies, profiles, offshore shadow-flicker disable),
/// 2) TurbineDetailViewModel (per-turbine heater/HVAC/yaw/untwist/derate/LOTO &amp; immediate pending states),
/// 3) GameMenuViewModel (5-slot save management, custom plant names, delete refresh),
/// 4) CrewResourceStatusViewModel (hire/dismiss gating &amp; immediate pending 24h Crew Rest feedback),
/// 5) SensorDetailViewModel &amp; AlertsManagementViewModel (watch, reboot, OEM silence, USR-* CRUD),
/// 6) WorkOrderDetailViewModel (priority edits, lead-days clamp, freight expedite &amp; cancel commands).
/// </summary>
public sealed class ComprehensiveDialogViewModelTests
{
    private sealed class RecordingSessionHost : ISimulationSessionHost
    {
        private readonly SimulationSessionHost _inner;
        private ScadaSnapshot? _overrideSnapshot;

        public RecordingSessionHost(SimulationSessionHost inner)
        {
            _inner = inner;
        }

        public List<CommandEnvelope> SubmittedCommands { get; } = new();

        public void SetOverrideSnapshot(ScadaSnapshot? snapshot) => _overrideSnapshot = snapshot;

        public string MapTitle => _inner.MapTitle;
        public string MapId => _inner.MapId;
        public string? CustomPlantName => _inner.CustomPlantName;
        public string EffectivePlantName => _inner.EffectivePlantName;
        public bool AutosaveEnabled => _inner.AutosaveEnabled;
        public int AutosaveIntervalHours => _inner.AutosaveIntervalHours;
        public bool AutosaveOnExit => _inner.AutosaveOnExit;
        public string? ActiveSaveSlotId => _inner.ActiveSaveSlotId;
        public bool DebugUiEnabled => _inner.DebugUiEnabled;
        public ScadaSnapshot CurrentSnapshot => _overrideSnapshot ?? _inner.CurrentSnapshot;
        public int SpeedMultiplier => _inner.SpeedMultiplier;
        public bool IsPaused => _inner.IsPaused;

        public event Action<ScadaSnapshot>? SnapshotUpdated
        {
            add => _inner.SnapshotUpdated += value;
            remove => _inner.SnapshotUpdated -= value;
        }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x
        {
            add => _inner.SpeedAutoResetTo1x += value;
            remove => _inner.SpeedAutoResetTo1x -= value;
        }
        public event Action? WatchedSensorsChanged
        {
            add => _inner.WatchedSensorsChanged += value;
            remove => _inner.WatchedSensorsChanged -= value;
        }
        public event Action? UserAlarmRulesChanged
        {
            add => _inner.UserAlarmRulesChanged += value;
            remove => _inner.UserAlarmRulesChanged -= value;
        }
        public event Action? SilencedSensorAlertsChanged
        {
            add => _inner.SilencedSensorAlertsChanged += value;
            remove => _inner.SilencedSensorAlertsChanged -= value;
        }
        public event Action<string>? SessionSaved
        {
            add => _inner.SessionSaved += value;
            remove => _inner.SessionSaved -= value;
        }
        public event Action<string>? PlantNameChanged
        {
            add => _inner.PlantNameChanged += value;
            remove => _inner.PlantNameChanged -= value;
        }

        public void SetCustomPlantName(string? customName) => _inner.SetCustomPlantName(customName);
        public void ConfigureAutosave(bool enabled, int intervalHours, bool saveOnExit) => _inner.ConfigureAutosave(enabled, intervalHours, saveOnExit);

        public CommandValidationResult SubmitCommand(CommandEnvelope command)
        {
            SubmittedCommands.Add(command);
            return _inner.SubmitCommand(command);
        }

        public bool SaveNow(string? overrideSlotId = null) => _inner.SaveNow(overrideSlotId);
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => _inner.GetSensorHistory(sensorId);
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => _inner.GetSensorAlertHistory(sensorId);
        public bool IsSensorWatched(string sensorId) => _inner.IsSensorWatched(sensorId);
        public void SetSensorWatched(string sensorId, bool watched) => _inner.SetSensorWatched(sensorId, watched);
        public IReadOnlySet<string> GetWatchedSensorIds() => _inner.GetWatchedSensorIds();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => _inner.IsTurbineComponentWatched(turbineId, componentKey);
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) => _inner.SetTurbineComponentWatched(turbineId, componentKey, displayName, watched);
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => _inner.GetWatchlistEntries();
        public bool RemoveWatchlistEntry(string entryId) => _inner.RemoveWatchlistEntry(entryId);
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => _inner.GetUserAlarmRules(sensorId);
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) =>
            _inner.AddUserAlarmRule(sensorId, comparisonOp, thresholdValue, severity, customLabel);
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) =>
            _inner.UpdateUserAlarmRule(ruleId, comparisonOp, thresholdValue, severity, customLabel, enabled);
        public bool DeleteUserAlarmRule(string ruleId) => _inner.DeleteUserAlarmRule(ruleId);
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) =>
            _inner.CopyUserAlarmRuleToSimilarSensors(ruleId);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => _inner.IsOemSensorAlertSilenced(sensorId, alarmCode);
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => _inner.SetOemSensorAlertSilenced(sensorId, alarmCode, silenced);
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => _inner.GetSilencedOemSensorAlertKeys();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => _inner.GetDailyFinancialLedger();
        public double GetLedgerCashBalanceUsd() => _inner.GetLedgerCashBalanceUsd();
        public double GetLedgerOpeningCashBalanceUsd() => _inner.GetLedgerOpeningCashBalanceUsd();
        public void SetSpeedMultiplier(int multiplier) => _inner.SetSpeedMultiplier(multiplier);
        public void SetPaused(bool paused) => _inner.SetPaused(paused);
        public void Start() => _inner.Start();
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => _inner.StepOnceAsync(cancellationToken);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => _inner.DebugJumpTicksAsync(tickCount, cancellationToken);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => _inner.GetDebugHiddenDiagnostics();
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => _inner.ExportDebugDiagnosticDump(outputDirectory);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }

    private static RecordingSessionHost CreateSession(string mapId, ulong seed, SaveSlotRepository? repo = null, string? slotId = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        var host = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId,
            saveRepository: repo,
            activeSaveSlotId: slotId);
        return new RecordingSessionHost(host);
    }

    [Fact]
    public async Task GlobalFeatheringViewModel_ConsolidatedPolicies_Profiles_AndOffshoreShadowFlickerDisable()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"wp-bl013-gf-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            await using var onshoreSession = CreateSession("nebraska-great-plains", 91013UL);
            var store = new FeatheringProfileStore(Path.Combine(tempRoot, "profiles.json"));
            var vm = new GlobalFeatheringViewModel(onshoreSession, store);

            Assert.True(vm.FleetRows.Count >= 4);
            Assert.Single(vm.SavedProfiles);
            Assert.Equal(FeatheringProfileStore.OemDefaultProfileName, vm.SavedProfiles[0].ProfileName);
            Assert.True(vm.SavedProfiles[0].IsBuiltIn);
            Assert.False(vm.CanDeleteSelectedProfile);
            Assert.False(vm.DeleteSelectedProfileCommand.CanExecute(null));
            Assert.True(vm.ShadowFlickerToggleEnabled);
            Assert.True(vm.ToggleShadowFlickerCommand.CanExecute(null));

            // 1. Consolidated fleet policies trigger immediate pending UI states & typed commands
            vm.SetFleetBladeHeaterModeCommand.Execute("MANUAL_ON");
            Assert.Contains("PENDING", vm.FleetHeaterSummary);
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.SET_TURBINE_BLADE_HEATER_MODE && c.Payload["mode"] == "MANUAL_ON");

            vm.ToggleIceExclusionCommand.Execute(null);
            Assert.Contains("Engaging Ice-Throw Exclusion", vm.IceExclusionButtonLabel);
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.ENFORCE_EXCLUSION_LOCKOUT && c.Payload["active"] == "true");

            vm.SetFleetHvacModeCommand.Execute("SMOKE_RECIRC");
            Assert.Contains("PENDING", vm.FleetHvacSummary);
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.SET_TURBINE_HVAC_MODE && c.Payload["mode"] == "SMOKE_RECIRC");

            vm.SetWildlifePolicyCommand.Execute("AUTO_SMART");
            Assert.Contains("PENDING", vm.WildlifePolicySummary);
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.SET_CURTAILMENT_MODE
                && c.Payload.TryGetValue("wildlifeMode", out var wm) && wm == "AUTO_SMART");

            vm.ToggleShadowFlickerCommand.Execute(null);
            Assert.Contains("Enabling Shadow Flicker", vm.ShadowFlickerButtonLabel);
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.SET_CURTAILMENT_MODE
                && c.Payload.TryGetValue("shadowFlickerEnabled", out var sf) && sf == "true");

            // 2. TUR-000 fleet-wide master row sets pitch program and yaw steer across all active turbines
            Assert.Equal("TUR-000", vm.FleetMasterRow.TurbineId);
            Assert.True(vm.FleetMasterRow.IsFleetMaster);
            onshoreSession.SubmittedCommands.Clear();

            vm.FleetMasterRow.SelectedAlgorithmSpec = PitchAlgorithmCatalog.Get(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR);
            vm.FleetMasterRow.SelectedYawOption = vm.FleetMasterRow.AvailableYawOptions.First(o => Math.Abs(o.OffsetDeg - 10.0) < 0.01);
            foreach (var row in vm.FleetRows)
            {
                Assert.Contains(onshoreSession.SubmittedCommands, c =>
                    c.CommandType == CommandType.SET_TURBINE_PITCH_ALGORITHM
                    && c.TargetEntityId == row.TurbineId
                    && c.Payload["algorithm"] == "CONSERVATIVE_LOW_WEAR");
                Assert.Contains(onshoreSession.SubmittedCommands, c =>
                    c.CommandType == CommandType.SET_WAKE_STEERING_OFFSET
                    && c.TargetEntityId == row.TurbineId
                    && c.Payload["offsetDeg"] == "10.0");
            }

            // 3. Per-turbine override switches TUR-000 to Mixed state; OEM Default recalls nominal + 0° across all units
            var firstRow = vm.FleetRows[0];
            firstRow.SelectedAlgorithmSpec = PitchAlgorithmCatalog.Get(PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED);
            firstRow.SelectedYawOffsetDeg = 15.0;
            Assert.True(firstRow.IsTransitioning);
            Assert.Equal(15.0, firstRow.CurrentIntendedYawOffsetDeg, 2);
            Assert.Equal("MIXED FLEET PROGRAMS", vm.FleetMasterRow.ActiveAlgoDisplayName);
            Assert.Null(vm.FleetMasterRow.SelectedAlgorithmSpec);

            // Attempt to overwrite built-in OEM Default is cleanly rejected
            vm.NewProfileName = "OEM Default";
            vm.SaveCurrentProfileCommand.Execute(null);
            Assert.Contains("built-in", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

            vm.NewProfileName = "Storm Wake Split";
            vm.SaveCurrentProfileCommand.Execute(null);
            Assert.Contains(vm.SavedProfiles, p => p.ProfileName == "Storm Wake Split");
            Assert.True(vm.CanDeleteSelectedProfile);
            Assert.True(vm.DeleteSelectedProfileCommand.CanExecute(null));

            // Recall built-in OEM Default -> resets EVERY turbine to BALANCED_NOMINAL + 0° neutral yaw
            onshoreSession.SubmittedCommands.Clear();
            vm.SelectedProfile = vm.SavedProfiles.First(p => p.ProfileName == FeatheringProfileStore.OemDefaultProfileName);
            Assert.False(vm.CanDeleteSelectedProfile);
            vm.ApplySelectedProfileCommand.Execute(null);
            foreach (var row in vm.FleetRows)
            {
                Assert.Contains(onshoreSession.SubmittedCommands, c =>
                    c.CommandType == CommandType.SET_TURBINE_PITCH_ALGORITHM
                    && c.TargetEntityId == row.TurbineId
                    && c.Payload["algorithm"] == "BALANCED_NOMINAL");
                Assert.Contains(onshoreSession.SubmittedCommands, c =>
                    c.CommandType == CommandType.SET_WAKE_STEERING_OFFSET
                    && c.TargetEntityId == row.TurbineId
                    && c.Payload["offsetDeg"] == "0.0");
            }

            // Recall custom saved profile -> restores per-turbine mix & yaw offsets
            onshoreSession.SubmittedCommands.Clear();
            vm.SelectedProfile = vm.SavedProfiles.First(p => p.ProfileName == "Storm Wake Split");
            vm.ApplySelectedProfileCommand.Execute(null);
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.SET_TURBINE_PITCH_ALGORITHM
                && c.TargetEntityId == firstRow.TurbineId
                && c.Payload["algorithm"] == "HIGH_WIND_LOAD_SHED");
            Assert.Contains(onshoreSession.SubmittedCommands, c =>
                c.CommandType == CommandType.SET_WAKE_STEERING_OFFSET
                && c.TargetEntityId == firstRow.TurbineId
                && c.Payload["offsetDeg"] == "15.0");

            // Delete custom profile succeeds, leaving OEM Default intact & non-deletable
            vm.DeleteSelectedProfileCommand.Execute(null);
            Assert.Single(vm.SavedProfiles);
            Assert.Equal(FeatheringProfileStore.OemDefaultProfileName, vm.SavedProfiles[0].ProfileName);

            // 4. Offshore map disables residential shadow flicker compliance
            await using var offshoreSession = CreateSession("virginia-atlantic-offshore", 91014UL);
            var offshoreStore = new FeatheringProfileStore(Path.Combine(tempRoot, "offshore-profiles.json"));
            var offshoreVm = new GlobalFeatheringViewModel(offshoreSession, offshoreStore);

            Assert.False(offshoreVm.ShadowFlickerToggleEnabled);
            Assert.False(offshoreVm.ToggleShadowFlickerCommand.CanExecute(null));
            Assert.Contains("Offshore", offshoreVm.ShadowFlickerButtonLabel, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task TurbineDetailViewModel_DirectControls_ImmediatePendingFeedback_AndLotoGating()
    {
        await using var session = CreateSession("nebraska-great-plains", 91015UL);
        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        using var vm = new TurbineDetailViewModel(session, tid);

        Assert.True(vm.ControlsUnlocked);
        // Online turbine cannot engage LOTO ON until parked; LOTO OFF and Spin-Up / Run are Selected
        Assert.False(vm.CanEngageLoto);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RemoveLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RestartActionState);

        // Per-turbine Blade Heater, HVAC, Yaw Offset, Untwist, Derate
        vm.SetBladeHeaterModeCommand.Execute("MANUAL_ON");
        Assert.Contains("SWITCHING → MANUAL_ON", vm.BladeHeaterStatusText);
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.SET_TURBINE_BLADE_HEATER_MODE && c.TargetEntityId == tid && c.Payload["mode"] == "MANUAL_ON");

        vm.SetHvacModeCommand.Execute("SMOKE_RECIRC");
        Assert.Contains("SWITCHING → SMOKE_RECIRC", vm.HvacStatusText);
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.SET_TURBINE_HVAC_MODE && c.TargetEntityId == tid && c.Payload["mode"] == "SMOKE_RECIRC");

        vm.SetYawOffsetCommand.Execute("15");
        Assert.Contains("SLEWING → +15°", vm.YawStatusText);
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.SET_WAKE_STEERING_OFFSET && c.TargetEntityId == tid && c.Payload["offsetDeg"] == "15.0");

        vm.YawUntwistCommand.Execute(null);
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.COMMAND_YAW_UNTWIST && c.TargetEntityId == tid);

        vm.DerateCommand.Execute("60");
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.SET_TURBINE_DERATE_CAP && c.TargetEntityId == tid && c.Payload["derateCapPct"] == "60");

        // Park the unit in projected snapshot -> LOTO becomes enabled
        var parkedSnap = WithModifiedTurbine(session.CurrentSnapshot, tid, t => t with
        {
            ParkedByOperator = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            TransitionPhase = TurbineTransitionPhase.NONE
        });
        session.SetOverrideSnapshot(parkedSnap);
        vm.ApplySnapshot(parkedSnap);
        Assert.True(vm.CanToggleLoto);
        Assert.Equal("Engage LOTO", vm.LotoButtonLabel);

        // Click Engage LOTO -> immediate pending lock feedback & command submission
        vm.ToggleLotoCommand.Execute(null);
        Assert.Equal("Engaging LOTO...", vm.LotoButtonLabel);
        Assert.False(vm.CanToggleLoto);
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.ENGAGE_TURBINE_LOTO && c.TargetEntityId == tid);

        // Confirm LOTO locked in snapshot -> controls lock out & button switches to Remove LOTO
        var lockedSnap = WithModifiedTurbine(parkedSnap, tid, t => t with
        {
            LotoLocked = true,
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
        });
        session.SetOverrideSnapshot(lockedSnap);
        vm.ApplySnapshot(lockedSnap);
        Assert.Equal("LOTO (LOCKED OUT)", vm.StateLabel);
        Assert.Equal("Remove LOTO", vm.LotoButtonLabel);
        Assert.True(vm.CanToggleLoto);
        Assert.False(vm.ControlsUnlocked);
    }

    [Fact]
    public async Task GameMenuViewModel_StartsWithSingleEmptySlot_GrowsDynamically_AndUnifiesSelectionLabels()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"wp-bl013-gm-{Guid.NewGuid():N}");
        try
        {
            var repo = new SaveSlotRepository(Path.Combine(tempRoot, "saves"));
            var startupVm = new GameMenuViewModel(repo, activeSlotId: null, isStartupLaunch: true);

            // Starts with 1 clean empty slot, unselected with disabled Start New Map button.
            Assert.Single(startupVm.Slots);
            Assert.False(startupVm.Slots[0].IsOccupied);
            Assert.Equal("slot-1", startupVm.Slots[0].SlotId);
            Assert.Equal("EMPTY", startupVm.Slots[0].StateBadgeText);
            Assert.Null(startupVm.SelectedSlot);
            Assert.False(startupVm.CanProceed);
            Assert.False(startupVm.CanDeleteSelected);
            Assert.Equal(Visibility.Collapsed, startupVm.DeleteSelectedVisibility);
            Assert.Equal("Start New Map", startupVm.ProceedButtonLabel);
            Assert.Equal(Visibility.Collapsed, startupVm.ReturnButtonVisibility);

            // Selecting the empty card activates Start New Map and keeps Delete hidden.
            startupVm.SelectedSlot = startupVm.Slots[0];
            Assert.True(startupVm.CanProceed);
            Assert.False(startupVm.CanDeleteSelected);
            Assert.Equal("Start New Map", startupVm.ProceedButtonLabel);

            // Save 6 careers (> legacy 5-slot cap) to verify dynamic unlimited growth + always 1 trailing empty card!
            for (int n = 1; n <= 6; n++)
            {
                string sid = $"slot-{n}";
                await using var s = CreateSession("nebraska-great-plains", (ulong)(91016 + n), repo, sid);
                if (n == 2)
                {
                    s.SetCustomPlantName("Sandhills Apex Wind");
                }
                Assert.True(s.SaveNow(sid));
            }

            var inGameVm = new GameMenuViewModel(repo, activeSlotId: "slot-2", isStartupLaunch: false);
            Assert.Equal(Visibility.Visible, inGameVm.ReturnButtonVisibility);
            Assert.Equal(7, inGameVm.Slots.Count); // 6 occupied + 1 new empty slot-7!
            Assert.Equal("slot-2", inGameVm.Slots[0].SlotId); // Active session pinned first!
            Assert.True(inGameVm.Slots[0].IsOccupied);
            Assert.True(inGameVm.Slots[0].IsCurrentActiveSlot);
            Assert.Equal("ACTIVE", inGameVm.Slots[0].StateBadgeText);
            Assert.Equal("Sandhills Apex Wind", inGameVm.Slots[0].TitleText);
            Assert.False(inGameVm.Slots[^1].IsOccupied);
            Assert.Equal("slot-7", inGameVm.Slots[^1].SlotId);

            // Starts unselected even when occupied saves exist!
            Assert.Null(inGameVm.SelectedSlot);
            Assert.False(inGameVm.CanProceed);
            Assert.False(inGameVm.CanDeleteSelected);

            // Selecting occupied slot -> button says Load Map and Delete activates.
            inGameVm.SelectedSlot = inGameVm.Slots[0];
            Assert.True(inGameVm.CanProceed);
            Assert.True(inGameVm.CanDeleteSelected);
            Assert.Equal(Visibility.Visible, inGameVm.DeleteSelectedVisibility);
            Assert.Equal("Load Map", inGameVm.ProceedButtonLabel);

            // Selecting trailing empty slot -> button switches to Start New Map and Delete hides.
            inGameVm.SelectedSlot = inGameVm.Slots[^1];
            Assert.True(inGameVm.CanProceed);
            Assert.False(inGameVm.CanDeleteSelected);
            Assert.Equal("Start New Map", inGameVm.ProceedButtonLabel);

            // Deleting slot-2 removes it cleanly without leaving blank gaps (5 occupied + 1 empty = 6 cards).
            Assert.True(inGameVm.DeleteSlot("slot-2"));
            Assert.Equal(6, inGameVm.Slots.Count);
            Assert.DoesNotContain(inGameVm.Slots, s => s.SlotId == "slot-2");
            Assert.Equal(1, inGameVm.Slots.Count(static s => !s.IsOccupied));
            Assert.Null(inGameVm.SelectedSlot);
            Assert.False(inGameVm.CanProceed);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CrewResourceStatusViewModel_HireDismissGating_AndPendingCrewRestFeedback()
    {
        await using var session = CreateSession("nebraska-great-plains", 91017UL);
        var snap = session.CurrentSnapshot;

        // Ensure roster has 1 plant crew, max 2 hireable, sufficient cash -> CanHire = true, CanDismiss = false
        var baseSnap = snap with
        {
            PlantBessGrid = snap.PlantBessGrid with { CashBalanceUsd = 100_000.0 },
            WorkEmergency = snap.WorkEmergency with { MaxHireablePlantCrews = 2 }
        };
        var vm = new CrewResourceStatusViewModel(baseSnap);
        Assert.True(vm.PlantCrews.Count >= 1);
        Assert.True(vm.CanHirePlantCrew);
        Assert.False(vm.CanDismissPlantCrew);

        // Low cash disables hire
        var lowCashSnap = baseSnap with { PlantBessGrid = baseSnap.PlantBessGrid with { CashBalanceUsd = 10_000.0 } };
        vm.ApplySnapshot(lowCashSnap);
        Assert.False(vm.CanHirePlantCrew);

        // Immediate pending 24h Crew Rest updates target card without mutating snapshot
        string crewId = vm.PlantCrews[0].CrewId;
        vm.MarkCrewRestOrdered(crewId, baseSnap);
        var pendingCard = vm.PlantCrews.First(c => c.CrewId == crewId);
        Assert.False(pendingCard.CanOrderCrewRest);
        Assert.Contains("REST", pendingCard.StatusLabel, StringComparison.OrdinalIgnoreCase);

        // Confirming snapshot with CREW_REST clears pending state cleanly
        var updatedRoster = (baseSnap.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster())
            .Select(c => c.CrewId == crewId ? c with { Status = CrewOperationalStatus.CREW_REST, CooldownTicksRemaining = 1440 } : c)
            .ToList();
        var confirmedSnap = baseSnap with
        {
            Tick = baseSnap.Tick + 1,
            WorkEmergency = baseSnap.WorkEmergency with { CrewRoster = updatedRoster }
        };
        vm.ApplySnapshot(confirmedSnap);
        var confirmedCard = vm.PlantCrews.First(c => c.CrewId == crewId);
        Assert.Equal("CREW REST", confirmedCard.StatusLabel);
        Assert.False(confirmedCard.CanOrderCrewRest);
    }

    [Fact]
    public async Task SensorDetailAndAlertsManagementViewModels_Watch_Reboot_OemSilence_AndCustomRuleCrud()
    {
        await using var session = CreateSession("nebraska-great-plains", 91018UL);
        string sensorId = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot)
            .First(s => SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId).Count > 0)
            .SensorId;
        var sensorVm = new SensorDetailViewModel(session, sensorId);

        Assert.NotNull(sensorVm.CurrentSensor);
        Assert.True(sensorVm.CanReboot);
        Assert.False(sensorVm.IsWatched);

        // 1. Watch toggle
        sensorVm.ToggleWatched();
        Assert.True(sensorVm.IsWatched);
        Assert.Contains("Watching", sensorVm.WatchButtonLabel, StringComparison.OrdinalIgnoreCase);

        // 2. Immediate pending reboot guard
        sensorVm.MarkRebootOrdered();
        Assert.False(sensorVm.CanReboot);
        Assert.Equal("Reboot Ordered...", sensorVm.RebootButtonLabel);

        // 3. OEM alert silence/re-enable on valid sensor monitor, reject core/unowned alarm
        Assert.NotEmpty(sensorVm.OemAlarmMonitors);
        string[] validTriggerPrefixes = [">= ", "<= ", "> ", "< ", "= "];
        foreach (var oemRow in sensorVm.OemAlarmMonitors)
        {
            Assert.False(string.IsNullOrWhiteSpace(oemRow.AlertName));
            Assert.True(
                validTriggerPrefixes.Any(p => oemRow.ConditionDisplay.StartsWith(p, StringComparison.Ordinal)),
                $"OEM alert '{oemRow.AlarmCode}' trigger '{oemRow.ConditionDisplay}' must start with a standard comparison operator.");
        }
        string validCode = sensorVm.OemAlarmMonitors[0].AlarmCode;
        Assert.Equal("Silence", sensorVm.FindOemAlertRow(validCode)!.ActionButtonLabel);
        Assert.True(sensorVm.SetOemAlertSilenced(validCode, true));
        Assert.True(sensorVm.FindOemAlertRow(validCode)!.IsSilenced);
        Assert.Equal("SILENCED", sensorVm.FindOemAlertRow(validCode)!.StateDisplay);
        Assert.Equal("Unsilence", sensorVm.FindOemAlertRow(validCode)!.ActionButtonLabel);
        Assert.True(sensorVm.SetOemAlertSilenced(validCode, false));
        Assert.False(sensorVm.FindOemAlertRow(validCode)!.IsSilenced);
        Assert.Equal("ACTIVE", sensorVm.FindOemAlertRow(validCode)!.StateDisplay);
        Assert.Equal("Silence", sensorVm.FindOemAlertRow(validCode)!.ActionButtonLabel);
        Assert.False(sensorVm.SetOemAlertSilenced("GRID-401", true));

        // 4. Create custom USR-* alert in SensorDetailViewModel -> edit, silence & delete in AlertsManagementViewModel
        sensorVm.NewRuleComparisonOp = SensorAlarmComparisonOp.GREATER_OR_EQUAL;
        sensorVm.NewRuleThresholdText = "82.5";
        sensorVm.NewRuleSeverity = AlarmSeverity.WARNING;
        sensorVm.NewRuleLabel = "Watch hot gearbox";
        Assert.True(sensorVm.TryAddCustomRule());
        Assert.Single(sensorVm.UserAlarmRules);
        Assert.Equal("ACTIVE", sensorVm.UserAlarmRules[0].StateDisplay);
        Assert.Equal("Silence", sensorVm.UserAlarmRules[0].ActionButtonLabel);
        Assert.False(sensorVm.UserAlarmRules[0].IsSilenced);

        var alertsVm = new AlertsManagementViewModel(session);
        Assert.Single(alertsVm.Rules);
        Assert.Equal(Visibility.Collapsed, alertsVm.EmptyStateVisibility);
        Assert.True(alertsVm.HasSelection);
        Assert.Equal("ACTIVE", alertsVm.Rules[0].StateDisplay);
        Assert.False(alertsVm.EditSilenced);
        Assert.Equal("Silence", alertsVm.ToggleSilenceButtonLabel);

        alertsVm.EditThresholdText = "88.0";
        alertsVm.EditSeverity = AlarmSeverity.CRITICAL;
        alertsVm.EditLabel = "Escalated hot gearbox";
        alertsVm.SaveSelectedEdit();
        Assert.Equal("CRITICAL", alertsVm.Rules[0].SeverityDisplay);
        Assert.Contains("88.0", alertsVm.Rules[0].ConditionDisplay);

        alertsVm.ToggleSelectedEnabled();
        Assert.False(alertsVm.Rules[0].Enabled);
        Assert.True(alertsVm.Rules[0].IsSilenced);
        Assert.Equal("SILENCED", alertsVm.Rules[0].StateDisplay);
        Assert.Equal("Unsilence", alertsVm.Rules[0].ActionButtonLabel);
        Assert.True(alertsVm.EditSilenced);
        Assert.Equal("Unsilence", alertsVm.ToggleSilenceButtonLabel);
        Assert.Contains("silenced", alertsVm.StatusMessage, StringComparison.OrdinalIgnoreCase);

        sensorVm.RefreshUserAlarmRules();
        Assert.Equal("SILENCED", sensorVm.UserAlarmRules[0].StateDisplay);
        Assert.Equal("Unsilence", sensorVm.UserAlarmRules[0].ActionButtonLabel);

        alertsVm.DeleteSelected();
        Assert.Empty(alertsVm.Rules);
        Assert.Equal(Visibility.Visible, alertsVm.EmptyStateVisibility);
    }

    [Fact]
    public async Task WorkOrderDetailViewModel_PriorityLeadDays_ExpediteFreight_AndCancelCommands()
    {
        await using var session = CreateSession("nebraska-great-plains", 91019UL);
        const string woId = "WO-TEST-1001";
        var order = new WorkOrderRecord(
            WorkOrderId: woId,
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.WAITING_PARTS_OR_CRANE,
            RequiresLoto: true,
            RemainingWorkTicks: 180,
            EstimatedCostUsd: 12_000.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "pw-gearbox-oil-service",
            DisplayTitle: "Gearbox Oil & Filter Service",
            RemainingTravelTicks: 90,
            BaseCostUsd: 12_000.0,
            RequiresHeavyCrane: true);

        var shipment = new PartsShipmentRecord(
            ShipmentId: "SHP-1001",
            WorkOrderId: woId,
            TargetEntityId: "TUR-001",
            ComponentName: "Synthetic Gear Oil + Filter Kit",
            DeliveryTicksRemaining: 360,
            InitialDeliveryTicks: 720,
            Expedited: false,
            ExpediteFeeUsd: 2_500.0,
            Arrived: false);

        var snap = session.CurrentSnapshot with
        {
            WorkEmergency = session.CurrentSnapshot.WorkEmergency with
            {
                WorkOrders = [order],
                PartsShipments = [shipment]
            }
        };
        session.SetOverrideSnapshot(snap);

        var vm = new WorkOrderDetailViewModel(session, woId);
        Assert.Equal(woId, vm.WorkOrderId);
        Assert.True(vm.CanEditPriority);
        Assert.True(vm.CanCancelOrder);
        Assert.True(vm.CanExpediteShipment);
        Assert.Equal(Visibility.Visible, vm.LogisticsBannerVisibility);

        // Schedule priority & lead-day clamping [3..10]
        vm.SelectPriorityCommand.Execute("SCHEDULE");
        Assert.Equal(DispatchPriority.SCHEDULE, vm.SelectedPriority);
        vm.AdjustLeadDaysCommand.Execute("20");
        Assert.Equal(DispatchPricingPolicy.MaxScheduledLeadDays, vm.ScheduledLeadDays);
        vm.AdjustLeadDaysCommand.Execute("-50");
        Assert.Equal(DispatchPricingPolicy.MinScheduledLeadDays, vm.ScheduledLeadDays);

        // Switch to EMERGENCY and build update command
        vm.SelectPriorityCommand.Execute("EMERGENCY");
        vm.OperatorNotes = "High wind window closing";
        var updateCmd = vm.BuildUpdatePriorityCommand();
        Assert.NotNull(updateCmd);
        Assert.Equal(CommandType.UPDATE_WORK_ORDER_PRIORITY, updateCmd!.CommandType);
        Assert.Equal("EMERGENCY", updateCmd.Payload["dispatchPriority"]);
        Assert.Equal(woId, updateCmd.Payload["workOrderId"]);

        // Expedite freight -> immediate pending UI state + command submission
        vm.ExpediteShipmentCommand.Execute(null);
        Assert.False(vm.CanExpediteShipment);
        Assert.Equal("EXPEDITING...", vm.ExpediteShipmentButtonLabel);
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.EXPEDITE_WORK_ORDER && c.Payload["workOrderId"] == woId);

        // Cancel command
        var cancelCmd = vm.BuildCancelCommand();
        Assert.NotNull(cancelCmd);
        Assert.Equal(CommandType.CANCEL_WORK_ORDER, cancelCmd!.CommandType);
        Assert.Equal(woId, cancelCmd.Payload["workOrderId"]);
    }

    [Fact]
    public async Task WorkOrderDetailViewModel_RendersOnSite_DemobilizingLotoWarning_AndReturningSafeToClear()
    {
        await using var session = CreateSession("nebraska-great-plains", 91020UL);

        var vehicleOnSiteOrder = new WorkOrderRecord(
            WorkOrderId: "SEC-PTRL-TUR-001-001",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkType: WorkOrderType.LONGEVITY_INSPECTION,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: false,
            RemainingWorkTicks: 45,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "pw-security-patrol",
            DisplayTitle: "Security Patrol & Tamper Survey",
            LotoScope: LotoScope.NONE,
            RequiresVehicleExit: false,
            StagingDelayMultiplier: 1.0);

        var demobLotoOrder = new WorkOrderRecord(
            WorkOrderId: "MNT-GEAR-TUR-001-002",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.PREVENTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.DEMOBILIZING,
            RequiresLoto: true,
            RemainingWorkTicks: 0,
            EstimatedCostUsd: 1869.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "pw-gearbox-oil-service",
            DisplayTitle: "Gearbox / Bearing Oil Reservoir Service",
            LotoScope: LotoScope.TURBINE,
            RequiresVehicleExit: true,
            StagingDelayMultiplier: 1.0,
            RemainingDemobTicks: 12,
            RemainingReturnTicks: 15);

        var returningLotoOrder = demobLotoOrder with
        {
            WorkOrderId = "MNT-GEAR-TUR-001-003",
            Status = WorkOrderStatus.RETURNING,
            RemainingDemobTicks = 0,
            RemainingReturnTicks = 14
        };

        var snap = session.CurrentSnapshot with
        {
            WorkEmergency = session.CurrentSnapshot.WorkEmergency with
            {
                WorkOrders = [vehicleOnSiteOrder, demobLotoOrder, returningLotoOrder]
            }
        };
        session.SetOverrideSnapshot(snap);

        var vmOnSite = new WorkOrderDetailViewModel(session, vehicleOnSiteOrder.WorkOrderId);
        Assert.Equal("On Site", vmOnSite.StatusBadge);
        Assert.Contains("Remaining On-Site Time", vmOnSite.ScheduleAndEtaDisplay);

        var vmDemob = new WorkOrderDetailViewModel(session, demobLotoOrder.WorkOrderId);
        Assert.Equal("Demobilizing (LOTO)", vmDemob.StatusBadge);
        Assert.Contains("LOTO Zone Occupied", vmDemob.ScheduleAndEtaDisplay);
        Assert.DoesNotContain("HOLD LOTO", vmDemob.ScheduleAndEtaDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.False(vmDemob.CanEditPriority);
        Assert.False(vmDemob.CanCancelOrder);

        var vmReturn = new WorkOrderDetailViewModel(session, returningLotoOrder.WorkOrderId);
        Assert.Equal("Returning to Bay", vmReturn.StatusBadge);
        Assert.Contains("LOTO Zone Clear", vmReturn.ScheduleAndEtaDisplay);
        Assert.DoesNotContain("Safe to remove LOTO", vmReturn.ScheduleAndEtaDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.False(vmReturn.CanEditPriority);
        Assert.False(vmReturn.CanCancelOrder);
    }

    [Fact]
    public async Task DispatchOrderViewModel_PreviewShowsVehicleOnlyVsFieldEntry_AndScaledWorkDuration()
    {
        await using var session = CreateSession("nebraska-great-plains", 91021UL);

        var vmPatrol = new DispatchOrderViewModel(
            session,
            new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: "pw-security-patrol",
                LocationId: "TUR-001",
                Priority: DispatchPriority.NORMAL));
        Assert.Contains("Vehicle-Only (No PACS)", vmPatrol.PreviewEtaLine);

        var vmGearbox = new DispatchOrderViewModel(
            session,
            new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: "pw-gearbox-oil-service",
                LocationId: "TUR-001",
                Priority: DispatchPriority.NORMAL));
        Assert.Contains("Field Entry + Pack-Up", vmGearbox.PreviewEtaLine);
        Assert.Contains("3.0 hr", vmGearbox.PreviewEtaLine);

        vmGearbox.SelectedPriority = DispatchPriority.EMERGENCY;
        Assert.Contains("2.2 hr", vmGearbox.PreviewEtaLine);
    }

    [Fact]
    public async Task FarmExpansionAndTurbineUpgradeViewModels_EnforceTier4MegaGate_AndSubmitRepowerCommand()
    {
        await using var session = CreateSession("texas-high-plains", 91025UL);

        // At Tier 1 with plenty of cash, standard models are orderable while Tier-4 Mega-Class models are locked.
        var richTier1Snap = session.CurrentSnapshot with
        {
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                CashBalanceUsd = 30_000_000.0,
                SubstationTier = 1
            }
        };
        session.SetOverrideSnapshot(richTier1Snap);

        var expVm = new FarmExpansionViewModel(session);
        Assert.True(expVm.CanOpenRepowerDialog);
        var starterOpt = expVm.ModelOptions.Single(m => m.ModelId == "compact-starter-0p85mw");
        var megaOpt = expVm.ModelOptions.Single(m => m.ModelId == "mega-onshore-9mw");
        Assert.True(starterOpt.CanOrder);
        Assert.False(megaOpt.CanOrder);
        Assert.Contains("Tier 4", megaOpt.DisabledReason);

        // Upgrade snapshot to Tier 4 -> Mega-Class unlocks cleanly!
        var richTier4Snap = richTier1Snap with
        {
            PlantBessGrid = richTier1Snap.PlantBessGrid with { SubstationTier = 4 }
        };
        session.SetOverrideSnapshot(richTier4Snap);
        expVm.RefreshFromSnapshot(richTier4Snap);
        Assert.True(megaOpt.CanOrder);

        // Open NewProjectWalkthroughViewModel pre-selected to TURB-REPOWER on TUR-001 and repower into mega-onshore-9mw!
        var walkthroughVm = new NewProjectWalkthroughViewModel(session, initialUpgradeId: "TURB-REPOWER", preselectedUnitId: "TUR-001");
        Assert.Equal(2, walkthroughVm.Step);
        var selectedRepower = walkthroughVm.RepowerUnits.Single(u => u.TurbineId == "TUR-001");
        Assert.True(selectedRepower.IsSelected);
        Assert.Contains("Salvage Credit: $", selectedRepower.Subline);

        var megaTarget = walkthroughVm.ModelChoices.Single(m => m.Model.ModelId == "mega-onshore-9mw");
        Assert.False(megaTarget.IsLocked);
        Assert.True(megaTarget.NetCapexUsd < megaTarget.GrossCapexUsd);
        walkthroughVm.SelectModelCommand.Execute(megaTarget);

        // Advance to Step 3 (Work Ticket) and submit the repower command cleanly.
        Assert.True(walkthroughVm.CanAdvance);
        walkthroughVm.NextCommand.Execute(null);
        Assert.Equal(3, walkthroughVm.Step);

        Assert.True(walkthroughVm.TrySubmitProject());
        Assert.Contains(session.SubmittedCommands, c =>
            c.CommandType == CommandType.ORDER_TURBINE_REPOWER
            && c.TargetEntityId == "TUR-001"
            && c.Payload["modelId"] == "mega-onshore-9mw");
    }

    private static ScadaSnapshot WithModifiedTurbine(ScadaSnapshot snap, string turbineId, Func<TurbineUnitState, TurbineUnitState> mutator)
    {
        var list = snap.TurbineFleet.Turbines
            .Select(t => string.Equals(t.TurbineId, turbineId, StringComparison.OrdinalIgnoreCase) ? mutator(t) : t)
            .ToList();
        return snap with { TurbineFleet = snap.TurbineFleet with { Turbines = list } };
    }
}
