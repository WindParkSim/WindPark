using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WeatherSite;

/// <summary>
/// Lightweight, zero-allocation deterministic wind-style state machine and boundary-transition
/// evaluator housed inside Engine 1 (WEATHER_SITE) (BL-136).
/// Models natural wind regimes (lulls, sea-breeze reversals, fronts, squall gust fronts,
/// marine gales, downslope foehn winds) and diurnal nocturnal low-level jets without CFD overhead.
/// </summary>
internal static class WindDynamicsSubsystem
{
    internal readonly record struct WindStyleProfile(
        double TargetSpeedScale,
        double GustSpreadMultiplier,
        double TargetDirectionOffsetDeg,
        WindTransitionProfile DefaultProfile,
        int DefaultTransitionDurationTicks,
        int DefaultHoldTicks);

    internal readonly record struct WindDynamicsStepOutput(
        WindDynamicsInternalState NextState,
        double SpeedScale,
        double GustSpreadMultiplier,
        double DirectionOffsetDeg,
        double NocturnalJetBoostMps);

    public static WindStyleProfile GetProfile(WindStyleKind style) => style switch
    {
        WindStyleKind.SMOOTH_PREVAILING => new(1.00, 1.00, 0.0, WindTransitionProfile.S_CURVE, 45, 240),
        WindStyleKind.THERMAL_LULL => new(0.52, 0.65, 8.0, WindTransitionProfile.S_CURVE, 60, 180),
        WindStyleKind.COASTAL_SEA_BREEZE => new(1.08, 1.05, 65.0, WindTransitionProfile.VEER_ROTATION, 90, 240),
        WindStyleKind.SYNOPTIC_FRONT => new(1.28, 1.35, 50.0, WindTransitionProfile.VEER_ROTATION, 75, 240),
        WindStyleKind.PRE_FRONTAL_GUSTY => new(1.38, 1.65, 22.0, WindTransitionProfile.SHARP_FRONT, 35, 120),
        WindStyleKind.SQUALL_GUST_FRONT => new(1.65, 2.25, 38.0, WindTransitionProfile.SHARP_FRONT, 18, 90),
        WindStyleKind.MARINE_GALE => new(1.75, 1.85, -18.0, WindTransitionProfile.VEER_ROTATION, 60, 240),
        WindStyleKind.DOWNSLOPE_FOEHN => new(1.55, 1.75, -42.0, WindTransitionProfile.SHARP_FRONT, 28, 150),
        _ => new(1.00, 1.00, 0.0, WindTransitionProfile.S_CURVE, 45, 240)
    };

    public static (WindStyleKind Style, WindTransitionProfile Profile) MapEventToWindStyle(
        string? sourceId,
        NwsWeatherHazardKind hazardKind)
    {
        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            switch (sourceId.Trim().ToLowerInvariant())
            {
                case "localized-gust-front":
                    return (WindStyleKind.SQUALL_GUST_FRONT, WindTransitionProfile.SHARP_FRONT);
                case "sudden-wind-direction-veer":
                    return (WindStyleKind.SYNOPTIC_FRONT, WindTransitionProfile.VEER_ROTATION);
                case "derecho-squall-line":
                case "passing-convective-thunderstorm":
                case "canyon-microburst-shear":
                    return (WindStyleKind.SQUALL_GUST_FRONT, WindTransitionProfile.SHARP_FRONT);
                case "dry-santa-ana-wind-event":
                    return (WindStyleKind.DOWNSLOPE_FOEHN, WindTransitionProfile.SHARP_FRONT);
                case "atlantic-noreaster-cyclone":
                    return (WindStyleKind.MARINE_GALE, WindTransitionProfile.VEER_ROTATION);
                case "marine-fog-swell-spike":
                    return (WindStyleKind.COASTAL_SEA_BREEZE, WindTransitionProfile.VEER_ROTATION);
                case "overnight-radiation-fog-condensation":
                    return (WindStyleKind.THERMAL_LULL, WindTransitionProfile.S_CURVE);
            }
        }

        return hazardKind switch
        {
            NwsWeatherHazardKind.SEVERE_THUNDERSTORM or NwsWeatherHazardKind.TORNADO =>
                (WindStyleKind.SQUALL_GUST_FRONT, WindTransitionProfile.SHARP_FRONT),
            NwsWeatherHazardKind.HURRICANE_NOR_EASTER =>
                (WindStyleKind.MARINE_GALE, WindTransitionProfile.VEER_ROTATION),
            NwsWeatherHazardKind.HIGH_WIND_GALE or NwsWeatherHazardKind.HABOOB_DUST_STORM =>
                (WindStyleKind.PRE_FRONTAL_GUSTY, WindTransitionProfile.SHARP_FRONT),
            NwsWeatherHazardKind.RAIN_FRONT or NwsWeatherHazardKind.WINTER_BLIZZARD_ICE =>
                (WindStyleKind.SYNOPTIC_FRONT, WindTransitionProfile.VEER_ROTATION),
            NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE =>
                (WindStyleKind.THERMAL_LULL, WindTransitionProfile.S_CURVE),
            NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG =>
                (WindStyleKind.DOWNSLOPE_FOEHN, WindTransitionProfile.SHARP_FRONT),
            _ => (WindStyleKind.SMOOTH_PREVAILING, WindTransitionProfile.S_CURVE)
        };
    }

    public static WindDynamicsInternalState BeginTransition(
        WindDynamicsInternalState prev,
        WindStyleKind targetStyle,
        WindTransitionProfile? profileOverride = null,
        int? durationTicksOverride = null,
        int? holdTicksOverride = null,
        bool immediate = false)
    {
        var currentEval = EvaluateInterpolation(prev);
        var profile = GetProfile(targetStyle);
        var transitionProfile = profileOverride ?? profile.DefaultProfile;
        int duration = immediate
            ? 0
            : Math.Clamp(durationTicksOverride ?? profile.DefaultTransitionDurationTicks, 1, 720);
        int holdTicks = Math.Max(0, holdTicksOverride ?? profile.DefaultHoldTicks);

        return new WindDynamicsInternalState(
            CurrentStyle: immediate ? targetStyle : prev.TargetStyle,
            TargetStyle: targetStyle,
            TransitionProfile: transitionProfile,
            TransitionElapsedTicks: immediate ? duration : 0,
            TransitionDurationTicks: duration,
            StartDirectionOffsetDeg: immediate ? profile.TargetDirectionOffsetDeg : currentEval.DirectionOffsetDeg,
            TargetDirectionOffsetDeg: profile.TargetDirectionOffsetDeg,
            StartSpeedScale: immediate ? profile.TargetSpeedScale : currentEval.SpeedScale,
            TargetSpeedScale: profile.TargetSpeedScale,
            ActiveStyleHoldTicksRemaining: holdTicks);
    }

    public static WindDynamicsStepOutput Step(
        WindDynamicsInternalState prev,
        double hourOfDay,
        double cloudCoverPct,
        int stepMinutes,
        bool isManualDebugStyleActive,
        bool allowAmbientStyleShifts,
        ISeededRng rng)
    {
        int dt = Math.Max(1, stepMinutes);
        var state = prev;

        if (state.TransitionDurationTicks > 0 && state.TransitionElapsedTicks < state.TransitionDurationTicks)
        {
            int nextElapsed = Math.Min(state.TransitionDurationTicks, state.TransitionElapsedTicks + dt);
            state = state with
            {
                TransitionElapsedTicks = nextElapsed,
                CurrentStyle = nextElapsed >= state.TransitionDurationTicks ? state.TargetStyle : state.CurrentStyle
            };
        }
        else if (state.ActiveStyleHoldTicksRemaining > 0)
        {
            int nextHold = Math.Max(0, state.ActiveStyleHoldTicksRemaining - dt);
            state = state with { ActiveStyleHoldTicksRemaining = nextHold };
            if (nextHold == 0 && state.TargetStyle != WindStyleKind.SMOOTH_PREVAILING && !isManualDebugStyleActive)
            {
                state = BeginTransition(state, WindStyleKind.SMOOTH_PREVAILING);
            }
        }
        else if (allowAmbientStyleShifts
            && state.TargetStyle == WindStyleKind.SMOOTH_PREVAILING
            && rng.NextUnitDouble() < 0.00018 * dt)
        {
            // Rare subtle ambient wind-style variation between prevailing corridor and gentle lull / breeze.
            double roll = rng.NextUnitDouble();
            WindStyleKind nextStyle = roll < 0.55
                ? WindStyleKind.THERMAL_LULL
                : WindStyleKind.SYNOPTIC_FRONT;
            state = BeginTransition(state, nextStyle);
        }

        var eval = EvaluateInterpolation(state);
        double nocturnalJetBoostMps = allowAmbientStyleShifts
            ? ComputeNocturnalLowLevelJetBoostMps(hourOfDay, cloudCoverPct)
            : 0.0;

        return new WindDynamicsStepOutput(
            NextState: state,
            SpeedScale: eval.SpeedScale,
            GustSpreadMultiplier: eval.GustSpreadMultiplier,
            DirectionOffsetDeg: eval.DirectionOffsetDeg,
            NocturnalJetBoostMps: nocturnalJetBoostMps);
    }

    public static double EvaluateEasing(double t, WindTransitionProfile profile)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return profile switch
        {
            // Hermite smoothstep for gradual prevailing <-> lull acceleration/deceleration.
            WindTransitionProfile.S_CURVE => u * u * (3.0 - (2.0 * u)),
            // Steep cubic ease-out for sharp gust fronts / squall-line boundaries.
            WindTransitionProfile.SHARP_FRONT => 1.0 - Math.Pow(1.0 - u, 3.0),
            // Coherent cosine-blended rotation for frontal passages & sea-breeze reversals.
            WindTransitionProfile.VEER_ROTATION => 0.5 - (0.5 * Math.Cos(Math.PI * u)),
            _ => u
        };
    }

    /// <summary>
    /// Clear-sky nighttime boundary-layer decoupling produces mild nocturnal low-level jets
    /// (DTU Lecture 4), elevating hub-height wind speed overnight when wholesale spot prices dip.
    /// </summary>
    public static double ComputeNocturnalLowLevelJetBoostMps(double hourOfDay, double cloudCoverPct)
    {
        if (cloudCoverPct > 55.0)
        {
            return 0.0;
        }

        // Peak centered at 02:30 local time, tapering cleanly to 0 outside 22:00..06:00.
        double distHours = hourOfDay <= 6.0
            ? Math.Abs(hourOfDay - 2.5)
            : (hourOfDay >= 22.0 ? Math.Abs((hourOfDay - 24.0) - 2.5) : 99.0);
        if (distHours >= 4.0)
        {
            return 0.0;
        }

        double clearSkyFactor = Math.Clamp((55.0 - cloudCoverPct) / 55.0, 0.0, 1.0);
        double timeEnvelope = Math.Cos((distHours / 4.0) * (Math.PI * 0.5));
        return Math.Round(0.45 * clearSkyFactor * timeEnvelope, 3);
    }

    private static (double SpeedScale, double GustSpreadMultiplier, double DirectionOffsetDeg) EvaluateInterpolation(
        WindDynamicsInternalState state)
    {
        var startProfile = GetProfile(state.CurrentStyle);
        var targetProfile = GetProfile(state.TargetStyle);

        if (state.TransitionDurationTicks <= 0 || state.TransitionElapsedTicks >= state.TransitionDurationTicks)
        {
            return (
                state.TargetSpeedScale,
                targetProfile.GustSpreadMultiplier,
                state.TargetDirectionOffsetDeg);
        }

        double rawT = state.TransitionElapsedTicks / (double)state.TransitionDurationTicks;
        double e = EvaluateEasing(rawT, state.TransitionProfile);
        double speedScale = state.StartSpeedScale + ((state.TargetSpeedScale - state.StartSpeedScale) * e);
        double gustMult = startProfile.GustSpreadMultiplier + ((targetProfile.GustSpreadMultiplier - startProfile.GustSpreadMultiplier) * e);
        double dirOffset = state.StartDirectionOffsetDeg + ((state.TargetDirectionOffsetDeg - state.StartDirectionOffsetDeg) * e);
        return (speedScale, gustMult, dirOffset);
    }
}
