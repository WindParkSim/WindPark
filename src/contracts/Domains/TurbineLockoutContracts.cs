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
    /// Note: <see cref="OverridableTripMask"/> (<c>BL-114</c>), <see cref="SoftResettableTripMask"/>,
    /// and <see cref="OperationalHoldMask"/> do not block operator restart submission.
    /// </summary>
    public const TurbineLockoutReason RestartBlockingMask =
        HardSafetyMask | HardwareFaultMask;

    /// <summary>
    /// Lockouts that force the MV unit breaker open during stopped/faulted operational evaluation.
    /// </summary>
    public const TurbineLockoutReason ForcedOpenBreakerMask =
        HardSafetyMask
        | HardwareFaultMask
        | TurbineLockoutReason.YawTwistHang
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
