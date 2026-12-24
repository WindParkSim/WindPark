using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.Helpers;

public enum FleetSupervisoryAction
{
    DERATE_70,
    FULL_100,
    PARK,
    ENGAGE_LOTO,
    REMOVE_LOTO,
    RESTART,
    REBOOT_PLC,
    EMERGENCY_STOP
}

public sealed record TurbineSupervisoryEvaluation(
    string TurbineId,
    bool IsUnderConstruction,
    bool IsLotoLocked,
    bool IsHardLocked,
    bool IsSafelyStopped,
    bool CanDerate70,
    string Derate70DisabledReason,
    string Derate70SkipBucket,
    bool CanFull100,
    string Full100DisabledReason,
    string Full100SkipBucket,
    bool CanPark,
    string ParkDisabledReason,
    string ParkSkipBucket,
    bool CanEngageLoto,
    string EngageLotoDisabledReason,
    string EngageLotoSkipBucket,
    bool CanRemoveLoto,
    string RemoveLotoDisabledReason,
    string RemoveLotoSkipBucket,
    bool CanRestart,
    string RestartDisabledReason,
    string RestartSkipBucket,
    bool CanRebootPlc,
    string RebootPlcDisabledReason,
    string RebootPlcSkipBucket,
    bool CanEmergencyStop,
    string EmergencyStopDisabledReason,
    string EmergencyStopSkipBucket,
    bool IsDerate70Selected = false,
    bool IsFull100Selected = false,
    bool IsParkedSelected = false,
    bool IsRunningSelected = false,
    bool IsLotoOnSelected = false,
    bool IsLotoOffSelected = false)
{
    public bool CanSelectDerateChoice => !IsUnderConstruction && !IsLotoLocked && !IsHardLocked;
    public bool CanToggleLoto => IsLotoLocked ? CanRemoveLoto : CanEngageLoto;
    public string ToggleLotoDisabledReason => IsLotoLocked ? RemoveLotoDisabledReason : EngageLotoDisabledReason;

    public bool CanDerateTo(double targetPct) => targetPct <= 75.0 ? CanDerate70 : CanFull100;
    public string DerateDisabledReason(double targetPct) => targetPct <= 75.0 ? Derate70DisabledReason : Full100DisabledReason;

    public bool IsEligibleFor(FleetSupervisoryAction action) => action switch
    {
        FleetSupervisoryAction.DERATE_70 => CanDerate70,
        FleetSupervisoryAction.FULL_100 => CanFull100,
        FleetSupervisoryAction.PARK => CanPark,
        FleetSupervisoryAction.ENGAGE_LOTO => CanEngageLoto,
        FleetSupervisoryAction.REMOVE_LOTO => CanRemoveLoto,
        FleetSupervisoryAction.RESTART => CanRestart,
        FleetSupervisoryAction.REBOOT_PLC => CanRebootPlc,
        FleetSupervisoryAction.EMERGENCY_STOP => CanEmergencyStop,
        _ => false
    };

    public string GetSkipBucket(FleetSupervisoryAction action) => action switch
    {
        FleetSupervisoryAction.DERATE_70 => Derate70SkipBucket,
        FleetSupervisoryAction.FULL_100 => Full100SkipBucket,
        FleetSupervisoryAction.PARK => ParkSkipBucket,
        FleetSupervisoryAction.ENGAGE_LOTO => EngageLotoSkipBucket,
        FleetSupervisoryAction.REMOVE_LOTO => RemoveLotoSkipBucket,
        FleetSupervisoryAction.RESTART => RestartSkipBucket,
        FleetSupervisoryAction.REBOOT_PLC => RebootPlcSkipBucket,
        FleetSupervisoryAction.EMERGENCY_STOP => EmergencyStopSkipBucket,
        _ => "ineligible"
    };
}

public sealed record FleetSupervisoryConfirmRequest(
    FleetSupervisoryAction Action,
    string DialogTitle,
    string TargetLine,
    string ImpactSummary,
    bool IsHighRisk,
    int AffectedCount,
    int SkippedCount,
    IReadOnlyList<string> EligibleTurbineIds);

public sealed record FleetSupervisoryPlan(
    FleetSupervisoryAction Action,
    IReadOnlyList<string> EligibleTurbineIds,
    IReadOnlyList<(string Reason, int Count)> SkippedBreakdown,
    int TotalEvaluatedUnits)
{
    public int EligibleCount => EligibleTurbineIds.Count;
    public int SkippedCount => SkippedBreakdown.Sum(static b => b.Count);
    public bool CanExecute => EligibleCount > 0;

    public string FormatSkippedSummary()
    {
        if (SkippedCount <= 0)
        {
            return "Skipped: 0 units.";
        }

        string reasons = string.Join(", ", SkippedBreakdown.Select(static b => $"{b.Count} {b.Reason}"));
        return $"Skipped: {SkippedCount} unit{(SkippedCount == 1 ? string.Empty : "s")} ({reasons}).";
    }
}

/// <summary>
/// Centralized per-turbine and fleet-wide supervisory interlock evaluator (BL-058).
/// Consumed identically by TurbineDetailViewModel, ScadaMainViewModel, and GlobalFeatheringViewModel
/// so individual and fleet command eligibility never drifts.
/// </summary>
public static class TurbineSupervisoryEligibility
{
    public static TurbineSupervisoryEvaluation Evaluate(
        TurbineUnitState unit,
        ConstructionProjectRecord? activeConstruction = null,
        double? pendingDeratePct = null,
        bool? pendingLotoLocked = null,
        bool pendingEmergencyStop = false,
        bool stationAuxDeEnergized = false)
    {
        if (stationAuxDeEnergized)
        {
            string msg = "Disabled while substation auxiliary control bus is de-energized (Station Blackout).";
            return new TurbineSupervisoryEvaluation(
                TurbineId: unit.TurbineId,
                IsUnderConstruction: false,
                IsLotoLocked: unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE,
                IsHardLocked: true,
                IsSafelyStopped: true,
                CanDerate70: false, Derate70DisabledReason: msg, Derate70SkipBucket: "station blackout",
                CanFull100: false, Full100DisabledReason: msg, Full100SkipBucket: "station blackout",
                CanPark: false, ParkDisabledReason: msg, ParkSkipBucket: "station blackout",
                CanEngageLoto: false, EngageLotoDisabledReason: msg, EngageLotoSkipBucket: "station blackout",
                CanRemoveLoto: false, RemoveLotoDisabledReason: msg, RemoveLotoSkipBucket: "station blackout",
                CanRestart: false, RestartDisabledReason: msg, RestartSkipBucket: "station blackout",
                CanRebootPlc: false, RebootPlcDisabledReason: msg, RebootPlcSkipBucket: "station blackout",
                CanEmergencyStop: false, EmergencyStopDisabledReason: msg, EmergencyStopSkipBucket: "station blackout");
        }

        bool underConstruction = activeConstruction is not null
            && activeConstruction.Stage != ConstructionStage.COMMISSIONED
            && string.Equals(activeConstruction.TurbineId, unit.TurbineId, StringComparison.OrdinalIgnoreCase);

        if (underConstruction)
        {
            string msg = $"Command disabled while {unit.TurbineId} is under construction.";
            return new TurbineSupervisoryEvaluation(
                TurbineId: unit.TurbineId,
                IsUnderConstruction: true,
                IsLotoLocked: false,
                IsHardLocked: false,
                IsSafelyStopped: true,
                CanDerate70: false, Derate70DisabledReason: msg, Derate70SkipBucket: "under construction",
                CanFull100: false, Full100DisabledReason: msg, Full100SkipBucket: "under construction",
                CanPark: false, ParkDisabledReason: msg, ParkSkipBucket: "under construction",
                CanEngageLoto: false, EngageLotoDisabledReason: msg, EngageLotoSkipBucket: "under construction",
                CanRemoveLoto: false, RemoveLotoDisabledReason: msg, RemoveLotoSkipBucket: "under construction",
                CanRestart: false, RestartDisabledReason: msg, RestartSkipBucket: "under construction",
                CanRebootPlc: false, RebootPlcDisabledReason: msg, RebootPlcSkipBucket: "under construction",
                CanEmergencyStop: false, EmergencyStopDisabledReason: msg, EmergencyStopSkipBucket: "under construction");
        }

        bool isLoto = pendingLotoLocked ?? (unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE);
        bool isHardLocked = unit.EmergencyStopLockout || pendingEmergencyStop || unit.CatastrophicFailure || unit.NacelleFireActive;

        bool isSpinningDown = unit.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
        bool isStarting = unit.TransitionPhase is TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC;
        bool isRebootingPlc = unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING;
        bool isYawUntwisting = unit.YawUntwistTicksRemaining > 0
            || unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST;

        bool isSafelyStoppedForLoto = unit.TransitionPhase == TurbineTransitionPhase.NONE
            && !isYawUntwisting
            && (unit.ParkedByOperator || isHardLocked);

        bool isOfflineOrFaulted = unit.ParkedByOperator
            || !unit.BreakerClosed
            || isHardLocked
            || unit.OperationalState is TurbineOperationalState.PITCH_TO_FEATHER
                or TurbineOperationalState.FAULT_TRIP;

        if (isLoto)
        {
            string lotoReason = $"Command disabled while LOTO isolation is active on {unit.TurbineId}.";
            return new TurbineSupervisoryEvaluation(
                TurbineId: unit.TurbineId,
                IsUnderConstruction: false,
                IsLotoLocked: true,
                IsHardLocked: isHardLocked,
                IsSafelyStopped: true,
                CanDerate70: false, Derate70DisabledReason: lotoReason, Derate70SkipBucket: "LOTO-locked",
                CanFull100: false, Full100DisabledReason: lotoReason, Full100SkipBucket: "LOTO-locked",
                CanPark: false, ParkDisabledReason: lotoReason, ParkSkipBucket: "LOTO-locked",
                CanEngageLoto: false, EngageLotoDisabledReason: $"LOTO isolation is already engaged on {unit.TurbineId}.", EngageLotoSkipBucket: "already LOTO-locked",
                CanRemoveLoto: true, RemoveLotoDisabledReason: string.Empty, RemoveLotoSkipBucket: string.Empty,
                CanRestart: false, RestartDisabledReason: lotoReason, RestartSkipBucket: "LOTO-locked",
                CanRebootPlc: false, RebootPlcDisabledReason: lotoReason, RebootPlcSkipBucket: "LOTO-locked",
                CanEmergencyStop: false, EmergencyStopDisabledReason: lotoReason, EmergencyStopSkipBucket: "LOTO-locked",
                IsLotoOnSelected: true);
        }

        string hardLockLabel = unit.NacelleFireActive
            ? "active nacelle fire"
            : (unit.CatastrophicFailure ? "catastrophic failure lockout" : "emergency-stop lockout");
        string hardLockBucket = unit.NacelleFireActive
            ? "fire-locked"
            : (unit.CatastrophicFailure ? "catastrophic-locked" : "E-Stop locked");

        // 1. Derate 70% & Full 100% (enabled on non-LOTO, non-hard-locked units including parked units to allow pre-staging caps)
        double effectiveDerate = pendingDeratePct ?? unit.DerateCapPct;
        bool canDerate70;
        string derate70Reason = string.Empty;
        string derate70Bucket = string.Empty;
        if (isHardLocked)
        {
            canDerate70 = false;
            derate70Reason = $"Derate disabled during {hardLockLabel} on {unit.TurbineId}.";
            derate70Bucket = hardLockBucket;
        }
        else if (Math.Abs(effectiveDerate - 70.0) < 0.5)
        {
            canDerate70 = false;
            derate70Reason = $"{unit.TurbineId} is already capped at 70% rated output.";
            derate70Bucket = "already at 70%";
        }
        else
        {
            canDerate70 = true;
        }

        bool canFull100;
        string full100Reason = string.Empty;
        string full100Bucket = string.Empty;
        if (isHardLocked)
        {
            canFull100 = false;
            full100Reason = $"Full-output limit disabled during {hardLockLabel} on {unit.TurbineId}.";
            full100Bucket = hardLockBucket;
        }
        else if (effectiveDerate >= 99.5)
        {
            canFull100 = false;
            full100Reason = $"{unit.TurbineId} is already at 100% rated limit.";
            full100Bucket = "already at 100%";
        }
        else
        {
            canFull100 = true;
        }

        // 2. Spin-Down / Park (always required before LOTO except catastrophic failure, nacelle fire, or E-Stop lockout)
        bool canPark;
        string parkReason = string.Empty;
        string parkBucket = string.Empty;
        if (isHardLocked)
        {
            canPark = false;
            parkReason = $"Spin-Down / Park disabled during {hardLockLabel} on {unit.TurbineId}.";
            parkBucket = hardLockBucket;
        }
        else if (isYawUntwisting)
        {
            canPark = false;
            parkReason = $"Spin-Down / Park locked while down-tower yaw cable untwist is active on {unit.TurbineId}.";
            parkBucket = "yaw untwisting";
        }
        else if (isStarting)
        {
            canPark = false;
            parkReason = $"Spin-Down / Park locked while {unit.TurbineId} spin-up and grid synchronization are in progress.";
            parkBucket = "starting up";
        }
        else if (isSpinningDown)
        {
            canPark = false;
            parkReason = $"{unit.TurbineId} spin-down sequence is already active.";
            parkBucket = "already spinning down";
        }
        else if (unit.ParkedByOperator)
        {
            canPark = false;
            parkReason = $"{unit.TurbineId} is already parked.";
            parkBucket = "already parked";
        }
        else
        {
            canPark = true;
        }

        // 3. LOTO ON (strictly requires manual spin-down & park unless immobilized by catastrophic failure, fire, or E-Stop lockout)
        bool canEngageLoto = isSafelyStoppedForLoto;
        string engageLotoReason = canEngageLoto
            ? string.Empty
            : (isYawUntwisting
                ? $"LOTO ON disabled while down-tower yaw cable untwist is active on {unit.TurbineId}."
                : (unit.TransitionPhase != TurbineTransitionPhase.NONE
                    ? $"LOTO ON disabled while {unit.TurbineId} transition sequence is active."
                    : $"LOTO ON disabled until {unit.TurbineId} is manually spun down and parked."));
        string engageLotoBucket = canEngageLoto
            ? string.Empty
            : (isYawUntwisting ? "yaw untwisting" : (unit.TransitionPhase != TurbineTransitionPhase.NONE ? "in transition" : "not parked"));

        // 4. LOTO OFF (disabled when LOTO is not engaged)
        const bool canRemoveLoto = false;
        string removeLotoReason = $"LOTO isolation is not active on {unit.TurbineId}.";
        const string removeLotoBucket = "not LOTO-locked";

        // 5. Spin-Up / Run (enabled when parked/stopped/tripped and not hard-locked, pitch-locked, yaw-untwisting, or spinning down)
        bool canRestart;
        string restartReason = string.Empty;
        string restartBucket = string.Empty;
        if (isHardLocked)
        {
            canRestart = false;
            restartReason = $"Spin-Up / Run disabled during {hardLockLabel} on {unit.TurbineId}.";
            restartBucket = hardLockBucket;
        }
        else if (isYawUntwisting)
        {
            canRestart = false;
            restartReason = $"Spin-Up / Run locked while down-tower yaw cable untwist is active on {unit.TurbineId}.";
            restartBucket = "yaw untwisting";
        }
        else if (isSpinningDown)
        {
            canRestart = false;
            restartReason = $"Spin-Up / Run locked while {unit.TurbineId} spin-down sequence is in progress.";
            restartBucket = "spinning down";
        }
        else if (unit.PitchLockoutActive)
        {
            canRestart = false;
            restartReason = $"Spin-Up / Run disabled while pitch safety lockout is active on {unit.TurbineId}.";
            restartBucket = "pitch safety locked";
        }
        else if (isStarting)
        {
            canRestart = false;
            restartReason = $"{unit.TurbineId} spin-up sequence is already active.";
            restartBucket = "already starting";
        }
        else if (isRebootingPlc)
        {
            canRestart = false;
            restartReason = $"Spin-Up / Run disabled while {unit.TurbineId} PLC reboot is active.";
            restartBucket = "PLC rebooting";
        }
        else if (!isOfflineOrFaulted)
        {
            canRestart = false;
            restartReason = $"{unit.TurbineId} is already online and running.";
            restartBucket = "already running";
        }
        else
        {
            canRestart = true;
        }

        // 6. Reboot PLC (enabled on ANY non-LOTO unit unless hard-locked by E-Stop/catastrophic/fire or already rebooting)
        bool canRebootPlc;
        string rebootPlcReason = string.Empty;
        string rebootPlcBucket = string.Empty;
        if (isHardLocked)
        {
            canRebootPlc = false;
            rebootPlcReason = $"PLC reboot disabled during {hardLockLabel} on {unit.TurbineId}.";
            rebootPlcBucket = hardLockBucket;
        }
        else if (isRebootingPlc)
        {
            canRebootPlc = false;
            rebootPlcReason = $"{unit.TurbineId} PLC reboot is already in progress.";
            rebootPlcBucket = "already rebooting";
        }
        else
        {
            canRebootPlc = true;
        }

        // 7. Emergency Stop (enabled on spinning/generating/curtailed/starting/spinning-down non-LOTO units; disabled when already stopped or hard-locked)
        bool canEmergencyStop;
        string emergencyStopReason = string.Empty;
        string emergencyStopBucket = string.Empty;
        if (isHardLocked)
        {
            canEmergencyStop = false;
            emergencyStopReason = $"Emergency stop disabled during {hardLockLabel} on {unit.TurbineId}.";
            emergencyStopBucket = hardLockBucket;
        }
        else if (isOfflineOrFaulted && !isStarting && !isSpinningDown)
        {
            canEmergencyStop = false;
            emergencyStopReason = $"Emergency stop disabled while {unit.TurbineId} is already parked or stopped.";
            emergencyStopBucket = "already parked/stopped";
        }
        else
        {
            canEmergencyStop = true;
        }

        bool isParkedSelected = !isHardLocked
            && unit.ParkedByOperator
            && !isYawUntwisting
            && !isSpinningDown
            && !isStarting
            && !isRebootingPlc;
        bool isRunningSelected = !isHardLocked
            && !isOfflineOrFaulted
            && !isYawUntwisting
            && !isSpinningDown
            && !isStarting
            && !isRebootingPlc;

        return new TurbineSupervisoryEvaluation(
            TurbineId: unit.TurbineId,
            IsUnderConstruction: false,
            IsLotoLocked: false,
            IsHardLocked: isHardLocked,
            IsSafelyStopped: isSafelyStoppedForLoto,
            CanDerate70: canDerate70, Derate70DisabledReason: derate70Reason, Derate70SkipBucket: derate70Bucket,
            CanFull100: canFull100, Full100DisabledReason: full100Reason, Full100SkipBucket: full100Bucket,
            CanPark: canPark, ParkDisabledReason: parkReason, ParkSkipBucket: parkBucket,
            CanEngageLoto: canEngageLoto, EngageLotoDisabledReason: engageLotoReason, EngageLotoSkipBucket: engageLotoBucket,
            CanRemoveLoto: canRemoveLoto, RemoveLotoDisabledReason: removeLotoReason, RemoveLotoSkipBucket: removeLotoBucket,
            CanRestart: canRestart, RestartDisabledReason: restartReason, RestartSkipBucket: restartBucket,
            CanRebootPlc: canRebootPlc, RebootPlcDisabledReason: rebootPlcReason, RebootPlcSkipBucket: rebootPlcBucket,
            CanEmergencyStop: canEmergencyStop, EmergencyStopDisabledReason: emergencyStopReason, EmergencyStopSkipBucket: emergencyStopBucket,
            IsDerate70Selected: !isHardLocked && Math.Abs(effectiveDerate - 70.0) < 0.5,
            IsFull100Selected: !isHardLocked && effectiveDerate >= 99.5,
            IsParkedSelected: isParkedSelected,
            IsRunningSelected: isRunningSelected,
            IsLotoOnSelected: false,
            IsLotoOffSelected: true);
    }

    public static FleetSupervisoryPlan BuildFleetPlan(
        ScadaSnapshot snapshot,
        FleetSupervisoryAction action,
        IReadOnlyDictionary<string, double>? pendingDerates = null,
        IReadOnlyDictionary<string, bool>? pendingLotoTargets = null)
    {
        var activeConstruction = snapshot.WorkEmergency.ActiveConstructionProject;
        bool auxDeEnergized = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        var turbines = snapshot.TurbineFleet.Turbines;

        var eligible = new List<string>(turbines.Count);
        var skippedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool constructionAlreadyCounted = false;

        foreach (var unit in turbines)
        {
            double? pendingDerate = pendingDerates is not null && pendingDerates.TryGetValue(unit.TurbineId, out double pd) ? pd : null;
            bool? pendingLoto = pendingLotoTargets is not null && pendingLotoTargets.TryGetValue(unit.TurbineId, out bool pl) ? pl : null;
            var eval = Evaluate(unit, activeConstruction, pendingDerate, pendingLoto, stationAuxDeEnergized: auxDeEnergized);

            if (eval.IsUnderConstruction)
            {
                constructionAlreadyCounted = true;
            }

            if (eval.IsEligibleFor(action))
            {
                eligible.Add(unit.TurbineId);
            }
            else
            {
                string bucket = eval.GetSkipBucket(action);
                if (!string.IsNullOrWhiteSpace(bucket))
                {
                    skippedCounts[bucket] = skippedCounts.TryGetValue(bucket, out int existing) ? existing + 1 : 1;
                }
            }
        }

        // Also surface an active uncommissioned construction pad in the Skipped breakdown so operators see it excluded.
        int totalUnits = turbines.Count;
        if (!constructionAlreadyCounted
            && activeConstruction is not null
            && activeConstruction.Stage != ConstructionStage.COMMISSIONED)
        {
            totalUnits++;
            skippedCounts["under construction"] = skippedCounts.TryGetValue("under construction", out int c) ? c + 1 : 1;
        }

        var breakdown = skippedCounts
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static kv => (kv.Key, kv.Value))
            .ToList();

        return new FleetSupervisoryPlan(action, eligible, breakdown, totalUnits);
    }

    public static FleetSupervisoryConfirmRequest BuildConfirmationRequest(
        FleetSupervisoryPlan plan,
        double currentWindMps)
    {
        int n = plan.EligibleCount;
        string unitWord = n == 1 ? "unit" : "units";
        string skippedLine = plan.FormatSkippedSummary();

        return plan.Action switch
        {
            FleetSupervisoryAction.DERATE_70 => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET DERATE (70%)",
                TargetLine: $"DERATE 70%  ->  {n} ELIGIBLE {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Cap rated active power at 70% on {n} eligible {unitWord}. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.FULL_100 => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET FULL OUTPUT (100%)",
                TargetLine: $"FULL 100%  ->  {n} ELIGIBLE {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Restore 100% rated power limit on {n} eligible {unitWord}. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.PARK => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET SPIN-DOWN / PARK",
                TargetLine: $"SPIN-DOWN / PARK  ->  {n} ELIGIBLE {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Command staged aerodynamic pitch-to-feather spin-down and park on {n} eligible {unitWord}. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.ENGAGE_LOTO => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET LOTO ON",
                TargetLine: $"LOTO ON  ->  {n} PARKED {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Engage Lock-Out / Tag-Out (LOTO) isolation on {n} safely parked {unitWord}. Spinning units are never auto-parked. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.REMOVE_LOTO => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET LOTO OFF",
                TargetLine: $"LOTO OFF  ->  {n} LOTO-LOCKED {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Remove LOTO isolation on {n} locked-out {unitWord} and return units to parked operational control. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.RESTART => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET SPIN-UP / RUN",
                TargetLine: $"SPIN-UP / RUN  ->  {n} ELIGIBLE {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Clear parked state and initiate staged grid resync on {n} eligible {unitWord}. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.REBOOT_PLC => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET PLC REBOOT",
                TargetLine: $"REBOOT PLC  ->  {n} ELIGIBLE {unitWord.ToUpperInvariant()}",
                ImpactSummary: $"Command remote PLC controller reboot and self-diagnostic cycle across {n} eligible {unitWord}. Brief telemetry drop expected during reboot. {skippedLine}",
                IsHighRisk: false,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            FleetSupervisoryAction.EMERGENCY_STOP => new FleetSupervisoryConfirmRequest(
                Action: plan.Action,
                DialogTitle: "CONFIRM FLEET EMERGENCY STOP",
                TargetLine: $"FLEET EMERGENCY STOP  ->  {n} ELIGIBLE {unitWord.ToUpperInvariant()}",
                ImpactSummary:
                    $"Engage mechanical emergency holding brakes and open unit breakers on {n} eligible {unitWord}. Lock out affected units until individual safety inspection and mechanical repair complete. " +
                    (currentWindMps >= 14.0
                        ? $"Site wind: {currentWindMps:F1} m/s. High-wind brake fire risk active (>= 14.0 m/s). "
                        : $"Site wind: {currentWindMps:F1} m/s. ") +
                    skippedLine,
                IsHighRisk: true,
                AffectedCount: n,
                SkippedCount: plan.SkippedCount,
                EligibleTurbineIds: plan.EligibleTurbineIds),

            _ => new FleetSupervisoryConfirmRequest(
                plan.Action, "CONFIRM FLEET ACTION", $"{n} {unitWord}", skippedLine, false, n, plan.SkippedCount, plan.EligibleTurbineIds)
        };
    }

    public static string FormatFleetButtonToolTip(FleetSupervisoryPlan plan, string activeVerbDescription)
    {
        if (plan.CanExecute)
        {
            string unitWord = plan.EligibleCount == 1 ? "unit" : "units";
            string skipSuffix = plan.SkippedCount > 0 ? $" ({plan.SkippedCount} skipped)" : string.Empty;
            return $"{activeVerbDescription} Eligible: {plan.EligibleCount} {unitWord}{skipSuffix}. Confirmation required.";
        }

        if (plan.TotalEvaluatedUnits == 0)
        {
            return "Disabled while 0 turbines are commissioned.";
        }

        return $"Disabled. {plan.FormatSkippedSummary()}";
    }
}
