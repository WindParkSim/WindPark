using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class BessGridControlViewModelTests
{
    [Fact]
    public void BessGridControlViewModel_SubmitsEmsRules_AuxTransfer_RampIn_AndListsTrackedPlantControllers()
    {
        var session = new StubBessSessionHost();
        var vm = new BessGridControlViewModel(session);

        Assert.NotEmpty(vm.Feeders);
        Assert.NotEmpty(vm.Controllers);
        Assert.Contains(vm.Controllers, c => c.ControllerModuleId == "BES-001-PLC-BMS");
        Assert.Contains(vm.Controllers, c => c.ControllerModuleId == "SUB-001-IED-POI");

        vm.AutoArbitrageEnabled = true;
        vm.ChargeBelowUsdPerMwh = 32;
        vm.DischargeAboveUsdPerMwh = 78;
        vm.ReserveSocFloorPct = 22;
        vm.ApplyEmsRulesCommand.Execute(null);
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_BESS_EMS_RULES);

        vm.SetAuxBusSourceCommand.Execute("BACKUP_DIESEL_GENERATOR");
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_AUX_BLACK_START_SOURCE);
        Assert.Contains("TRANSFERRING", vm.BlackStartSummary, StringComparison.OrdinalIgnoreCase);

        vm.StartSequentialRampInCommand.Execute(null);
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.START_SEQUENTIAL_RAMP_IN);
        Assert.Equal("Sequential Ramp-In", vm.RampInButtonLabel);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RampInActionState);
        Assert.Contains("Ramp-In: Queued", vm.BlackStartSummary, StringComparison.OrdinalIgnoreCase);

        Assert.NotEmpty(vm.Racks);
        Assert.NotEmpty(vm.ThermalRacks);
        Assert.NotNull(vm.MasterBmsItem);
        Assert.NotNull(vm.BessPcsControllerItem);
        Assert.NotNull(vm.BessSafetyControllerItem);
        Assert.Contains("LFP Containers", vm.BessSizingSummary, StringComparison.OrdinalIgnoreCase);

        vm.SetAutoPlantBalanceCommand.Execute(null);
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_BESS_PCS_MODE && c.Payload["mode"] == "AUTO_PLANT_BALANCE");

        vm.SetChargeSourcePriorityCommand.Execute("GRID_OVERRIDE");
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_BESS_EMS_RULES && c.Payload["chargeSourcePriority"] == "GRID_OVERRIDE");

        vm.SetThermalLoopModeCommand.Execute("MAXIMUM");
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_BESS_EMS_RULES && c.Payload["thermalLoopMode"] == "MAXIMUM");

        vm.SetMaxChargePowerPctCommand.Execute("50");
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_BESS_EMS_RULES && c.Payload["maxChargePowerPct"] == "50");

        vm.SetMaxDischargePowerPctCommand.Execute("75");
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.SET_BESS_EMS_RULES && c.Payload["maxDischargePowerPct"] == "75");
    }

    [Fact]
    public void BessGridControlViewModel_TwoStepSwitchyardIsolationAndLoto_ImmediatePendingFeedbackAndConfirmation()
    {
        var session = new StubBessSessionHost();
        var vm = new BessGridControlViewModel(session);

        // Step 0: SUB-001 starts ENERGIZED -> LOTO ON is disabled until breaker is opened
        var sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("CLOSED\nONLINE", sub.StatusBadge);
        Assert.Equal("Open Breaker", sub.ActionLabel);
        Assert.True(sub.CanToggleBreaker);
        Assert.False(sub.CanToggleLoto);

        // Step 1: Open SUB-001 breaker -> immediate OPENING... pending feedback & duplicate-click guard
        vm.ToggleFeederBreakerCommand.Execute("SUB-001");
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("OPENING...", sub.StatusBadge);
        Assert.False(sub.CanToggleBreaker);
        Assert.False(sub.CanToggleLoto);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.ISOLATE_ELECTRICAL_ASSET && c.TargetEntityId == "SUB-001");

        // Confirm breaker OPEN in snapshot -> OPEN STANDBY unlocks LOTO ON
        session.UpdateSub001(breakerClosed: false, lotoLocked: false, nextTick: 11);
        vm.RefreshFromSnapshot(session.CurrentSnapshot);
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("OPEN\nSTANDBY", sub.StatusBadge);
        Assert.True(sub.CanToggleLoto);
        Assert.Equal("LOTO ON", sub.LotoButtonLabel);

        // Step 2: Engage LOTO -> immediate ENGAGING LOTO... pending state + command submitted
        vm.ToggleElectricalLotoCommand.Execute("SUB-001");
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("ENGAGING LOTO...", sub.StatusBadge);
        Assert.False(sub.CanToggleLoto);
        Assert.False(sub.CanToggleBreaker);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.ENGAGE_ELECTRICAL_LOTO && c.TargetEntityId == "SUB-001");

        // Confirm LOTO LOCKED in snapshot -> breaker stays locked, LOTO OFF requires confirmation
        session.UpdateSub001(breakerClosed: false, lotoLocked: true, nextTick: 12);
        vm.RefreshFromSnapshot(session.CurrentSnapshot);
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("LOTO\nISOLATED", sub.StatusBadge);
        Assert.False(sub.CanToggleBreaker);
        Assert.True(sub.CanToggleLoto);
        Assert.Equal("LOTO OFF", sub.LotoButtonLabel);

        // Cancel confirmation blocks LOTO removal; accepting submits REMOVE_ELECTRICAL_LOTO
        vm.ConfirmRemoveElectricalLoto = _ => false;
        vm.ToggleElectricalLotoCommand.Execute("SUB-001");
        Assert.DoesNotContain(session.Commands, c => c.CommandType == CommandType.REMOVE_ELECTRICAL_LOTO);

        vm.ConfirmRemoveElectricalLoto = _ => true;
        vm.ToggleElectricalLotoCommand.Execute("SUB-001");
        Assert.Single(session.Commands, c => c.CommandType == CommandType.REMOVE_ELECTRICAL_LOTO && c.TargetEntityId == "SUB-001");
        Assert.Equal("REMOVING LOTO...", vm.Feeders.Single(f => f.AssetId == "SUB-001").StatusBadge);
    }

    [Fact]
    public void ScadaMainViewModel_ExpandedPlantWideStatsView_ReflectsGenerationDemandMarketAndSwitchyardLoto()
    {
        var session = new StubBessSessionHost();
        using var mainVm = new ScadaMainViewModel(session);

        Assert.Contains("SUB TIER 1", mainVm.PlantOverviewBadgeDisplay);
        Assert.Contains("12.0", mainVm.PlantStatGenValue);
        Assert.Contains("12.0 MW", mainVm.PlantStatDemandValue);
        Assert.Contains("$52.0/MWh", mainVm.PlantStatMarketValue);
        Assert.Contains("60%", mainVm.PlantStatBessValue);
        Assert.Contains("20.0°C", mainVm.PlantStatWeatherValue);
        Assert.Contains("ALL BREAKERS CLOSED", mainVm.PlantSwitchyardSummary);

        // Lock SUB-001 in LOTO -> Plant-Wide Switchyard summary immediately flags SUB-001[LOTO]
        session.UpdateSub001(breakerClosed: false, lotoLocked: true, nextTick: 11);
        mainVm.ApplySnapshot(session.CurrentSnapshot);
        Assert.Contains("SUB-001[LOTO]", mainVm.PlantSwitchyardSummary);
    }

    [Fact]
    public void GridImportTelemetry_SurfacesInScadaMainAndBessConsoleViewModels()
    {
        var session = new StubBessSessionHost();
        using var mainVm = new ScadaMainViewModel(session);
        var bessVm = new BessGridControlViewModel(session);

        var importingSnap = session.CurrentSnapshot with
        {
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                PoiExportMw = 0.0,
                PoiImportMw = 4.0,
                SpotPriceUsdPerMwh = 18.0
            }
        };

        mainVm.ApplySnapshot(importingSnap);
        bessVm.RefreshFromSnapshot(importingSnap);

        Assert.Contains("IMPORT 4.0", mainVm.PoiDisplay);
        Assert.Contains("GRID IMPORT 4 MW", mainVm.BessSystemSummaryDisplay);
        Assert.Contains("BESS Grid Import: 4.0 MW", mainVm.MarketKpiSummaryDisplay);
        Assert.Contains("Grid Import: 4.0 MW @ $18.00/MWh", bessVm.BessHeadlineSummary);
    }

    [Fact]
    public void NegativeSpotPrice_GridImportRevenue_SurfacesInBessAndFinancialReportViewModels()
    {
        var session = new StubBessSessionHost
        {
            Ledger =
            [
                new DailyFinancialSummary(
                    DayNumber: 1,
                    ExportedMwh: 0.0,
                    RevenueUsd: 450.0,
                    BaseAndPayrollOpexUsd: 229.0,
                    MaintenanceSpendUsd: 0.0,
                    PenaltiesUsd: 0.0,
                    NetProfitUsd: 221.0,
                    LostMwhCurtailment: 0.0,
                    LostMwhFaultDerate: 0.0,
                    LostMwhMaintenanceLoto: 0.0,
                    ClosingCashBalanceUsd: 1_000_221.0,
                    ImportedMwh: 20.0,
                    GridImportRevenueUsd: 450.0)
            ]
        };

        var negImportSnap = session.CurrentSnapshot with
        {
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                PoiExportMw = 0.0,
                PoiImportMw = 20.0,
                SpotPriceUsdPerMwh = -22.50,
                TickRevenueUsd = 7.50,
                TickGridImportCostUsd = -7.50
            }
        };

        var bessVm = new BessGridControlViewModel(session);
        bessVm.RefreshFromSnapshot(negImportSnap);
        Assert.Contains("Grid Import: 20.0 MW @ $-22.50/MWh (Earning +$450/hr)", bessVm.BessHeadlineSummary);

        var finVm = new FinancialReportViewModel(session);
        finVm.RefreshFromSnapshot(negImportSnap);
        Assert.Contains("Neg-LMP Rev +$450/hr", finVm.SpotPriceDisplay);
        Assert.Contains("Neg-LMP Grid Import Rev: +$450 (20.00 MWh)", finVm.BessCaptureVsSpillLine);
        Assert.Equal("$450", finVm.TotalRevenueDisplay);

        finVm.InspectDay(Assert.Single(finVm.DailyRows));
        Assert.Contains("Grid Import 20.00 MWh (+$450.00 Neg-LMP Rev)", finVm.SelectedDayDetail);
    }

    [Fact]
    public void BessIslandedAuxSource_DisablesNormalBessModesAndAutoPlantBalance_UntilAuxTransfersAway()
    {
        var session = new StubBessSessionHost();
        using var mainVm = new ScadaMainViewModel(session);
        var bessVm = new BessGridControlViewModel(session);

        Assert.True(mainVm.CanCommandBessNormalModes);
        Assert.True(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.CHARGE_ARBITRAGE)));
        Assert.True(bessVm.CanEnableAutoPlantBalance);

        var islandedSnap = session.CurrentSnapshot with
        {
            Tick = 11,
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                Tick = 11,
                AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                BessPcsMode = BessPcsMode.ISLANDED_BLACK_START
            }
        };

        mainVm.ApplySnapshot(islandedSnap);
        bessVm.RefreshFromSnapshot(islandedSnap);

        Assert.False(mainVm.CanCommandBessNormalModes);
        Assert.False(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.AUTO_PLANT_BALANCE)));
        Assert.False(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.IDLE)));
        Assert.False(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.CHARGE_ARBITRAGE)));
        Assert.False(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.DISCHARGE_FIRM)));
        Assert.True(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.ISLANDED_BLACK_START)));
        Assert.False(bessVm.CanEnableAutoPlantBalance);

        var restoredSnap = islandedSnap with
        {
            Tick = 12,
            PlantBessGrid = islandedSnap.PlantBessGrid with
            {
                Tick = 12,
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                BessPcsMode = BessPcsMode.IDLE
            }
        };

        mainVm.ApplySnapshot(restoredSnap);
        bessVm.RefreshFromSnapshot(restoredSnap);

        Assert.True(mainVm.CanCommandBessNormalModes);
        Assert.True(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.CHARGE_ARBITRAGE)));
        Assert.True(bessVm.CanEnableAutoPlantBalance);
    }

    [Fact]
    public void PlantEmergencySwitchyardBreakerClose_StaysClickable_AndEntersRejectedStateOnEngineRejection()
    {
        var session = new StubBessSessionHost();
        // Put plant in Plant Emergency (Step 8 awaiting safety inspection) with SUB-001 isolated
        session.UpdateSub001(breakerClosed: false, lotoLocked: false, nextTick: 10);
        session.SetPlantEmergency(active: true, phase: PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION);

        var vm = new BessGridControlViewModel(session);
        var sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("OPEN\nSTANDBY", sub.StatusBadge);
        Assert.Equal("Close Breaker", sub.ActionLabel);
        Assert.True(sub.CanToggleBreaker);
        Assert.Equal(ActionButtonLifecycleState.IDLE, sub.BreakerActionState);

        // Clicking Close Breaker immediately enters EXECUTING pulse at t = 0 ms
        vm.ToggleFeederBreakerCommand.Execute("SUB-001");
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal("CLOSING...", sub.StatusBadge);
        Assert.Equal("Closing...", sub.ActionLabel);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, sub.BreakerActionState);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.RESTORE_ELECTRICAL_ASSET && c.TargetEntityId == "SUB-001");

        // Next tick returns REJECTED actuator receipt while breaker remains open -> button exits pulsing via REJECTED state and becomes clickable again
        var rejectedSnap = session.CurrentSnapshot with
        {
            Tick = 11,
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with { Tick = 11 },
            ActiveActuators =
            [
                new ActiveActuatorRecord(
                    ActionBtnTag: "ACTION_BTN:SWITCHYARD:BREAKER:CLOSE",
                    CommandType: CommandType.RESTORE_ELECTRICAL_ASSET,
                    Kind: ActionButtonKind.STATEFUL,
                    TargetEntityId: "SUB-001",
                    MutexGroupKey: "SUB-001:BREAKER",
                    ProgressState: ActuatorProgressState.REJECTED,
                    StartedTick: 11,
                    CompletedTick: 11,
                    StatusMessage: "SUB-001: Breaker close failed. Plant Emergency isolation is active.")
            ]
        };
        vm.RefreshFromSnapshot(rejectedSnap);

        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal(ActionButtonLifecycleState.REJECTED, sub.BreakerActionState);
        Assert.Equal("OPEN\nSTANDBY", sub.StatusBadge);
        Assert.Equal("Close Breaker", sub.ActionLabel);
        Assert.True(sub.CanToggleBreaker);
        Assert.Contains("Plant Emergency", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // Subsequent tick without rejection receipt keeps the 1.0s REJECTED hold, then settles cleanly to IDLE once cleared
        var idleSnap = rejectedSnap with
        {
            Tick = 12,
            PlantBessGrid = rejectedSnap.PlantBessGrid with { Tick = 12 },
            ActiveActuators = Array.Empty<ActiveActuatorRecord>()
        };
        vm.RefreshFromSnapshot(idleSnap);
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal(ActionButtonLifecycleState.REJECTED, sub.BreakerActionState);

        ((ISimulationSessionHost)session).ActionButtons.ClearCompletedOneShots();
        vm.RefreshFromSnapshot(idleSnap);
        sub = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.Equal(ActionButtonLifecycleState.IDLE, sub.BreakerActionState);
        Assert.True(sub.CanToggleBreaker);
    }

    [Fact]
    public void PlantEmergencyStep8_BessReconnect_UnlocksBlackStartAndCharge_WhileKeepingAutoAndDischargeDisabled()
    {
        var session = new StubBessSessionHost();
        session.SetPlantEmergency(active: true, phase: PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION);

        // In Station Blackout (DE_ENERGIZED) with BES-001 open and healthy SoC > 10%, BES-001 Close stays clickable while SUB-001 stays locked out.
        var openAssets = (session.CurrentSnapshot.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
            .Select(a => a with { BreakerClosed = false, LotoLocked = false })
            .ToList();
        var blackoutSnap = session.CurrentSnapshot with
        {
            Tick = 11,
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                Tick = 11,
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                BessSocPct = 60.0,
                BessCapacityMwh = 10.0,
                BessRatedPowerMw = 2.0,
                ElectricalAssets = openAssets
            }
        };
        var bessVm = new BessGridControlViewModel(session);
        bessVm.RefreshFromSnapshot(blackoutSnap);
        Assert.True(bessVm.Feeders.Single(f => f.AssetId == "BES-001").CanToggleBreaker);
        Assert.False(bessVm.Feeders.Single(f => f.AssetId == "SUB-001").CanToggleBreaker);
        Assert.False(bessVm.CanEnableAutoPlantBalance);

        // Once BES-001 is closed with Backup Diesel running during Plant Emergency Step 8:
        // Blk-Start, Idle, and Charge are enabled; Auto and Discharge stay disabled until SYS ARM!
        var besClosedAssets = openAssets
            .Select(a => a.AssetId == "BES-001" ? a with { BreakerClosed = true } : a)
            .ToList();
        var emergencyBessClosedSnap = blackoutSnap with
        {
            Tick = 12,
            PlantBessGrid = blackoutSnap.PlantBessGrid with
            {
                Tick = 12,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                ElectricalAssets = besClosedAssets
            }
        };

        using var mainVm = new ScadaMainViewModel(session);
        mainVm.ApplySnapshot(emergencyBessClosedSnap);
        bessVm.RefreshFromSnapshot(emergencyBessClosedSnap);

        Assert.True(mainVm.CanCommandBess);
        Assert.True(mainVm.CanCommandBessEmergencyCapableModes);
        Assert.False(mainVm.CanCommandBessNormalModes);
        Assert.True(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.ISLANDED_BLACK_START)));
        Assert.True(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.IDLE)));
        Assert.True(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.CHARGE_ARBITRAGE)));
        Assert.False(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.AUTO_PLANT_BALANCE)));
        Assert.False(mainVm.SetBessModeCommand.CanExecute(nameof(BessPcsMode.DISCHARGE_FIRM)));
        Assert.False(bessVm.CanEnableAutoPlantBalance);
    }

    [Fact]
    public void DarkBlackoutAux403_AllAssetsLoto_ShowsRecoveryGuidance_AndKeepsGen001LotoAndBreakerControlsActionable()
    {
        var session = new StubBessSessionHost();
        var allOpenLoto = new List<ElectricalAssetState>
        {
            new("SUB-001", "Central Switchyard & Main Substation", "34.5 kV → 138 kV", "POI Main HV Breaker", BreakerClosed: false, LotoLocked: true),
            new("BES-001", "BESS Battery Storage Yard", "34.5 kV / 1500V DC", "BESS PCS & LFP Racks", BreakerClosed: false, LotoLocked: true),
            new("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW Black-Start Genset", BreakerClosed: false, LotoLocked: true),
            new("FDR-001", "MV Collector Feeder A", "34.5 kV AC", "FDR-001", BreakerClosed: false, LotoLocked: true)
        };
        var baseBlackoutSnap = session.CurrentSnapshot with
        {
            Tick = 20,
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                Tick = 20,
                SubstationTier = 1,
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UpsChargePct = 0.0,
                DieselFuelReservePct = 80.0,
                DieselStarterBatteryVoltageV = 26.4,
                DieselFailedToStartLocked = false,
                ElectricalAssets = allOpenLoto
            }
        };

        // 1. All assets open & LOTO locked at 0 V: banner visible with fact-only Technical Voice (zero operator coaching).
        session.SetSnapshot(baseBlackoutSnap);
        var vm = new BessGridControlViewModel(session);
        Assert.Equal(System.Windows.Visibility.Visible, vm.DarkBlackoutRecoveryVisibility);
        Assert.StartsWith("PLANT BLACKOUT (AUX-403): Power to ATS-001 bus at 0 V.", vm.DarkBlackoutRecoveryGuidance, StringComparison.Ordinal);
        Assert.Contains("GEN-001 breaker OPEN (LOTO locked)", vm.DarkBlackoutRecoveryGuidance, StringComparison.Ordinal);
        Assert.DoesNotContain("Remove Electrical LOTO", vm.DarkBlackoutRecoveryGuidance, StringComparison.OrdinalIgnoreCase);

        var genRow = vm.Feeders.Single(f => f.AssetId == "GEN-001");
        Assert.True(genRow.CanToggleLoto);
        Assert.Equal("LOTO OFF", genRow.LotoButtonLabel);
        Assert.False(genRow.CanToggleBreaker);

        // Execute Remove LOTO -> submits REMOVE_ELECTRICAL_LOTO and enters pending REMOVING LOTO... state without false blackout reject.
        vm.ToggleElectricalLotoCommand.Execute("GEN-001");
        Assert.Contains(session.Commands, c => c.CommandType == CommandType.REMOVE_ELECTRICAL_LOTO && c.TargetEntityId == "GEN-001");
        Assert.Equal("REMOVING LOTO...", vm.Feeders.Single(f => f.AssetId == "GEN-001").StatusBadge);

        // 2. GEN-001 LOTO removed (still open at 0 V): breaker close requires verified 480 V AC output (BL-133 sensor-verified control power).
        var genUnlockedAssets = allOpenLoto
            .Select(a => a.AssetId == "GEN-001" ? a with { LotoLocked = false } : a)
            .ToList();
        var genUnlockedSnap = baseBlackoutSnap with
        {
            Tick = 21,
            PlantBessGrid = baseBlackoutSnap.PlantBessGrid with
            {
                Tick = 21,
                DieselOutputVoltageV = 0.0,
                ElectricalAssets = genUnlockedAssets
            }
        };
        session.SetSnapshot(genUnlockedSnap);
        vm.RefreshFromSnapshot(genUnlockedSnap);
        genRow = vm.Feeders.Single(f => f.AssetId == "GEN-001");
        Assert.False(genRow.CanToggleBreaker);
        Assert.Equal(BreakerControlPowerState.UNPOWERED, genRow.ControlPowerState);
        Assert.Contains("GEN-001 breaker OPEN (0 V AC)", vm.DarkBlackoutRecoveryGuidance, StringComparison.Ordinal);

        // Once GEN-001 reaches 480 V AC output, control power lamp turns ENERGIZED and Close Breaker unlocks.
        var genLiveSnap = genUnlockedSnap with
        {
            Tick = 21,
            PlantBessGrid = genUnlockedSnap.PlantBessGrid with
            {
                Tick = 21,
                DieselOutputVoltageV = 480.0
            }
        };
        session.SetSnapshot(genLiveSnap);
        vm.RefreshFromSnapshot(genLiveSnap);
        genRow = vm.Feeders.Single(f => f.AssetId == "GEN-001");
        Assert.True(genRow.CanToggleBreaker);
        Assert.Equal(BreakerControlPowerState.ENERGIZED, genRow.ControlPowerState);

        // 3. GEN-001 closed with empty fuel -> fact-only fuel depleted status (no Dispatch coaching).
        var genClosedAssets = genUnlockedAssets
            .Select(a => a.AssetId == "GEN-001" ? a with { BreakerClosed = true } : a)
            .ToList();
        vm.RefreshFromSnapshot(genUnlockedSnap with
        {
            Tick = 22,
            PlantBessGrid = genUnlockedSnap.PlantBessGrid with
            {
                Tick = 22,
                DieselFuelReservePct = 0.0,
                ElectricalAssets = genClosedAssets
            }
        });
        Assert.Contains("GEN-001 fuel reserve depleted (0.0%)", vm.DarkBlackoutRecoveryGuidance, StringComparison.Ordinal);
        Assert.DoesNotContain("Dispatch", vm.DarkBlackoutRecoveryGuidance, StringComparison.OrdinalIgnoreCase);

        // 4. GEN-001 closed with fuel but start lockout / depleted 24 V battery -> fact-only start lockout status.
        vm.RefreshFromSnapshot(genUnlockedSnap with
        {
            Tick = 23,
            PlantBessGrid = genUnlockedSnap.PlantBessGrid with
            {
                Tick = 23,
                DieselFuelReservePct = 80.0,
                DieselStarterBatteryVoltageV = 19.5,
                DieselFailedToStartLocked = true,
                ElectricalAssets = genClosedAssets
            }
        });
        Assert.Contains("GEN-001 start lockout active (24 V starter battery: 19.5 V)", vm.DarkBlackoutRecoveryGuidance, StringComparison.Ordinal);
        Assert.DoesNotContain("Dispatch", vm.DarkBlackoutRecoveryGuidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BlackStartButtons_DisableWhenSourceOffline_AndTopStatusBarSurfacesAux403PlantBlackout()
    {
        var session = new StubBessSessionHost();
        var vm = new BessGridControlViewModel(session);
        using var mainVm = new ScadaMainViewModel(session);

        // 1. Healthy plant: Grid, UPS are live; GEN-001 (0 V standby) and BES-001 (IDLE, not in black-start) are disabled for Manual ATS lock!
        Assert.True(vm.CanSelectAtsAuto);
        Assert.True(vm.CanSelectAtsOff);
        Assert.True(vm.CanSelectAtsGrid);
        Assert.False(vm.CanSelectAtsBess);
        Assert.True(vm.CanSelectAtsUps);
        Assert.False(vm.CanSelectAtsDiesel);
        Assert.True(vm.CanRunSequentialRampIn);
        Assert.Equal(WindPark.UI.Controls.ScadaStatusSeverity.Nominal, mainVm.TopPlantStatusSeverity);

        // Switching BESS to ISLANDED_BLACK_START enables Manual: BESS!
        vm.RefreshFromSnapshot(session.CurrentSnapshot with
        {
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with { BessPcsMode = BessPcsMode.ISLANDED_BLACK_START }
        });
        Assert.True(vm.CanSelectAtsBess);

        // 2. ATS-001 built with 0 V Aux Bus (even when UtilityBlackoutActive == false) -> PLANT BLACKOUT in top status bar & switchyard strip, all manual feeds & Ramp-In disabled!
        var allOpen = DispatchPricingPolicy.CreateDefaultElectricalAssets()
            .Select(a => a.AssetId == "ATS-001" ? a with { BreakerClosed = true } : a with { BreakerClosed = false })
            .ToList();
        var blackoutSnap = session.CurrentSnapshot with
        {
            Tick = 50,
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                Tick = 50,
                SubstationTier = 1,
                IsAtsBuilt = true,
                IsUpsBuilt = true,
                IsDieselBuilt = true,
                UtilityBlackoutActive = false,
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UpsOutputVoltageV = 0.0,
                DieselOutputVoltageV = 0.0,
                BessSocPct = 5.0,
                ElectricalAssets = allOpen
            }
        };
        session.SetSnapshot(blackoutSnap);
        vm.RefreshFromSnapshot(blackoutSnap);
        mainVm.ApplySnapshot(blackoutSnap);

        Assert.True(vm.CanSelectAtsAuto);
        Assert.True(vm.CanSelectAtsOff);
        Assert.False(vm.CanSelectAtsGrid);
        Assert.False(vm.CanSelectAtsDiesel);
        Assert.False(vm.CanSelectAtsBess);
        Assert.False(vm.CanSelectAtsUps);
        Assert.False(vm.CanRunSequentialRampIn);
        Assert.Equal(WindPark.UI.Controls.ScadaStatusSeverity.Critical, mainVm.TopPlantStatusSeverity);
        Assert.Equal("PLANT BLACKOUT", mainVm.TopPlantStatusBadgeText);
        Assert.Contains("PLANT BLACKOUT (AUX-403)", mainVm.TopPlantStatusMessageText, StringComparison.Ordinal);
        Assert.Contains("0 V", mainVm.TopPlantStatusMessageText, StringComparison.Ordinal);
        Assert.Contains("PLANT BLACKOUT (AUX-403)", mainVm.PlantStatusStripText, StringComparison.Ordinal);

        // 3. Greenfield Tier 0 (nothing built yet) -> must NOT raise PLANT BLACKOUT (AUX-403).
        var tier0Snap = blackoutSnap with
        {
            Tick = 51,
            PlantBessGrid = blackoutSnap.PlantBessGrid with
            {
                Tick = 51,
                SubstationTier = 0,
                IsAtsBuilt = false,
                IsUpsBuilt = false,
                IsDieselBuilt = false,
                BessCapacityMwh = 0.0,
                BessRatedPowerMw = 0.0,
                ElectricalAssets = Array.Empty<ElectricalAssetState>()
            }
        };
        mainVm.ApplySnapshot(tier0Snap);
        Assert.Equal(WindPark.UI.Controls.ScadaStatusSeverity.Nominal, mainVm.TopPlantStatusSeverity);
        Assert.Equal("PLANT ONLINE", mainVm.TopPlantStatusBadgeText);
        Assert.Contains("STATION AUXILIARY UNBUILT", mainVm.TopPlantStatusMessageText, StringComparison.Ordinal);
        Assert.DoesNotContain("AUX-403", mainVm.PlantStatusStripText, StringComparison.Ordinal);
    }

    [Fact]
    public void SwitchyardRedesign_ThreeModeUnits_AtsModes_BesAuxInterlock_SensorFaultLamps_AndBessControllersFilter()
    {
        var session = new StubBessSessionHost();
        var vm = new BessGridControlViewModel(session);

        // 3-mode selector strictly on UPS-001 & GEN-001
        Assert.Equal(System.Windows.Visibility.Visible, vm.Feeders.Single(f => f.AssetId == "UPS-001").UnitModeVisibility);
        Assert.Equal(System.Windows.Visibility.Visible, vm.Feeders.Single(f => f.AssetId == "GEN-001").UnitModeVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.Feeders.Single(f => f.AssetId == "SUB-001").UnitModeVisibility);
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.Feeders.Single(f => f.AssetId == "BES-AUX").UnitModeVisibility);

        // Commands submit exact envelopes
        vm.SetAuxUnitModeCommand.Execute("UPS-001|START_RUN");
        Assert.Contains(session.Commands, c =>
            c.CommandType == CommandType.SET_AUX_UNIT_MODE
            && c.TargetEntityId == "UPS-001"
            && c.Payload["mode"] == "START_RUN");

        vm.SetAtsTransferModeCommand.Execute("MANUAL_UPS");
        Assert.Contains(session.Commands, c =>
            c.CommandType == CommandType.SET_ATS_TRANSFER_MODE
            && c.TargetEntityId == "ATS-001"
            && c.Payload["mode"] == "MANUAL_UPS");

        // BessControllers strictly contains BES-* controllers only
        Assert.NotEmpty(vm.BessControllers);
        Assert.All(vm.BessControllers, c => Assert.StartsWith("BES-", c.HostEntityId, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(vm.BessControllers, c => c.HostEntityId == "SUB-001");

        // BES-AUX close blocked while BES-001 is in LOTO (prevents ATS back-feed)
        var besLotoAssets = DispatchPricingPolicy.CreateDefaultElectricalAssets()
            .Select(a => a.AssetId switch
            {
                "BES-001" => a with { BreakerClosed = false, LotoLocked = true },
                "BES-AUX" => a with { BreakerClosed = false, LotoLocked = false },
                _ => a
            })
            .ToList();
        var besLotoSnap = session.CurrentSnapshot with
        {
            Tick = 30,
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                Tick = 30,
                ElectricalAssets = besLotoAssets
            }
        };
        session.SetSnapshot(besLotoSnap);
        vm.RefreshFromSnapshot(besLotoSnap);
        Assert.False(vm.Feeders.Single(f => f.AssetId == "BES-AUX").CanToggleBreaker);
        Assert.Equal(System.Windows.Visibility.Visible, vm.BessIsolationBannerVisibility);
        Assert.Equal("BES-001 ISOLATED: Electrical LOTO engaged. Controls locked out.", vm.BessIsolationBannerText);
        Assert.False(vm.CanModifyBessSettings);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.LoopModeOffActionState);

        // ATS-001-BUS-V COMMS_LOSS sets downstream lamps to SENSOR_FAULT (Amber FLT) and blocks remote CLOSE
        var sensorFaultSnap = session.CurrentSnapshot with
        {
            Tick = 31,
            SystemHealth =
            [
                new PlayerSystemHealthRecord("ATS-001-PLC", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 1, 31, 0, "Fault")
            ],
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                Tick = 31,
                ElectricalAssets = DispatchPricingPolicy.CreateDefaultElectricalAssets()
                    .Select(a => a.AssetId == "FDR-001" ? a with { BreakerClosed = false } : a)
                    .ToList()
            }
        };
        session.SetSnapshot(sensorFaultSnap);
        vm.RefreshFromSnapshot(sensorFaultSnap);
        var fdr1 = vm.Feeders.Single(f => f.AssetId == "FDR-001");
        Assert.Equal(BreakerControlPowerState.SENSOR_FAULT, fdr1.ControlPowerState);
        Assert.Equal("FLT", fdr1.ControlPowerLabel);
        Assert.False(fdr1.CanToggleBreaker);
    }

    [Fact]
    public void HeroGenBattVoltage_ColorsFontByStartPowerThresholds_AndHandlesUnbuilt()
    {
        var session = new StubBessSessionHost();
        var vm = new BessGridControlViewModel(session);

        static System.Windows.Media.Color BrushColor(System.Windows.Media.Brush b) =>
            ((System.Windows.Media.SolidColorBrush)b).Color;

        var teal = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentNominal.Color;
        var amber = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentWarn.Color;
        var red = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentCrit.Color;

        // Good (> 22.2 V) -> Green
        var goodSnap = session.CurrentSnapshot with
        {
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with { DieselStarterBatteryVoltageV = 26.4 }
        };
        vm.RefreshFromSnapshot(goodSnap);
        Assert.Equal("Batt ", vm.HeroGenSubPrefix);
        Assert.Equal("26.4 V", vm.HeroGenBattVoltageText);
        Assert.Equal(teal, BrushColor(vm.HeroGenBattVoltageBrush));
        Assert.StartsWith(" | ", vm.HeroGenSubSuffix);

        // Warning (> 21.0 V && <= 22.2 V) -> Yellow
        vm.RefreshFromSnapshot(goodSnap with
        {
            PlantBessGrid = goodSnap.PlantBessGrid with { DieselStarterBatteryVoltageV = 21.8 }
        });
        Assert.Equal("21.8 V", vm.HeroGenBattVoltageText);
        Assert.Equal(amber, BrushColor(vm.HeroGenBattVoltageBrush));

        // Low / Zero (<= 21.0 V) -> Red
        vm.RefreshFromSnapshot(goodSnap with
        {
            PlantBessGrid = goodSnap.PlantBessGrid with { DieselStarterBatteryVoltageV = 21.0 }
        });
        Assert.Equal("21.0 V", vm.HeroGenBattVoltageText);
        Assert.Equal(red, BrushColor(vm.HeroGenBattVoltageBrush));

        vm.RefreshFromSnapshot(goodSnap with
        {
            PlantBessGrid = goodSnap.PlantBessGrid with { DieselStarterBatteryVoltageV = 0.0 }
        });
        Assert.Equal("0.0 V", vm.HeroGenBattVoltageText);
        Assert.Equal(red, BrushColor(vm.HeroGenBattVoltageBrush));

        // Unbuilt GEN-001
        vm.RefreshFromSnapshot(goodSnap with
        {
            PlantBessGrid = goodSnap.PlantBessGrid with { IsDieselBuilt = false }
        });
        Assert.Equal("Build GEN-001", vm.HeroGenSubPrefix);
        Assert.Equal(string.Empty, vm.HeroGenBattVoltageText);
        Assert.Equal(string.Empty, vm.HeroGenSubSuffix);
    }

    [Fact]
    public void SwitchyardAndThermalHeroes_AlignWithCanonicalUpsDieselAndRackTempSensorThresholds()
    {
        var session = new StubBessSessionHost();
        var vm = new BessGridControlViewModel(session);
        var p = WindPark.UI.Theme.ScadaThemeManager.CurrentPalette;
        System.Windows.Media.Color nominalBorder = p.BorderMinor.Color;
        System.Windows.Media.Color warnColor = p.AccentWarn.Color;
        System.Windows.Media.Color critColor = p.AccentCrit.Color;
        static System.Windows.Media.Color BrushColor(System.Windows.Media.Brush b) => Assert.IsType<System.Windows.Media.SolidColorBrush>(b).Color;

        var basePlant = session.CurrentSnapshot.PlantBessGrid with
        {
            IsUpsBuilt = true,
            IsDieselBuilt = true,
            DieselStarterBatteryVoltageV = 26.4,
            DieselFailedToStartLocked = false,
            BessCapacityMwh = 16.0,
            BessRatedPowerMw = 4.0,
            BessHvacFaulted = false,
            BessThermalAutoPaused = false,
            BessThermalLockoutActive = false,
            ElectricalAssets = DispatchPricingPolicy.CreateDefaultElectricalAssets()
        };

        void Apply(PlantBessGridState plant) =>
            vm.RefreshFromSnapshot(session.CurrentSnapshot with { PlantBessGrid = plant });

        // UPS SoC: > 35% nominal, <= 35% warning, <= 15% critical.
        Apply(basePlant with { UpsChargePct = 36.0 });
        Assert.Equal(nominalBorder, BrushColor(vm.HeroUpsBorderBrush));
        Apply(basePlant with { UpsChargePct = 35.0 });
        Assert.Equal(warnColor, BrushColor(vm.HeroUpsBorderBrush));
        Apply(basePlant with { UpsChargePct = 15.0 });
        Assert.Equal(critColor, BrushColor(vm.HeroUpsBorderBrush));

        // Diesel Fuel: > 30% nominal, <= 30% warning, <= 12% critical.
        Apply(basePlant with { DieselFuelReservePct = 31.0 });
        Assert.Equal(nominalBorder, BrushColor(vm.HeroGenBorderBrush));
        Apply(basePlant with { DieselFuelReservePct = 30.0 });
        Assert.Equal(warnColor, BrushColor(vm.HeroGenBorderBrush));
        Apply(basePlant with { DieselFuelReservePct = 12.0 });
        Assert.Equal(critColor, BrushColor(vm.HeroGenBorderBrush));

        // BESS Peak Rack Temp: < 42.0 C nominal, >= 42.0 C warning.
        var rackTemplate = new BessRackTelemetry(
            RackId: "BES-101",
            NominalPowerMw: 1.0,
            NominalCapacityKwh: 4000.0,
            EffectiveCapacityKwh: 4000.0,
            StoredEnergyKwh: 2000.0,
            RackSocPct: 50.0,
            MaxTempC: 41.5);
        Apply(basePlant with
        {
            BessRackTempC = 41.5,
            BessSubstationTelemetry = basePlant.SafeSubstationTelemetry with { BessRacks = [rackTemplate] }
        });
        Assert.Equal(nominalBorder, BrushColor(vm.BessHeroThermalBorderBrush));

        Apply(basePlant with
        {
            BessRackTempC = 42.0,
            BessSubstationTelemetry = basePlant.SafeSubstationTelemetry with { BessRacks = [rackTemplate with { MaxTempC = 42.0 }] }
        });
        Assert.Equal(warnColor, BrushColor(vm.BessHeroThermalBorderBrush));
    }

    private sealed class StubBessSessionHost : ISimulationSessionHost
    {
        public List<CommandEnvelope> Commands { get; } = new();
        public IReadOnlyList<DailyFinancialSummary> Ledger { get; set; } = Array.Empty<DailyFinancialSummary>();
        public string MapTitle => "BESS Console Test";
        public string MapId => "nebraska-great-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; private set; } = CreateSnapshot();

        public void SetSnapshot(ScadaSnapshot snapshot) => CurrentSnapshot = snapshot;

        public void SetPlantEmergency(bool active, PlantEmergencyPhase phase)
        {
            CurrentSnapshot = CurrentSnapshot with
            {
                PlantBessGrid = CurrentSnapshot.PlantBessGrid with
                {
                    PlantEmergencyActive = active,
                    PlantEmergencyPhase = phase
                }
            };
        }

        public void UpdateSub001(bool breakerClosed, bool lotoLocked, long nextTick)
        {
            var nextAssets = (CurrentSnapshot.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
                .Select(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase)
                    ? a with { BreakerClosed = breakerClosed, LotoLocked = lotoLocked }
                    : a)
                .ToList();
            CurrentSnapshot = CurrentSnapshot with
            {
                Tick = nextTick,
                PlantBessGrid = CurrentSnapshot.PlantBessGrid with
                {
                    Tick = nextTick,
                    ElectricalAssets = nextAssets
                }
            };
        }
        public int SpeedMultiplier => 1;
        public bool IsPaused => false;
#pragma warning disable CS0067
        public event Action<ScadaSnapshot>? SnapshotUpdated;
        public event Action<EventEnvelope>? SpeedAutoResetTo1x;
        public event Action? WatchedSensorsChanged;
        public event Action? UserAlarmRulesChanged;
        public event Action? SilencedSensorAlertsChanged;
        public event Action<string>? SessionSaved;
#pragma warning restore CS0067
        public CommandValidationResult SubmitCommand(CommandEnvelope command) { Commands.Add(command); return new(true); }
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
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label = null) => throw new NotImplementedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int, int, int, string) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, "USR-1");
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Ledger;
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken ct = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken ct = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static ScadaSnapshot CreateSnapshot() => new(
            SchemaVersion: "0.4.0",
            Tick: 10,
            WeatherSite: new WeatherSiteState("0.1.0", 10, 9.0, 10.5, 240, 1.225, 20.0, 0.0, true, 1.0, new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.1.0", 10, Array.Empty<TurbineUnitState>()),
            PlantBessGrid: new PlantBessGridState("0.1.0", 10, PlantPosture.NORMAL_AUTO_DISPATCH, AuxBusSource.GRID_STATION_SERVICE, BessPcsMode.IDLE, 60.0, 99.0, 12.0, 52.0, 2_500_000, 10.0, 2.0, ElectricalAssets: DispatchPricingPolicy.CreateDefaultElectricalAssets()),
            WorkEmergency: new WorkEmergencyState("0.1.0", 10, 94.0, 1, 0, 0),
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(12.0, 100.0, 50.0, 0, 0),
            AcknowledgedAlarms: Array.Empty<AcknowledgedAlarmRecord>(),
            OperationalLog: Array.Empty<OperationalLogEntry>());
    }
}
