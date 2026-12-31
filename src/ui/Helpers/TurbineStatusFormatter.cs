using System.Windows.Media;
using WindPark.Contracts.Domains;

namespace WindPark.UI.Helpers;

public enum TurbineVisualTier
{
    NormalOperating = 0,
    Resting = 1,
    ConstrainedOrTransition = 2,
    Loto = 3,
    Warning = 4,
    Critical = 5
}

public sealed record TurbineStatusBannerState(
    string BadgeText,
    string StatusText,
    Brush AccentBrush,
    Brush BadgeBackgroundBrush,
    bool IsFeatheringTransition = false);

/// <summary>
/// Shared formatter producing identical, unambiguous live operational status &amp; active command
/// readouts for both WP-DETAIL-STATUS-BAR (MainWindow) and WP-TDET-STATUS-BAR (TurbineDetailWindow).
/// </summary>
public static class TurbineStatusFormatter
{
    private static Brush NominalBrush => Theme.ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBgBrush => Theme.ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush WarningBrush => Theme.ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBgBrush => Theme.ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush CriticalBrush => Theme.ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush CriticalBgBrush => Theme.ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush InfoBrush => Theme.ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush InfoBgBrush => Theme.ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush LotoSurfaceBgBrush => Theme.ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush LotoBorderBrush => Theme.ScadaThemeManager.CurrentPalette.AccentLotoBar;
    private static Brush MutedBrush => Theme.ScadaThemeManager.CurrentPalette.TextMuted;

    public static TurbineVisualTier ClassifyVisualTier(TurbineUnitState unit, bool plantEmergencyActive = false)
    {
        if (plantEmergencyActive
            || unit.NacelleFireActive
            || unit.CatastrophicFailure
            || unit.GroundFaultAlarm
            || unit.EmergencyStopLockout
            || (unit.TransitionPhase != TurbineTransitionPhase.NONE && unit.SpinDownEmergencyBraking)
            || unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING
            || unit.OperationalState is TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.HIGH_WIND_WARN)
        {
            return TurbineVisualTier.Critical;
        }

        if (unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
        {
            return TurbineVisualTier.Loto;
        }

        if (IsThermalAlertDerate(unit) || !unit.PlcHeartbeatOk)
        {
            return TurbineVisualTier.Warning;
        }

        if (unit.TransitionPhase != TurbineTransitionPhase.NONE
            || unit.OperationalState is TurbineOperationalState.CURTAILMENT
                or TurbineOperationalState.DERATED
                or TurbineOperationalState.YAW_CABLE_UNTWIST)
        {
            return TurbineVisualTier.ConstrainedOrTransition;
        }

        if (unit.ParkedByOperator
            || unit.OperationalState is TurbineOperationalState.PITCH_TO_FEATHER or TurbineOperationalState.STANDBY)
        {
            return TurbineVisualTier.Resting;
        }

        return TurbineVisualTier.NormalOperating;
    }

    public static Brush ResolveTierTextBrush(TurbineVisualTier tier)
    {
        var pal = Theme.ScadaThemeManager.CurrentPalette;
        return tier switch
        {
            TurbineVisualTier.Resting => pal.TextMuted,
            TurbineVisualTier.ConstrainedOrTransition => pal.AccentInfo,
            TurbineVisualTier.Loto => pal.LotoSleepText,
            TurbineVisualTier.Warning => pal.AccentWarn,
            TurbineVisualTier.Critical => pal.AccentCrit,
            _ => pal.TextPrimary
        };
    }

    public static bool IsThermalAlertDerate(TurbineUnitState unit) =>
        unit.ThermalDerateActive
        && unit.BreakerClosed
        && !unit.ParkedByOperator
        && !unit.LotoLocked
        && unit.OperationalState is not (
            TurbineOperationalState.LOTO_MAINTENANCE
            or TurbineOperationalState.FAULT_TRIP
            or TurbineOperationalState.HIGH_WIND_WARN);

    public static string GetUnitStateLabel(TurbineUnitState unit)
    {
        if (unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
        {
            return "<LOTO>";
        }

        if (unit.TransitionPhase != TurbineTransitionPhase.NONE)
        {
            return unit.TransitionPhase switch
            {
                TurbineTransitionPhase.SPINNING_DOWN_PITCH
                    or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
                    or TurbineTransitionPhase.SPINNING_DOWN_BRAKE => unit.SpinDownEmergencyBraking ? "EMERG STOP" : "SPINNING DOWN",
                TurbineTransitionPhase.STARTING_YAW_ALIGNMENT
                    or TurbineTransitionPhase.STARTING_BRAKE_RELEASE
                    or TurbineTransitionPhase.STARTING_GRID_SYNC => "STARTING UP",
                TurbineTransitionPhase.PLC_REBOOTING => "PLC REBOOT",
                TurbineTransitionPhase.EMERGENCY_SYS_ARMING => "SYS ARMING",
                TurbineTransitionPhase.ROTOR_INDEXING => "ROTOR INDEX",
                TurbineTransitionPhase.PITCH_EXERCISING => "PITCH EXERCISE",
                TurbineTransitionPhase.YAW_UNTWISTING => "YAW UNTWIST",
                _ => unit.TransitionPhase.ToString()
            };
        }

        if (unit.OperationalState == TurbineOperationalState.FAULT_TRIP)
        {
            return "FAULT TRIP";
        }
        if (unit.OperationalState == TurbineOperationalState.HIGH_WIND_WARN)
        {
            return "HIGH WIND";
        }
        if (IsThermalAlertDerate(unit))
        {
            return "THERMAL ALERT";
        }
        if (unit.OperationalState == TurbineOperationalState.CURTAILMENT)
        {
            return "CURTAILED";
        }
        if (unit.OperationalState == TurbineOperationalState.DERATED)
        {
            return "DERATED";
        }
        if (unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST)
        {
            return "YAW UNTWIST";
        }
        if (unit.ParkedByOperator || unit.OperationalState == TurbineOperationalState.PITCH_TO_FEATHER)
        {
            return "PARKED";
        }
        if (unit.OperationalState == TurbineOperationalState.POWER_MAX)
        {
            return "POWER MAX";
        }
        return unit.OperationalState.ToString();
    }

    public static TurbineStatusBannerState Evaluate(
        TurbineUnitState unit,
        double localWindMps,
        PitchFeatherAlgorithm? pendingUiAlgorithm = null,
        bool plantEmergencyActive = false)
    {
        var tel = unit.SafeTelemetry;
        bool isLoto = unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;

        PitchFeatherAlgorithm? changingToAlgo = unit.TargetPitchAlgorithm
            ?? (pendingUiAlgorithm.HasValue && pendingUiAlgorithm.Value != unit.PitchAlgorithm ? pendingUiAlgorithm : null);

        string pendingSuffix = string.Empty;
        if (unit.TargetDerateCapPct.HasValue)
        {
            pendingSuffix += $"  •  Derate ramping → {unit.TargetDerateCapPct.Value:F0}%";
        }

        // Priority hierarchy: Plant Emergency > Unit Emergency > Active Fire > Transitions > LOTO > Fault Trip > ...
        if (plantEmergencyActive)
        {
            string msg = unit.NacelleFireActive
                ? "Plant Emergency Shutdown active (NACELLE FIRE ACTIVE). Breaker open, holding brake set."
                : "Plant Emergency Shutdown active. Unit isolated until plant reset.";
            return new("PLANT EMERGENCY", msg, CriticalBrush, CriticalBgBrush);
        }

        if (unit.TransitionPhase != TurbineTransitionPhase.NONE && unit.SpinDownEmergencyBraking)
        {
            int rem = Math.Max(1, unit.TransitionTicksRemaining);
            string fireTag = unit.NacelleFireActive ? "NACELLE FIRE ACTIVE. " : string.Empty;
            return new(
                "EMERG SPIN-DOWN",
                $"{fireTag}Emergency spin-down active. Heavy braking and feathering blades (Pitch {tel.PitchAngleDeg:F0}°, Rotor {tel.RotorRpm:F1} RPM, ~{rem} min).",
                CriticalBrush,
                CriticalBgBrush);
        }

        if (unit.EmergencyStopLockout)
        {
            string insp = unit.EmergencyInspectionCompleted ? "DONE" : "REQUIRED";
            string rep = unit.EmergencyRepairCompleted ? "DONE" : "REQUIRED";
            string fireTag = unit.NacelleFireActive ? " (NACELLE FIRE ACTIVE)" : string.Empty;
            return new(
                "E-STOP LOCKOUT",
                $"Unit locked out by Emergency Stop{fireTag}. Inspection: {insp}  •  Mechanical Repair: {rep}.",
                CriticalBrush,
                CriticalBgBrush);
        }

        if (unit.NacelleFireActive)
        {
            return new(
                "FIRE ACTIVE",
                "Nacelle fire active. Call 911 and dispatch fire response teams.",
                CriticalBrush,
                CriticalBgBrush);
        }

        if (unit.TransitionPhase != TurbineTransitionPhase.NONE)
        {
            int rem = Math.Max(1, unit.TransitionTicksRemaining);
            bool forUntwist = unit.YawUntwistAfterSpinDown;
            var (badge, text) = unit.TransitionPhase switch
            {
                TurbineTransitionPhase.SPINNING_DOWN_PITCH => (
                    unit.SpinDownEmergencyBraking ? "EMERG SPIN-DOWN" : (forUntwist ? "YAW UNTWIST" : "SPIN-DOWN PARK"),
                    unit.SpinDownEmergencyBraking
                        ? $"Emergency spin-down active. Heavy braking and feathering blades (Pitch {tel.PitchAngleDeg:F0}°, Rotor {tel.RotorRpm:F1} RPM, ~{rem} min)."
                        : (forUntwist
                            ? $"Yaw cable untwist queued. Feathering blades to park before unwinding (Pitch {tel.PitchAngleDeg:F0}°, Rotor {tel.RotorRpm:F1} RPM, ~{rem} min)."
                            : $"Spin-down active. Feathering blades to stop (Pitch {tel.PitchAngleDeg:F0}°, Rotor {tel.RotorRpm:F1} RPM, ~{rem} min).")),
                TurbineTransitionPhase.SPINNING_DOWN_BREAKER => (
                    forUntwist ? "YAW UNTWIST" : "BREAKER TRIP",
                    forUntwist
                        ? $"Yaw cable untwist queued. Generator unloaded to 0.0 MW, opening MV unit breaker (Rotor {tel.RotorRpm:F1} RPM)."
                        : $"Spin-down active. Generator unloaded to 0.0 MW, opening MV unit breaker (Rotor {tel.RotorRpm:F1} RPM)."),
                TurbineTransitionPhase.SPINNING_DOWN_BRAKE => (
                    forUntwist ? "YAW UNTWIST" : "ENGAGING BRAKE",
                    forUntwist
                        ? $"Yaw cable untwist queued. Engaging holding brake before unwinding (Rotor {tel.RotorRpm:F1} RPM, ~{rem} min)."
                        : $"Mechanical holding brake arresting rotor (Rotor {tel.RotorRpm:F1} RPM, Disc {tel.BrakeDiscTempC:F0}°C, ~{rem} min)."),
                TurbineTransitionPhase.STARTING_YAW_ALIGNMENT => (
                    "YAW ALIGN",
                    $"Pre-start yaw alignment active (Err {tel.YawErrorDeg:+0.0;-0.0;0.0}°, ~{rem} min). Blades feathered, holding brake engaged."),
                TurbineTransitionPhase.STARTING_BRAKE_RELEASE => (
                    "STARTING UP",
                    $"Startup active. Releasing mechanical brake and pitching out of feather (Rotor {tel.RotorRpm:F1} RPM, ~{rem} min)."),
                TurbineTransitionPhase.STARTING_GRID_SYNC => (
                    "GRID SYNC",
                    $"Accelerating rotor ({tel.RotorRpm:F1} RPM). Synchronizing phase with {unit.FeederId} breaker (~{rem} min)."),
                TurbineTransitionPhase.PLC_REBOOTING => (
                    "PLC REBOOTING",
                    $"Turbine PLC cycling and running relay self-test (~{rem} min)."),
                TurbineTransitionPhase.ROTOR_INDEXING => (
                    "ROTOR INDEX",
                    $"Indexing rotor hub to target azimuth ({tel.RotorHubAzimuthDeg:F0}° → {(unit.TargetRotorHubAzimuthDeg ?? tel.RotorHubAzimuthDeg):F0}°, ~{rem} min)."),
                TurbineTransitionPhase.PITCH_EXERCISING => (
                    "PITCH EXERCISE",
                    $"Running parked full-stroke blade pitch exercise (~{rem} min)."),
                TurbineTransitionPhase.YAW_UNTWISTING => (
                    "YAW UNTWIST",
                    unit.YawUntwistRealigning
                        ? $"Down-tower cable untwist active: re-aligning into wind (~{rem} min left). Breaker open, rotor parked. Unit will remain parked on completion."
                        : $"Down-tower cable untwist active ({tel.CableTwistTurns:+0.00;-0.00;0.00} turns → 0.00, ~{rem} min left). Breaker open, rotor parked. Unit will remain parked on completion."),
                _ => ("TRANSITION", $"Executing staged command ({unit.TransitionPhase}).")
            };
            return new(badge, text, InfoBrush, InfoBgBrush);
        }

        if (isLoto)
        {
            return new(
                "<LOTO>",
                "LOTO engaged. Breaker open, holding brake set.",
                LotoBorderBrush,
                LotoSurfaceBgBrush);
        }

        if (unit.CatastrophicFailure || unit.GroundFaultAlarm || unit.OperationalState == TurbineOperationalState.FAULT_TRIP)
        {
            string cause = unit.CatastrophicFailure
                ? "Catastrophic drivetrain seizure. Unit offline."
                : (unit.GroundFaultAlarm
                    ? "Electrical ground-fault protection trip. Breaker open."
                    : "Protection fault trip active.");
            return new("FAULT TRIP", cause, CriticalBrush, CriticalBgBrush);
        }

        if (unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST)
        {
            int remMin = Math.Max(1, unit.ActiveYawUntwistTicksRemaining);
            return new(
                "YAW UNTWIST",
                $"Down-tower cable untwist active ({tel.CableTwistTurns:+0.00;-0.00;0.00} turns → 0.00, ~{remMin} min left). Breaker open, rotor parked. Unit will remain parked on completion.",
                InfoBrush,
                InfoBgBrush);
        }

        if (unit.ParkedByOperator || unit.OperationalState == TurbineOperationalState.PITCH_TO_FEATHER)
        {
            var notes = new List<string>(2);
            if (unit.ManualFeatherOverride) notes.Add("Manual Feather (88°)");
            if (unit.EffectiveRotorLockPinEngaged) notes.Add("Rotor Lock Pin engaged");
            string suffix = notes.Count > 0 ? $" ({string.Join(", ", notes)})" : string.Empty;
            return new(
                "PARKED",
                $"Unit parked{suffix}. Breaker open, holding brake engaged.",
                MutedBrush,
                NominalBgBrush);
        }

        // Highlight active prop feathering algorithm transition right in the status bar!
        if (changingToAlgo.HasValue)
        {
            var spec = PitchAlgorithmCatalog.Get(changingToAlgo.Value);
            string eta = unit.PitchAlgorithmTransitionTicks > 0
                ? $" (~{unit.PitchAlgorithmTransitionTicks} min)"
                : " (uploading to pitch PLC...)";
            return new(
                "FEATHERING CHANGE",
                $"Feathering program switching to {spec.DisplayName}. Slewing pitch hydraulics{eta}.{pendingSuffix}",
                InfoBrush,
                InfoBgBrush,
                IsFeatheringTransition: true);
        }

        if (unit.OperationalState == TurbineOperationalState.HIGH_WIND_WARN)
        {
            return new(
                "HIGH WIND CUTOUT",
                $"High-wind cutout active ({localWindMps:F1} m/s). Blades feathered.",
                CriticalBrush,
                CriticalBgBrush);
        }

        if (unit.ThermalDerateActive)
        {
            string causeMsg;
            if (tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempDerateC)
            {
                causeMsg = $"Stator RTD high ({tel.StatorWindingTempC:F1} °C >= {TurbineSensorDescriptors.StatorTempDerateC:F1} °C, THERM-202). Protective output derate active ({unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW).{pendingSuffix}";
            }
            else if (tel.ConverterTempC >= TurbineSensorDescriptors.ConverterTempDerateC)
            {
                causeMsg = $"Converter IGBT RTD high ({tel.ConverterTempC:F1} °C >= {TurbineSensorDescriptors.ConverterTempDerateC:F1} °C, CONV-203). Protective output derate active ({unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW).{pendingSuffix}";
            }
            else if (unit.AmbientThermalDeratePct >= 1.0)
            {
                causeMsg = $"Ambient temperature above OEM limit (-{unit.AmbientThermalDeratePct:F0}%, THERM-203). Protective output derate active ({unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW).{pendingSuffix}";
            }
            else
            {
                causeMsg = $"Thermal protection limit active. Generating {unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW.{pendingSuffix}";
            }
            return new(
                "THERMAL ALERT",
                causeMsg,
                WarningBrush,
                WarningBgBrush);
        }

        if (unit.OperationalState == TurbineOperationalState.CURTAILMENT)
        {
            return new(
                "CURTAILED",
                $"Grid curtailment hold active. Output capped at {unit.ActivePowerMw:F2} MW.{pendingSuffix}",
                InfoBrush,
                InfoBgBrush);
        }

        if (unit.OperationalState == TurbineOperationalState.DERATED)
        {
            return new(
                "DERATED",
                $"Output cap active ({unit.DerateCapPct:F0}%). Generating {unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW.{pendingSuffix}",
                InfoBrush,
                InfoBgBrush);
        }

        if (unit.OperationalState == TurbineOperationalState.STANDBY)
        {
            return new(
                "STANDBY",
                $"Wind below cut-in ({localWindMps:F1} m/s). Unit armed.",
                MutedBrush,
                NominalBgBrush);
        }

        return new(
            unit.OperationalState == TurbineOperationalState.POWER_MAX ? "POWER MAX" : "NOMINAL",
            $"Generating {unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW ({tel.RotorRpm:F1} RPM, Pitch {tel.PitchAngleDeg:F1}°). Breaker closed, interlocks clear.{pendingSuffix}",
            NominalBrush,
            NominalBgBrush);
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
