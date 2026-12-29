using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class YawUntwistUiAndLockoutTests
{
    private static readonly TurbineUnitState TemplateUnit = MapPresetLoader
        .CreateInitialWorld(MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), MapPresetLoader.DefaultMapId))
        .TurbineFleet.Turbines[0];

    private static TurbineUnitState MakeUnit(
        string id = "TUR-001",
        TurbineOperationalState opState = TurbineOperationalState.NOMINAL,
        TurbineTransitionPhase phase = TurbineTransitionPhase.NONE,
        bool breakerClosed = true,
        bool parkedByOperator = false,
        int yawUntwistTicks = 0,
        double cableTwist = 2.40,
        double activePowerMw = 2.10,
        double rotorRpm = 11.5)
    {
        bool isSpinDown = phase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
        var effectivePhase = yawUntwistTicks > 0 && phase == TurbineTransitionPhase.NONE
            ? TurbineTransitionPhase.YAW_UNTWISTING
            : phase;
        int effectiveTicks = yawUntwistTicks > 0 && phase == TurbineTransitionPhase.NONE
            ? yawUntwistTicks
            : (effectivePhase == TurbineTransitionPhase.NONE ? 0 : 2);

        return TemplateUnit with
        {
            TurbineId = id,
            OperationalState = opState,
            ActivePowerMw = activePowerMw,
            ReactivePowerMvar = 0.0,
            DerateCapPct = 100.0,
            OverallHealthPct = 95.0,
            LotoLocked = false,
            BreakerClosed = breakerClosed,
            PlcHeartbeatOk = true,
            ParkedByOperator = parkedByOperator,
            TransitionPhase = effectivePhase,
            TransitionTicksRemaining = effectiveTicks,
            YawUntwistAfterSpinDown = yawUntwistTicks > 0 && isSpinDown,
            Telemetry = TemplateUnit.SafeTelemetry with
            {
                CableTwistTurns = cableTwist,
                RotorRpm = rotorRpm,
                PitchAngleDeg = breakerClosed ? 4.0 : 88.0,
                HoldingBrakeEngaged = !breakerClosed
            }
        };
    }

    [Fact]
    public void TurbineStatusFormatter_ShowsYawUntwistBanner_DuringSpinDownAndActiveUnwind()
    {
        // 1. Spinning down for queued yaw untwist
        var spinningDownForUntwist = MakeUnit(
            opState: TurbineOperationalState.PITCH_TO_FEATHER,
            phase: TurbineTransitionPhase.SPINNING_DOWN_PITCH,
            breakerClosed: true,
            yawUntwistTicks: 15,
            cableTwist: 2.85,
            activePowerMw: 1.2);
        var b1 = TurbineStatusFormatter.Evaluate(spinningDownForUntwist, 10.0);
        Assert.Equal("YAW UNTWIST", b1.BadgeText);
        Assert.Contains("untwist", b1.StatusText, StringComparison.OrdinalIgnoreCase);

        // 2. Actively unwinding after rotor parked (running unit -> will auto-resync)
        var unwindingRunning = MakeUnit(
            opState: TurbineOperationalState.YAW_CABLE_UNTWIST,
            phase: TurbineTransitionPhase.NONE,
            breakerClosed: false,
            parkedByOperator: false,
            yawUntwistTicks: 12,
            cableTwist: 2.10,
            activePowerMw: 0.0,
            rotorRpm: 0.0);
        var b2 = TurbineStatusFormatter.Evaluate(unwindingRunning, 10.0);
        Assert.Equal("YAW UNTWIST", b2.BadgeText);
        Assert.Contains("Down-tower cable untwist active", b2.StatusText);
        Assert.Contains("12 min left", b2.StatusText);
        Assert.Contains("remain parked", b2.StatusText, StringComparison.OrdinalIgnoreCase);

        // 3. Actively unwinding on an operator-parked unit (must NOT fall into PARKED / SAFE)
        var unwindingParked = MakeUnit(
            opState: TurbineOperationalState.YAW_CABLE_UNTWIST,
            phase: TurbineTransitionPhase.NONE,
            breakerClosed: false,
            parkedByOperator: true,
            yawUntwistTicks: 9,
            cableTwist: -1.50,
            activePowerMw: 0.0,
            rotorRpm: 0.0);
        var b3 = TurbineStatusFormatter.Evaluate(unwindingParked, 10.0);
        Assert.Equal("YAW UNTWIST", b3.BadgeText);
        Assert.Contains("remain parked", b3.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SupervisoryEligibility_LocksOutParkAndRunDuringYawUntwist_AndLocksOppositeControlDuringTransitions()
    {
        // 1. Active yaw untwist locks BOTH Spin-Down/Park and Spin-Up/Run (and LOTO ON)
        var untwisting = MakeUnit(
            opState: TurbineOperationalState.YAW_CABLE_UNTWIST,
            phase: TurbineTransitionPhase.NONE,
            breakerClosed: false,
            parkedByOperator: false,
            yawUntwistTicks: 10,
            activePowerMw: 0.0,
            rotorRpm: 0.0);
        var evalUntwist = TurbineSupervisoryEligibility.Evaluate(untwisting);
        Assert.False(evalUntwist.CanPark);
        Assert.False(evalUntwist.CanRestart);
        Assert.False(evalUntwist.CanEngageLoto);
        Assert.False(evalUntwist.IsParkedSelected);
        Assert.False(evalUntwist.IsRunningSelected);
        Assert.Contains("untwist", evalUntwist.ParkDisabledReason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("untwist", evalUntwist.RestartDisabledReason, StringComparison.OrdinalIgnoreCase);

        // 2. Spin-down locks out Spin-Up/Run (opposite control) as well as Spin-Down/Park
        var spinningDown = MakeUnit(
            opState: TurbineOperationalState.PITCH_TO_FEATHER,
            phase: TurbineTransitionPhase.SPINNING_DOWN_PITCH,
            breakerClosed: true,
            activePowerMw: 1.0,
            rotorRpm: 7.0);
        var evalDown = TurbineSupervisoryEligibility.Evaluate(spinningDown);
        Assert.False(evalDown.CanPark);
        Assert.False(evalDown.CanRestart);
        Assert.Contains("spin-down", evalDown.RestartDisabledReason, StringComparison.OrdinalIgnoreCase);

        // 3. Spin-up locks out Spin-Down/Park (opposite control) as well as Spin-Up/Run
        var spinningUp = MakeUnit(
            opState: TurbineOperationalState.PITCH_TO_FEATHER,
            phase: TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
            breakerClosed: false,
            activePowerMw: 0.0,
            rotorRpm: 2.0);
        var evalUp = TurbineSupervisoryEligibility.Evaluate(spinningUp);
        Assert.False(evalUp.CanRestart);
        Assert.False(evalUp.CanPark);
        Assert.Contains("spin-up", evalUp.ParkDisabledReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TurbineDetailViewModel_YawUntwist_RequiresConfirmationWhenRunningOrStarting_AndSkipsWhenParked()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        var t0 = world.TurbineFleet.Turbines[0];
        string tid = t0.TurbineId;

        var runningT0 = t0 with
        {
            ParkedByOperator = false,
            BreakerClosed = true,
            OperationalState = TurbineOperationalState.NOMINAL,
            ActivePowerMw = 2.25,
            Telemetry = t0.SafeTelemetry with { CableTwistTurns = 2.35, RotorRpm = 12.0 }
        };
        var runningWorld = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, i) => i == 0 ? runningT0 : t).ToList()
            }
        };

        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, runningWorld, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        int confirmCalls = 0;
        double? confirmedMw = null;
        bool confirmResult = false;
        using var vm = new TurbineDetailViewModel(session, tid)
        {
            ConfirmYawUntwistOffline = (_, mw, _) =>
            {
                confirmCalls++;
                confirmedMw = mw;
                return confirmResult;
            }
        };

        // 1. Running unit + user cancels PROCEED dialog -> command NOT submitted
        vm.YawUntwistCommand.Execute(null);
        Assert.Equal(1, confirmCalls);
        Assert.Equal(2.25, confirmedMw);
        Assert.Contains("cancelled", vm.DispatchStatus, StringComparison.OrdinalIgnoreCase);

        // 2. Running unit + user confirms PROCEED -> command IS submitted
        confirmResult = true;
        vm.YawUntwistCommand.Execute(null);
        Assert.Equal(2, confirmCalls);
        Assert.Contains("untwist cycle commanded", vm.DispatchStatus, StringComparison.OrdinalIgnoreCase);

        // 3. Already parked unit -> skips confirmation dialog cleanly and submits immediately
        var parkedT0 = t0 with
        {
            ParkedByOperator = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            ActivePowerMw = 0.0,
            Telemetry = t0.SafeTelemetry with { CableTwistTurns = 2.10, RotorRpm = 0.0, HoldingBrakeEngaged = true }
        };
        var parkedWorld = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, i) => i == 0 ? parkedT0 : t).ToList()
            }
        };
        var parkedOrch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, parkedWorld, [], enforceWallClockWatchdog: false);
        await using var parkedSession = new SimulationSessionHost(bundle.Map.DisplayName, parkedOrch, bundle.Map.MapId);

        int parkedConfirmCalls = 0;
        using var parkedVm = new TurbineDetailViewModel(parkedSession, tid)
        {
            ConfirmYawUntwistOffline = (_, _, _) => { parkedConfirmCalls++; return false; }
        };
        parkedVm.YawUntwistCommand.Execute(null);
        Assert.Equal(0, parkedConfirmCalls);
        Assert.Contains("untwist cycle commanded", parkedVm.DispatchStatus, StringComparison.OrdinalIgnoreCase);
    }
}
