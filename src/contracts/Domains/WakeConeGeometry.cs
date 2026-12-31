namespace WindPark.Contracts.Domains;

/// <summary>
/// Physical &amp; visual wake cone dimensions in world meters for a spinning upstream turbine.
/// Shared by both WeatherSiteEngine wake physics and the SCADA map renderer (WP-MAP-WAKE)
/// so visual wake cones and physical wake impact detection remain 1-to-1 accurate.
/// </summary>
public readonly record struct WakeConeSpec(
    double LengthM,
    double StartHalfWidthM,
    double EndHalfWidthM,
    double DepthScale)
{
    public double HalfWidthAt(double alongM)
    {
        if (LengthM <= 0.0) return StartHalfWidthM;
        double frac = Math.Clamp(alongM / LengthM, 0.0, 1.0);
        return StartHalfWidthM + (frac * (EndHalfWidthM - StartHalfWidthM));
    }
}

/// <summary>
/// Canonical wake-cone geometry and proximity impact evaluator.
/// </summary>
public static class WakeConeGeometry
{
    public const double BaseWakeRangeDiameters = 5.2;
    public const double BaseStartHalfWidthDiameters = 0.45;
    public const double BaseExpansionSlope = 0.14;
    public const double NearTouchBufferM = 28.0;
    public const double WakeSteeringDeflectionFactor = 0.65;

    /// <summary>
    /// Computes the canonical world-space (+X East, +Y North) downstream wind unit vector and its
    /// left-hand perpendicular (+90° CCW) from a meteorological wind direction (degrees from North).
    /// </summary>
    public static (double DownX, double DownY, double PerpX, double PerpY) ComputeWorldWakeBasis(double windDirectionDeg)
    {
        double rad = windDirectionDeg * (Math.PI / 180.0);
        double downX = -Math.Sin(rad);
        double downY = -Math.Cos(rad);
        return (downX, downY, -downY, downX);
    }

    /// <summary>
    /// Computes the exact screen-space (+X East, +Y South / inverted Y) projection of
    /// <see cref="ComputeWorldWakeBasis"/> so 2D SCADA wake-cone polygons and physical yaw wake
    /// steering stay strictly 1:1 aligned across all wind directions and yaw offsets.
    /// </summary>
    public static (double DownX, double DownYScreen, double PerpX, double PerpYScreen) ComputeScreenWakeBasis(double windDirectionDeg)
    {
        var (downX, downY, perpX, perpY) = ComputeWorldWakeBasis(windDirectionDeg);
        return (downX, -downY, perpX, -perpY);
    }

    /// <summary>
    /// Rotates the downstream wake orthonormal basis by the upstream turbine's deliberate yaw-steering offset
    /// (-15°..+15°, Jimenez lateral wake deflection) so physics and 2D SCADA wake rendering stay 1:1 aligned.
    /// </summary>
    public static (double SteeredDownX, double SteeredDownY, double SteeredPerpX, double SteeredPerpY) ComputeSteeredWakeBasis(
        double wakeSteeringOffsetDeg,
        double downX,
        double downY,
        double perpX,
        double perpY)
    {
        double clampedYaw = Math.Clamp(wakeSteeringOffsetDeg, -15.0, 15.0);
        if (Math.Abs(clampedYaw) < 0.05)
        {
            return (downX, downY, perpX, perpY);
        }

        double deflectRad = (clampedYaw * WakeSteeringDeflectionFactor) * (Math.PI / 180.0);
        double cos = Math.Cos(deflectRad);
        double sin = Math.Sin(deflectRad);
        double sDownX = (downX * cos) + (perpX * sin);
        double sDownY = (downY * cos) + (perpY * sin);
        double sPerpX = (perpX * cos) - (downX * sin);
        double sPerpY = (perpY * cos) - (downY * sin);
        return (sDownX, sDownY, sPerpX, sPerpY);
    }

    /// <summary>
    /// Returns true when a turbine is aerodynamically active and casting a downstream wake cone.
    /// </summary>
    public static bool ProducesWake(TurbineUnitState upstream, double? freeStreamWindMps = null)
    {
        if (upstream.ParkedByOperator || !upstream.BreakerClosed || upstream.LotoLocked)
        {
            return false;
        }

        if (freeStreamWindMps.HasValue && freeStreamWindMps.Value < 2.8)
        {
            return false;
        }

        if (upstream.Telemetry is { } tel
            && (Math.Abs(tel.YawErrorDeg) >= 85.0
                || tel.PitchAngleDeg >= 65.0
                || (tel.RotorRpm <= 0.1 && upstream.ActivePowerMw <= 0.01)))
        {
            return false;
        }

        if (upstream.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.STARTING_GRID_SYNC
            && upstream.ActivePowerMw > 0.05)
        {
            return true;
        }

        return upstream.OperationalState is not (
            TurbineOperationalState.FAULT_TRIP
            or TurbineOperationalState.LOTO_MAINTENANCE
            or TurbineOperationalState.HIGH_WIND_WARN
            or TurbineOperationalState.PITCH_TO_FEATHER
            or TurbineOperationalState.CURTAILMENT
            or TurbineOperationalState.STANDBY);
    }

    /// <summary>
    /// Computes the canonical world-space wake cone dimensions for an upstream turbine
    /// based on its rotor diameter and active blade pitch/feathering algorithm.
    /// </summary>
    public static WakeConeSpec ComputeCone(TurbineUnitState upstream)
    {
        double dRotor = Math.Max(40.0, upstream.RotorDiameterM);
        var algo = PitchAlgorithmCatalog.Get(upstream.PitchAlgorithm);

        double lengthM = dRotor * BaseWakeRangeDiameters * algo.WakeRangeScale;
        double startHalfWidthM = dRotor * BaseStartHalfWidthDiameters * Math.Sqrt(algo.WakeWidthScale);
        double endHalfWidthM = startHalfWidthM + (lengthM * BaseExpansionSlope * algo.WakeWidthScale);

        return new WakeConeSpec(
            LengthM: lengthM,
            StartHalfWidthM: startHalfWidthM,
            EndHalfWidthM: endHalfWidthM,
            DepthScale: algo.WakeDepthScale);
    }

    /// <summary>
    /// Computes the target turbine's touch &amp; near-touch proximity radius (rotor radius + close-proximity buffer)
    /// so any wake cone touching or very close to touching a turbine triggers a wake impact.
    /// </summary>
    public static double GetTargetProximityMarginM(TurbineUnitState target) =>
        (0.5 * Math.Max(40.0, target.RotorDiameterM)) + NearTouchBufferM;

    /// <summary>
    /// Evaluates the wake velocity deficit ratio induced on <paramref name="target"/> by <paramref name="upstream"/>
    /// along the unit downstream wind vector (<paramref name="downX"/>, <paramref name="downY"/>).
    /// Returns 0.0 when outside the cone + proximity margin.
    /// </summary>
    public static double EvaluateWakeDeficit(
        TurbineUnitState upstream,
        TurbineUnitState target,
        double downX,
        double downY,
        double perpX,
        double perpY,
        double? freeStreamWindMps = null)
    {
        if (upstream.TurbineId == target.TurbineId || !ProducesWake(upstream, freeStreamWindMps))
        {
            return 0.0;
        }

        var (sDownX, sDownY, sPerpX, sPerpY) = ComputeSteeredWakeBasis(
            upstream.WakeSteeringOffsetDeg,
            downX,
            downY,
            perpX,
            perpY);

        double dx = target.Position.XM - upstream.Position.XM;
        double dy = target.Position.YM - upstream.Position.YM;
        double along = (dx * sDownX) + (dy * sDownY);
        if (along <= 0.0)
        {
            return 0.0;
        }

        var cone = ComputeCone(upstream);
        double touchMargin = GetTargetProximityMarginM(target);
        if (along > cone.LengthM + touchMargin)
        {
            return 0.0;
        }

        double cross = Math.Abs((dx * sPerpX) + (dy * sPerpY));
        double coneHalfW = cone.HalfWidthAt(along);
        if (cross > coneHalfW + touchMargin)
        {
            return 0.0;
        }

        double dRotor = Math.Max(40.0, upstream.RotorDiameterM);
        double expansion = 1.0 + (0.125 * (along / dRotor));
        double centerlineDeficit = ((1.0 - Math.Sqrt(1.0 - 0.72)) / (expansion * expansion)) * cone.DepthScale;

        double lateralFactor;
        if (cross <= coneHalfW)
        {
            lateralFactor = 1.0 - (0.45 * (cross / Math.Max(1.0, coneHalfW)));
        }
        else
        {
            // Cone boundary is touching or very close to touching the target rotor/node -> smooth grazing wake impact.
            double edgeFrac = Math.Clamp((cross - coneHalfW) / Math.Max(1.0, touchMargin), 0.0, 1.0);
            lateralFactor = 0.55 - (0.37 * edgeFrac); // 0.55 at cone border -> 0.18 at outer proximity edge
        }

        double axialTipFactor = along <= cone.LengthM
            ? 1.0
            : 1.0 - (0.75 * Math.Clamp((along - cone.LengthM) / Math.Max(1.0, touchMargin), 0.0, 1.0));

        return Math.Clamp(centerlineDeficit * lateralFactor * axialTipFactor, 0.0, 0.55);
    }
}
