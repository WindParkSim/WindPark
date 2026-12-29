using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;

namespace WindPark.UI.Rendering;

public enum MimicMechBrakeState
{
    Released,
    Set,
    EmergencyBrake,
    Locked
}

public enum MimicYawCaliperState
{
    Released,
    Clamped,
    Warning,
    EmergencyBrake
}

/// <summary>
/// Immutable value-equality key covering every rendered field, theme mode, and callout option
/// so static orthographic and switching renderers skip WPF tree rebuilds when nothing visible changed.
/// </summary>
public readonly record struct TurbineMimicRenderKey(
    string TurbineId,
    string ModelId,
    string DisplayName,
    TurbineHullFamily HullFamily,
    DrivetrainArchetype Archetype,
    bool IsOffshore,
    string VoltageRatioLabel,
    string FeederId,
    NacelleCoolingType CoolingType,
    bool HasAntiIce,
    bool HasSerratedBlades,
    bool HasProBladeLep,
    bool HasUltrasonicBat,
    bool HasHighTempCooling,
    bool HasRadarAviationStrobe,
    bool HasYawBackupBattery,
    bool HasOilDebrisCms,
    bool HasStatcom,
    bool GridConnected,
    bool BreakerClosed,
    bool LotoLocked,
    bool IsolatorClosed,
    bool GroundSwitchClosed,
    bool PlcEstop,
    bool StatcomEnabled,
    string ActivePowerText,
    string ConverterLoadText,
    string RpmText,
    bool PitchFeathered,
    bool PitchLocked,
    string PitchLabel,
    string GearboxTempText,
    bool GearboxTrip,
    string GeneratorTempText,
    bool GeneratorFire,
    bool ConverterTrip,
    string OilTempText,
    string YawBackupBatterySocText,
    MimicMechBrakeState MechBrakeState,
    string MechBrakeLabel,
    bool YawSlewArrow,
    bool YawMotorWarn,
    string YawDriveText,
    MimicYawCaliperState YawCaliperState,
    string YawCaliperLabel,
    UiThemeMode ThemeMode,
    bool ShowCalloutCards,
    bool CommsLoss = false,
    bool DrivetrainCommsLoss = false,
    bool ConverterCommsLoss = false,
    bool YawCommsLoss = false);

/// <summary>
/// Pure read-only UI projection feeding both TurbineMimicRenderer and TurbineSwitchingRenderer.
/// Never mutates simulation state and structurally excludes any hidden Chaos Engine fields.
/// </summary>
public sealed record TurbineMimicModel(
    string TurbineId,
    string ModelId,
    string DisplayName,
    TurbineHullFamily HullFamily,
    DrivetrainArchetype Archetype,
    bool IsOffshore,
    string VoltageRatioLabel,
    string FeederId,
    NacelleCoolingType CoolingType,
    bool HasAntiIce,
    bool HasSerratedBlades,
    bool HasProBladeLep,
    bool HasUltrasonicBat,
    bool HasHighTempCooling,
    bool HasRadarAviationStrobe,
    bool HasYawBackupBattery,
    bool HasOilDebrisCms,
    bool HasStatcom,
    bool GridConnected,
    bool BreakerClosed,
    bool LotoLocked,
    bool IsolatorClosed,
    bool GroundSwitchClosed,
    bool PlcEstop,
    bool StatcomEnabled,
    string ActivePowerText,
    string ConverterLoadText,
    string RpmText,
    bool PitchFeathered,
    bool PitchLocked,
    string PitchLabel,
    string GearboxTempText,
    bool GearboxTrip,
    string GeneratorTempText,
    bool GeneratorFire,
    bool ConverterTrip,
    string OilTempText,
    string YawBackupBatterySocText,
    MimicMechBrakeState MechBrakeState,
    string MechBrakeLabel,
    bool YawSlewArrow,
    bool YawMotorWarn,
    string YawDriveText,
    MimicYawCaliperState YawCaliperState,
    string YawCaliperLabel,
    bool CommsLoss = false,
    bool DrivetrainCommsLoss = false,
    bool ConverterCommsLoss = false,
    bool YawCommsLoss = false)
{
    public TurbineMimicRenderKey ToRenderKey(UiThemeMode themeMode, bool showCalloutCards) => new(
        TurbineId,
        ModelId,
        DisplayName,
        HullFamily,
        Archetype,
        IsOffshore,
        VoltageRatioLabel,
        FeederId,
        CoolingType,
        HasAntiIce,
        HasSerratedBlades,
        HasProBladeLep,
        HasUltrasonicBat,
        HasHighTempCooling,
        HasRadarAviationStrobe,
        HasYawBackupBattery,
        HasOilDebrisCms,
        HasStatcom,
        GridConnected,
        BreakerClosed,
        LotoLocked,
        IsolatorClosed,
        GroundSwitchClosed,
        PlcEstop,
        StatcomEnabled,
        ActivePowerText,
        ConverterLoadText,
        RpmText,
        PitchFeathered,
        PitchLocked,
        PitchLabel,
        GearboxTempText,
        GearboxTrip,
        GeneratorTempText,
        GeneratorFire,
        ConverterTrip,
        OilTempText,
        YawBackupBatterySocText,
        MechBrakeState,
        MechBrakeLabel,
        YawSlewArrow,
        YawMotorWarn,
        YawDriveText,
        YawCaliperState,
        YawCaliperLabel,
        themeMode,
        showCalloutCards,
        CommsLoss,
        DrivetrainCommsLoss,
        ConverterCommsLoss,
        YawCommsLoss);

    public static TurbineMimicModel FromSnapshot(
        TurbineUnitState unit,
        TurbineModelPreset? preset,
        ScadaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(snapshot);

        bool isOffshore = preset is not null
            ? string.Equals(preset.SiteAccessMode, "OFFSHORE", StringComparison.OrdinalIgnoreCase)
            : TurbineModelVisualCatalog.TryGet(unit.ModelId, out var knownSpec) && knownSpec.DefaultOffshore;

        var visualSpec = TurbineModelVisualCatalog.Resolve(unit.ModelId, unit.Archetype, isOffshore);
        string displayName = preset?.DisplayName ?? unit.ModelId;

        var baseCaps = preset?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(unit.Archetype);
        var effectiveCaps = baseCaps.WithInstalledRetrofits(unit.SafeInstalledRetrofits);
        var tel = unit.SafeTelemetry;

        bool hasAntiIce = effectiveCaps.HasBladeHeaterSystem;
        bool hasSerrated = unit.HasRetrofit("SERRATED_BLADES");
        bool hasLep = unit.HasRetrofit("PROBLADE_LEP") || unit.LepCoatingActive;
        bool hasBatUs = unit.HasRetrofit("ULTRASONIC_BAT");
        bool hasHighTempCooling = unit.HasRetrofit("HIGH_TEMP_COOLING");
        bool hasRadarStrobe = unit.HasRetrofit("RADAR_AVIATION_STROBE");
        bool hasYawBattery = effectiveCaps.HasYawBackupBattery;
        bool hasOilCms = effectiveCaps.HasOilDebrisMonitor;
        bool hasStatcom = effectiveCaps.ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM;

        bool loto = unit.LotoLocked;
        bool plcEstop = unit.EmergencyStopLockout || unit.NacelleFireActive;

        // Tier-3 controller COMMS_LOSS / watchdog fault checks (BL-158)
        bool IsControllerDown(string suffix)
        {
            if (snapshot.SystemHealth is not { Count: > 0 }) return false;
            string modId = $"{unit.TurbineId}-{suffix}";
            for (int i = 0; i < snapshot.SystemHealth.Count; i++)
            {
                var h = snapshot.SystemHealth[i];
                if (string.Equals(h.ModuleId, modId, StringComparison.OrdinalIgnoreCase)
                    && h.HealthState is SupervisionHealthState.COMMS_LOSS
                        or SupervisionHealthState.WATCHDOG_FAULT)
                {
                    return true;
                }
            }
            return false;
        }

        bool convCommsLoss = !unit.PlcHeartbeatOk || IsControllerDown("PLC-CONV");
        bool drvtCommsLoss = !unit.PlcHeartbeatOk || IsControllerDown("IO-DRVT");
        bool yawnCommsLoss = !unit.PlcHeartbeatOk || IsControllerDown("PLC-YAWN");
        bool genrCommsLoss = !unit.PlcHeartbeatOk || IsControllerDown("IO-GENR");
        bool unitCommsLoss = !unit.PlcHeartbeatOk || convCommsLoss || drvtCommsLoss || yawnCommsLoss;

        bool breakerClosed = unit.BreakerClosed;
        bool isolatorClosed = !loto;
        bool groundSwitchClosed = loto;
        bool gridConnected = breakerClosed && !loto && !plcEstop;
        bool statcomEnabled = hasStatcom && unit.ReactivePowerMode == ReactivePowerMode.STOPPED_ROTOR_STATCOM;

        double activeMw = gridConnected ? Math.Max(0.0, unit.ActivePowerMw) : 0.0;
        bool isDfig = unit.Archetype == DrivetrainArchetype.GEARED_DFIG;
        double convMw = isDfig ? activeMw * 0.27 : activeMw;

        bool pitchLocked = loto;
        bool pitchFeathered = tel.PitchAngleDeg >= 70.0
            || loto
            || plcEstop
            || unit.ParkedByOperator
            || unit.OperationalState is TurbineOperationalState.PITCH_TO_FEATHER
                or TurbineOperationalState.FAULT_TRIP
                or TurbineOperationalState.LOTO_MAINTENANCE;
        string pitchLabel = pitchLocked
            ? "LOCK 88 deg"
            : (pitchFeathered ? $"FEATH {Math.Max(80.0, tel.PitchAngleDeg):F0} deg" : $"RUN {tel.PitchAngleDeg:F1} deg");

        bool hasGbxCritAlarm = false;
        bool hasConvCritAlarm = false;
        if (snapshot.ActiveAlarms is not null)
        {
            for (int i = 0; i < snapshot.ActiveAlarms.Count; i++)
            {
                var alarm = snapshot.ActiveAlarms[i];
                if (alarm.Severity is not (AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY))
                {
                    continue;
                }
                if (!string.Equals(alarm.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)
                    && !(alarm.EventType?.StartsWith(unit.TurbineId, StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    continue;
                }

                string desc = $"{alarm.EventType} {alarm.AlarmCode} {alarm.Summary}".ToUpperInvariant();
                if (desc.Contains("GEAR", StringComparison.Ordinal) || desc.Contains("GBX", StringComparison.Ordinal))
                {
                    hasGbxCritAlarm = true;
                }
                if (desc.Contains("CONV", StringComparison.Ordinal) || desc.Contains("IGBT", StringComparison.Ordinal))
                {
                    hasConvCritAlarm = true;
                }
            }
        }

        bool isGeared = unit.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        bool gbxTrip = isGeared && (unit.CatastrophicFailure || hasGbxCritAlarm);
        bool genFire = unit.NacelleFireActive;
        bool convTrip = tel.ConverterTempC >= TurbineSensorDescriptors.ConverterTempTripC || hasConvCritAlarm;

        MimicMechBrakeState mechState;
        string mechLabel;
        if (loto)
        {
            mechState = MimicMechBrakeState.Locked;
            mechLabel = "LOCK";
        }
        else if (plcEstop)
        {
            mechState = MimicMechBrakeState.EmergencyBrake;
            mechLabel = "E-BRAKE";
        }
        else if (tel.HoldingBrakeEngaged)
        {
            mechState = MimicMechBrakeState.Set;
            mechLabel = "BRAKE SET";
        }
        else
        {
            mechState = MimicMechBrakeState.Released;
            mechLabel = "REL";
        }

        bool isUntwisting = unit.TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
            || unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST;
        bool isSlewing = !loto && !plcEstop && !unit.YawMotorThermalLockout && !unit.YawMotorFailed
            && (unit.TransitionPhase == TurbineTransitionPhase.STARTING_YAW_ALIGNMENT
                || (unit.OperationalState is TurbineOperationalState.NOMINAL
                        or TurbineOperationalState.POWER_MAX
                        or TurbineOperationalState.DERATED
                        or TurbineOperationalState.CURTAILMENT
                    && Math.Abs(tel.YawErrorDeg) > 10.0));
        bool yawSlewArrow = isUntwisting || isSlewing;
        bool yawMotorWarn = unit.YawBrakeDragActive
            || unit.YawMotorThermalLockout
            || unit.YawMotorFailed
            || tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC;

        string yawDriveText;
        if (loto)
        {
            yawDriveText = "LOTO";
        }
        else if (plcEstop)
        {
            yawDriveText = "E-STOP";
        }
        else if (unit.YawMotorThermalLockout)
        {
            yawDriveText = "THERMAL HOLD";
        }
        else if (unit.YawBrakeDragActive || unit.YawMotorFailed || tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC)
        {
            yawDriveText = "DRAG / WARN";
        }
        else if (isUntwisting)
        {
            yawDriveText = "UNTWIST";
        }
        else if (isSlewing)
        {
            yawDriveText = "SLEWING";
        }
        else
        {
            yawDriveText = "HOLDING";
        }

        MimicYawCaliperState calState;
        string calLabel;
        if (plcEstop)
        {
            calState = MimicYawCaliperState.EmergencyBrake;
            calLabel = "E-BRAKE";
        }
        else if (unit.YawBrakeDragActive || unit.YawBrakeDepletedLockout || tel.YawBrakePadDepthMm <= TurbineSensorDescriptors.YawBrakePadWarningDepthMm)
        {
            calState = MimicYawCaliperState.Warning;
            calLabel = "DRAG / WARN";
        }
        else if (yawSlewArrow)
        {
            calState = MimicYawCaliperState.Released;
            calLabel = "RELEASED";
        }
        else
        {
            calState = MimicYawCaliperState.Clamped;
            calLabel = "CLAMPED";
        }

        return new TurbineMimicModel(
            TurbineId: unit.TurbineId,
            ModelId: unit.ModelId,
            DisplayName: displayName,
            HullFamily: visualSpec.HullFamily,
            Archetype: unit.Archetype,
            IsOffshore: isOffshore,
            VoltageRatioLabel: visualSpec.VoltageRatioLabel,
            FeederId: string.IsNullOrWhiteSpace(unit.FeederId) ? "FEEDER" : unit.FeederId,
            CoolingType: effectiveCaps.NacelleCoolingType,
            HasAntiIce: hasAntiIce,
            HasSerratedBlades: hasSerrated,
            HasProBladeLep: hasLep,
            HasUltrasonicBat: hasBatUs,
            HasHighTempCooling: hasHighTempCooling,
            HasRadarAviationStrobe: hasRadarStrobe,
            HasYawBackupBattery: hasYawBattery,
            HasOilDebrisCms: hasOilCms,
            HasStatcom: hasStatcom,
            GridConnected: gridConnected,
            BreakerClosed: breakerClosed,
            LotoLocked: loto,
            IsolatorClosed: isolatorClosed,
            GroundSwitchClosed: groundSwitchClosed,
            PlcEstop: plcEstop,
            StatcomEnabled: statcomEnabled,
            ActivePowerText: convCommsLoss ? "---" : $"{activeMw:F2} MW",
            ConverterLoadText: convCommsLoss ? "---" : $"{convMw:F2} MW",
            RpmText: drvtCommsLoss ? "---" : $"{tel.RotorRpm:F1} RPM",
            PitchFeathered: pitchFeathered,
            PitchLocked: pitchLocked,
            PitchLabel: unitCommsLoss && !unit.PlcHeartbeatOk ? "---" : pitchLabel,
            GearboxTempText: drvtCommsLoss ? "---" : $"{tel.GearboxOilTempC:F0} C",
            GearboxTrip: gbxTrip,
            GeneratorTempText: genrCommsLoss ? "---" : $"{tel.StatorWindingTempC:F0} C",
            GeneratorFire: genFire,
            ConverterTrip: convTrip,
            OilTempText: convCommsLoss ? "---" : $"{tel.TransformerTempC:F0} C",
            YawBackupBatterySocText: yawnCommsLoss ? "DC | SoC ---" : $"DC | SoC {Math.Clamp(unit.YawBackupBatterySocPct, 0.0, 100.0):F0}%",
            MechBrakeState: mechState,
            MechBrakeLabel: mechLabel,
            YawSlewArrow: !unitCommsLoss && yawSlewArrow,
            YawMotorWarn: yawMotorWarn,
            YawDriveText: yawnCommsLoss ? "COMMS LOSS" : yawDriveText,
            YawCaliperState: calState,
            YawCaliperLabel: yawnCommsLoss ? "---" : calLabel,
            CommsLoss: unitCommsLoss,
            DrivetrainCommsLoss: drvtCommsLoss,
            ConverterCommsLoss: convCommsLoss,
            YawCommsLoss: yawnCommsLoss);
    }
}
