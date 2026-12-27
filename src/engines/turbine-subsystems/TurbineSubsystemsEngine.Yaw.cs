using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    public const double YawSlewRateDegPerMin = TurbineUnitState.YawSlewRateDegPerMin;
    public const double RunningYawDeadbandDeg = 7.0;
    public const double ParkedYawDeadbandDeg = 18.0;
    public const double UntwistWindAlignToleranceDeg = 1.0;
    public const double PreStartYawAlignEnterDeg = 15.0;
    public const double PreStartYawAlignExitDeg = 10.0;
    public const double PreStartTwistLimitTurns = 2.8;

    internal readonly record struct YawStepResult(
        double NextYawAngleDeg,
        double NextYawErrorDeg,
        double AppliedDeltaDeg,
        double NextCableTwistTurns,
        bool Slewed);

    internal readonly record struct YawUntwistStepResult(
        double NextYawAngleDeg,
        double NextYawErrorDeg,
        double NextCableTwistTurns,
        bool NextRealigning,
        bool Completed,
        int EstimatedMinutesRemaining);

    /// <summary>
    /// Normalizes any azimuth angle into <c>[0.0, 360.0)</c> without negative-modulo drift.
    /// </summary>
    public static double NormalizeCompassDeg(double deg)
    {
        double m = deg % 360.0;
        return m < 0.0 ? m + 360.0 : m;
    }

    /// <summary>
    /// Rounds an azimuth angle to 0.1 deg precision and wraps <c>360.0</c> cleanly to <c>0.0</c>.
    /// </summary>
    public static double NormalizeRoundedCompassDeg(double deg)
    {
        double rounded = Math.Round(NormalizeCompassDeg(deg), 1);
        return rounded >= 360.0 ? 0.0 : rounded;
    }

    /// <summary>
    /// Returns the signed shortest angular delta <c>(toDeg - fromDeg)</c> wrapped into <c>(-180.0, +180.0]</c>.
    /// </summary>
    public static double WrapSignedAngleDeltaDeg(double fromDeg, double toDeg)
    {
        double diff = (toDeg - fromDeg) % 360.0;
        if (diff > 180.0) diff -= 360.0;
        if (diff <= -180.0) diff += 360.0;
        return diff;
    }

    /// <summary>
    /// Canonical signed yaw error derived strictly from nacelle heading relative to wind direction:
    /// positive means nacelle is rotated clockwise of incoming wind (matching +wakeSteeringOffsetDeg).
    /// </summary>
    public static double ComputeYawErrorDeg(double yawAngleDeg, double windDirectionDeg) =>
        Math.Round(WrapSignedAngleDeltaDeg(windDirectionDeg, yawAngleDeg), 2);

    private static bool HasYawControlPower(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        AuxBusSource auxBusSource)
    {
        if (auxBusSource != AuxBusSource.DE_ENERGIZED)
        {
            return true;
        }

        return (modelCaps.HasYawBackupBattery || turbine.HasRetrofit("YAW_BACKUP_BATTERY"))
            && turbine.YawBackupBatterySocPct > 0.5;
    }

    private static bool CanActivelyTrackYaw(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        AuxBusSource auxBusSource,
        bool plantEmergencyActive,
        bool anySubsystemFaulted)
    {
        if (plantEmergencyActive || anySubsystemFaulted || !turbine.PlcHeartbeatOk)
        {
            return false;
        }

        if (TurbineLockoutPolicy.HasHardSafetyLockout(turbine.LockoutReasons)
            || TurbineLockoutPolicy.HasHardwareFaultLockout(turbine.LockoutReasons)
            || turbine.YawTwistHangFault)
        {
            return false;
        }

        return HasYawControlPower(turbine, modelCaps, auxBusSource);
    }

    /// <summary>
    /// Advances nacelle azimuth toward <paramref name="targetYawDeg"/> at a bounded slew rate once
    /// outside <paramref name="deadbandDeg"/>, coupling <c>CableTwistTurns</c> strictly to the actual
    /// slewed angular delta and computing unified geometric <c>YawErrorDeg</c>.
    /// </summary>
    internal static YawStepResult StepYawTracking(
        double currentYawDeg,
        double targetYawDeg,
        double windDirectionDeg,
        double currentCableTwistTurns,
        double deadbandDeg,
        int stepMinutes,
        bool canYaw,
        double slewRateDegPerMin = YawSlewRateDegPerMin)
    {
        double normalizedCurrent = NormalizeRoundedCompassDeg(currentYawDeg);
        if (!canYaw)
        {
            return new YawStepResult(
                normalizedCurrent,
                ComputeYawErrorDeg(normalizedCurrent, windDirectionDeg),
                0.0,
                currentCableTwistTurns,
                false);
        }

        double targetDeltaDeg = WrapSignedAngleDeltaDeg(normalizedCurrent, targetYawDeg);
        if (Math.Abs(targetDeltaDeg) <= deadbandDeg)
        {
            return new YawStepResult(
                normalizedCurrent,
                ComputeYawErrorDeg(normalizedCurrent, windDirectionDeg),
                0.0,
                currentCableTwistTurns,
                false);
        }

        double maxSlewDeg = Math.Max(0.1, slewRateDegPerMin * Math.Max(1, stepMinutes));
        double stepDeltaDeg = Math.Abs(targetDeltaDeg) <= maxSlewDeg
            ? targetDeltaDeg
            : Math.CopySign(maxSlewDeg, targetDeltaDeg);
        double nextYawDeg = NormalizeRoundedCompassDeg(normalizedCurrent + stepDeltaDeg);
        double appliedDeltaDeg = Math.Round(WrapSignedAngleDeltaDeg(normalizedCurrent, nextYawDeg), 2);
        double nextTwist = Math.Round(Math.Clamp(currentCableTwistTurns + (appliedDeltaDeg / 360.0), -3.2, 3.2), 3);
        double nextYawErr = ComputeYawErrorDeg(nextYawDeg, windDirectionDeg);
        return new YawStepResult(nextYawDeg, nextYawErr, appliedDeltaDeg, nextTwist, Math.Abs(appliedDeltaDeg) > 0.001);
    }

    internal static int EstimateRemainingUntwistMinutes(
        double currentYawDeg,
        double currentCableTwistTurns,
        double windDirectionDeg,
        bool isRealigning)
    {
        double normalizedYaw = NormalizeRoundedCompassDeg(currentYawDeg);
        if (isRealigning)
        {
            double remAlignDeg = Math.Abs(WrapSignedAngleDeltaDeg(normalizedYaw, windDirectionDeg));
            return remAlignDeg <= UntwistWindAlignToleranceDeg
                ? 0
                : Math.Max(1, (int)Math.Ceiling(remAlignDeg / YawSlewRateDegPerMin));
        }

        return TurbineUnitState.ComputeYawUntwistDurationTicks(currentCableTwistTurns, normalizedYaw, windDirectionDeg);
    }

    /// <summary>
    /// Advances a two-stage physical down-tower cable untwist cycle at <see cref="YawSlewRateDegPerMin"/>:
    /// Stage 1 unwinds <c>YawAngleDeg</c> opposite the twist sign down to exact cable neutral (<c>0.000</c> turns);
    /// Stage 2 (<paramref name="isRealigning"/>) automatically slews the nacelle via the shortest path back into
    /// <paramref name="windDirectionDeg"/> (introducing at most <c>[-0.5, +0.5]</c> turns) before parking.
    /// </summary>
    internal static YawUntwistStepResult StepYawUntwist(
        double currentYawDeg,
        double currentCableTwistTurns,
        double windDirectionDeg,
        int stepMinutes,
        bool isRealigning,
        bool canYaw)
    {
        double yaw = NormalizeRoundedCompassDeg(currentYawDeg);
        double twist = currentCableTwistTurns;
        if (!canYaw)
        {
            return new YawUntwistStepResult(
                yaw,
                ComputeYawErrorDeg(yaw, windDirectionDeg),
                twist,
                isRealigning,
                Completed: false,
                EstimatedMinutesRemaining: Math.Max(1, EstimateRemainingUntwistMinutes(yaw, twist, windDirectionDeg, isRealigning)));
        }

        double budgetDeg = YawSlewRateDegPerMin * Math.Max(1, stepMinutes);

        if (!isRealigning)
        {
            double remainingUnwindDeg = Math.Abs(twist) * 360.0;
            if (remainingUnwindDeg <= 0.05)
            {
                twist = 0.0;
                isRealigning = true;
            }
            else if (remainingUnwindDeg <= budgetDeg)
            {
                double unwindDir = -Math.Sign(twist);
                double neutralYaw = NormalizeRoundedCompassDeg(yaw + (unwindDir * remainingUnwindDeg));
                double alignDelta = WrapSignedAngleDeltaDeg(neutralYaw, windDirectionDeg);
                if (Math.Abs(alignDelta) <= UntwistWindAlignToleranceDeg)
                {
                    return new YawUntwistStepResult(
                        neutralYaw,
                        ComputeYawErrorDeg(neutralYaw, windDirectionDeg),
                        0.0,
                        NextRealigning: false,
                        Completed: true,
                        EstimatedMinutesRemaining: 0);
                }

                int remAlignMin = Math.Max(1, (int)Math.Ceiling(Math.Abs(alignDelta) / YawSlewRateDegPerMin));
                return new YawUntwistStepResult(
                    neutralYaw,
                    ComputeYawErrorDeg(neutralYaw, windDirectionDeg),
                    0.0,
                    NextRealigning: true,
                    Completed: false,
                    EstimatedMinutesRemaining: remAlignMin);
            }
            else
            {
                // Raw stepDeg avoids WrapSignedAngleDeltaDeg clamping when stepMinutes >= 7 (budgetDeg > 180 deg).
                double stepDeg = -Math.Sign(twist) * budgetDeg;
                double nextYaw = NormalizeRoundedCompassDeg(yaw + stepDeg);
                double nextTwist = Math.Round(twist + (stepDeg / 360.0), 3);
                if (Math.Sign(nextTwist) != Math.Sign(twist))
                {
                    nextTwist = 0.0;
                }

                int estMin = Math.Max(1, EstimateRemainingUntwistMinutes(nextYaw, nextTwist, windDirectionDeg, isRealigning: false));
                return new YawUntwistStepResult(
                    nextYaw,
                    ComputeYawErrorDeg(nextYaw, windDirectionDeg),
                    nextTwist,
                    NextRealigning: false,
                    Completed: false,
                    EstimatedMinutesRemaining: estMin);
            }
        }

        // Stage 2: shortest-path PLC wind re-alignment from neutral (0.00 turns).
        double finalAlignDelta = WrapSignedAngleDeltaDeg(yaw, windDirectionDeg);
        if (Math.Abs(finalAlignDelta) <= UntwistWindAlignToleranceDeg)
        {
            return new YawUntwistStepResult(
                yaw,
                ComputeYawErrorDeg(yaw, windDirectionDeg),
                twist,
                NextRealigning: false,
                Completed: true,
                EstimatedMinutesRemaining: 0);
        }

        if (Math.Abs(finalAlignDelta) <= budgetDeg)
        {
            double alignedYaw = NormalizeRoundedCompassDeg(windDirectionDeg);
            double appliedDeg = WrapSignedAngleDeltaDeg(yaw, alignedYaw);
            double alignedTwist = Math.Round(Math.Clamp(twist + (appliedDeg / 360.0), -3.2, 3.2), 3);
            return new YawUntwistStepResult(
                alignedYaw,
                ComputeYawErrorDeg(alignedYaw, windDirectionDeg),
                alignedTwist,
                NextRealigning: false,
                Completed: true,
                EstimatedMinutesRemaining: 0);
        }

        double realignStepDeg = Math.CopySign(budgetDeg, finalAlignDelta);
        double steppedYaw = NormalizeRoundedCompassDeg(yaw + realignStepDeg);
        double steppedTwist = Math.Round(Math.Clamp(twist + (realignStepDeg / 360.0), -3.2, 3.2), 3);
        int remMinutes = Math.Max(1, EstimateRemainingUntwistMinutes(steppedYaw, steppedTwist, windDirectionDeg, isRealigning: true));
        return new YawUntwistStepResult(
            steppedYaw,
            ComputeYawErrorDeg(steppedYaw, windDirectionDeg),
            steppedTwist,
            NextRealigning: true,
            Completed: false,
            EstimatedMinutesRemaining: remMinutes);
    }

    public static (double DeltaDeg, int EstimatedMinutes) ComputePreStartYawAlignmentPlan(
        double currentYawDeg,
        double currentCableTwistTurns,
        double windDirectionDeg)
    {
        double yaw = NormalizeRoundedCompassDeg(currentYawDeg);
        double shortestDelta = WrapSignedAngleDeltaDeg(yaw, windDirectionDeg);
        double chosenDelta = shortestDelta;

        double projectedTwist = currentCableTwistTurns + (shortestDelta / 360.0);
        if (Math.Abs(projectedTwist) > PreStartTwistLimitTurns)
        {
            double altDelta = shortestDelta >= 0.0 ? shortestDelta - 360.0 : shortestDelta + 360.0;
            double altTwist = currentCableTwistTurns + (altDelta / 360.0);
            if (Math.Abs(altTwist) < Math.Abs(projectedTwist))
            {
                chosenDelta = altDelta;
            }
        }

        if (Math.Abs(chosenDelta) <= PreStartYawAlignExitDeg)
        {
            return (chosenDelta, 0);
        }

        double excessToExit = Math.Abs(chosenDelta) - PreStartYawAlignExitDeg;
        int minutes = Math.Max(1, (int)Math.Ceiling(excessToExit / YawSlewRateDegPerMin));
        return (chosenDelta, minutes);
    }

    /// <summary>
    /// Advances pre-start nacelle alignment (<c>STARTING_YAW_ALIGNMENT</c>) with blades feathered and
    /// holding brake engaged until <c>|yawError| &lt;= PreStartYawAlignExitDeg</c> (<c>10°</c>),
    /// selecting the alternate turn direction when the shortest path would exceed <c>±2.8</c> cable turns.
    /// </summary>
    internal static YawUntwistStepResult StepPreStartYawAlignment(
        double currentYawDeg,
        double currentCableTwistTurns,
        double windDirectionDeg,
        int stepMinutes,
        bool canYaw)
    {
        double yaw = NormalizeRoundedCompassDeg(currentYawDeg);
        var (chosenDelta, estMin) = ComputePreStartYawAlignmentPlan(yaw, currentCableTwistTurns, windDirectionDeg);
        if (!canYaw)
        {
            return new YawUntwistStepResult(
                yaw,
                ComputeYawErrorDeg(yaw, windDirectionDeg),
                currentCableTwistTurns,
                NextRealigning: false,
                Completed: false,
                EstimatedMinutesRemaining: Math.Max(1, estMin));
        }

        if (Math.Abs(chosenDelta) <= PreStartYawAlignExitDeg)
        {
            return new YawUntwistStepResult(
                yaw,
                ComputeYawErrorDeg(yaw, windDirectionDeg),
                currentCableTwistTurns,
                NextRealigning: false,
                Completed: true,
                EstimatedMinutesRemaining: 0);
        }

        double budgetDeg = YawSlewRateDegPerMin * Math.Max(1, stepMinutes);
        double stepDeg = Math.Abs(chosenDelta) <= budgetDeg
            ? chosenDelta
            : Math.CopySign(budgetDeg, chosenDelta);
        double nextYaw = NormalizeRoundedCompassDeg(yaw + stepDeg);
        double nextTwist = Math.Round(Math.Clamp(currentCableTwistTurns + (stepDeg / 360.0), -3.2, 3.2), 3);
        double nextErr = ComputeYawErrorDeg(nextYaw, windDirectionDeg);
        var (_, remMin) = ComputePreStartYawAlignmentPlan(nextYaw, nextTwist, windDirectionDeg);
        bool completed = Math.Abs(nextErr) <= PreStartYawAlignExitDeg;
        return new YawUntwistStepResult(
            nextYaw,
            nextErr,
            nextTwist,
            NextRealigning: false,
            Completed: completed,
            EstimatedMinutesRemaining: completed ? 0 : Math.Max(1, remMin));
    }

    private static TurbineComponentTelemetry ApplyParkedYawTracking(
        TurbineComponentTelemetry tel,
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        WeatherSiteState weather,
        AuxBusSource auxBusSource,
        bool plantEmergencyActive,
        bool anySubsystemFaulted,
        int stepMinutes)
    {
        bool canYaw = CanActivelyTrackYaw(turbine, modelCaps, auxBusSource, plantEmergencyActive, anySubsystemFaulted);
        var step = StepYawTracking(
            tel.YawAngleDeg,
            weather.WindDirectionDeg,
            weather.WindDirectionDeg,
            tel.CableTwistTurns,
            ParkedYawDeadbandDeg,
            stepMinutes,
            canYaw);

        return tel with
        {
            YawAngleDeg = step.NextYawAngleDeg,
            YawErrorDeg = step.NextYawErrorDeg,
            CableTwistTurns = step.NextCableTwistTurns
        };
    }

    /// <summary>
    /// BL-074: Evaluates external Yaw Control Power Backup during high-wind blackouts (AuxBusSource == DE_ENERGIZED &amp;&amp; wind &gt;= 18 m/s).
    /// Equipped units drain backup battery to hold nacelle into shifting storm gusts (recharging once BESS/Diesel restores aux bus);
    /// unequipped or depleted units stall broadside (&gt;35 deg), amplifying tower/blade structural damage and latching YAW-405.
    /// </summary>
    private static TurbineUnitState EvaluateStormYawBackupStep(
        TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        TurbineWindSample wind,
        WeatherSiteState weather,
        AuxBusSource auxBusSource,
        TurbineModelCapabilities modelCaps,
        long tick,
        int stepMinutes,
        List<EventEnvelope> events)
    {
        if (turbine.LotoLocked || turbine.CatastrophicFailure)
        {
            return turbine;
        }

        bool hasBatt = modelCaps.HasYawBackupBattery || turbine.HasRetrofit("YAW_BACKUP_BATTERY");
        double extendedEnduranceScale = (modelCaps.HasYawBackupBattery && turbine.HasRetrofit("YAW_BACKUP_BATTERY")) ? 0.50 : 1.0;
        int currentDay = Math.Max(1, weather.DayNumber);
        int daysSinceTest = Math.Max(0, currentDay - turbine.YawBackupBatteryLastTestedDay);
        double nextHealthPct = internalState.YawBackupBatteryHealthPct;
        if (hasBatt && daysSinceTest > 90)
        {
            // Gradual calendar capacity degradation past 90-day test/service window
            double targetHealth = Math.Clamp(100.0 - ((daysSinceTest - 90) * 0.35), 35.0, 100.0);
            nextHealthPct = Math.Min(nextHealthPct, Math.Round(targetHealth, 2));
        }

        internalState = internalState with { YawBackupBatteryHealthPct = nextHealthPct };

        if (auxBusSource != AuxBusSource.DE_ENERGIZED)
        {
            if (hasBatt && turbine.YawBackupBatterySocPct < 100.0)
            {
                double recharged = Math.Round(Math.Clamp(turbine.YawBackupBatterySocPct + (0.80 * stepMinutes), 0.0, 100.0), 2);
                return turbine with { YawBackupBatterySocPct = recharged };
            }
            return turbine;
        }

        // Station aux bus is DE_ENERGIZED (blackout without BESS/Diesel black-start)
        if (wind.EffectiveWindSpeedMps < 18.0)
        {
            return turbine;
        }

        // High-wind blackout (>= 18 m/s): shifting storm gusts demand active yaw torque!
        if (hasBatt && turbine.YawBackupBatterySocPct > 0.5)
        {
            double healthScale = 100.0 / Math.Max(35.0, nextHealthPct);
            double drain = 0.55 * stepMinutes * healthScale * extendedEnduranceScale;
            double prevSoc = turbine.YawBackupBatterySocPct;
            double nextSoc = Math.Round(Math.Clamp(prevSoc - drain, 0.0, 100.0), 2);

            if (prevSoc > TurbineSensorDescriptors.YawBackupBatteryWarningSocPct
                && nextSoc <= TurbineSensorDescriptors.YawBackupBatteryWarningSocPct)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-205-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_BACKUP_BATTERY_LOW",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-205",
                    Summary: $"Yaw storm backup battery reserve at {nextSoc:F1} % SoC (warning threshold <= 35.0 %).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                        ["sensorId"] = $"{turbine.TurbineId}-YAW-BATT",
                        ["readingDisplay"] = $"{nextSoc:F1}% SoC (warn <= 35.0%)",
                        ["sensorSource"] = $"Yaw Backup Battery State of Charge ({turbine.TurbineId}-PLC-YAWN)"
                    }));
            }

            if (nextSoc > 0.5)
            {
                // Battery kept nacelle pointed safely into incoming storm winds!
                return turbine with
                {
                    YawBackupBatterySocPct = nextSoc
                };
            }

            // Battery depleted during this step -> fall through into broadside gust exposure!
            turbine = turbine with { YawBackupBatterySocPct = 0.0 };
        }

        // Unequipped or depleted yaw backup battery during high-wind blackout -> nacelle stalls broadside (>35 deg)!
        var tel = turbine.SafeTelemetry;
        double currentGeomErrDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg);
        double minBroadsideErrDeg = Math.Round(Math.Clamp(44.0 + (wind.LocalTurbulenceRatio * 18.0), 42.0, 75.0), 1);
        double nextYawAngleDeg;
        double nextYawErrorDeg;
        if (Math.Abs(currentGeomErrDeg) >= minBroadsideErrDeg)
        {
            nextYawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg);
            nextYawErrorDeg = currentGeomErrDeg;
        }
        else
        {
            double sign = currentGeomErrDeg < 0.0 ? -1.0 : 1.0;
            nextYawAngleDeg = NormalizeRoundedCompassDeg(weather.WindDirectionDeg + (sign * minBroadsideErrDeg));
            nextYawErrorDeg = ComputeYawErrorDeg(nextYawAngleDeg, weather.WindDirectionDeg);
        }

        double absErrDeg = Math.Abs(nextYawErrorDeg);
        double nextTowerVib = Math.Round(Math.Max(tel.TowerVibrationMmS, 5.2 + (wind.EffectiveWindSpeedMps - 18.0) * 0.25), 2);
        double nextBladeStrain = Math.Round(Math.Max(tel.BladeRootStrainUe, 1650.0 + (wind.EffectiveWindSpeedMps - 18.0) * 45.0), 0);
        double nextYawWear = Math.Round(Math.Clamp(tel.YawWearPct + (0.35 * stepMinutes), 0.0, 100.0), 2);
        double nextHealth = Math.Round(Math.Clamp(turbine.OverallHealthPct - (0.45 * stepMinutes), 5.0, 100.0), 2);

        if (!turbine.StormBroadsideDamageActive)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-405-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_STORM_BROADSIDE_DAMAGE",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-405",
                Summary: $"Yaw heading alignment fault (yaw error {absErrDeg:F0} deg; yaw setting cannot be maintained). Yaw protection interlock engaged; remote restart disabled.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                    ["sensorId"] = $"{turbine.TurbineId}-YAW-ERR",
                    ["readingDisplay"] = $"{absErrDeg:F0} deg error (crit >= 35)",
                    ["sensorSource"] = $"Nacelle Yaw Heading Error Sensor ({turbine.TurbineId}-PLC-YAWN)"
                }));
        }

        return turbine with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ActivePowerMw = 0.0,
            ReactivePowerMvar = 0.0,
            BreakerClosed = false,
            StormBroadsideDamageActive = true,
            OverallHealthPct = nextHealth,
            Telemetry = tel with
            {
                YawAngleDeg = nextYawAngleDeg,
                YawErrorDeg = nextYawErrorDeg,
                TowerVibrationMmS = nextTowerVib,
                BladeRootStrainUe = nextBladeStrain,
                YawWearPct = nextYawWear
            }
        };
    }
}
