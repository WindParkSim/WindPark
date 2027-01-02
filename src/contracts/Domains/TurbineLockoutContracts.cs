using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Canonical 4-tier turbine safety, hardware-fault, soft/overridable-trip, and operational hold bitmask
/// persisted on <see cref="TurbineUnitState.LockoutReasons"/> (<c>BL-135</c> Wave 3B).
/// </summary>
[Flags]
[JsonConverter(typeof(TurbineLockoutReasonJsonConverter))]
public enum TurbineLockoutReason : uint
{
    None = 0u,

    // Tier A — Hard Non-Overridable Safety & Structural Lockouts
    // Blocks Restart, Breaker Close, Derate, Park, E-Stop, and PLC Reboot.
    Loto = 1u << 0,
    EmergencyStop = 1u << 1,
    CatastrophicFailure = 1u << 2,
    NacelleFire = 1u << 3,
    SecurityIntrusion = 1u << 4,

    // Tier B — Protective Hardware Fault Lockouts
    // Blocks Restart & Breaker Close until physical work-order repair; NOT cleared by PLC Reboot.
    PitchSafetyLockout = 1u << 8,
    StormBroadsideLockout = 1u << 9,
    YawBrakeDepletedLockout = 1u << 10, // Reserved for BL-111 (0 mm yaw-brake high-wind protective trip)

    // Tier C — Soft / Resettable & Overridable Protective Trips
    YawTwistHang = 1u << 16,
    GroundFaultTrip = 1u << 17,
    BearingOverridableTrip = 1u << 18,  // Reserved for BL-114 (Stage-2 bearing trip allowing explicit operator restart override)

    // Tier D — Operational & Environmental Auto-Holds
    OperatorParked = 1u << 24,
    HighWindCutOut = 1u << 25
}

/// <summary>
/// Canonical single-source turbine lockout algebra shared identically by <c>TurbineSubsystemsEngine</c>
/// and WPF supervisory helpers (<c>TurbineSupervisoryEligibility</c>) so Engine and UI command interlocks never drift.
/// </summary>
public static class TurbineLockoutPolicy
{
    public const TurbineLockoutReason NonLotoHardSafetyMask =
        TurbineLockoutReason.EmergencyStop
        | TurbineLockoutReason.CatastrophicFailure
        | TurbineLockoutReason.NacelleFire
        | TurbineLockoutReason.SecurityIntrusion;

    public const TurbineLockoutReason HardSafetyMask =
        TurbineLockoutReason.Loto | NonLotoHardSafetyMask;

    public const TurbineLockoutReason HardwareFaultMask =
        TurbineLockoutReason.PitchSafetyLockout
        | TurbineLockoutReason.StormBroadsideLockout
        | TurbineLockoutReason.YawBrakeDepletedLockout;

    public const TurbineLockoutReason SoftResettableTripMask =
        TurbineLockoutReason.YawTwistHang
        | TurbineLockoutReason.GroundFaultTrip;

    public const TurbineLockoutReason OverridableTripMask =
        TurbineLockoutReason.BearingOverridableTrip;

    public const TurbineLockoutReason OperationalHoldMask =
        TurbineLockoutReason.OperatorParked
        | TurbineLockoutReason.HighWindCutOut;

    /// <summary>
    /// Lockouts that block <c>COMMAND_TURBINE_RESTART</c> and <c>CLOSE_ELECTRICAL_BREAKER</c>.
    /// Includes <see cref="TurbineLockoutReason.GroundFaultTrip"/> (<c>ELEC-402</c>), which remains
    /// clearable via local PLC reboot or corrective electrical repair.
    /// Note: <see cref="OverridableTripMask"/> (<c>BL-114</c>), <see cref="TurbineLockoutReason.YawTwistHang"/>,
    /// and <see cref="OperationalHoldMask"/> do not block operator restart submission.
    /// </summary>
    public const TurbineLockoutReason RestartBlockingMask =
        HardSafetyMask | HardwareFaultMask | TurbineLockoutReason.GroundFaultTrip;

    /// <summary>
    /// Lockouts that force the MV unit breaker open during stopped/faulted operational evaluation.
    /// </summary>
    public const TurbineLockoutReason ForcedOpenBreakerMask =
        HardSafetyMask
        | HardwareFaultMask
        | TurbineLockoutReason.YawTwistHang
        | TurbineLockoutReason.GroundFaultTrip
        | TurbineLockoutReason.BearingOverridableTrip
        | TurbineLockoutReason.OperatorParked;

    public const TurbineLockoutReason AllKnownMask =
        HardSafetyMask
        | HardwareFaultMask
        | SoftResettableTripMask
        | OverridableTripMask
        | OperationalHoldMask;

    public static bool HasLoto(TurbineLockoutReason reasons) =>
        (reasons & TurbineLockoutReason.Loto) != 0;

    public static bool HasHardSafetyLockout(TurbineLockoutReason reasons) =>
        (reasons & HardSafetyMask) != 0;

    public static bool HasNonLotoHardSafetyLockout(TurbineLockoutReason reasons) =>
        (reasons & NonLotoHardSafetyMask) != 0;

    public static bool HasHardwareFaultLockout(TurbineLockoutReason reasons) =>
        (reasons & HardwareFaultMask) != 0;

    public static bool HasNonCatastrophicProtectiveTrip(TurbineLockoutReason reasons) =>
        (reasons & (HardwareFaultMask | SoftResettableTripMask | OverridableTripMask)) != 0;

    public static TurbineLockoutReason GetBlockingRestartLockouts(TurbineLockoutReason reasons) =>
        reasons & RestartBlockingMask;

    public static bool CanCloseBreaker(TurbineLockoutReason reasons, bool plantEmergencyActive = false) =>
        !plantEmergencyActive && (reasons & RestartBlockingMask) == 0;

    public static bool AllowsRestartAsExplicitOverride(TurbineLockoutReason reasons) =>
        (reasons & RestartBlockingMask) == 0 && (reasons & OverridableTripMask) != 0;

    /// <summary>
    /// Clears soft PLC trips and operator-parked hold upon local PLC reboot completion while
    /// strictly preserving all hard safety and physical hardware fault lockouts.
    /// </summary>
    public static TurbineLockoutReason ClearPlcRebootResettableTrips(TurbineLockoutReason reasons) =>
        reasons & ~(SoftResettableTripMask | TurbineLockoutReason.OperatorParked);

    public static void DescribeNonLotoHardSafetyLockout(
        TurbineLockoutReason reasons,
        out string hardLockLabel,
        out string hardLockBucket)
    {
        if ((reasons & TurbineLockoutReason.NacelleFire) != 0)
        {
            hardLockLabel = "active nacelle fire";
            hardLockBucket = "fire-locked";
            return;
        }

        if ((reasons & TurbineLockoutReason.CatastrophicFailure) != 0)
        {
            hardLockLabel = "catastrophic failure lockout";
            hardLockBucket = "catastrophic-locked";
            return;
        }

        if ((reasons & TurbineLockoutReason.SecurityIntrusion) != 0)
        {
            hardLockLabel = "security intrusion lockout";
            hardLockBucket = "intrusion-locked";
            return;
        }

        hardLockLabel = "emergency-stop lockout";
        hardLockBucket = "E-Stop locked";
    }

    public static bool TryGetHardwareFaultRestartBlocker(
        TurbineLockoutReason reasons,
        string turbineId,
        out TurbineLockoutReason primaryFault,
        out string alarmCode,
        out string disabledReason,
        out string skipBucket)
    {
        if ((reasons & TurbineLockoutReason.PitchSafetyLockout) != 0)
        {
            primaryFault = TurbineLockoutReason.PitchSafetyLockout;
            alarmCode = "PITCH-401";
            disabledReason = $"Spin-Up / Run disabled while pitch safety lockout is active on {turbineId}.";
            skipBucket = "pitch safety locked";
            return true;
        }

        if ((reasons & TurbineLockoutReason.StormBroadsideLockout) != 0)
        {
            primaryFault = TurbineLockoutReason.StormBroadsideLockout;
            alarmCode = "YAW-405";
            disabledReason = $"Spin-Up / Run disabled while storm broadside yaw damage lockout is active on {turbineId}.";
            skipBucket = "storm yaw damage";
            return true;
        }

        if ((reasons & TurbineLockoutReason.YawBrakeDepletedLockout) != 0)
        {
            primaryFault = TurbineLockoutReason.YawBrakeDepletedLockout;
            alarmCode = "YAW-406";
            disabledReason = $"Spin-Up / Run disabled while yaw brake pad depletion lockout is active on {turbineId}.";
            skipBucket = "yaw brake depleted";
            return true;
        }

        primaryFault = TurbineLockoutReason.None;
        alarmCode = string.Empty;
        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    public static bool TryGetGroundFaultRestartBlocker(
        TurbineLockoutReason reasons,
        string turbineId,
        out string alarmCode,
        out string disabledReason,
        out string skipBucket)
    {
        if ((reasons & TurbineLockoutReason.GroundFaultTrip) != 0)
        {
            alarmCode = "ELEC-402";
            disabledReason = $"Spin-Up / Run disabled while electrical ground fault lockout is active on {turbineId}.";
            skipBucket = "ground fault";
            return true;
        }

        alarmCode = string.Empty;
        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    public static bool IsSpinningDown(TurbineTransitionPhase phase) =>
        phase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE;

    public static bool IsStarting(TurbineTransitionPhase phase) =>
        phase is TurbineTransitionPhase.STARTING_YAW_ALIGNMENT
            or TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC;

    public static bool IsInActiveTransition(TurbineUnitState unit) =>
        IsSpinningDown(unit.TransitionPhase)
        || IsStarting(unit.TransitionPhase)
        || unit.IsYawUntwistSequenceActive
        || unit.TransitionPhase is TurbineTransitionPhase.PLC_REBOOTING
            or TurbineTransitionPhase.EMERGENCY_SYS_ARMING
            or TurbineTransitionPhase.ROTOR_INDEXING
            or TurbineTransitionPhase.PITCH_EXERCISING;

    public static bool TryGetTransitionBlocker(
        TurbineUnitState unit,
        string controlName,
        out string disabledReason,
        out string skipBucket)
    {
        if (IsSpinningDown(unit.TransitionPhase))
        {
            disabledReason = $"{controlName} locked while {unit.TurbineId} spin-down sequence is in progress.";
            skipBucket = "spinning down";
            return true;
        }

        if (IsStarting(unit.TransitionPhase))
        {
            disabledReason = $"{controlName} locked while {unit.TurbineId} spin-up and grid synchronization are in progress.";
            skipBucket = "starting up";
            return true;
        }

        if (unit.IsYawUntwistSequenceActive)
        {
            disabledReason = $"{controlName} locked while down-tower yaw cable untwist is active on {unit.TurbineId}.";
            skipBucket = "yaw untwisting";
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
        {
            disabledReason = $"{controlName} disabled while {unit.TurbineId} PLC reboot is active.";
            skipBucket = "PLC rebooting";
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
        {
            disabledReason = $"{controlName} disabled while {unit.TurbineId} emergency interlocks are arming.";
            skipBucket = "arming interlocks";
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.ROTOR_INDEXING)
        {
            disabledReason = $"{controlName} locked while {unit.TurbineId} rotor indexing is in progress.";
            skipBucket = "rotor indexing";
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.PITCH_EXERCISING)
        {
            disabledReason = $"{controlName} locked while {unit.TurbineId} full-stroke pitch exercise is in progress.";
            skipBucket = "pitch exercise";
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    /// <summary>
    /// Canonical blocker for standard turbine PLC/actuator controls (Derate, Pitch, Reactive/STATCOM,
    /// High-Wind Mode, Yaw Untwist, Blade Heaters, Nacelle HVAC/Chiller, Unit MV Breaker, and optionally Yaw Offset).
    /// Locked during Station Blackout, Construction, LOTO, Hard Safety Lockout, Active Transitions, and PLC Comms Loss.
    /// </summary>
    public static bool TryGetStandardSubsystemControlBlocker(
        TurbineUnitState unit,
        string controlName,
        bool stationAuxDeEnergized,
        bool underConstruction,
        bool lockWhenParked,
        out string disabledReason,
        out string skipBucket)
    {
        if (stationAuxDeEnergized)
        {
            disabledReason = $"{controlName} disabled while substation auxiliary control bus is de-energized (Station Blackout).";
            skipBucket = "station blackout";
            return true;
        }

        if (underConstruction)
        {
            disabledReason = $"{controlName} disabled while {unit.TurbineId} is under construction.";
            skipBucket = "under construction";
            return true;
        }

        if (HasLoto(unit.LockoutReasons) || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
        {
            disabledReason = $"{controlName} disabled while LOTO isolation is active on {unit.TurbineId}.";
            skipBucket = "LOTO-locked";
            return true;
        }

        if (HasNonLotoHardSafetyLockout(unit.LockoutReasons))
        {
            DescribeNonLotoHardSafetyLockout(unit.LockoutReasons, out string hardLabel, out string hardBucket);
            disabledReason = $"{controlName} disabled during {hardLabel} on {unit.TurbineId}.";
            skipBucket = hardBucket;
            return true;
        }

        if (TryGetTransitionBlocker(unit, controlName, out disabledReason, out skipBucket))
        {
            return true;
        }

        if (!unit.PlcHeartbeatOk)
        {
            disabledReason = $"{controlName} disabled while local turbine PLC heartbeat is lost on {unit.TurbineId}.";
            skipBucket = "PLC offline";
            return true;
        }

        if (lockWhenParked && unit.ParkedByOperator)
        {
            disabledReason = $"{controlName} locked while {unit.TurbineId} is parked (yaw brake engaged).";
            skipBucket = "parked";
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    /// <summary>
    /// Canonical blocker for pure SCADA environmental/acoustic compliance overrides:
    /// stays editable during LOTO, Hard Lockouts, and active mechanical transitions, locking only
    /// when the station auxiliary bus or local PLC is unavailable (or unit is under construction).
    /// </summary>
    public static bool TryGetPolicyOverrideBlocker(
        TurbineUnitState unit,
        string controlName,
        bool stationAuxDeEnergized,
        bool underConstruction,
        out string disabledReason,
        out string skipBucket)
    {
        if (stationAuxDeEnergized)
        {
            disabledReason = $"{controlName} disabled while substation auxiliary control bus is de-energized (Station Blackout).";
            skipBucket = "station blackout";
            return true;
        }

        if (underConstruction)
        {
            disabledReason = $"{controlName} disabled while {unit.TurbineId} is under construction.";
            skipBucket = "under construction";
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
        {
            disabledReason = $"{controlName} disabled while {unit.TurbineId} PLC reboot is active.";
            skipBucket = "PLC rebooting";
            return true;
        }

        if (!unit.PlcHeartbeatOk)
        {
            disabledReason = $"{controlName} disabled while local turbine PLC heartbeat is lost on {unit.TurbineId}.";
            skipBucket = "PLC offline";
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    /// <summary>
    /// Canonical blocker for REBOOT_TURBINE_CONTROLLER: locked during Spin-Down, Spin-Up, Yaw Untwist,
    /// PLC Reboot, SYS ARMing, LOTO, and Hard Safety Lockouts, EXCEPT that PLC comms loss (!PlcHeartbeatOk)
    /// keeps Reboot PLC available for recovery during mechanical transitions.
    /// </summary>
    public static bool TryGetPlcRebootBlocker(
        TurbineUnitState unit,
        bool stationAuxDeEnergized,
        bool underConstruction,
        out string disabledReason,
        out string skipBucket)
    {
        if (stationAuxDeEnergized)
        {
            disabledReason = "PLC reboot disabled while substation auxiliary control bus is de-energized (Station Blackout).";
            skipBucket = "station blackout";
            return true;
        }

        if (underConstruction)
        {
            disabledReason = $"PLC reboot disabled while {unit.TurbineId} is under construction.";
            skipBucket = "under construction";
            return true;
        }

        if (HasLoto(unit.LockoutReasons) || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
        {
            disabledReason = $"PLC reboot disabled while LOTO isolation is active on {unit.TurbineId}.";
            skipBucket = "LOTO-locked";
            return true;
        }

        if (HasNonLotoHardSafetyLockout(unit.LockoutReasons))
        {
            DescribeNonLotoHardSafetyLockout(unit.LockoutReasons, out string hardLabel, out string hardBucket);
            disabledReason = $"PLC reboot disabled during {hardLabel} on {unit.TurbineId}.";
            skipBucket = hardBucket;
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
        {
            disabledReason = $"{unit.TurbineId} PLC reboot is already in progress.";
            skipBucket = "already rebooting";
            return true;
        }

        if (unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
        {
            disabledReason = $"PLC reboot disabled while {unit.TurbineId} emergency interlocks are arming.";
            skipBucket = "arming interlocks";
            return true;
        }

        if (unit.PlcHeartbeatOk && TryGetTransitionBlocker(unit, "PLC reboot", out disabledReason, out skipBucket))
        {
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    public static bool TryGetRotorLockPinBlocker(
        TurbineUnitState unit,
        bool stationAuxDeEnergized,
        bool underConstruction,
        out string disabledReason,
        out string skipBucket)
    {
        if (TryGetStandardSubsystemControlBlocker(
            unit, "Rotor lock pin", stationAuxDeEnergized, underConstruction, lockWhenParked: false,
            out disabledReason, out skipBucket))
        {
            return true;
        }

        var tel = unit.SafeTelemetry;
        if (!unit.ParkedByOperator || tel.RotorRpm > 0.05 || !tel.HoldingBrakeEngaged)
        {
            disabledReason = $"Rotor lock pin requires {unit.TurbineId} parked at 0.0 RPM with holding brake engaged.";
            skipBucket = "not parked";
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    public static bool TryGetRotorIndexBlocker(
        TurbineUnitState unit,
        bool stationAuxDeEnergized,
        bool underConstruction,
        out string disabledReason,
        out string skipBucket)
    {
        if (TryGetStandardSubsystemControlBlocker(
            unit, "Rotor indexing", stationAuxDeEnergized, underConstruction, lockWhenParked: false,
            out disabledReason, out skipBucket))
        {
            return true;
        }

        var tel = unit.SafeTelemetry;
        if (!unit.ParkedByOperator || tel.RotorRpm > 0.05 || !tel.HoldingBrakeEngaged)
        {
            disabledReason = $"Rotor indexing requires {unit.TurbineId} parked at 0.0 RPM with holding brake engaged.";
            skipBucket = "not parked";
            return true;
        }

        if (unit.EffectiveRotorLockPinEngaged)
        {
            disabledReason = $"Rotor indexing blocked while mechanical rotor lock pin is engaged on {unit.TurbineId}.";
            skipBucket = "rotor pin locked";
            return true;
        }

        if (unit.HighWindCutOutLatched)
        {
            disabledReason = $"Rotor indexing blocked during high-wind cut-out latch on {unit.TurbineId}.";
            skipBucket = "high wind";
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    public static bool TryGetPitchExerciseBlocker(
        TurbineUnitState unit,
        bool stationAuxDeEnergized,
        bool underConstruction,
        out string disabledReason,
        out string skipBucket)
    {
        if (TryGetStandardSubsystemControlBlocker(
            unit, "Full-stroke pitch exercise", stationAuxDeEnergized, underConstruction, lockWhenParked: false,
            out disabledReason, out skipBucket))
        {
            return true;
        }

        var tel = unit.SafeTelemetry;
        if (!unit.ParkedByOperator || tel.RotorRpm > 0.05 || !tel.HoldingBrakeEngaged)
        {
            disabledReason = $"Full-stroke pitch exercise requires {unit.TurbineId} parked at 0.0 RPM with holding brake engaged.";
            skipBucket = "not parked";
            return true;
        }

        if (unit.PitchLockoutActive)
        {
            disabledReason = $"Full-stroke pitch exercise blocked while pitch safety lockout is active on {unit.TurbineId}.";
            skipBucket = "pitch safety locked";
            return true;
        }

        disabledReason = string.Empty;
        skipBucket = string.Empty;
        return false;
    }

    public static bool TryGetManualFeatherBlocker(
        TurbineUnitState unit,
        bool stationAuxDeEnergized,
        bool underConstruction,
        out string disabledReason,
        out string skipBucket) =>
        TryGetStandardSubsystemControlBlocker(
            unit, "Manual feather override", stationAuxDeEnergized, underConstruction, lockWhenParked: false,
            out disabledReason, out skipBucket);
}

/// <summary>
/// Zero-LINQ <see cref="System.Text.Json"/> converter serializing <see cref="TurbineLockoutReason"/>
/// as a canonical JSON array of <c>SCREAMING_SNAKE_CASE</c> tokens matching <c>schemas/domains/turbine.schema.json</c>.
/// </summary>
public sealed class TurbineLockoutReasonJsonConverter : JsonConverter<TurbineLockoutReason>
{
    private static readonly (TurbineLockoutReason Flag, string Token)[] OrderedTokenArray =
    [
        (TurbineLockoutReason.Loto, "LOTO"),
        (TurbineLockoutReason.EmergencyStop, "EMERGENCY_STOP"),
        (TurbineLockoutReason.CatastrophicFailure, "CATASTROPHIC_FAILURE"),
        (TurbineLockoutReason.NacelleFire, "NACELLE_FIRE"),
        (TurbineLockoutReason.SecurityIntrusion, "SECURITY_INTRUSION"),
        (TurbineLockoutReason.PitchSafetyLockout, "PITCH_SAFETY_LOCKOUT"),
        (TurbineLockoutReason.StormBroadsideLockout, "STORM_BROADSIDE_LOCKOUT"),
        (TurbineLockoutReason.YawBrakeDepletedLockout, "YAW_BRAKE_DEPLETED_LOCKOUT"),
        (TurbineLockoutReason.YawTwistHang, "YAW_TWIST_HANG"),
        (TurbineLockoutReason.GroundFaultTrip, "GROUND_FAULT_TRIP"),
        (TurbineLockoutReason.BearingOverridableTrip, "BEARING_OVERRIDABLE_TRIP"),
        (TurbineLockoutReason.OperatorParked, "OPERATOR_PARKED"),
        (TurbineLockoutReason.HighWindCutOut, "HIGH_WIND_CUT_OUT")
    ];

    public static IReadOnlyList<(TurbineLockoutReason Flag, string Token)> OrderedTokens => OrderedTokenArray;

    private static readonly Dictionary<string, TurbineLockoutReason> TokenMap = BuildTokenMap();

    private static Dictionary<string, TurbineLockoutReason> BuildTokenMap()
    {
        var map = new Dictionary<string, TurbineLockoutReason>(OrderedTokenArray.Length * 2, StringComparer.OrdinalIgnoreCase);
        foreach (var (flag, token) in OrderedTokenArray)
        {
            map[token] = flag;
            map[flag.ToString()] = flag;
        }
        map["NONE"] = TurbineLockoutReason.None;
        return map;
    }

    public static bool TryParseToken(string? raw, out TurbineLockoutReason flag)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            flag = TurbineLockoutReason.None;
            return true;
        }

        return TokenMap.TryGetValue(raw.Trim(), out flag);
    }

    public override TurbineLockoutReason Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return TurbineLockoutReason.None;

            case JsonTokenType.StartArray:
            {
                TurbineLockoutReason result = TurbineLockoutReason.None;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndArray)
                    {
                        return result;
                    }

                    if (reader.TokenType != JsonTokenType.String)
                    {
                        throw new JsonException($"Expected string token inside lockoutReasons array, got {reader.TokenType}.");
                    }

                    string? token = reader.GetString();
                    if (!TryParseToken(token, out var flag))
                    {
                        throw new JsonException($"Unknown TurbineLockoutReason token '{token}'.");
                    }

                    result |= flag;
                }

                throw new JsonException("Unexpected end of JSON while reading lockoutReasons array.");
            }

            case JsonTokenType.String:
            {
                string? raw = reader.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return TurbineLockoutReason.None;
                }

                TurbineLockoutReason combined = TurbineLockoutReason.None;
                foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!TryParseToken(part, out var flag))
                    {
                        throw new JsonException($"Unknown TurbineLockoutReason token '{part}'.");
                    }
                    combined |= flag;
                }
                return combined;
            }

            case JsonTokenType.Number:
                if (reader.TryGetUInt32(out uint rawBits))
                {
                    return ((TurbineLockoutReason)rawBits) & TurbineLockoutPolicy.AllKnownMask;
                }
                throw new JsonException("Invalid numeric value for TurbineLockoutReason.");

            default:
                throw new JsonException($"Unexpected JSON token {reader.TokenType} for TurbineLockoutReason.");
        }
    }

    public override void Write(Utf8JsonWriter writer, TurbineLockoutReason value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        if (value != TurbineLockoutReason.None)
        {
            for (int i = 0; i < OrderedTokenArray.Length; i++)
            {
                var (flag, token) = OrderedTokenArray[i];
                if ((value & flag) != 0)
                {
                    writer.WriteStringValue(token);
                }
            }
        }
        writer.WriteEndArray();
    }
}
