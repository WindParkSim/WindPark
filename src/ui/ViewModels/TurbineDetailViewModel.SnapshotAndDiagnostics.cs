using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class TurbineDetailViewModel
{
    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        lock (_snapshotSync)
        {
            ApplySnapshotCore(snapshot);
        }
    }

    private void ApplySnapshotCore(ScadaSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        int currentSpeed = SimulationSpeedMultiplier;
        if (currentSpeed != _lastKnownSpeedMultiplier)
        {
            _lastKnownSpeedMultiplier = currentSpeed;
            OnPropertyChanged(nameof(SimulationSpeedMultiplier));
        }
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        var turbines = snapshot.TurbineFleet.Turbines;
        int fleetIdx = -1;
        for (int i = 0; i < turbines.Count; i++)
        {
            if (string.Equals(turbines[i].TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase))
            {
                fleetIdx = i;
                break;
            }
        }
        if (fleetIdx < 0) return;
        var unit = turbines[fleetIdx];

        CanNavigateFleet = turbines.Count > 1;
        FleetPositionDisplay = $"{fleetIdx + 1} / {turbines.Count}";

        var tel = unit.SafeTelemetry;
        int currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
        double wakePct = snapshot.WeatherSite.TurbineWindSamples.TryGetValue(unit.TurbineId, out var sample)
            ? sample.WakeDeficitRatio * 100.0
            : 0.0;
        double localWindMps = sample?.EffectiveWindSpeedMps ?? snapshot.WeatherSite.FreeStreamWindSpeedMps;
        double localTiPct = (sample?.LocalTurbulenceRatio ?? 0.09) * 100.0;

        _turbineModels.TryGetValue(unit.ModelId, out var modelPreset);
        ActiveModelPreset = modelPreset;
        var modelCaps = modelPreset?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(unit.Archetype);
        SyncListInPlace(InstalledCapabilityBadges, modelCaps.BuildCapabilityBadges());
        InstalledCapabilitiesSummary = modelCaps.BuildCompactSummary();
        HasBladeHeaterHardware = modelCaps.HasBladeHeaterSystem;
        SupportsIntakeDamper = modelCaps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT;
        HasActiveHvacHardware = modelCaps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER;
        BladeHeaterHardwareNote = modelCaps.HasBladeHeaterSystem
            ? $"Equipped: Electro-thermal blade anti-icing system ({modelCaps.BladeHeaterDrawKw:F0} kW draw)."
            : $"Not Equipped on {modelPreset?.DisplayName ?? unit.ModelId} (passive ice shedding only; repower to a heater-equipped OEM model for active de-icing).";
        NacelleCoolingHardwareNote = modelCaps.NacelleCoolingType switch
        {
            NacelleCoolingType.PASSIVE_VENT => $"Passive Louver Ventilation (no active chiller or smoke recirculation damper; derates above +{modelCaps.AmbientDerateStartC:F0}°C).",
            NacelleCoolingType.ACTIVE_HVAC_CHILLER => $"Active HVAC Chiller & Intake Damper (operating envelope {modelCaps.AmbientTempMinC:F0}°C..+{modelCaps.AmbientTempMaxC:F0}°C, derates > +{modelCaps.AmbientDerateStartC:F0}°C).",
            _ => $"Forced-Air Nacelle Fans & Intake Damper (operating envelope {modelCaps.AmbientTempMinC:F0}°C..+{modelCaps.AmbientTempMaxC:F0}°C, derates > +{modelCaps.AmbientDerateStartC:F0}°C)."
        };
        string modelDisplayName = modelPreset?.DisplayName ?? unit.ModelId;
        bool isDirectDrive = unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        string archLabel = unit.Archetype switch
        {
            DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS => "Direct-Drive Sync",
            DrivetrainArchetype.GEARED_FULL_CONVERTER => "Geared Full-Conv",
            _ => "Geared DFIG"
        };

        if (_hasPendingCustomName && string.Equals(unit.CustomName, _pendingCustomName, StringComparison.Ordinal))
        {
            _hasPendingCustomName = false;
            _pendingCustomName = null;
        }
        string? shownCustomName = _hasPendingCustomName ? _pendingCustomName : unit.CustomName;

        bool isSpinningDown = unit.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
        bool isStarting = unit.TransitionPhase is TurbineTransitionPhase.STARTING_YAW_ALIGNMENT
            or TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC;
        bool isRebootingPlc = unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING;

        // Reconcile pending unit supervisory action STRICTLY via engine-authoritative state or ActionButtons tracker
        // (ZERO arbitrary tick timeouts — pulse persists until engine verifies completion, supersedes, or rejects!).
        if (_pendingUnitAction is not null)
        {
            bool confirmed = _pendingUnitAction.ActionType switch
            {
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => isSpinningDown || unit.ParkedByOperator,
                CommandType.COMMAND_TURBINE_RESTART => isStarting || (!unit.ParkedByOperator && unit.BreakerClosed && unit.TransitionPhase == TurbineTransitionPhase.NONE),
                CommandType.REBOOT_TURBINE_CONTROLLER => isRebootingPlc,
                CommandType.ENGAGE_TURBINE_LOTO => unit.LotoLocked,
                CommandType.REMOVE_TURBINE_LOTO => !unit.LotoLocked,
                CommandType.SET_TURBINE_DERATE_CAP when _pendingUnitAction.TargetDeratePct.HasValue =>
                    Math.Abs(unit.DerateCapPct - _pendingUnitAction.TargetDeratePct.Value) < 0.5 || unit.TargetDerateCapPct.HasValue,
                CommandType.EMERGENCY_STOP_TURBINE => unit.EmergencyStopLockout,
                CommandType.ARM_TURBINE_EMERGENCY => unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING || !unit.EmergencyStopLockout,
                _ => unit.TransitionPhase != TurbineTransitionPhase.NONE
            };

            string pendingMutex = ActionButtonCatalog.Resolve(
                _pendingUnitAction.ActionType,
                _turbineId,
                _pendingUnitAction.TargetDeratePct.HasValue
                    ? new Dictionary<string, string> { ["derateCapPct"] = _pendingUnitAction.TargetDeratePct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    : null).MutexGroupKey;
            bool rejectedOrClearedByEngine = snapshot.Tick > _pendingUnitAction.IssuedTick
                && !_session.ActionButtons.TryGetPendingByMutex(pendingMutex, out _);

            if (confirmed || rejectedOrClearedByEngine)
            {
                _pendingUnitAction = null;
            }
        }

        bool? pendingLotoLocked = _pendingUnitAction?.TargetLoto;
        if (!pendingLotoLocked.HasValue
            && _session.ActionButtons.TryGetPendingByMutex($"{unit.TurbineId.ToUpperInvariant()}:LOTO", out var lotoAct)
            && lotoAct is not null)
        {
            pendingLotoLocked = lotoAct.CommandType == CommandType.ENGAGE_TURBINE_LOTO;
        }

        var eval = TurbineSupervisoryEligibility.Evaluate(
            unit,
            snapshot.WorkEmergency.ActiveConstructionProject,
            pendingDeratePct: _pendingUnitAction?.TargetDeratePct,
            pendingLotoLocked: pendingLotoLocked,
            pendingEmergencyStop: _pendingUnitAction?.IsEmergencyStop == true,
            stationAuxDeEnergized: snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED);
        _lastEval = eval;
        bool isLoto = eval.IsLotoLocked;
        bool isLotoTransitioning = pendingLotoLocked.HasValue && pendingLotoLocked.Value != isLoto;
        bool isUnitNonCommandable = IsUnitNonCommandableForRemote(unit) || eval.IsUnderConstruction || snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        UpdateFleetAutomationState(unit, snapshot.TurbineFleet.SafeFleetAutomation, isUnitNonCommandable);
        bool progRemoteLocked = ShowRemoteLockoutScrim;
        string progRemoteTip = RemoteLockoutToolTip;

        string displaySuffix = string.IsNullOrWhiteSpace(shownCustomName) ? modelDisplayName : shownCustomName!;
        WindowTitle = $"WindPark SCADA - Turbine {unit.TurbineId} ({displaySuffix}) Detail Console";
        HeaderPrefix = $"TURBINE {unit.TurbineId.ToUpperInvariant()} // ";
        CustomNameDisplay = displaySuffix;
        HeaderTitle = $"{HeaderPrefix}{displaySuffix}";
        ModelIdentityBadge = $"{modelDisplayName} • {archLabel} • {unit.FeederId}";
        HeaderSubtitle = $"{modelDisplayName} • {archLabel} • Feeder {unit.FeederId} • Rotor {unit.RotorDiameterM:F0} m • Rated {unit.RatedPowerMw:F2} MW";

        string exposureShort = unit.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => "LEAD",
            WindExposureTier.MID_ARRAY => "MID",
            _ => "TRAIL"
        };
        KpiActivePowerDisplay = $"{unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F2} MW";
        KpiReactivePowerDisplay = $"PF {tel.PowerFactor:F2} • {unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr";
        KpiLocalWindDisplay = $"{localWindMps:F1} m/s ({exposureShort} -{wakePct:F0}%)";
        KpiRotorPitchDisplay = $"{tel.RotorRpm:F1} RPM • {tel.PitchAngleDeg:F1}°";
        KpiHealthDisplay = $"{unit.OverallHealthPct:F1}%";
        if (!unit.PlcHeartbeatOk)
        {
            KpiInterlockPlcDisplay = "PLC COMMS LOSS";
            KpiInterlockPlcBrush = CriticalBrush;
        }
        else if (isLoto)
        {
            KpiInterlockPlcDisplay = "LOTO LOCKED • OPEN";
            KpiInterlockPlcBrush = LotoBorderBrush;
        }
        else if (!unit.BreakerClosed)
        {
            KpiInterlockPlcDisplay = "BRK OPEN • PLC OK";
            KpiInterlockPlcBrush = WarningBrush;
        }
        else
        {
            KpiInterlockPlcDisplay = "BRK CLOSED • PLC OK";
            KpiInterlockPlcBrush = NominalBrush;
        }
        KpiServiceComplianceDisplay = $"Svc D{unit.LastServiceDay} • Comp D{unit.NextComplianceDueDay}";

        // Persistent Right Status Readout Rail (BL-138 3C — strictly neutral tabular telemetry)
        RailActivePowerText = $"{unit.ActivePowerMw:F2} MW";
        double activePct = unit.RatedPowerMw > 0.01
            ? Math.Clamp((unit.ActivePowerMw / unit.RatedPowerMw) * 100.0, 0.0, 100.0)
            : 0.0;
        RailActivePowerPct = activePct;
        RailActivePowerPctText = $"{Math.Round(activePct):F0}% rated";
        RailRatedPowerText = $"Max {unit.RatedPowerMw:F2} MW";
        RailReactiveText = $"{unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr";
        RailPowerFactorText = $"{tel.PowerFactor:F3}";
        RailBreakerText = isLoto ? "LOTO LOCKED" : (unit.BreakerClosed ? "CLOSED" : "OPEN");

        if (snapshot.SystemHealth.Count > 0)
        {
            string[] ctrlKeys = ["drivetrain", "rotor", "generator", "brake", "yaw", "seal", "converter", "cms"];
            int onlineCtrls = 0;
            foreach (string ck in ctrlKeys)
            {
                var cDef = ControllerModuleCatalog.ResolveForTurbineComponent(unit.TurbineId, ck, unit.Archetype);
                var cHealth = ScadaSensorStatusBuilder.ResolveControllerHealth(snapshot, cDef);
                if (cHealth is not SupervisionHealthState.WATCHDOG_FAULT and not SupervisionHealthState.COMMS_LOSS)
                {
                    onlineCtrls++;
                }
            }
            RailPlcCountText = $"{onlineCtrls}/{ctrlKeys.Length} OK";
        }
        else
        {
            RailPlcCountText = unit.PlcHeartbeatOk ? "ONLINE" : "COMMS LOSS";
        }

        RailLocalWindText = $"{localWindMps:F1} m/s";
        RailWindDirText = $"Dir {snapshot.WeatherSite.WindDirectionDeg:F0}°";
        RailWakeText = $"Wake -{wakePct:F1}%";
        RailRotorRpmText = $"{tel.RotorRpm:F1} RPM";
        RailBladePitchText = $"{tel.PitchAngleDeg:F1}°";

        RailYawErrorText = $"{tel.YawErrorDeg:+0.0;-0.0;0.0}°";
        RailYawAzimuthText = $"Az {tel.YawAngleDeg:F0}°";
        RailYawTwistText = $"Twist {tel.CableTwistTurns:+0.00;-0.00;0.00}t";
        double yawErrBarWidth = Math.Min(50.0, (Math.Abs(tel.YawErrorDeg) / 90.0) * 50.0);
        RailYawErrorBarWidth = yawErrBarWidth;
        RailYawErrorBarLeft = tel.YawErrorDeg < 0.0 ? (50.0 - yawErrBarWidth) : 50.0;
        RailYawBrakePadText = $"{tel.YawBrakePadDepthMm:F1} mm";
        RailYawBrakePadPct = Math.Clamp((tel.YawBrakePadDepthMm / TurbineSensorDescriptors.YawBrakePadNominalDepthMm) * 100.0, 0.0, 100.0);
        RailYawMotorTempText = $"{tel.YawMotorTempC:F1} °C";
        RailYawMotorTempPct = Math.Clamp((tel.YawMotorTempC / 120.0) * 100.0, 0.0, 100.0);
        RailYawSystemStateText = (isLoto || unit.EmergencyStopLockout || unit.CatastrophicFailure)
            ? "Locked"
            : (unit.TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING || unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST
                ? "Untwist"
                : (unit.YawMotorFailed || unit.YawMotorThermalLockout
                    ? "Thermal Hold"
                    : (unit.ParkedByOperator && unit.TransitionPhase == TurbineTransitionPhase.NONE
                        ? "Parked"
                        : (unit.TransitionPhase == TurbineTransitionPhase.STARTING_YAW_ALIGNMENT || Math.Abs(tel.YawErrorDeg) > 7.0
                            ? "Moving"
                            : "Holding"))));

        RailDrivetrainTempLabel = isDirectDrive ? "Gen Stator" : "Drivetrain";
        RailDrivetrainTempText = isDirectDrive ? $"{tel.StatorWindingTempC:F1} °C" : $"{tel.GearboxOilTempC:F1} °C";
        RailConverterTempText = $"{tel.ConverterTempC:F1} °C";

        RailLastServiceText = $"Day {unit.LastServiceDay}";
        int compRem = unit.NextComplianceDueDay - currentDay;
        RailComplianceDueText = $"Day {unit.NextComplianceDueDay} ({(compRem < 0 ? $"Overdue {-compRem}d" : $"{compRem}d")})";
        int yawDueDay = Math.Max(1, tel.YawBrakeLastServicedDay) + 180;
        int yawRem = yawDueDay - currentDay;
        RailYawBrakeDueText = $"Day {yawDueDay} ({(yawRem < 0 ? $"Overdue {-yawRem}d" : $"{yawRem}d")})";

        // Bidirectional _Settings menu IsChecked sync flags
        var envOv = unit.SafeEnvironmentalOverrides;
        IsEnvInheritSelected = envOv.InheritFleet;
        IsEnvNightLowNoiseSelected = envOv.NightLowNoiseEnabled;
        IsEnvShadowSelected = envOv.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_ON;
        IsEnvBatSelected = envOv.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_ON;
        IsBladeHeaterAutoSelected = modelCaps.HasBladeHeaterSystem && unit.BladeHeaterMode == BladeHeaterMode.AUTO;
        IsBladeHeaterForceOnSelected = modelCaps.HasBladeHeaterSystem && unit.BladeHeaterMode == BladeHeaterMode.MANUAL_ON;
        IsBladeHeaterOffSelected = modelCaps.HasBladeHeaterSystem && unit.BladeHeaterMode == BladeHeaterMode.OFF;
        IsHvacFreshSelected = unit.HvacRecirculationMode == HvacRecirculationMode.FRESH_AIR;
        IsHvacRecircSelected = unit.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC;
        IsHvacCoolingAutoSelected = modelCaps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && unit.HvacCoolingMode == HvacCoolingMode.AUTO;
        IsHvacCoolingEcoSelected = modelCaps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && unit.HvacCoolingMode == HvacCoolingMode.ECO_OFF;
        IsReactiveUnitySelected = unit.ReactivePowerMode == ReactivePowerMode.UNITY_PF;
        IsReactiveAutoQSelected = unit.ReactivePowerMode == ReactivePowerMode.AUTO_VOLTAGE_Q;
        IsReactiveManualSelected = unit.ReactivePowerMode == ReactivePowerMode.MANUAL_MVAR;
        IsReactiveStatcomSelected = unit.ReactivePowerMode == ReactivePowerMode.STOPPED_ROTOR_STATCOM;
        IsHighWindStdSelected = unit.HighWindOperationMode == HighWindOperationMode.STANDARD_CUTOUT;
        IsHighWindHwrtSelected = modelCaps.HighWindRideThroughSupported && unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH;
        IsWakeSteerMinus10Selected = Math.Abs(unit.WakeSteeringOffsetDeg - (-10.0)) < 1.0;
        IsWakeSteerZeroSelected = Math.Abs(unit.WakeSteeringOffsetDeg) < 1.0;
        IsWakeSteerPlus10Selected = Math.Abs(unit.WakeSteeringOffsetDeg - 10.0) < 1.0;

        CurveLocalWindMps = localWindMps;
        CurveActivePowerMw = unit.ActivePowerMw;
        CurveRatedPowerMw = unit.RatedPowerMw;
        CurveDerateCapPct = unit.DerateCapPct;
        CurveThermalDerateActive = unit.ThermalDerateActive;
        CurveOperatingDotBrush = isLoto
            ? LotoBorderBrush
            : (unit.OperationalState is TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.HIGH_WIND_WARN ? CriticalBrush
                : (unit.ThermalDerateActive ? WarningBrush
                    : (unit.OperationalState is TurbineOperationalState.STANDBY or TurbineOperationalState.PITCH_TO_FEATHER ? InfoBrush : NominalBrush)));

        double expectedCurveMw = modelPreset is not null
            ? modelPreset.InterpolatePowerMw(localWindMps)
            : (localWindMps < 3.0 || localWindMps >= 25.0 ? 0.0 : unit.RatedPowerMw * Math.Clamp((localWindMps - 3.0) / 8.5, 0.0, 1.0));
        double deltaMw = unit.ActivePowerMw - expectedCurveMw;
        CurveExpectedPowerDisplay = $"Actual: {unit.ActivePowerMw:F2} MW  •  OEM Curve @ {localWindMps:F1} m/s: {expectedCurveMw:F2} MW  ({deltaMw:+0.00;-0.00;0.00} MW)";
        double cutInDisplay = modelPreset?.CutInWindSpeedMps ?? 3.0;
        double ratedWDisplay = modelPreset?.RatedWindSpeedMps ?? 11.5;
        double cutOutDisplay = modelPreset?.CutOutWindSpeedMps ?? 25.0;
        double reCutDisplay = modelPreset?.ReCutInWindSpeedMps ?? 20.0;
        CurveEnvelopeSummary = $"Envelope: Cut-In {cutInDisplay:F1} m/s • Rated {ratedWDisplay:F1} m/s • Re-Cut-In {reCutDisplay:F1} m/s • Cut-Out {cutOutDisplay:F1} m/s  |  Cap {unit.DerateCapPct:F0}%";
        SupportsHwrt = modelCaps.HighWindRideThroughSupported;
        bool hwrtModeSelected = unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH && modelCaps.HighWindRideThroughSupported;
        CurveHwrtRampStartMps = hwrtModeSelected ? modelCaps.HwrtRampStartMps : null;
        CurveHwrtFinalCutOutMps = hwrtModeSelected ? modelCaps.HwrtFinalCutOutMps : null;
        if (_pendingHighWindMode.HasValue && (unit.HighWindOperationMode == _pendingHighWindMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:HIGH_WIND", out _)))
        {
            _pendingHighWindMode = null;
        }
        var shownHwMode = _pendingHighWindMode ?? unit.HighWindOperationMode;
        HighWindStdActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:HIGH_WIND:STANDARD_CUTOUT", _turbineId, unit.HighWindOperationMode == HighWindOperationMode.STANDARD_CUTOUT && !_pendingHighWindMode.HasValue);
        HighWindHwrtActionState = modelCaps.HighWindRideThroughSupported
            ? _session.ResolveStateful("ACTION_BTN:TURBINE:HIGH_WIND:HIGH_WIND_RIDE_THROUGH", _turbineId, unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH && !_pendingHighWindMode.HasValue)
            : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(HighWindStdActionState));
        OnPropertyChanged(nameof(HighWindHwrtActionState));


        // Unified BL-145 subsystem control eligibility & disabled tooltips
        CanChangePitchProfile = eval.CanChangePitchProfile && !progRemoteLocked;
        PitchProfileToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanChangePitchProfile
                ? "Select blade pitch and feathering profile for this turbine."
                : eval.PitchProfileDisabledReason);
        CanChangeYawOffset = eval.CanChangeYawOffset;
        YawOffsetToolTip = eval.CanChangeYawOffset
            ? "Adjust nacelle yaw wake-steering offset relative to wind direction (-15 to +15 degrees)."
            : eval.YawOffsetDisabledReason;
        CanYawUntwist = eval.CanYawUntwist;
        YawUntwistToolTip = eval.CanYawUntwist
            ? "Run proactive down-tower cable untwist cycle."
            : eval.YawUntwistDisabledReason;
        CanSetHighWindStd = eval.CanChangeHighWindMode && !progRemoteLocked;
        CanSetHighWindHwrt = eval.CanChangeHighWindMode && !progRemoteLocked && modelCaps.HighWindRideThroughSupported;
        HighWindStdToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanChangeHighWindMode
                ? $"Cut out at nominal high-wind threshold ({cutOutDisplay:F0} m/s)."
                : eval.HighWindModeDisabledReason);
        HwrtDisabledToolTip = progRemoteLocked ? progRemoteTip
            : (!eval.CanChangeHighWindMode
                ? eval.HighWindModeDisabledReason
                : (modelCaps.HighWindRideThroughSupported
                    ? $"Enable progressive High-Wind Ride-Through ({modelCaps.HwrtRampStartMps:F0}–{modelCaps.HwrtFinalCutOutMps:F0} m/s taper; 1.35x storm fatigue)."
                    : $"High-Wind Ride-Through hardware unsupported on {modelDisplayName} (standard cut-out at {cutOutDisplay:F0} m/s, re-cut-in at {reCutDisplay:F0} m/s)."));
        string latchTxt = unit.HighWindCutOutLatched ? $"  •  HYSTERESIS LATCHED (awaits <= {reCutDisplay:F0} m/s)" : string.Empty;
        string activeHwrtTxt = unit.HwrtActive ? "  •  HWRT TAPERING ACTIVE" : string.Empty;
        HighWindStatusText = $"Mode: {(hwrtModeSelected ? $"Ride-Through ({modelCaps.HwrtRampStartMps:F0}–{modelCaps.HwrtFinalCutOutMps:F0} m/s)" : $"Standard Cut-Out ({cutOutDisplay:F0} m/s)")}  •  Re-Cut-In: {reCutDisplay:F0} m/s{activeHwrtTxt}{latchTxt}";
        HighWindStatusBrush = unit.HighWindCutOutLatched ? CriticalBrush : (unit.HwrtActive ? InfoBrush : NominalBrush);

        // BL-072: Reactive Power & WindFREE™ Stopped-Rotor STATCOM status & buttons
        SupportsOnlineReactive = modelCaps.ReactivePowerCapability != ReactivePowerCapability.NONE;
        SupportsStoppedRotorStatcom = modelCaps.ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM;
        if (_pendingReactiveMode.HasValue && (unit.ReactivePowerMode == _pendingReactiveMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:REACTIVE", out _)))
        {
            _pendingReactiveMode = null;
        }
        var shownQMode = _pendingReactiveMode ?? unit.ReactivePowerMode;
        ReactiveUnityActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:UNITY_PF", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.UNITY_PF && !_pendingReactiveMode.HasValue);
        ReactiveAutoQActionState = SupportsOnlineReactive ? _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:AUTO_VOLTAGE_Q", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.AUTO_VOLTAGE_Q && !_pendingReactiveMode.HasValue) : ActionButtonLifecycleState.IDLE;
        ReactiveManualActionState = SupportsOnlineReactive ? _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:MANUAL_MVAR", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.MANUAL_MVAR && !_pendingReactiveMode.HasValue) : ActionButtonLifecycleState.IDLE;
        ReactiveStatcomActionState = SupportsStoppedRotorStatcom ? _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:STOPPED_ROTOR_STATCOM", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.STOPPED_ROTOR_STATCOM && !_pendingReactiveMode.HasValue) : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(ReactiveUnityActionState));
        OnPropertyChanged(nameof(ReactiveAutoQActionState));
        OnPropertyChanged(nameof(ReactiveManualActionState));
        OnPropertyChanged(nameof(ReactiveStatcomActionState));


        CanSetReactiveUnity = eval.CanChangeReactiveMode;
        CanSetReactiveOnline = eval.CanChangeReactiveMode && SupportsOnlineReactive;
        CanSetReactiveStatcom = eval.CanChangeReactiveMode && SupportsStoppedRotorStatcom;
        ReactiveUnityToolTip = eval.CanChangeReactiveMode
            ? "Operate at unity power factor (0 MVAr)."
            : eval.ReactiveModeDisabledReason;
        ReactiveToolTip = !eval.CanChangeReactiveMode
            ? eval.ReactiveModeDisabledReason
            : (SupportsOnlineReactive
                ? $"Converter reactive capability ±{modelCaps.MaxReactiveMvar:F1} MVAr while synchronized."
                : $"Not equipped on {modelDisplayName} (fixed unity power factor, 0 MVAr).");
        StatcomToolTip = !eval.CanChangeReactiveMode
            ? eval.ReactiveModeDisabledReason
            : (SupportsStoppedRotorStatcom
                ? $"WindFREE™ Stopped-Rotor STATCOM: supply up to ±{modelCaps.MaxReactiveMvar:F1} MVAr even during calm wind lulls or storm cut-outs to earn ancillary revenue and stabilize 138 kV POI voltage."
                : $"Stopped-Rotor STATCOM unsupported on {modelDisplayName} (requires full-converter or WindFREE-capable OEM model).");
        CanControlBladeHeaters = eval.CanControlThermalAux && HasBladeHeaterHardware;
        CanControlIntakeDamper = eval.CanControlThermalAux && SupportsIntakeDamper;
        CanControlActiveChiller = eval.CanControlThermalAux && HasActiveHvacHardware;
        BladeHeaterControlToolTip = !eval.CanControlThermalAux ? eval.ThermalAuxDisabledReason : BladeHeaterHardwareNote;
        IntakeDamperControlToolTip = !eval.CanControlThermalAux ? eval.ThermalAuxDisabledReason : NacelleCoolingHardwareNote;
        ActiveChillerControlToolTip = !eval.CanControlThermalAux ? eval.ThermalAuxDisabledReason : NacelleCoolingHardwareNote;
        CanChangeEnvOverrides = eval.CanChangeEnvOverrides && !progRemoteLocked;
        CanChangeEnvCustomOverrides = eval.CanChangeEnvOverrides && !progRemoteLocked && !unit.SafeEnvironmentalOverrides.InheritFleet;
        CanChangeShadowOverrides = eval.CanChangeEnvOverrides && !unit.SafeEnvironmentalOverrides.InheritFleet;
        EnvOverridesToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanChangeEnvOverrides
                ? "Update per-unit environmental and acoustic compliance overrides."
                : eval.EnvOverridesDisabledReason);
        ShadowOverridesToolTip = eval.CanChangeEnvOverrides
            ? (unit.SafeEnvironmentalOverrides.InheritFleet
                ? "Switch off Inherit Fleet to configure per-unit shadow flicker override."
                : "Update per-unit shadow flicker compliance override.")
            : eval.EnvOverridesDisabledReason;
        bool statcomActiveNow = unit.ActivePowerMw <= 0.01 && Math.Abs(unit.ReactivePowerMvar) >= 0.05;
        string poiVStr = $"POI {snapshot.PlantBessGrid.PoiVoltagePu:F3} p.u. (Req {snapshot.PlantBessGrid.PoiReactiveTargetMvar:+0.0;-0.0;0.0} MVAr)";
        ReactiveStatusText = $"Mode: {shownQMode}  •  Live Q: {unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr (Cap ±{modelCaps.MaxReactiveMvar:F1})  •  {poiVStr}{(statcomActiveNow ? "  •  WindFREE™ ACTIVE" : string.Empty)}";
        ReactiveStatusBrush = statcomActiveNow ? InfoBrush : (Math.Abs(snapshot.PlantBessGrid.PoiVoltagePu - 1.0) >= 0.05 ? WarningBrush : NominalBrush);
        OverviewModesSummary = $"Pitch: {PitchAlgorithmCatalog.Get(unit.PitchAlgorithm).DisplayName}  •  Yaw Offset: {unit.WakeSteeringOffsetDeg:+0;-0;0}°  •  Heaters: {unit.BladeHeaterMode}  •  HVAC: {unit.HvacRecirculationMode}";
        StateLabel = isLotoTransitioning
            ? (pendingLotoLocked!.Value ? "LOCKING LOTO" : "REMOVING LOTO")
            : (isLoto
                ? "LOTO (LOCKED OUT)"
                : unit.TransitionPhase switch
            {
                TurbineTransitionPhase.SPINNING_DOWN_PITCH => unit.SpinDownEmergencyBraking ? "EMERG SPIN-DOWN" : (unit.YawUntwistAfterSpinDown ? "YAW UNTWIST (PARK)" : "SPINNING DOWN (PITCH)"),
                TurbineTransitionPhase.SPINNING_DOWN_BREAKER => unit.YawUntwistAfterSpinDown ? "YAW UNTWIST (BRK)" : "BREAKER TRIPPING",
                TurbineTransitionPhase.SPINNING_DOWN_BRAKE => unit.YawUntwistAfterSpinDown ? "YAW UNTWIST (BRAKE)" : "ENGAGING BRAKE",
                TurbineTransitionPhase.STARTING_YAW_ALIGNMENT => "ALIGNING YAW",
                TurbineTransitionPhase.STARTING_BRAKE_RELEASE => "RELEASING BRAKE",
                TurbineTransitionPhase.STARTING_GRID_SYNC => "SYNCHRONIZING GRID",
                TurbineTransitionPhase.PLC_REBOOTING => "PLC REBOOTING",
                TurbineTransitionPhase.EMERGENCY_SYS_ARMING => "ARMING INTERLOCKS",
                TurbineTransitionPhase.YAW_UNTWISTING => "YAW UNTWIST",
                _ => _pendingUnitAction is not null
                    ? _pendingUnitAction.BadgeText
                    : (unit.IsYawUntwistSequenceActive
                        ? "YAW UNTWIST"
                        : TurbineStatusFormatter.GetUnitStateLabel(unit))
            });
        StateBrush = isLoto
            ? LotoBorderBrush
            : (unit.TransitionPhase != TurbineTransitionPhase.NONE
                ? (unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING ? CriticalBrush : NominalBrush)
                : (_pendingUnitAction is not null
                    ? (_pendingUnitAction.IsEmergencyStop ? CriticalBrush : NominalBrush)
                    : ScadaMainViewModel.GetUnitStateBrush(unit)));
        HeaderBackgroundBrush = isLoto ? LotoSurfaceBgBrush : DefaultCardBgBrush;
        HeaderBorderBrush = isLoto ? LotoBorderBrush : NeutralBorderBrush;

        bool isParkPending = _pendingUnitAction?.ActionType == CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK;
        bool isRestartPending = _pendingUnitAction?.ActionType == CommandType.COMMAND_TURBINE_RESTART;
        bool isRebootPending = _pendingUnitAction?.ActionType == CommandType.REBOOT_TURBINE_CONTROLLER;
        bool isLotoPendingOn = pendingLotoLocked == true && !isLoto;
        bool isLotoPendingOff = pendingLotoLocked == false && isLoto;
        bool lotoPending = isLotoPendingOn || isLotoPendingOff;

        bool isParkedSelected = eval.IsParkedSelected && !isRestartPending && !isRebootPending && !lotoPending;
        bool isRunningSelected = eval.IsRunningSelected && !isParkPending && !isRebootPending && !lotoPending;
        bool isLotoOnSelected = eval.IsLotoOnSelected && !isLotoPendingOff;
        bool isLotoOffSelected = eval.IsLotoOffSelected && !isLotoPendingOn;

        bool boostHealthOk = unit.OverallHealthPct >= 75.0
            && !unit.ThermalDerateActive
            && tel.GearboxOilLevelPct > TurbineSensorDescriptors.OilLevelWarningPct
            && tel.GearboxVibrationMmS < TurbineSensorDescriptors.DrivetrainVibWarningMmS;
        CanDerate50 = !progRemoteLocked && eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMinPct <= 50.0;
        CanDerate70 = !progRemoteLocked && eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMinPct <= 70.0;
        CanDerate85 = !progRemoteLocked && eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMinPct <= 85.0;
        CanFull100 = !progRemoteLocked && eval.CanSelectDerateChoice;
        CanBoost105 = !progRemoteLocked && eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMaxBoostPct >= 105.0 && boostHealthOk;
        CanBoost110 = !progRemoteLocked && eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMaxBoostPct >= 110.0 && boostHealthOk;

        Derate50ToolTip = progRemoteLocked ? progRemoteTip
            : (!eval.CanSelectDerateChoice ? eval.Derate70DisabledReason
                : (modelCaps.FlexibleRatingMinPct > 50.0 ? $"Unsupported on {modelDisplayName} (min flexible rating: {modelCaps.FlexibleRatingMinPct:F0}%)." : $"Load-shed {unit.TurbineId} to 50% ({unit.RatedPowerMw * 0.50:F2} MW) for minimum wear."));
        Derate85ToolTip = progRemoteLocked ? progRemoteTip
            : (!eval.CanSelectDerateChoice ? eval.Derate70DisabledReason
                : $"Load-optimise {unit.TurbineId} at 85% ({unit.RatedPowerMw * 0.85:F2} MW) to reduce thermal & bearing fatigue.");
        Boost105ToolTip = progRemoteLocked ? progRemoteTip
            : (!eval.CanSelectDerateChoice ? eval.Full100DisabledReason
                : (modelCaps.FlexibleRatingMaxBoostPct < 105.0 ? $"Power Boost unsupported on {modelDisplayName} (max rating: {modelCaps.FlexibleRatingMaxBoostPct:F0}%)."
                    : (!boostHealthOk ? "Power Boost locked: requires >= 75% unit health, nominal thermal/oil, and < 2.8 mm/s vibration."
                        : $"Engage Power Optimised Boost 105% ({unit.RatedPowerMw * 1.05:F2} MW). Trade-off: ~1.35x wear & +4.3°C thermal load.")));
        Boost110ToolTip = progRemoteLocked ? progRemoteTip
            : (!eval.CanSelectDerateChoice ? eval.Full100DisabledReason
                : (modelCaps.FlexibleRatingMaxBoostPct < 110.0 ? $"110% Max Boost unsupported on {modelDisplayName} (max rating: {modelCaps.FlexibleRatingMaxBoostPct:F0}%)."
                    : (!boostHealthOk ? "Power Boost locked: requires >= 75% unit health, nominal thermal/oil, and < 2.8 mm/s vibration."
                        : $"Engage Max Power Boost 110% ({unit.RatedPowerMw * 1.10:F2} MW). Trade-off: ~1.75x wear & +8.5°C thermal load.")));

        double projectedCapMw = unit.RatedPowerMw * (unit.DerateCapPct / 100.0);
        string boostNote = unit.DerateCapPct > 100.1
            ? $"  •  POWER BOOST ACTIVE (+{unit.DerateCapPct - 100.0:F0}%: elevated thermal & bearing wear)"
            : (unit.BoostAutoBackoffActive ? "  •  AUTO-BACKED OFF TO 100% (Protection Interlock)" : string.Empty);
        PowerRatingSummaryText = $"Active Rating: {unit.DerateCapPct:F0}% ({projectedCapMw:F2} MW)  •  Model Envelope: {modelCaps.FlexibleRatingMinPct:F0}%..{modelCaps.FlexibleRatingMaxBoostPct:F0}%{boostNote}";
        CanPark = !progRemoteLocked && ((!isParkPending && !isRestartPending && eval.CanPark) || isParkedSelected);
        CanRestart = !progRemoteLocked && ((!isRestartPending && !isParkPending && eval.CanRestart) || isRunningSelected);
        CanEngageLoto = !lotoPending && (eval.CanEngageLoto || isLotoOnSelected);
        CanRemoveLoto = !lotoPending && (eval.CanRemoveLoto || isLotoOffSelected);
        CanRebootPlc = !isRebootPending && eval.CanRebootPlc;
        CanUnitEmergencyStop = eval.CanEmergencyStop;

        Derate70ToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanDerate70
                ? $"Cap {unit.TurbineId} output at 70% rated power."
                : (eval.IsDerate70Selected ? $"Active setting: {unit.TurbineId} is capped at 70% rated output." : eval.Derate70DisabledReason));
        Full100ToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanFull100
                ? $"Restore {unit.TurbineId} rated power limit to 100%."
                : (eval.IsFull100Selected ? $"Active setting: {unit.TurbineId} is set to 100% rated output." : eval.Full100DisabledReason));
        ParkToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanPark
                ? $"Command aerodynamic pitch-to-feather spin-down and park on {unit.TurbineId}."
                : (isParkedSelected ? $"Active state: {unit.TurbineId} is spun down and parked." : eval.ParkDisabledReason));
        RestartToolTip = progRemoteLocked ? progRemoteTip
            : (eval.CanRestart
                ? $"Clear park state and resume staged spin-up and grid resync on {unit.TurbineId}."
                : (isRunningSelected ? $"Active state: {unit.TurbineId} is online and running." : eval.RestartDisabledReason));
        EngageLotoToolTip = isLotoPendingOn
            ? "LOTO ON transition pending PLC confirmation."
            : (eval.CanEngageLoto
                ? $"Engage LOTO isolation on parked {unit.TurbineId}."
                : (isLotoOnSelected ? $"Active state: LOTO isolation is engaged on {unit.TurbineId}." : eval.EngageLotoDisabledReason));
        RemoveLotoToolTip = isLotoPendingOff
            ? "LOTO OFF transition pending PLC confirmation."
            : (eval.CanRemoveLoto
                ? $"Remove LOTO isolation on {unit.TurbineId} (confirmation required)."
                : (isLotoOffSelected ? $"Active state: LOTO isolation is off on {unit.TurbineId}." : eval.RemoveLotoDisabledReason));
        RebootPlcToolTip = eval.CanRebootPlc ? $"Reboot local turbine PLC controller on {unit.TurbineId}." : eval.RebootPlcDisabledReason;
        UnitEmergencyStopToolTip = eval.CanEmergencyStop
            ? $"Engage emergency mechanical holding brake and lock out {unit.TurbineId} (confirmation required)."
            : eval.EmergencyStopDisabledReason;

        if (isLotoTransitioning)
        {
            LotoButtonLabel = pendingLotoLocked!.Value ? "Engaging LOTO..." : "Removing LOTO...";
            CanToggleLoto = false;
            LotoToolTip = "LOTO transition pending PLC confirmation.";
        }
        else
        {
            LotoButtonLabel = isLoto ? "Remove LOTO" : "Engage LOTO";
            CanToggleLoto = eval.CanToggleLoto;
            LotoToolTip = eval.CanToggleLoto
                ? (isLoto ? $"Remove LOTO isolation on {unit.TurbineId} (confirmation required)." : $"Engage LOTO isolation on parked {unit.TurbineId}.")
                : eval.ToggleLotoDisabledReason;
        }

        bool isSysArmReady = unit.EmergencyStopLockout
            && unit.EmergencyInspectionCompleted
            && unit.EmergencyRepairCompleted
            && !unit.CatastrophicFailure
            && !unit.NacelleFireActive;
        bool isSysArmingNow = unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING;
        CanUnitSysArm = isSysArmReady && !isSysArmingNow && !_session.ActionButtons.IsButtonBusy("ACTION_BTN:TURBINE:UNIT_SYS_ARM", _turbineId);
        ShowUnitSysArmButton = (isSysArmReady || isSysArmingNow) ? Visibility.Visible : Visibility.Collapsed;
        ShowUnitEmergencyButton = (isSysArmReady || isSysArmingNow) ? Visibility.Collapsed : Visibility.Visible;
        UnitEmergencyButtonLabel = unit.EmergencyStopLockout ? "LOCKED OUT" : "UNIT EMERGENCY";
        UnitEmergencyActionState = _session.ActionButtons.ResolveState(
            "ACTION_BTN:TURBINE:UNIT_EMERGENCY",
            _turbineId,
            isConfirmedOnSnapshot: false,
            isLockedRed: unit.EmergencyStopLockout);
        UnitSysArmActionState = isSysArmingNow
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ActionButtons.ResolveState("ACTION_BTN:TURBINE:UNIT_SYS_ARM", _turbineId, isConfirmedOnSnapshot: false, isLockedRed: false);
        OnPropertyChanged(nameof(CanUnitSysArm));
        OnPropertyChanged(nameof(ShowUnitSysArmButton));
        OnPropertyChanged(nameof(ShowUnitEmergencyButton));
        OnPropertyChanged(nameof(UnitEmergencyButtonLabel));
        OnPropertyChanged(nameof(UnitEmergencyActionState));
        OnPropertyChanged(nameof(UnitSysArmActionState));
        UnitSysArmCommand.RaiseCanExecuteChanged();

        DerateCommand.RaiseCanExecuteChanged();
        ParkCommand.RaiseCanExecuteChanged();
        ToggleLotoCommand.RaiseCanExecuteChanged();
        EngageLotoCommand.RaiseCanExecuteChanged();
        RemoveLotoCommand.RaiseCanExecuteChanged();
        RestartCommand.RaiseCanExecuteChanged();
        RebootPlcCommand.RaiseCanExecuteChanged();
        UnitEmergencyStopCommand.RaiseCanExecuteChanged();

        int lastMin = Math.Clamp(unit.LastServiceMinuteOfDay, 0, 1439);
        LastOverallServiceDisplay = $"Day {unit.LastServiceDay} {lastMin / 60:D2}:{lastMin % 60:D2} ({Math.Max(0, currentDay - unit.LastServiceDay)}d ago)";

        string lastCompLabel = unit.LastComplianceInspectionDay == 0
            ? "Pre-Commissioning"
            : (unit.LastComplianceInspectionDay < 0
                ? $"{Math.Max(1, currentDay - unit.LastComplianceInspectionDay)}d ago (Pre-Takeover)"
                : $"Day {unit.LastComplianceInspectionDay}");
        string compDueText = unit.NextComplianceDueDay <= 0
            ? $"Overdue {Math.Max(1, currentDay - unit.NextComplianceDueDay)}d"
            : $"Due Day {unit.NextComplianceDueDay}";
        LastComplianceHeaderDisplay = $"{lastCompLabel} • {compDueText}";

        (WindExposureTitle, WindExposureNote, WindExposureBrush) = unit.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => (
                "LEADING EDGE",
                $"Unobstructed free-stream wind ({localWindMps:F1} m/s, wake -{wakePct:F1}%, TI {localTiPct:F0}%). Full upstream aerodynamic loading.",
                WarningBrush),
            WindExposureTier.MID_ARRAY => (
                "MID-ARRAY",
                $"Moderate upstream wake shelter ({localWindMps:F1} m/s, wake -{wakePct:F1}%, TI {localTiPct:F0}%). Balanced array wind inflow.",
                InfoBrush),
            _ => (
                "TRAILING WAKE",
                $"Shielded by upstream rotors ({localWindMps:F1} m/s, wake -{wakePct:F1}%, TI {localTiPct:F0}%). Reduced inflow velocity and higher wake turbulence.",
                NominalBrush)
        };

        // Clear local optimistic pending selection once the engine has either accepted it or finished slewing!
        if (_pendingPitchAlgorithm.HasValue && unit.PitchAlgorithm == _pendingPitchAlgorithm.Value && !unit.TargetPitchAlgorithm.HasValue)
        {
            _pendingPitchAlgorithm = null;
        }
        else if (unit.TargetPitchAlgorithm.HasValue)
        {
            _pendingPitchAlgorithm = unit.TargetPitchAlgorithm.Value;
        }

        // Live Operational Status & Active Command Execution Banner (shared with WP-DETAIL-STATUS-BAR)
        bool isPitchActuatingNow = unit.TargetPitchAlgorithm.HasValue
            || (_pendingPitchAlgorithm.HasValue && _pendingPitchAlgorithm.Value != unit.PitchAlgorithm);
        IsTransitionExecuting = !unit.EmergencyStopLockout
            && !unit.NacelleFireActive
            && (unit.TransitionPhase != TurbineTransitionPhase.NONE
                || (_pendingUnitAction is not null && !_pendingUnitAction.IsEmergencyStop)
                || (!isLoto && (isPitchActuatingNow
                    || unit.TargetDerateCapPct.HasValue
                    || unit.TargetWakeSteeringOffsetDeg.HasValue
                    || unit.IsYawUntwistSequenceActive)));

        if (_pendingUnitAction is not null)
        {
            ActiveCommandBadge = _pendingUnitAction.BadgeText;
            ActiveCommandStatusText = _pendingUnitAction.StatusText;
            ActiveCommandBrush = _pendingUnitAction.IsEmergencyStop ? CriticalBrush : NominalBrush;
            ActiveCommandBadgeBg = _pendingUnitAction.IsEmergencyStop ? CriticalBgBrush : NominalBgBrush;
        }
        else
        {
            var banner = TurbineStatusFormatter.Evaluate(unit, localWindMps, _pendingPitchAlgorithm, snapshot.PlantBessGrid.PlantEmergencyActive);
            if (progRemoteLocked && !unit.ThermalDerateActive && unit.OperationalState is TurbineOperationalState.NOMINAL or TurbineOperationalState.POWER_MAX or TurbineOperationalState.DERATED)
            {
                string extra = unit.SafeEnvironmentalOverrides.NightLowNoiseEnabled ? " • Low-Noise" : string.Empty;
                banner = banner with
                {
                    StatusText = $"Unit online. Running Program: {RunningProgramName} ({unit.DerateCapPct:F0}%{extra})."
                };
            }
            ApplyStatusBanner(banner);
        }

        // Unit Supervisory Controls left status badge
        if (unit.EmergencyStopLockout)
        {
            UnitControlBadgeText = "E-STOP LOCK";
            UnitControlBadgeBrush = CriticalBrush;
            UnitControlBadgeBg = CriticalBgBrush;
        }
        else if (_pendingUnitAction is not null)
        {
            UnitControlBadgeText = _pendingUnitAction.IsEmergencyStop ? "E-STOP ORDERED" : "COMMANDED";
            UnitControlBadgeBrush = _pendingUnitAction.IsEmergencyStop ? CriticalBrush : NominalBrush;
            UnitControlBadgeBg = _pendingUnitAction.IsEmergencyStop ? CriticalBgBrush : NominalBgBrush;
        }
        else if (isLoto)
        {
            UnitControlBadgeText = "LOTO LOCKED";
            UnitControlBadgeBrush = LotoBorderBrush;
            UnitControlBadgeBg = LotoSurfaceBgBrush;
        }
        else if (unit.IsYawUntwistSequenceActive)
        {
            UnitControlBadgeText = "UNTWISTING";
            UnitControlBadgeBrush = NominalBrush;
            UnitControlBadgeBg = NominalBgBrush;
        }
        else if (unit.TransitionPhase != TurbineTransitionPhase.NONE)
        {
            UnitControlBadgeText = "IN TRANSITION";
            UnitControlBadgeBrush = NominalBrush;
            UnitControlBadgeBg = NominalBgBrush;
        }
        else
        {
            UnitControlBadgeText = "READY";
            UnitControlBadgeBrush = NominalBrush;
            UnitControlBadgeBg = NominalBgBrush;
        }
        // Exception-only outer card border for Unit Supervisory Commands
        UnitActionsCardBorderBrush = unit.EmergencyStopLockout
            ? CriticalBrush
            : (isLoto ? LotoBorderBrush : NeutralBorderBrush);
        OnPropertyChanged(nameof(UnitActionsCardBorderBrush));

        if (!eval.CanSelectDerateChoice)
        {
            Derate50ActionState = ActionButtonLifecycleState.IDLE;
            Derate70ActionState = ActionButtonLifecycleState.IDLE;
            Derate85ActionState = ActionButtonLifecycleState.IDLE;
            Derate100ActionState = ActionButtonLifecycleState.IDLE;
            Boost105ActionState = ActionButtonLifecycleState.IDLE;
            Boost110ActionState = ActionButtonLifecycleState.IDLE;
        }
        else
        {
            bool anyDeratePending = _session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:DERATE", out _)
                || unit.TargetDerateCapPct.HasValue;
            Derate50ActionState = ResolveDerateState(50.0, unit, anyDeratePending);
            Derate70ActionState = ResolveDerateState(70.0, unit, anyDeratePending);
            Derate85ActionState = ResolveDerateState(85.0, unit, anyDeratePending);
            Derate100ActionState = ResolveDerateState(100.0, unit, anyDeratePending);
            Boost105ActionState = ResolveDerateState(105.0, unit, anyDeratePending);
            Boost110ActionState = ResolveDerateState(110.0, unit, anyDeratePending);
        }

        ParkActionState = (isParkPending || (isSpinningDown && !isRestartPending))
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", _turbineId, isParkedSelected);
        LotoActionState = lotoPending
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : ActionButtonLifecycleState.IDLE;
        EngageLotoActionState = isLotoPendingOn
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:LOTO:ON", _turbineId, isLotoOnSelected, isLotoStyle: true);
        RemoveLotoActionState = isLotoPendingOff
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:LOTO:OFF", _turbineId, isLotoOffSelected);
        RestartActionState = (isRestartPending || (isStarting && !isParkPending))
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:SPIN_UP_RUN", _turbineId, isRunningSelected);
        RebootPlcActionState = _session.ResolveOneShot("ACTION_BTN:TURBINE:REBOOT_PLC", _turbineId, isRebootPending || isRebootingPlc);
        RoutineComplianceActionState = _session.ResolveOneShot("ACTION_BTN:WORK_ORDER:CREATE", _turbineId, false);
        EmergencySafetyActionState = _session.ResolveOneShot("ACTION_BTN:WORK_ORDER:CREATE", _turbineId, false);

        OnPropertyChanged(nameof(Derate50ActionState));
        OnPropertyChanged(nameof(Derate70ActionState));
        OnPropertyChanged(nameof(Derate85ActionState));
        OnPropertyChanged(nameof(Derate100ActionState));
        OnPropertyChanged(nameof(Boost105ActionState));
        OnPropertyChanged(nameof(Boost110ActionState));
        OnPropertyChanged(nameof(ParkActionState));
        OnPropertyChanged(nameof(LotoActionState));
        OnPropertyChanged(nameof(EngageLotoActionState));
        OnPropertyChanged(nameof(RemoveLotoActionState));
        OnPropertyChanged(nameof(RestartActionState));
        OnPropertyChanged(nameof(RebootPlcActionState));
        OnPropertyChanged(nameof(RoutineComplianceActionState));
        OnPropertyChanged(nameof(EmergencySafetyActionState));

        // Prominent Oil Reservoir Header Card
        OilReservoirTitle = isDirectDrive
            ? "MAIN BEARING LUBRICATION RESERVOIR (DIRECT-DRIVE)"
            : "GEARBOX OIL RESERVOIR & LUBRICATION LOOP";
        OilLevelPct = Math.Clamp(tel.GearboxOilLevelPct, 0.0, 100.0);
        OilLevelText = $"{OilLevelPct:F1}%";

        // Update Prop Feathering & Emergency-Stop / LOTO Lockout controls.
        ControlsUnlocked = !eval.IsHardLocked && !eval.IsLotoLocked && !eval.IsUnderConstruction;
        PitchFeatherAlgorithm displayedAlgo = unit.TargetPitchAlgorithm
            ?? _pendingPitchAlgorithm
            ?? unit.PitchAlgorithm;
        bool isActuating = unit.TargetPitchAlgorithm.HasValue
            || (_pendingPitchAlgorithm.HasValue && _pendingPitchAlgorithm.Value != unit.PitchAlgorithm);

        var algoSpec = PitchAlgorithmCatalog.Get(displayedAlgo);
        _suppressPitchDispatch = true;
        if (_selectedPitchAlgorithm != displayedAlgo)
        {
            _selectedPitchAlgorithm = displayedAlgo;
            OnPropertyChanged(nameof(SelectedPitchAlgorithmSpec));
        }
        _suppressPitchDispatch = false;

        IsFeatheringTransitioning = isActuating && !unit.EmergencyStopLockout && !isLoto;
        if (unit.EmergencyStopLockout)
        {
            FeatherBadgeText = "LOCKED OUT";
            FeatherBrush = CriticalBrush;
            FeatherBadgeBackground = CriticalBgBrush;
            FeatherActuationStatusText = "LOCKED OUT: Controls disabled until inspection and repair complete.";
            FeatherActuationBrush = CriticalBrush;
            string inspState = unit.EmergencyInspectionCompleted ? "DONE" : "REQUIRED";
            string repState = unit.EmergencyRepairCompleted ? "DONE" : "REQUIRED";
            FeatherSummaryText = $"EMERGENCY-STOP CONTROL LOCKOUT ACTIVE | Inspection: {inspState} • Brake/Drivetrain Repair: {repState}.";
        }
        else if (IsFeatheringTransitioning)
        {
            FeatherBadgeText = "SLEWING";
            FeatherBrush = NominalBrush;
            FeatherBadgeBackground = NominalBgBrush;
            string eta = unit.PitchAlgorithmTransitionTicks > 0 ? $" (~{unit.PitchAlgorithmTransitionTicks} min)" : string.Empty;
            FeatherActuationStatusText = $"IMPLEMENTING: {algoSpec.DisplayName}{eta}";
            FeatherActuationBrush = NominalBrush;
            FeatherSummaryText = $"{algoSpec.OperationalSummary}  (Wake Width {algoSpec.WakeWidthScale:F2}x, Depth {algoSpec.WakeDepthScale:F2}x)";
        }
        else
        {
            FeatherBadgeText = algoSpec.ShortBadge;
            (FeatherBrush, FeatherBadgeBackground) = unit.PitchAlgorithm switch
            {
                PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => (WarningBrush, WarningBgBrush),
                PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR or PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED or PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => (InfoBrush, InfoBgBrush),
                _ => (NominalBrush, NominalBgBrush)
            };
            FeatherActuationStatusText = $"ACTIVE: {algoSpec.DisplayName}";
            FeatherActuationBrush = NominalBrush;
            FeatherSummaryText = $"{algoSpec.OperationalSummary}  (Wake Width {algoSpec.WakeWidthScale:F2}x, Depth {algoSpec.WakeDepthScale:F2}x)";
        }
        // Exception-only outer card border for Feathering card
        FeatherCardBorderBrush = unit.EmergencyStopLockout
            ? CriticalBrush
            : (isLoto ? LotoBorderBrush : NeutralBorderBrush);
        OnPropertyChanged(nameof(FeatherCardBorderBrush));

        if (unit.NacelleFireActive)
        {
            OilStatusText = "NACELLE FIRE";
            OilBrush = CriticalBrush;
            OilBadgeBackground = CriticalBgBrush;
            HazardBannerText = "EMERGENCY: NACELLE / GEARBOX FIRE ACTIVE | Unit locked out.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (unit.EmergencyStopLockout)
        {
            OilStatusText = OilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct ? "CRITICAL OIL" : (OilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct ? "LOW OIL" : "NOMINAL");
            OilBrush = OilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct ? CriticalBrush : (OilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct ? WarningBrush : NominalBrush);
            OilBadgeBackground = ResolveBadgeBackground(OilBrush);
            string inspState = unit.EmergencyInspectionCompleted ? "DONE" : "PENDING";
            string repState = unit.EmergencyRepairCompleted ? "DONE" : "PENDING";
            HazardBannerText = (unit.EmergencyInspectionCompleted && unit.EmergencyRepairCompleted)
                ? "EMERGENCY STOP LOCKOUT: Inspection and brake repair complete. SYS ARM required."
                : $"EMERGENCY STOP LOCKOUT ACTIVE | Safety Inspection: {inspState} • Mechanical Brake/Drivetrain Repair: {repState}.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (unit.CatastrophicFailure)
        {
            OilStatusText = "SEIZURE";
            OilBrush = CriticalBrush;
            OilBadgeBackground = CriticalBgBrush;
            HazardBannerText = "EMERGENCY: CATASTROPHIC DRIVETRAIN SEIZURE | Lubrication oil exhausted, unit offline.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (OilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct)
        {
            OilStatusText = "CRITICAL OIL";
            OilBrush = CriticalBrush;
            OilBadgeBackground = CriticalBgBrush;
            HazardBannerText = $"CRITICAL OIL LEVEL ({OilLevelPct:F1}%) | Severe bearing friction and thermal rise active.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (OilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct)
        {
            OilStatusText = "LOW OIL";
            OilBrush = WarningBrush;
            OilBadgeBackground = WarningBgBrush;
            HazardBannerText = $"LOW OIL WARNING ({OilLevelPct:F1}%) | Approaching critical lubrication threshold (15%).";
            HazardBannerVisibility = Visibility.Visible;
        }
        else
        {
            OilStatusText = "NOMINAL";
            OilBrush = NominalBrush;
            OilBadgeBackground = NominalBgBrush;
            HazardBannerText = string.Empty;
            HazardBannerVisibility = Visibility.Collapsed;
        }

        OilSensorSummary =
            $"Sump Temp: {tel.GearboxOilTempC:F1} °C  •  Pressure: {tel.GearboxOilPressureBar:F2} bar  •  CMS Vibration: {tel.GearboxVibrationMmS:F2} mm/s  •  " +
            $"Last Oil Service: {FormatServiceDay(tel.GearboxLastServiceDay, currentDay)}";

        // BL-073: Side-by-side Predictive Drivetrain CMS Diagnostics Strip
        if (modelCaps.HasOilDebrisMonitor)
        {
            CmsOilDebrisDisplay = $"{tel.OilDebrisPpm:F1} ppm";
            CmsOilDebrisBrush = tel.OilDebrisPpm >= TurbineSensorDescriptors.OilDebrisCriticalPpm ? CriticalBrush : (tel.OilDebrisPpm >= TurbineSensorDescriptors.OilDebrisWarningPpm ? WarningBrush : NominalBrush);
        }
        else
        {
            CmsOilDebrisDisplay = isDirectDrive ? "N/A (Direct-Drive)" : "Not Equipped";
            CmsOilDebrisBrush = ScadaThemeManager.CurrentPalette.TextMuted;
        }
        CmsFilterDpDisplay = $"{tel.LubeFilterDeltaPBar:F2} bar";
        CmsFilterDpBrush = tel.LubeFilterDeltaPBar >= TurbineSensorDescriptors.LubeFilterDeltaPCriticalBar ? CriticalBrush : (tel.LubeFilterDeltaPBar >= TurbineSensorDescriptors.LubeFilterDeltaPWarningBar ? WarningBrush : NominalBrush);
        CmsVibrationDisplay = $"{tel.GearboxVibrationMmS:F2} mm/s";
        CmsVibrationBrush = tel.GearboxVibrationMmS >= TurbineSensorDescriptors.DrivetrainVibCriticalMmS ? CriticalBrush : (tel.GearboxVibrationMmS >= TurbineSensorDescriptors.DrivetrainVibWarningMmS ? WarningBrush : NominalBrush);
        if (tel.GearboxVibrationMmS >= TurbineSensorDescriptors.DrivetrainVibCriticalMmS || (modelCaps.HasOilDebrisMonitor && tel.OilDebrisPpm >= TurbineSensorDescriptors.OilDebrisCriticalPpm))
        {
            CmsPredictiveStatusText = "SPALLING CRITICAL: SERVICE DRIVETRAIN";
            CmsPredictiveStatusBrush = CriticalBrush;
        }
        else if (tel.GearboxVibrationMmS >= TurbineSensorDescriptors.DrivetrainVibWarningMmS)
        {
            CmsPredictiveStatusText = "VIBRATION ELEVATED (VIB-201)";
            CmsPredictiveStatusBrush = WarningBrush;
        }
        else if (modelCaps.HasOilDebrisMonitor && tel.OilDebrisPpm >= TurbineSensorDescriptors.OilDebrisWarningPpm)
        {
            CmsPredictiveStatusText = "EARLY DEBRIS (GEAR-205): OIL FLUSH WINDOW";
            CmsPredictiveStatusBrush = WarningBrush;
        }
        else
        {
            CmsPredictiveStatusText = "NOMINAL";
            CmsPredictiveStatusBrush = NominalBrush;
        }

        if (_pendingHeaterMode.HasValue && (unit.BladeHeaterMode == _pendingHeaterMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:BLADE_HEATER", out _)))
        {
            _pendingHeaterMode = null;
        }
        BladeHeaterMode shownHeater = _pendingHeaterMode ?? unit.BladeHeaterMode;
        string heaterStateTxt = _pendingHeaterMode.HasValue
            ? $"SWITCHING → {_pendingHeaterMode.Value}..."
            : (unit.BladeHeaterFaulted
                ? $"FAULTED (HTR-401, 0 kW - Service Required)"
                : $"{unit.BladeHeaterMode} ({(tel.HeatersActive ? $"ON, {unit.BladeHeaterDrawMw * 1000.0:F0} kW" : "OFF, 0 kW")})");
        string heaterRunSuffix = HasBladeHeaterHardware
            ? $"  •  Runtime: {unit.BladeHeaterRuntimeHours:F1} hr  •  Last Check: {FormatServiceDay(unit.BladeHeaterLastCheckedDay, currentDay)}"
            : string.Empty;
        BladeHeaterStatusText = $"Blade Heaters: {heaterStateTxt}  •  Ice: {unit.BladeIceAccumulationPct:F1}%{heaterRunSuffix}";
        BladeHeaterStatusBrush = unit.BladeHeaterFaulted || unit.BladeIceAccumulationPct >= TurbineSensorDescriptors.BladeIceCriticalPct ? CriticalBrush
            : (unit.BladeIceAccumulationPct >= TurbineSensorDescriptors.BladeIceWarningPct ? WarningBrush : (tel.HeatersActive ? InfoBrush : NominalBrush));
        HeaterAutoBorder = shownHeater == BladeHeaterMode.AUTO ? NominalBrush : NeutralBorderBrush;
        HeaterOnBorder = shownHeater == BladeHeaterMode.MANUAL_ON ? NominalBrush : NeutralBorderBrush;
        HeaterOffBorder = shownHeater == BladeHeaterMode.OFF ? NominalBrush : NeutralBorderBrush;
        HeaterAutoActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:BLADE_HEATER:AUTO", _turbineId, unit.BladeHeaterMode == BladeHeaterMode.AUTO && !_pendingHeaterMode.HasValue);
        HeaterOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:BLADE_HEATER:MANUAL_ON", _turbineId, unit.BladeHeaterMode == BladeHeaterMode.MANUAL_ON && !_pendingHeaterMode.HasValue);
        HeaterOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:BLADE_HEATER:OFF", _turbineId, unit.BladeHeaterMode == BladeHeaterMode.OFF && !_pendingHeaterMode.HasValue);
        OnPropertyChanged(nameof(HeaterAutoActionState));
        OnPropertyChanged(nameof(HeaterOnActionState));
        OnPropertyChanged(nameof(HeaterOffActionState));


        if (_pendingHvacMode.HasValue && (unit.HvacRecirculationMode == _pendingHvacMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:HVAC_INTAKE", out _)))
        {
            _pendingHvacMode = null;
        }
        if (_pendingHvacCoolingMode.HasValue && (unit.HvacCoolingMode == _pendingHvacCoolingMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:HVAC_CHILLER", out _)))
        {
            _pendingHvacCoolingMode = null;
        }
        HvacRecirculationMode shownHvac = _pendingHvacMode ?? unit.HvacRecirculationMode;
        string hvacLabel = _pendingHvacMode.HasValue ? $"SWITCHING → {_pendingHvacMode.Value}..." : unit.HvacRecirculationMode.ToString();
        string coolPart = HasActiveHvacHardware
            ? (unit.HvacCoolingFaulted
                ? "  •  Chiller: FAULTED (HVAC-401, +14°C)"
                : $"  •  Active Chiller: {(_pendingHvacCoolingMode.HasValue ? $"SWITCHING → {_pendingHvacCoolingMode.Value}..." : $"{unit.HvacCoolingMode} ({(unit.HvacDrawMw > 0.025 ? $"ON, {unit.HvacDrawMw * 1000.0:F0} kW" : "IDLE, 0 kW")})")} • Runtime: {unit.HvacRuntimeHours:F1} hr")
            : string.Empty;
        string jamPart = unit.HvacDamperJammed ? "  •  DAMPER JAMMED (HVAC-402)" : string.Empty;
        string ambDeratePart = unit.AmbientThermalDeratePct >= 0.5 ? $"  •  OEM Ambient Derate: -{unit.AmbientThermalDeratePct:F1}%" : (unit.ThermalDerateActive ? "  •  THERMAL DERATE" : string.Empty);
        HvacStatusText = $"Intake Damper: {hvacLabel}  •  Filter: {unit.IntakeFilterFoulingPct:F0}% ({tel.IntakeFilterDeltaPPa:F0} Pa){coolPart}{jamPart}{ambDeratePart}";
        HvacStatusBrush = unit.HvacCoolingFaulted || unit.HvacDamperJammed || unit.ThermalDerateActive ? CriticalBrush
            : (unit.IntakeFilterFoulingPct >= 45.0 ? WarningBrush : (shownHvac == HvacRecirculationMode.SMOKE_RECIRC ? InfoBrush : NominalBrush));
        HvacFreshBorder = shownHvac == HvacRecirculationMode.FRESH_AIR ? NominalBrush : NeutralBorderBrush;
        HvacRecircBorder = shownHvac == HvacRecirculationMode.SMOKE_RECIRC ? NominalBrush : NeutralBorderBrush;
        HvacFreshActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_INTAKE:FRESH_AIR", _turbineId, unit.HvacRecirculationMode == HvacRecirculationMode.FRESH_AIR && !_pendingHvacMode.HasValue);
        HvacRecircActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_INTAKE:SMOKE_RECIRC", _turbineId, unit.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC && !_pendingHvacMode.HasValue);
        HvacCoolAutoActionState = HasActiveHvacHardware ? _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_CHILLER:AUTO", _turbineId, unit.HvacCoolingMode == HvacCoolingMode.AUTO && !_pendingHvacCoolingMode.HasValue) : ActionButtonLifecycleState.IDLE;
        HvacCoolEcoOffActionState = HasActiveHvacHardware ? _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_CHILLER:ECO_OFF", _turbineId, unit.HvacCoolingMode == HvacCoolingMode.ECO_OFF && !_pendingHvacCoolingMode.HasValue) : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(HvacFreshActionState));
        OnPropertyChanged(nameof(HvacRecircActionState));
        OnPropertyChanged(nameof(HvacCoolAutoActionState));
        OnPropertyChanged(nameof(HvacCoolEcoOffActionState));

        ApplyPhase4CoolingSnapshot(
            unit,
            modelCaps,
            isDirectDrive,
            snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED,
            eval.IsUnderConstruction);
        ApplyPhase4BearingsSnapshot(unit, isDirectDrive, currentDay);

        if (_pendingYawOffsetDeg.HasValue && ((Math.Abs(unit.WakeSteeringOffsetDeg - _pendingYawOffsetDeg.Value) < 0.2 && !unit.TargetWakeSteeringOffsetDeg.HasValue) || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:WAKE_STEER", out _)))
        {
            _pendingYawOffsetDeg = null;
        }
        double shownYaw = unit.TargetWakeSteeringOffsetDeg ?? _pendingYawOffsetDeg ?? unit.WakeSteeringOffsetDeg;
        bool yawSlewing = unit.TargetWakeSteeringOffsetDeg.HasValue || (_pendingYawOffsetDeg.HasValue && Math.Abs(_pendingYawOffsetDeg.Value - unit.WakeSteeringOffsetDeg) >= 0.2);
        YawM15ActionState = ResolveYawState(-15.0, unit, yawSlewing);
        YawM10ActionState = ResolveYawState(-10.0, unit, yawSlewing);
        YawM5ActionState = ResolveYawState(-5.0, unit, yawSlewing);
        YawZeroActionState = ResolveYawState(0.0, unit, yawSlewing);
        YawP5ActionState = ResolveYawState(5.0, unit, yawSlewing);
        YawP10ActionState = ResolveYawState(10.0, unit, yawSlewing);
        YawP15ActionState = ResolveYawState(15.0, unit, yawSlewing);
        YawUntwistActionState = _session.ResolveOneShot("ACTION_BTN:TURBINE:YAW_UNTWIST", _turbineId, unit.IsYawUntwistSequenceActive);
        OnPropertyChanged(nameof(YawM15ActionState));
        OnPropertyChanged(nameof(YawM10ActionState));
        OnPropertyChanged(nameof(YawM5ActionState));
        OnPropertyChanged(nameof(YawZeroActionState));
        OnPropertyChanged(nameof(YawP5ActionState));
        OnPropertyChanged(nameof(YawP10ActionState));
        OnPropertyChanged(nameof(YawP15ActionState));
        OnPropertyChanged(nameof(YawUntwistActionState));


        string yawSlewNote = yawSlewing
            ? $" (SLEWING → {shownYaw:+0;-0;0}°)"
            : string.Empty;
        string untwistNote = unit.IsYawUntwistSequenceActive
            ? $"  •  UNTWISTING ({Math.Max(1, unit.ActiveYawUntwistTicksRemaining)}m left)"
            : (unit.YawTwistHangFault ? "  •  TWIST HANG FAULT" : string.Empty);
        YawStatusText = $"Yaw Wake Steering: {unit.WakeSteeringOffsetDeg:+0;-0;0}°{yawSlewNote}  •  Cable Twist: {tel.CableTwistTurns:+0.00;-0.00;0.00} turns{untwistNote}";
        YawStatusBrush = unit.YawTwistHangFault || unit.StormBroadsideDamageActive ? CriticalBrush
            : (unit.IsYawUntwistSequenceActive || Math.Abs(tel.CableTwistTurns) >= TurbineSensorDescriptors.YawTwistWarningTurns ? WarningBrush : (Math.Abs(shownYaw) >= 0.5 ? InfoBrush : NominalBrush));

        if (unit.StormBroadsideDamageActive)
        {
            YawBackupBatteryStatusText = "STORM BROADSIDE LOCKOUT (YAW-405): Nacelle yaw drivetrain damaged during high-wind blackout.";
            YawBackupBatteryStatusBrush = CriticalBrush;
        }
        else if (modelCaps.HasYawBackupBattery)
        {
            string auxState = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED ? "BLACKOUT ACTIVE" : "STANDBY / CHARGING";
            YawBackupBatteryStatusText = $"Storm Yaw Backup Battery: {unit.YawBackupBatterySocPct:F0}% SoC ({auxState})  •  Last Tested: {FormatServiceDay(unit.YawBackupBatteryLastTestedDay, currentDay)}";
            YawBackupBatteryStatusBrush = unit.YawBackupBatterySocPct <= TurbineSensorDescriptors.YawBackupBatteryCriticalSocPct ? CriticalBrush
                : (unit.YawBackupBatterySocPct <= TurbineSensorDescriptors.YawBackupBatteryWarningSocPct ? WarningBrush : NominalBrush);
        }
        else
        {
            YawBackupBatteryStatusText = $"Storm Yaw Backup Battery: Not Equipped on {modelDisplayName} (blackout storm yaw relies on BESS / Diesel station aux bus).";
            YawBackupBatteryStatusBrush = ScadaThemeManager.CurrentPalette.TextMuted;
        }

        // 30-Day Routine Compliance & Safety Inspection Card
        bool isEarlyWindow = unit.ComplianceRequestRaisedDay is null && currentDay < unit.NextComplianceDueDay;
        CanOrderEarlyCompliance = isEarlyWindow;
        int daysUntilDue = unit.NextComplianceDueDay - currentDay;
        bool isParked = unit.TransitionPhase == TurbineTransitionPhase.NONE
            && (unit.ParkedByOperator || unit.OperationalState == TurbineOperationalState.PITCH_TO_FEATHER);
        bool clearWx = snapshot.WeatherSite.PrecipitationMmph < 1.0 && snapshot.WeatherSite.FreeStreamWindSpeedMps < 14.0;
        string kindText = unit.PendingComplianceKind switch
        {
            RoutineInspectionKind.SAFETY_INSPECTION => "Safety Inspection",
            RoutineInspectionKind.GROUNDS_INSPECTION => "Grounds Inspection",
            _ => "Compliance Inspection"
        };

        if (unit.ComplianceFineLeviedForCycle)
        {
            ComplianceStatusText = "FINE LEVIED";
            ComplianceBrush = CriticalBrush;
            ComplianceBadgeBackground = CriticalBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  OVERDUE (Raised Day {unit.ComplianceRequestRaisedDay})  •  $15,000 Fine Levied";
            ComplianceGateSummary = "Unit operated past 7-day compliance grace window. Requires parked unit in clear weather with no WARNING/CRITICAL alerts.";
        }
        else if (unit.ComplianceRequestRaisedDay is int raisedDay)
        {
            int deadlineDay = raisedDay + 7;
            int graceRemaining = Math.Max(0, deadlineDay - currentDay);
            ComplianceStatusText = isParked ? "PARKED / READY" : "PARK TO INSPECT";
            ComplianceBrush = isParked ? InfoBrush : WarningBrush;
            ComplianceBadgeBackground = isParked ? InfoBgBrush : WarningBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  Requested: {kindText} (Day {raisedDay})  •  Grace Deadline: Day {deadlineDay} ({graceRemaining}d left)";
            ComplianceGateSummary = isParked
                ? (clearWx
                    ? "Turbine parked in clear weather. Routine inspection queued pending clear WARNING/CRITICAL alert state."
                    : "Turbine parked. Waiting for inclement weather to clear before routine inspection begins.")
                : "Safe & park turbine in clear weather with no WARNING/CRITICAL alerts. No fine if parked before due & kept offline until inspected.";
        }
        else if (daysUntilDue <= 5)
        {
            ComplianceStatusText = "DUE SOON";
            ComplianceBrush = InfoBrush;
            ComplianceBadgeBackground = InfoBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  Next 30-Day Compliance Due: {(unit.NextComplianceDueDay <= 0 ? $"Overdue {Math.Max(1, currentDay - unit.NextComplianceDueDay)}d" : $"Day {unit.NextComplianceDueDay} (in {Math.Max(0, daysUntilDue)}d)")}";
            ComplianceGateSummary = "On-site crew handles routine inspection ($1,800) once due & parked in clear weather, or order early (+20% surcharge).";
        }
        else
        {
            ComplianceStatusText = "COMPLIANT";
            ComplianceBrush = NominalBrush;
            ComplianceBadgeBackground = NominalBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  Next 30-Day Compliance Due: Day {unit.NextComplianceDueDay} (in {daysUntilDue}d)";
            ComplianceGateSummary = "Certified under 30-day routine compliance window. Clear weather & zero WARNING/CRITICAL alerts required during inspection.";
        }
        // Exception-only outer card border for Compliance card: neutral slate unless overdue/fine or warning
        ComplianceCardBorderBrush = (ComplianceBrush == CriticalBrush || ComplianceBrush == WarningBrush)
            ? ComplianceBrush
            : NeutralBorderBrush;
        OnPropertyChanged(nameof(ComplianceCardBorderBrush));

        RoutineOrderButtonText = isEarlyWindow
            ? $"Order Early (${RoutineEarlyCostUsd:N0} +20%)"
            : $"Order Early (Normal Window Active)";

        // Build all 8 tracked PLC / RTU / I/O module rows and sync in place to prevent scroll flicker.
        var nextComponents = new List<TurbineComponentDetailRow>(8);

        // 1. Drivetrain & Lube I/O Module
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "drivetrain",
            subsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            statusLabel: OilStatusText,
            statusBrush: OilBrush,
            sensors: $"Oil Level: {tel.GearboxOilLevelPct:F1}%  |  Sump Temp: {tel.GearboxOilTempC:F1} °C  |  Pressure: {tel.GearboxOilPressureBar:F2} bar  |  Vibration: {tel.GearboxVibrationMmS:F2} mm/s",
            wearPct: tel.GearboxWearPct,
            wearContext: unit.WindExposureTier == WindExposureTier.LEADING_EDGE ? "Leading-Edge Load" : "Standard Load",
            lastServiceDay: tel.GearboxLastServiceDay,
            currentDay: currentDay,
            serviceLabel: unit.CatastrophicFailure || unit.NacelleFireActive ? "Emergency Overhaul" : (OilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct ? "Service Oil Now" : "Service Oil"),
            urgent: unit.CatastrophicFailure || unit.NacelleFireActive || OilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct));

        // 2. Hub Pitch PLC (BL-027: raw LeadingEdgeErosionPct hidden until External Contractor Drone Inspection!)
        double displayedLeePct = unit.InspectedLeadingEdgeErosionPct ?? 0.0;
        var (rotorStatus, rotorBrush) = unit.BladeDelaminationDetected
            ? ("DELAMINATION", CriticalBrush)
            : (unit.InspectedLeadingEdgeErosionPct >= 35.0
                ? ("EROSION WARN", WarningBrush)
                : ("NOMINAL", NominalBrush));
        string leeDisplay = unit.InspectedLeadingEdgeErosionPct.HasValue
            ? $"Last Drone LEE: {unit.InspectedLeadingEdgeErosionPct.Value:F1}% (Day {unit.LastBladeDroneInspectionDay ?? 1}){(unit.LepCoatingActive ? " [LEP]" : "")}"
            : "Blade LEE: Uninspected (Order Drone Survey)";
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "rotor",
            subsystem: WorkOrderSubsystem.ROTOR_BLADES_PITCH,
            statusLabel: rotorStatus,
            statusBrush: rotorBrush,
            sensors: $"Rotor: {tel.RotorRpm:F2} RPM  |  Pitch: {tel.PitchAngleDeg:F1}° (Resv {tel.PitchReservePct:F0}%)  |  Acoustic: {tel.AcousticNoiseDba:F1} dBA  |  {leeDisplay}",
            wearPct: displayedLeePct,
            wearContext: unit.InspectedLeadingEdgeErosionPct.HasValue ? "Drone-Measured LEE" : "Uninspected (Drone Needed)",
            lastServiceDay: tel.RotorLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Service Pitch",
            urgent: unit.BladeDelaminationDetected));

        // 3. Generator & Stator I/O Module
        var (genStatus, genBrush) = tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempCriticalC
            ? ("OVER-TEMP", CriticalBrush)
            : (tel.GeneratorWearPct >= 40.0 ? ("HIGH WEAR", WarningBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "generator",
            subsystem: WorkOrderSubsystem.GENERATOR_STATOR,
            statusLabel: genStatus,
            statusBrush: genBrush,
            sensors: $"Generator: {tel.GeneratorRpm:F0} RPM  |  Stator Temp: {tel.StatorWindingTempC:F1} °C  |  Bearing Temp: {tel.MainBearingTempC:F1} °C  |  Cooling Flow: {tel.CoolingFlowPct:F0}%",
            wearPct: tel.GeneratorWearPct,
            wearContext: "Thermal & Bearing",
            lastServiceDay: tel.GeneratorLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Service Generator",
            urgent: tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempCriticalC));

        // 4. High-Speed Brake Safety I/O
        var (brkStatus, brkBrush) = tel.BrakePadWearPct >= TurbineSensorDescriptors.BrakePadWearWarningPct
            ? ("PADS WORN", WarningBrush)
            : (tel.HoldingBrakeEngaged ? ("ENGAGED", InfoBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "braking",
            subsystem: WorkOrderSubsystem.BRAKING_SPEED,
            statusLabel: brkStatus,
            statusBrush: brkBrush,
            sensors: $"Holding Brake: {(tel.HoldingBrakeEngaged ? "ENGAGED" : "RELEASED")}  |  Disc Temp: {tel.BrakeDiscTempC:F1} °C  |  Pad Wear: {tel.BrakePadWearPct:F1}%",
            wearPct: tel.BrakePadWearPct,
            wearContext: "Friction Pads",
            lastServiceDay: tel.BrakeLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Service Brakes",
            urgent: tel.BrakePadWearPct >= TurbineSensorDescriptors.BrakePadWearCriticalPct));

        // 5. Yaw & Tower Safety PLC
        var (yawStatus, yawBrush) = unit.NacelleFireActive || tel.SmokeDetected
            ? ("FIRE / SMOKE", CriticalBrush)
            : (Math.Abs(tel.CableTwistTurns) >= TurbineSensorDescriptors.YawTwistWarningTurns ? ("CABLE TWIST", WarningBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "yaw",
            subsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
            statusLabel: yawStatus,
            statusBrush: yawBrush,
            sensors: $"Yaw: {tel.YawAngleDeg:F0}° (Err {tel.YawErrorDeg:+0.0;-0.0;0.0}°)  |  Twist: {tel.CableTwistTurns:F2} turns  |  Tower Vib: {tel.TowerVibrationMmS:F2} mm/s  |  Smoke: {(tel.SmokeDetected ? "DETECTED" : "CLEAR")}",
            wearPct: tel.YawWearPct,
            wearContext: "Yaw Ring & Pinions",
            lastServiceDay: tel.YawLastServiceDay,
            currentDay: currentDay,
            serviceLabel: unit.NacelleFireActive ? "Fire / Nacelle Crew" : "Service Yaw",
            urgent: unit.NacelleFireActive || tel.SmokeDetected));

        // 6. Nacelle Enclosure & Env I/O (weather seal integrity is a hidden property uncovered only by inspection!)
        var pacs = unit.SafeSecurityPacs;
        bool pacsCritical = pacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER;
        bool pacsWarning = pacs.SecurityStatus is SecuritySensorStatus.DOOR_HELD_OPEN or SecuritySensorStatus.MOTION_ALERT;
        string pacsBadge = pacs.SecurityStatus switch
        {
            SecuritySensorStatus.ACCESS_GRANTED => "CREW ACCESS",
            SecuritySensorStatus.DOOR_HELD_OPEN => "DOOR HELD OPEN",
            SecuritySensorStatus.DOOR_FORCED => "DOOR FORCED",
            SecuritySensorStatus.TAMPER => "HATCH TAMPER",
            SecuritySensorStatus.MOTION_ALERT => "MOTION ALERT",
            SecuritySensorStatus.COMMS_LOSS => "COMMS LOSS",
            _ => "ARMED"
        };
        bool sealIssueDiscovered = unit.InspectedSealIntegrityPct.HasValue && unit.InspectedSealIntegrityPct.Value < 75.0;
        string structureReading = sealIssueDiscovered
            ? $"Inspection Report: Weather Seal Compromised ({unit.InspectedSealIntegrityPct!.Value:F0}%)"
            : (unit.InspectedSealIntegrityPct.HasValue
                ? "Enclosure Inspection: Passed (No ingress defects)"
                : "Enclosure Status: Nominal (Not recently inspected)");
        var (structureStatus, structureBrush) = pacsCritical
            ? ("SEC BREACH", CriticalBrush)
            : (pacsWarning
                ? ("DOOR / PIR", WarningBrush)
                : (unit.NacelleMoistureAlert
                    ? ("MOISTURE", WarningBrush)
                    : (tel.NacelleAmbientTempC >= TurbineSensorDescriptors.NacelleAmbientTempWarningC ? ("HIGH TEMP", WarningBrush) : (sealIssueDiscovered ? ("DEFECT FOUND", WarningBrush) : ("NOMINAL", NominalBrush)))));
        double displayedStructureWear = sealIssueDiscovered
            ? Math.Clamp(100.0 - unit.InspectedSealIntegrityPct!.Value, 0.0, 100.0)
            : 0.0;
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "seal",
            subsystem: WorkOrderSubsystem.NACELLE_HOUSING_SEAL,
            statusLabel: structureStatus,
            statusBrush: structureBrush,
            sensors: $"{structureReading}  |  Bay Temp: {tel.NacelleAmbientTempC:F1} °C  |  Moisture: {(unit.NacelleMoistureAlert ? "WET ALERT" : "DRY")}  |  PACS (Door/Hatch/PIR): {pacsBadge}",
            wearPct: displayedStructureWear,
            wearContext: sealIssueDiscovered ? "Inspected Enclosure Defect" : "Enclosure, Thermal & PACS",
            lastServiceDay: tel.SealLastServiceDay,
            currentDay: currentDay,
            serviceLabel: sealIssueDiscovered ? "Reseal Structure" : "Service Enclosure",
            urgent: pacsCritical || pacsWarning || unit.NacelleMoistureAlert || sealIssueDiscovered || tel.NacelleAmbientTempC >= TurbineSensorDescriptors.NacelleAmbientTempWarningC));

        // 7. Main Turbine & Converter PLC
        var (convStatus, convBrush) = unit.GroundFaultAlarm || !unit.PlcHeartbeatOk
            ? ("ELEC FAULT", CriticalBrush)
            : ("NOMINAL", NominalBrush);
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "converter",
            subsystem: WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            statusLabel: convStatus,
            statusBrush: convBrush,
            sensors: $"Converter: {tel.ConverterTempC:F1} °C  |  Transformer: {tel.TransformerTempC:F1} °C  |  Breaker: {(unit.BreakerClosed ? "CLOSED" : "OPEN")}  |  Ground Fault: {(unit.GroundFaultAlarm ? "TRIPPED" : "CLEAR")}  |  PLC: {(unit.PlcHeartbeatOk ? "OK" : "LOSS")}",
            wearPct: tel.ConverterWearPct,
            wearContext: "IGBT & Relays",
            lastServiceDay: tel.ConverterLastServiceDay,
            currentDay: currentDay,
            serviceLabel: unit.GroundFaultAlarm ? "Repair Electrical" : "Service Cabinet",
            urgent: unit.GroundFaultAlarm || !unit.PlcHeartbeatOk));

        // 8. CMS & Ancillary RTU
        var (cmsStatus, cmsBrush) = !tel.LpsIntact
            ? ("LPS FAULT", WarningBrush)
            : (unit.InspectionBoostTicksRemaining > 0 ? ("BOOST ON", InfoBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "cms",
            subsystem: WorkOrderSubsystem.CMS_ANCILLARY,
            statusLabel: cmsStatus,
            statusBrush: cmsBrush,
            sensors: $"LPS Continuity: {(tel.LpsIntact ? "INTACT" : "CHECK")}  |  Heaters: {(tel.HeatersActive ? "ON" : "OFF")}  |  Longevity Boost: {unit.InspectionBoostTicksRemaining} min",
            wearPct: Math.Clamp(100.0 - unit.OverallHealthPct, 0.0, 100.0),
            wearContext: "Overall Fleet Health",
            lastServiceDay: tel.CmsLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Calibrate CMS",
            urgent: !tel.LpsIntact));

        SyncComponentsInPlace(nextComponents);

        // Refresh dedicated per-turbine Sensors tab, Active Alarms, Open Work Orders, Maintenance Ledger & Tab Exception Dots
        var nextSensors = RefreshTurbineSensors(snapshot);
        RefreshUnitAlarmsAndWorkOrders(snapshot, unit);
        RefreshMaintenanceLedger(unit, tel, currentDay);
        RefreshEnvironmentalOverridesAndRetrofits(snapshot, unit, tel, modelCaps);
        RefreshLockedEightTabData(snapshot, unit, tel, modelPreset, modelCaps, localWindMps, isLoto, currentDay);
        RefreshBl166State(snapshot, unit, tel, modelPreset, modelCaps, eval, localWindMps, isLoto);
        RefreshTabAlertIndicators(unit, tel, nextComponents, nextSensors);
    }

    private IReadOnlyList<TurbineSensorRowItem> RefreshTurbineSensors(ScadaSnapshot snapshot)
    {
        var all = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        var next = new List<TurbineSensorRowItem>();
        foreach (var s in all)
        {
            if (!string.Equals(s.HostEntityId, _turbineId, StringComparison.OrdinalIgnoreCase)) continue;
            bool watched = _session.IsSensorWatched(s.SensorId);
            Brush statusBrush = s.HealthLevel switch
            {
                ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => CriticalBrush,
                ScadaSensorHealthLevel.WARNING => WarningBrush,
                _ => NominalBrush
            };
            string statusLabel = s.HealthLevel switch
            {
                ScadaSensorHealthLevel.COMMS_LOSS => "COMMS LOSS",
                ScadaSensorHealthLevel.CRITICAL => "CRITICAL",
                ScadaSensorHealthLevel.WARNING => "WARNING",
                _ => "ONLINE"
            };
            string capturedId = s.SensorId;
            next.Add(new TurbineSensorRowItem(
                SensorId: s.SensorId,
                Category: s.Category,
                ComponentKey: s.ComponentKey,
                ComponentDisplay: SensorCatalog.ResolveComponentDisplay(s.ComponentKey),
                SensorName: s.SensorName,
                ReadingDisplay: s.CurrentValueDisplay,
                StatusLabel: statusLabel,
                StatusBrush: statusBrush,
                IsWatched: watched,
                WatchedLabel: watched ? "★ Yes" : "☆ No",
                WatchedBrush: watched ? WarningBrush : ScadaThemeManager.CurrentPalette.TextMuted,
                ToggleWatchCommand: new RelayCommand(_ => ToggleWatchSensor(capturedId))));
        }

        lock (_snapshotSync)
        {
            SyncListInPlace(TurbineSensors, next);
            TurbineSensorsCountDisplay = $"{TurbineSensors.Count} Sensors";
        }
        return next;
    }

    private void RefreshUnitAlarmsAndWorkOrders(ScadaSnapshot snapshot, TurbineUnitState unit)
    {
        int activeCount = 0;
        AlarmSeverity highestSev = AlarmSeverity.INFO;
        bool allLoto = true;
        var timelineEntries = new List<(EventEnvelope Envelope, int Sequence)>();
        var seenEventIds = new HashSet<string>(StringComparer.Ordinal);
        int seq = 0;

        foreach (var ev in snapshot.ActiveAlarms)
        {
            if (!string.Equals(ev.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)) continue;
            activeCount++;
            if (ev.Severity > highestSev) highestSev = ev.Severity;
            string code = string.IsNullOrWhiteSpace(ev.AlarmCode) ? "EVT-000" : ev.AlarmCode.Trim().ToUpperInvariant();
            if (!ScadaAlarmPalette.ResolveIsLoto(ev.Severity, code, ev.Metadata)) allLoto = false;
            if (seenEventIds.Add(ev.EventId))
            {
                timelineEntries.Add((ev, seq++));
            }
        }

        if (!_hideAlarmHistory && snapshot.AcknowledgedAlarms is not null)
        {
            foreach (var ack in snapshot.AcknowledgedAlarms)
            {
                var ev = ack.Alarm;
                if (!string.Equals(ev.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)) continue;
                if (seenEventIds.Add(ev.EventId))
                {
                    timelineEntries.Add((ev, seq++));
                }
            }
        }

        var nextAlarms = new List<TurbineActiveAlarmRowItem>(timelineEntries.Count);
        foreach (var entry in timelineEntries
            .OrderByDescending(static x => x.Envelope.Tick)
            .ThenBy(static x => x.Sequence))
        {
            var ev = entry.Envelope;
            var card = ScadaAlarmPresentation.FromEventEnvelope(ev, snapshot);
            nextAlarms.Add(new TurbineActiveAlarmRowItem(
                EventId: ev.EventId,
                AlarmCode: card.AlarmCode,
                SeverityLabel: card.SeverityLabel,
                SeverityBrush: card.AccentBrush,
                Summary: card.Summary,
                TimeDisplay: card.LongTimeDisplay,
                Card: card));
        }

        SyncListInPlace(UnitActiveAlarms, nextAlarms);
        ActiveUnitAlarmCount = activeCount;
        ActiveUnitAlarmBadgeText = activeCount == 1 ? "1 ALARM" : $"{activeCount} ALARMS";
        ActiveUnitAlarmBadgeBrush = activeCount == 0
            ? NominalBrush
            : ScadaAlarmPalette.ResolveAccentBrush(highestSev, allLoto);
        OnPropertyChanged(nameof(UnitAlarmsEmptyVisibility));
        OnPropertyChanged(nameof(UnitAlarmsEmptyText));
        OnPropertyChanged(nameof(AlarmsTabHeader));
        OnPropertyChanged(nameof(AlarmsTabAlertVisibility));
        OnPropertyChanged(nameof(AlarmsTabAlertBrush));

        var nextWos = new List<TurbineWorkOrderRowItem>();
        foreach (var wo in snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
        {
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED) continue;
            if (!string.Equals(wo.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)) continue;
            var statusPres = WorkOrderStatusFormatter.Format(
                wo,
                snapshot.PlantBessGrid.PlantEmergencyActive,
                snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining);
            nextWos.Add(new TurbineWorkOrderRowItem(
                WorkOrderId: wo.WorkOrderId,
                Title: string.IsNullOrWhiteSpace(wo.DisplayTitle) ? wo.WorkType.ToString() : wo.DisplayTitle,
                StatusLabel: statusPres.GridLabel,
                StatusBrush: statusPres.ForegroundBrush,
                PriorityLabel: wo.SchedulingMode == WorkSchedulingMode.EMERGENCY_EXPEDITED ? "EMERGENCY" : "SCHEDULED",
                ResourceLabel: wo.ResourceType.ToString()));
        }
        SyncListInPlace(UnitOpenWorkOrders, nextWos);
        OnPropertyChanged(nameof(UnitWorkOrdersEmptyVisibility));
        OnPropertyChanged(nameof(OpenUnitWorkOrderCount));
        OnPropertyChanged(nameof(WorkOrdersTabHeader));
    }

    private void RefreshMaintenanceLedger(TurbineUnitState unit, TurbineComponentTelemetry tel, int currentDay)
    {
        string droneStatus = unit.LastBladeDroneInspectionDay.HasValue
            ? $"Day {unit.LastBladeDroneInspectionDay.Value} ({Math.Max(0, currentDay - unit.LastBladeDroneInspectionDay.Value)}d ago)"
            : "Not Yet Surveyed";
        Brush droneBrush = unit.BladeDelaminationDetected ? CriticalBrush
            : (!unit.LastBladeDroneInspectionDay.HasValue || (unit.InspectedLeadingEdgeErosionPct ?? 0.0) >= 35.0 ? WarningBrush : NominalBrush);

        var next = new List<TurbineMaintenanceLedgerRowItem>
        {
            new("30-Day Routine Compliance", unit.LastComplianceInspectionDay == 0 ? "Pre-Commissioning" : FormatServiceDay(unit.LastComplianceInspectionDay, currentDay), "30-Day Cycle", ComplianceStatusText, ComplianceBrush),
            new(unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Main Bearing Lubrication" : "Drivetrain & Gearbox Oil", FormatServiceDay(tel.GearboxLastServiceDay, currentDay), "Condition / 60-Day", OilStatusText, OilBrush),
            new("Blade Composite Drone Survey (LEE)", droneStatus, "Periodic / Post-Storm", unit.BladeDelaminationDetected ? "DELAMINATION" : (unit.LastBladeDroneInspectionDay.HasValue ? "INSPECTED" : "UNINSPECTED"), droneBrush),
            new("Pitch Hydraulics & Accumulators", FormatServiceDay(tel.RotorLastServiceDay, currentDay), "90-Day / As Needed", unit.PitchLockoutActive ? "LOCKOUT" : (tel.PitchReservePct <= TurbineSensorDescriptors.PitchReserveWarningPct ? "LOW RESERVE" : "NOMINAL"), unit.PitchLockoutActive ? CriticalBrush : (tel.PitchReservePct <= TurbineSensorDescriptors.PitchReserveWarningPct ? WarningBrush : NominalBrush)),
            new("Generator & Stator Cooling", FormatServiceDay(tel.GeneratorLastServiceDay, currentDay), "90-Day", tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempWarningC ? "HIGH TEMP" : "NOMINAL", tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempCriticalC ? CriticalBrush : (tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempWarningC ? WarningBrush : NominalBrush)),
            new("Nacelle Intake Filter & Enclosure", FormatServiceDay(tel.SealLastServiceDay, currentDay), "90-Day / Smoke Event", unit.IntakeFilterFoulingPct >= 45.0 ? $"FOULED ({unit.IntakeFilterFoulingPct:F0}%)" : "NOMINAL", unit.IntakeFilterFoulingPct >= 45.0 ? WarningBrush : NominalBrush),
            new("Lightning Protection (LPS) & CMS", FormatServiceDay(unit.LastLpsCheckDay, currentDay), "30-Day / Post-Strike", tel.LpsIntact ? "INTACT" : "CHECK LPS", tel.LpsIntact ? NominalBrush : WarningBrush)
        };
        if (HasBladeHeaterHardware)
        {
            int daysSinceHtr = Math.Max(0, currentDay - unit.BladeHeaterLastCheckedDay);
            string htrLedgerStatus = unit.BladeHeaterFaulted
                ? "FAULTED (HTR-401)"
                : (daysSinceHtr > 90 ? $"TEST OVERDUE ({daysSinceHtr}d)" : $"{unit.BladeHeaterRuntimeHours:F1} hr RUN");
            Brush htrLedgerBrush = unit.BladeHeaterFaulted
                ? CriticalBrush
                : (daysSinceHtr > 90 ? WarningBrush : NominalBrush);
            next.Add(new("Blade Anti-Ice Heaters", FormatServiceDay(unit.BladeHeaterLastCheckedDay, currentDay), "90-Day Test / 720 hr", htrLedgerStatus, htrLedgerBrush));
        }
        if (HasActiveHvacHardware)
        {
            int daysSinceHvac = Math.Max(0, currentDay - unit.HvacLastCheckedDay);
            string hvacLedgerStatus = unit.HvacCoolingFaulted
                ? "CHILLER FAULT (HVAC-401)"
                : (unit.HvacDamperJammed
                    ? "DAMPER JAM (HVAC-402)"
                    : (daysSinceHvac > 90 ? $"TEST OVERDUE ({daysSinceHvac}d)" : $"{unit.HvacRuntimeHours:F1} hr RUN"));
            Brush hvacLedgerBrush = unit.HvacCoolingFaulted || unit.HvacDamperJammed
                ? CriticalBrush
                : (daysSinceHvac > 90 ? WarningBrush : NominalBrush);
            next.Add(new("Nacelle HVAC Chiller & Dampers", FormatServiceDay(unit.HvacLastCheckedDay, currentDay), "90-Day Test / 720 hr", hvacLedgerStatus, hvacLedgerBrush));
        }
        if (ActiveModelPreset?.EffectiveCapabilities.HasYawBackupBattery == true)
        {
            int daysSinceYb = Math.Max(0, currentDay - unit.YawBackupBatteryLastTestedDay);
            string ybStatus = unit.StormBroadsideDamageActive
                ? "BROADSIDE LOCKOUT (YAW-405)"
                : (unit.YawBackupBatterySocPct <= TurbineSensorDescriptors.YawBackupBatteryWarningSocPct
                    ? $"LOW SOC ({unit.YawBackupBatterySocPct:F0}%)"
                    : (daysSinceYb > 90 ? $"TEST OVERDUE ({daysSinceYb}d)" : $"{unit.YawBackupBatterySocPct:F0}% SoC"));
            Brush ybBrush = unit.StormBroadsideDamageActive || unit.YawBackupBatterySocPct <= TurbineSensorDescriptors.YawBackupBatteryCriticalSocPct
                ? CriticalBrush
                : (unit.YawBackupBatterySocPct <= TurbineSensorDescriptors.YawBackupBatteryWarningSocPct || daysSinceYb > 90 ? WarningBrush : NominalBrush);
            next.Add(new("Storm Yaw Backup Battery", FormatServiceDay(unit.YawBackupBatteryLastTestedDay, currentDay), "90-Day Load Test", ybStatus, ybBrush));
        }
        SyncListInPlace(UnitMaintenanceLedger, next);
    }

    private void RefreshTabAlertIndicators(
        TurbineUnitState unit,
        TurbineComponentTelemetry tel,
        IReadOnlyList<TurbineComponentDetailRow> components,
        IReadOnlyList<TurbineSensorRowItem> sensors)
    {
        bool powerCrit = unit.PitchLockoutActive || unit.YawTwistHangFault || unit.StormBroadsideDamageActive || unit.EmergencyStopLockout;
        bool powerWarn = Math.Abs(tel.CableTwistTurns) >= TurbineSensorDescriptors.YawTwistWarningTurns || unit.DerateCapPct < 99.5;
        PowerTabAlertVisibility = (powerCrit || powerWarn) ? Visibility.Visible : Visibility.Collapsed;
        PowerTabAlertBrush = powerCrit ? CriticalBrush : WarningBrush;

        bool thermalCrit = unit.ThermalDerateActive || unit.BladeIceAccumulationPct >= TurbineSensorDescriptors.BladeIceCriticalPct || unit.BladeHeaterFaulted || unit.HvacCoolingFaulted || unit.HvacDamperJammed;
        bool thermalWarn = unit.BladeIceAccumulationPct >= TurbineSensorDescriptors.BladeIceWarningPct || unit.IntakeFilterFoulingPct >= 45.0;
        ThermalTabAlertVisibility = (thermalCrit || thermalWarn) ? Visibility.Visible : Visibility.Collapsed;
        ThermalTabAlertBrush = thermalCrit ? CriticalBrush : WarningBrush;

        bool compCrit = components.Any(c => ReferenceEquals(c.StatusBrush, CriticalBrush) || ReferenceEquals(c.ControllerHealthBrush, CriticalBrush));
        bool compWarn = components.Any(c => ReferenceEquals(c.StatusBrush, WarningBrush) || ReferenceEquals(c.ControllerHealthBrush, WarningBrush));
        ComponentsTabAlertVisibility = (compCrit || compWarn) ? Visibility.Visible : Visibility.Collapsed;
        ComponentsTabAlertBrush = compCrit ? CriticalBrush : WarningBrush;

        bool sensCrit = sensors.Any(s => ReferenceEquals(s.StatusBrush, CriticalBrush));
        bool sensWarn = sensors.Any(s => ReferenceEquals(s.StatusBrush, WarningBrush));
        SensorsTabAlertVisibility = (sensCrit || sensWarn) ? Visibility.Visible : Visibility.Collapsed;
        SensorsTabAlertBrush = sensCrit ? CriticalBrush : WarningBrush;

        bool maintCrit = ReferenceEquals(ComplianceBrush, CriticalBrush);
        bool maintWarn = ReferenceEquals(ComplianceBrush, WarningBrush);
        MaintenanceTabAlertVisibility = (maintCrit || maintWarn) ? Visibility.Visible : Visibility.Collapsed;
        MaintenanceTabAlertBrush = maintCrit ? CriticalBrush : WarningBrush;
    }

    private static void SyncListInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < target.Count)
            {
                if (!EqualityComparer<T>.Default.Equals(target[i], next[i]))
                {
                    target[i] = next[i];
                }
            }
            else
            {
                target.Add(next[i]);
            }
        }
        while (target.Count > next.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private void SyncComponentsInPlace(IReadOnlyList<TurbineComponentDetailRow> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < Components.Count && string.Equals(Components[i].ComponentKey, next[i].ComponentKey, StringComparison.OrdinalIgnoreCase))
            {
                // Update properties in place so WPF never tears down and recreates the Sensors / Inspect / Service buttons mid-click.
                Components[i].UpdateFrom(next[i]);
            }
            else if (i < Components.Count)
            {
                Components[i] = next[i];
            }
            else
            {
                Components.Add(next[i]);
            }
        }
        while (Components.Count > next.Count)
        {
            Components.RemoveAt(Components.Count - 1);
        }
    }

    private void ApplyStatusBanner(TurbineStatusBannerState banner)
    {
        ActiveCommandBadge = banner.BadgeText;
        ActiveCommandStatusText = banner.StatusText;
        ActiveCommandBrush = banner.AccentBrush;
        ActiveCommandBadgeBg = banner.BadgeBackgroundBrush;
    }

    private TurbineComponentDetailRow BuildRow(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        string key,
        WorkOrderSubsystem subsystem,
        string statusLabel,
        Brush statusBrush,
        string sensors,
        double wearPct,
        string wearContext,
        int lastServiceDay,
        int currentDay,
        string serviceLabel,
        bool urgent)
    {
        var ctrlDef = ControllerModuleCatalog.ResolveForTurbineComponent(unit.TurbineId, key, unit.Archetype);
        var ctrlHealth = ScadaSensorStatusBuilder.ResolveControllerHealth(snapshot, ctrlDef);
        (Brush ctrlBrush, Brush ctrlBg) = ctrlHealth switch
        {
            SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS => (CriticalBrush, CriticalBgBrush),
            SupervisionHealthState.DEGRADED => (WarningBrush, WarningBgBrush),
            _ => (NominalBrush, NominalBgBrush)
        };
        string ctrlBadgeText = $"{ctrlDef.ControllerModuleId} • {ctrlHealth}";

        string wearGrade = wearPct >= 65.0 ? "HIGH" : (wearPct >= 30.0 ? "MODERATE" : "LOW");
        string wearText = wearContext == "Inspect to Assess"
            ? "Expected Wear: Uninspected"
            : $"Expected Wear: {wearPct:F1}% ({wearGrade}: {wearContext})";

        Brush badgeBg = ResolveBadgeBackground(statusBrush);
        Brush border = statusBrush == CriticalBrush
            ? CriticalBrush
            : (statusBrush == WarningBrush ? WarningBrush : NeutralBorderBrush);

        return new TurbineComponentDetailRow(
            componentKey: key,
            componentName: ctrlDef.DisplayName,
            controllerModuleId: ctrlDef.ControllerModuleId,
            controllerBadgeText: ctrlBadgeText,
            controllerHealthBrush: ctrlBrush,
            controllerBadgeBackground: ctrlBg,
            targetSubsystem: subsystem,
            statusLabel: statusLabel,
            statusBrush: statusBrush,
            statusBadgeBackground: badgeBg,
            cardBorderBrush: border,
            sensorReadingsDisplay: sensors,
            expectedWearDisplay: wearText,
            lastServiceDisplay: $"Last Service: {FormatServiceDay(lastServiceDay, currentDay)}",
            serviceActionLabel: serviceLabel,
            serviceUrgent: urgent,
            onViewSensors: row =>
            {
                OpenFilteredSensorsRequested?.Invoke(new SensorFilterNavigationRequest(
                    HostEntityId: _turbineId,
                    ComponentKey: row.ComponentKey));
                DispatchStatus = $"Opened Sensors tab filtered to {_turbineId}: {row.ComponentName}.";
            },
            onInspect: row => DispatchComponentInspection(row.TargetSubsystem),
            onService: row => DispatchComponentService(row.TargetSubsystem, row.ServiceUrgent));
    }
}
