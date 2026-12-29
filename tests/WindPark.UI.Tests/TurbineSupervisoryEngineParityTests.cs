using System.IO;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-119 Wave 1 (Suite 2 — UI Half, Guards BL-135 Phase 3):
/// Exhaustive TurbineSupervisoryEligibility + TurbineDetailViewModel + SimulationSessionHost
/// lockout truth-table and ACTION_BTN parity tests across all turbine lockout flags and transition phases.
/// </summary>
[Collection("WpfUi")]
public sealed class TurbineSupervisoryEngineParityTests
{
    private static SimulationSessionHost CreateSession(
        out SimulationOrchestrator orchestrator,
        Func<SimulationWorldState, SimulationWorldState>? mutator = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        if (mutator is not null)
        {
            world = mutator(world);
        }

        orchestrator = new SimulationOrchestrator(
            masterSeed: 119250UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: Array.Empty<ISimulationEngine>(),
            enforceWallClockWatchdog: false);

        return new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId);
    }

    private static TurbineUnitState MutateUnit(
        TurbineUnitState baseUnit,
        bool lotoLocked = false,
        bool emergencyStopLockout = false,
        bool pitchLockout = false,
        bool catastrophicFailure = false,
        bool nacelleFireActive = false,
        bool parkedByOperator = true,
        bool breakerClosed = false,
        TurbineTransitionPhase phase = TurbineTransitionPhase.NONE,
        int yawUntwistTicks = 0) =>
        baseUnit with
        {
            OperationalState = lotoLocked
                ? TurbineOperationalState.LOTO_MAINTENANCE
                : (yawUntwistTicks > 0 || phase == TurbineTransitionPhase.YAW_UNTWISTING
                    ? TurbineOperationalState.YAW_CABLE_UNTWIST
                    : (catastrophicFailure || emergencyStopLockout || pitchLockout || nacelleFireActive
                        ? TurbineOperationalState.FAULT_TRIP
                        : (parkedByOperator ? TurbineOperationalState.PITCH_TO_FEATHER : TurbineOperationalState.NOMINAL))),
            ParkedByOperator = parkedByOperator,
            BreakerClosed = breakerClosed,
            ActivePowerMw = breakerClosed ? baseUnit.RatedPowerMw * 0.75 : 0.0,
            LotoLocked = lotoLocked,
            EmergencyStopLockout = emergencyStopLockout,
            PitchLockoutActive = pitchLockout,
            CatastrophicFailure = catastrophicFailure,
            NacelleFireActive = nacelleFireActive,
            TransitionPhase = yawUntwistTicks > 0 && phase == TurbineTransitionPhase.NONE ? TurbineTransitionPhase.YAW_UNTWISTING : phase,
            TransitionTicksRemaining = yawUntwistTicks > 0 && phase == TurbineTransitionPhase.NONE ? yawUntwistTicks : (phase == TurbineTransitionPhase.NONE ? 0 : 2),
            YawUntwistAfterSpinDown = yawUntwistTicks > 0 && phase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
            Telemetry = baseUnit.SafeTelemetry with
            {
                RotorRpm = breakerClosed ? 12.0 : 0.0,
                PitchAngleDeg = breakerClosed ? 4.0 : 88.0,
                HoldingBrakeEngaged = !breakerClosed
            }
        };

    [Theory]
    [InlineData("LOTO", true, false, false, false, false, false, false, false, true)]
    [InlineData("ESTOP", false, true, false, false, false, false, false, true, false)]
    [InlineData("CATASTROPHIC", false, false, false, true, false, false, false, true, false)]
    [InlineData("NACELLE_FIRE", false, false, false, false, true, false, false, true, false)]
    [InlineData("LOTO_PLUS_ESTOP", true, true, false, false, false, false, false, false, true)]
    [InlineData("STATION_BLACKOUT", false, false, false, false, false, true, false, false, false)]
    [InlineData("PARKED_HEALTHY", false, false, false, false, false, false, true, true, false)]
    public void SupervisoryEligibility_LockoutTruthTable_MatchesEngineSafetyInvariants(
        string scenario,
        bool lotoLocked,
        bool emergencyStopLockout,
        bool pitchLockout,
        bool catastrophicFailure,
        bool nacelleFireActive,
        bool stationBlackout,
        bool expectedCanRestart,
        bool expectedCanEngageLoto,
        bool expectedCanRemoveLoto)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];

        var unit = MutateUnit(
            baseUnit,
            lotoLocked: lotoLocked,
            emergencyStopLockout: emergencyStopLockout,
            pitchLockout: pitchLockout,
            catastrophicFailure: catastrophicFailure,
            nacelleFireActive: nacelleFireActive,
            parkedByOperator: true,
            breakerClosed: false);

        var eval = TurbineSupervisoryEligibility.Evaluate(unit, stationAuxDeEnergized: stationBlackout);

        Assert.Equal(expectedCanRestart, eval.CanRestart);
        Assert.Equal(expectedCanEngageLoto, eval.CanEngageLoto);
        Assert.Equal(expectedCanRemoveLoto, eval.CanRemoveLoto);
        if (!expectedCanRestart)
        {
            Assert.False(string.IsNullOrWhiteSpace(eval.RestartDisabledReason), $"[{scenario}] Missing RestartDisabledReason.");
        }
        if (lotoLocked || emergencyStopLockout || catastrophicFailure || nacelleFireActive || stationBlackout)
        {
            Assert.False(eval.CanDerate70, $"[{scenario}] Derate must be locked out.");
            Assert.False(eval.CanFull100, $"[{scenario}] Full 100% must be locked out.");
        }
    }

    [Theory]
    [InlineData(TurbineTransitionPhase.SPINNING_DOWN_PITCH, false, false, false)]
    [InlineData(TurbineTransitionPhase.SPINNING_DOWN_BREAKER, false, false, false)]
    [InlineData(TurbineTransitionPhase.SPINNING_DOWN_BRAKE, false, false, false)]
    [InlineData(TurbineTransitionPhase.STARTING_YAW_ALIGNMENT, false, false, false)]
    [InlineData(TurbineTransitionPhase.STARTING_BRAKE_RELEASE, false, false, false)]
    [InlineData(TurbineTransitionPhase.STARTING_GRID_SYNC, false, false, false)]
    [InlineData(TurbineTransitionPhase.EMERGENCY_SYS_ARMING, false, false, false)]
    [InlineData(TurbineTransitionPhase.PLC_REBOOTING, false, false, false)]
    [InlineData(TurbineTransitionPhase.YAW_UNTWISTING, false, false, false)]
    public void SupervisoryEligibility_ActiveTransitionPhases_BlockConflictingRunParkAndLotoEngage(
        TurbineTransitionPhase phase,
        bool expectedCanPark,
        bool expectedCanRestart,
        bool expectedCanEngageLoto)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];

        bool isSpinDown = phase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
        var unit = MutateUnit(
            baseUnit,
            emergencyStopLockout: phase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING,
            parkedByOperator: !isSpinDown,
            breakerClosed: isSpinDown && phase != TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
            phase: phase);

        var eval = TurbineSupervisoryEligibility.Evaluate(unit);
        Assert.Equal(expectedCanPark, eval.CanPark);
        Assert.Equal(expectedCanRestart, eval.CanRestart);
        Assert.Equal(expectedCanEngageLoto, eval.CanEngageLoto);
    }

    [Fact]
    public async Task TurbineDetailViewModel_WithRealSession_ReflectsHardLockoutsAndActionButtonSubmissions()
    {
        await using var session = CreateSession(out var orchestrator, world => world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, i) => i == 0
                    ? MutateUnit(t, emergencyStopLockout: true, parkedByOperator: true, breakerClosed: false)
                    : t).ToList()
            }
        });
        await using var _ = orchestrator;

        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;

        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, tid);
            try
            {
                Assert.False(vm.CanRestart, "TurbineDetailViewModel must block Restart during Unit Emergency Stop Lockout.");
                Assert.False(vm.CanDerate70, "TurbineDetailViewModel must block Derate during Unit Emergency Stop Lockout.");
                Assert.True(vm.CanEngageLoto, "Unit in Emergency Stop Lockout must allow engaging LOTO for inspection/repair.");
                Assert.Contains("Active state: LOTO isolation is off", vm.RemoveLotoToolTip, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                vm.Cleanup();
            }
        });
    }

    [Theory]
    [InlineData(TurbineLockoutReason.PitchSafetyLockout, "pitch safety locked")]
    [InlineData(TurbineLockoutReason.StormBroadsideLockout, "storm yaw damage")]
    [InlineData(TurbineLockoutReason.YawBrakeDepletedLockout, "yaw brake depleted")]
    public void SupervisoryEligibility_HardwareFaultLockouts_BlockRestartWithCanonicalSkipBucket_WhileAllowingDerateAndLotoWhenParked(
        TurbineLockoutReason hwFault,
        string expectedSkipBucket)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];

        var unit = baseUnit with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            BreakerClosed = false,
            ActivePowerMw = 0.0,
            LockoutReasons = TurbineLockoutReason.OperatorParked | hwFault
        };

        var eval = TurbineSupervisoryEligibility.Evaluate(unit);
        Assert.False(eval.CanRestart);
        Assert.Equal(expectedSkipBucket, eval.RestartSkipBucket);
        Assert.DoesNotContain("\u2014", eval.RestartDisabledReason);
        Assert.True(eval.CanDerate70);
        Assert.True(eval.CanEngageLoto);
    }

    [Fact]
    public void SupervisoryEligibility_BL145_TruthTable_ParkedDerateAllowed_YawLocked_TransitionsLocked_PlcCommsLossRecoverable()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];

        // 1. Parked: Derate, Reactive, Pitch, Untwist, Heaters/HVAC, HWRT, Env Overrides, Reboot PLC enabled; Yaw Offset disabled.
        var parked = MutateUnit(baseUnit, parkedByOperator: true, breakerClosed: false) with { PlcHeartbeatOk = true };
        var pEval = TurbineSupervisoryEligibility.Evaluate(parked);
        Assert.True(pEval.CanSelectDerateChoice);
        Assert.True(pEval.CanChangePitchProfile);
        Assert.False(pEval.CanChangeYawOffset);
        Assert.Equal("parked", pEval.YawOffsetSkipBucket);
        Assert.True(pEval.CanYawUntwist);
        Assert.True(pEval.CanChangeHighWindMode);
        Assert.True(pEval.CanChangeReactiveMode);
        Assert.True(pEval.CanControlThermalAux);
        Assert.True(pEval.CanChangeEnvOverrides);
        Assert.True(pEval.CanRebootPlc);

        // 2. Active transitions: all actuator/PLC controls + Reboot PLC locked; Env Overrides stay enabled; E-Stop stays enabled on moving transitions.
        TurbineTransitionPhase[] movingPhases =
        [
            TurbineTransitionPhase.SPINNING_DOWN_PITCH,
            TurbineTransitionPhase.SPINNING_DOWN_BREAKER,
            TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
            TurbineTransitionPhase.STARTING_YAW_ALIGNMENT,
            TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
            TurbineTransitionPhase.STARTING_GRID_SYNC,
            TurbineTransitionPhase.YAW_UNTWISTING
        ];
        foreach (var phase in movingPhases)
        {
            var trans = MutateUnit(baseUnit, parkedByOperator: false, breakerClosed: phase != TurbineTransitionPhase.YAW_UNTWISTING, phase: phase)
                with { PlcHeartbeatOk = true };
            var tEval = TurbineSupervisoryEligibility.Evaluate(trans);
            Assert.False(tEval.CanSelectDerateChoice, $"[{phase}] Derate must be locked.");
            Assert.False(tEval.CanRebootPlc, $"[{phase}] Reboot PLC must be locked when heartbeat OK.");
            Assert.False(tEval.CanChangePitchProfile, $"[{phase}] Pitch must be locked.");
            Assert.False(tEval.CanChangeYawOffset, $"[{phase}] Yaw offset must be locked.");
            Assert.False(tEval.CanYawUntwist, $"[{phase}] Yaw untwist must be locked.");
            Assert.False(tEval.CanChangeHighWindMode, $"[{phase}] HWRT must be locked.");
            Assert.False(tEval.CanChangeReactiveMode, $"[{phase}] Reactive must be locked.");
            Assert.False(tEval.CanControlThermalAux, $"[{phase}] Thermal/HVAC must be locked.");
            Assert.True(tEval.CanChangeEnvOverrides, $"[{phase}] Env Overrides must remain editable.");
            Assert.True(tEval.CanEmergencyStop, $"[{phase}] Unit E-Stop must remain enabled.");
            Assert.DoesNotContain("\u2014", tEval.PitchProfileDisabledReason);
            Assert.DoesNotContain("\u2014", tEval.ThermalAuxDisabledReason);
        }

        // 3. PLC comms loss during spin-down: Reboot PLC MUST stay enabled for recovery.
        var commsLoss = MutateUnit(baseUnit, parkedByOperator: false, breakerClosed: true, phase: TurbineTransitionPhase.SPINNING_DOWN_PITCH)
            with { PlcHeartbeatOk = false };
        var cEval = TurbineSupervisoryEligibility.Evaluate(commsLoss);
        Assert.True(cEval.CanRebootPlc);
        Assert.False(cEval.CanChangePitchProfile);
        Assert.False(cEval.CanChangeEnvOverrides);

        // 4. LOTO: everything locked except LOTO OFF and Env Overrides.
        var loto = MutateUnit(baseUnit, lotoLocked: true, parkedByOperator: true, breakerClosed: false) with { PlcHeartbeatOk = true };
        var lEval = TurbineSupervisoryEligibility.Evaluate(loto);
        Assert.True(lEval.CanRemoveLoto);
        Assert.False(lEval.CanSelectDerateChoice);
        Assert.False(lEval.CanChangePitchProfile);
        Assert.False(lEval.CanChangeYawOffset);
        Assert.False(lEval.CanYawUntwist);
        Assert.False(lEval.CanChangeHighWindMode);
        Assert.False(lEval.CanChangeReactiveMode);
        Assert.False(lEval.CanControlThermalAux);
        Assert.True(lEval.CanChangeEnvOverrides);
    }

    [Fact]
    public async Task GlobalFeatheringViewModel_SkipsIneligibleUnits_ReportsSkippedCounts_AndNeverSticksPending()
    {
        await using var session = CreateSession(out var orchestrator, world => world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, i) => i switch
                {
                    0 => MutateUnit(t, parkedByOperator: true, breakerClosed: false) with { PlcHeartbeatOk = true },
                    1 => MutateUnit(t, lotoLocked: true, parkedByOperator: true, breakerClosed: false) with { PlcHeartbeatOk = true },
                    _ => MutateUnit(t, parkedByOperator: false, breakerClosed: true) with { PlcHeartbeatOk = true }
                }).ToList()
            }
        });
        await using var _ = orchestrator;

        WpfTestStaRunner.Run(() =>
        {
            var store = new WindPark.Adapters.Presets.FeatheringProfileStore(
                Path.Combine(Path.GetTempPath(), $"wp-gfeath-test-{Guid.NewGuid():N}.json"));
            var vm = new GlobalFeatheringViewModel(session, store);

            Assert.True(vm.FleetRows[0].IsEditable, "Parked unit must allow Pitch Profile pre-staging.");
            Assert.False(vm.FleetRows[0].IsYawEditable, "Parked unit must lock Yaw Wake-Steering Offset.");
            Assert.False(vm.FleetRows[1].IsEditable, "LOTO unit must lock Pitch Profile.");
            Assert.False(vm.FleetRows[1].IsYawEditable, "LOTO unit must lock Yaw Wake-Steering Offset.");

            vm.SetFleetBladeHeaterModeCommand.Execute(nameof(BladeHeaterMode.MANUAL_ON));
            Assert.Contains("skipped", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LOTO-locked", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PENDING", vm.FleetHeaterSummary, StringComparison.OrdinalIgnoreCase);

            // Simulate next snapshot where eligible units switched to MANUAL_ON while LOTO unit (index 1) stayed AUTO.
            var nextSnap = session.CurrentSnapshot with
            {
                Tick = session.CurrentSnapshot.Tick + 1,
                TurbineFleet = session.CurrentSnapshot.TurbineFleet with
                {
                    Turbines = session.CurrentSnapshot.TurbineFleet.Turbines.Select((t, i) => i == 1
                        ? t with { BladeHeaterMode = BladeHeaterMode.AUTO }
                        : t with { BladeHeaterMode = BladeHeaterMode.MANUAL_ON }).ToList()
                }
            };
            vm.ApplySnapshot(nextSnap);
            Assert.DoesNotContain("PENDING", vm.FleetHeaterSummary, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Theory]
    [InlineData(true, false, "LOTO OFF transition is pending")]
    [InlineData(false, true, "LOTO ON transition is pending")]
    public void SupervisoryEligibility_PendingLotoTransition_LocksOutSpinUpAndAllHardwareControlsUntilConfirmed(
        bool actualLotoLocked,
        bool pendingTargetLotoLocked,
        string expectedReasonSubstring)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseUnit = MapPresetLoader.CreateInitialWorld(bundle).TurbineFleet.Turbines[0];

        var unit = MutateUnit(
            baseUnit,
            lotoLocked: actualLotoLocked,
            parkedByOperator: true,
            breakerClosed: false) with { PlcHeartbeatOk = true };

        var eval = TurbineSupervisoryEligibility.Evaluate(unit, pendingLotoLocked: pendingTargetLotoLocked);

        Assert.False(eval.CanRestart);
        Assert.False(eval.CanDerate70);
        Assert.False(eval.CanFull100);
        Assert.False(eval.CanSelectDerateChoice);
        Assert.False(eval.CanPark);
        Assert.False(eval.CanEngageLoto);
        Assert.False(eval.CanRemoveLoto);
        Assert.False(eval.CanRebootPlc);
        Assert.False(eval.CanEmergencyStop);
        Assert.False(eval.CanChangePitchProfile);
        Assert.False(eval.CanChangeYawOffset);
        Assert.False(eval.CanYawUntwist);
        Assert.False(eval.CanChangeHighWindMode);
        Assert.False(eval.CanChangeReactiveMode);
        Assert.False(eval.CanControlThermalAux);
        Assert.True(eval.CanChangeEnvOverrides);
        Assert.False(eval.IsLotoOnSelected);
        Assert.False(eval.IsLotoOffSelected);
        Assert.Contains(expectedReasonSubstring, eval.RestartDisabledReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("LOTO transitioning", eval.RestartSkipBucket);
    }

    [Fact]
    public async Task TurbineDetailViewModel_LotoOffPendingWhilePaused_KeepsSpinUpAndControlsLockedUntilSnapshotConfirmsOff()
    {
        await using var session = CreateSession(out var orchestrator, world => world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, i) => i == 0
                    ? MutateUnit(t, lotoLocked: true, parkedByOperator: true, breakerClosed: false) with { PlcHeartbeatOk = true, RemoteFleetControl = false }
                    : t).ToList()
            }
        });
        await using var _ = orchestrator;
        session.SetPaused(true);

        string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;

        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, tid)
            {
                ConfirmRemoveLoto = _ => true
            };
            try
            {
                Assert.True(vm.CanRemoveLoto);
                Assert.False(vm.CanRestart);

                vm.RemoveLotoCommand.Execute(null);

                Assert.False(vm.CanRestart, "Spin-Up / Run must stay disabled while LOTO OFF is pending.");
                Assert.False(vm.CanDerate70);
                Assert.False(vm.CanFull100);
                Assert.False(vm.CanEngageLoto);
                Assert.False(vm.CanRemoveLoto);
                Assert.False(vm.CanRebootPlc);
                Assert.Equal("REMOVING LOTO", vm.StateLabel);

                // Once engine snapshot confirms LOTO OFF, Parked controls unlock cleanly.
                var unlockedSnap = session.CurrentSnapshot with
                {
                    Tick = session.CurrentSnapshot.Tick + 1,
                    TurbineFleet = session.CurrentSnapshot.TurbineFleet with
                    {
                        Turbines = session.CurrentSnapshot.TurbineFleet.Turbines.Select((t, i) => i == 0
                            ? MutateUnit(t, lotoLocked: false, parkedByOperator: true, breakerClosed: false) with { PlcHeartbeatOk = true }
                            : t).ToList()
                    }
                };
                vm.ApplySnapshot(unlockedSnap);

                Assert.True(vm.CanRestart);
                Assert.True(vm.CanDerate70);
            }
            finally
            {
                vm.Cleanup();
            }
        });
    }
}
