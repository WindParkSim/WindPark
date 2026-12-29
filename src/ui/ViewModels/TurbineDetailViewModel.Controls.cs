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
    private static Brush ResolveBadgeBackground(Brush statusBrush)
    {
        if (ReferenceEquals(statusBrush, CriticalBrush)) return CriticalBgBrush;
        if (ReferenceEquals(statusBrush, WarningBrush)) return WarningBgBrush;
        if (ReferenceEquals(statusBrush, InfoBrush)) return InfoBgBrush;
        return NominalBgBrush;
    }

    private ActionButtonLifecycleState ResolveDerateState(double pct, TurbineUnitState unit, bool anyDeratePending)
    {
        string tag = $"ACTION_BTN:TURBINE:DERATE:{(int)Math.Round(pct)}";
        if (unit.TargetDerateCapPct.HasValue && Math.Abs(unit.TargetDerateCapPct.Value - pct) < 1.0)
        {
            return _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
        }
        bool isConfirmed = !anyDeratePending && Math.Abs(unit.DerateCapPct - pct) < 1.0;
        return _session.ResolveStateful(tag, _turbineId, isConfirmed);
    }

    private ActionButtonLifecycleState ResolveYawState(double deg, TurbineUnitState unit, bool yawSlewing)
    {
        string token = ((int)Math.Round(deg)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string tag = $"ACTION_BTN:TURBINE:WAKE_STEER:{token}";
        if (unit.TargetWakeSteeringOffsetDeg.HasValue && Math.Abs(unit.TargetWakeSteeringOffsetDeg.Value - deg) < 1.0)
        {
            return _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
        }
        bool isConfirmed = !yawSlewing && Math.Abs(unit.WakeSteeringOffsetDeg - deg) < 1.0;
        return _session.ResolveStateful(tag, _turbineId, isConfirmed);
    }

    private void DispatchDirectUnitCommand(CommandType type, Dictionary<string, string> payload, string okMessage)
    {
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-unit-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: type,
            Payload: payload));

        if (res.IsValid)
        {
            string pausedSuffix = _session.IsPaused ? " (Clock paused; queued until resume.)" : string.Empty;
            PendingUnitAction? pending = type switch
            {
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => new(type, "SPIN-DOWN ORDERED", $"Command queued: Spin-down and park sent. Awaiting PLC blade feathering.{pausedSuffix}", snap.Tick),
                CommandType.COMMAND_TURBINE_RESTART => new(type, "SPIN-UP ORDERED", $"Command queued: Spin-Up / Run sent. Awaiting brake release.{pausedSuffix}", snap.Tick),
                CommandType.ENGAGE_TURBINE_LOTO => new(type, "LOCKING LOTO", $"Command queued: LOTO ON sent. Awaiting interlock confirmation.{pausedSuffix}", snap.Tick, TargetLoto: true),
                CommandType.REMOVE_TURBINE_LOTO => new(type, "REMOVING LOTO", $"Command queued: LOTO OFF sent. Awaiting interlock confirmation.{pausedSuffix}", snap.Tick, TargetLoto: false),
                CommandType.REBOOT_TURBINE_CONTROLLER => new(type, "REBOOTING PLC", $"Command queued: Remote PLC reboot sent. Awaiting controller cycle.{pausedSuffix}", snap.Tick),
                CommandType.EMERGENCY_STOP_TURBINE => new(type, "E-STOP ORDERED", $"Command queued: Unit Emergency Stop sent. Engaging emergency brake and lockout.{pausedSuffix}", snap.Tick, IsEmergencyStop: true),
                CommandType.ARM_TURBINE_EMERGENCY => new(type, "ARMING INTERLOCKS", $"SYS ARM initiated on {_turbineId}. Verifying safety interlocks.{pausedSuffix}", snap.Tick, IsEmergencyStop: true),
                CommandType.SET_TURBINE_DERATE_CAP when payload.TryGetValue("derateCapPct", out string? raw)
                    && double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out double pct)
                    => new(type, $"DERATE -> {pct:F0}%", $"Command queued: Derate cap {pct:F0}% sent. Awaiting PLC ramp.{pausedSuffix}", snap.Tick, TargetDeratePct: pct),
                _ => null
            };

            if (pending is not null)
            {
                _pendingUnitAction = pending;
                ApplySnapshot(_session.CurrentSnapshot);
            }
        }

        DispatchStatus = res.IsValid ? okMessage : (res.RejectionReason ?? "Command rejected.");
    }

    private void ExecuteEngageLoto()
    {
        if (_lastEval is null || !_lastEval.CanEngageLoto) return;
        DispatchDirectUnitCommand(
            CommandType.ENGAGE_TURBINE_LOTO,
            new Dictionary<string, string>(),
            $"Lock-Out / Tag-Out (LOTO ON) engaged on {_turbineId}.");
    }

    private void ExecuteRemoveLoto()
    {
        if (_lastEval is null || !_lastEval.CanRemoveLoto) return;
        if (ConfirmRemoveLoto is not null && !ConfirmRemoveLoto(_turbineId))
        {
            DispatchStatus = $"LOTO OFF on {_turbineId} cancelled.";
            return;
        }

        DispatchDirectUnitCommand(
            CommandType.REMOVE_TURBINE_LOTO,
            new Dictionary<string, string>(),
            $"Lock-Out / Tag-Out (LOTO OFF) removed from {_turbineId}.");
    }

    private void ExecuteToggleLoto()
    {
        if (!CanToggleLoto) return;
        var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _turbineId);
        if (unit is null) return;

        if (!unit.LotoLocked)
        {
            ExecuteEngageLoto();
            return;
        }

        ExecuteRemoveLoto();
    }

    private void ExecuteUnitEmergencyStop()
    {
        if (!CanUnitEmergencyStop) return;
        double windMps = _session.CurrentSnapshot.WeatherSite.FreeStreamWindSpeedMps;
        if (ConfirmUnitEmergencyStop is not null && !ConfirmUnitEmergencyStop(_turbineId, windMps))
        {
            DispatchStatus = $"Unit Emergency Stop on {_turbineId} cancelled.";
            return;
        }

        DispatchDirectUnitCommand(
            CommandType.EMERGENCY_STOP_TURBINE,
            new Dictionary<string, string>(),
            $"Command queued: Unit Emergency Stop sent to {_turbineId}.");
    }

    private void ExecuteUnitSysArm()
    {
        if (!CanUnitSysArm) return;
        DispatchDirectUnitCommand(
            CommandType.ARM_TURBINE_EMERGENCY,
            new Dictionary<string, string>(),
            $"SYS ARM sequence initiated on {_turbineId}.");
    }

    private void DispatchRoutineCompliance(bool emergencySafety)
    {
        if (OpenDispatchDialogRequested is not null)
        {
            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: emergencySafety ? "pw-emergency-safety-inspection" : "pw-routine-compliance",
                LocationId: _turbineId,
                Priority: emergencySafety ? DispatchPriority.EMERGENCY : DispatchPriority.SCHEDULE,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
                SourceContextBadge: $"From {_turbineId} Detail"));
            DispatchStatus = $"Opened Dispatch Console for {(emergencySafety ? "Emergency Safety" : "Routine Compliance")} inspection on {_turbineId}.";
            return;
        }

        var workType = emergencySafety ? WorkOrderType.EMERGENCY_SAFETY_INSPECTION : WorkOrderType.ROUTINE_COMPLIANCE;
        var mode = emergencySafety ? WorkSchedulingMode.EMERGENCY_EXPEDITED : WorkSchedulingMode.PLANNED_WINDOW;

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-comp-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.CREATE_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = workType.ToString(),
                ["schedulingMode"] = mode.ToString()
            }));

        DispatchStatus = res.IsValid
            ? (emergencySafety
                ? $"Ordered Emergency Safety Inspection on {_turbineId} (${EmergencySafetyCostUsd:N0}, +50%). Safe & park turbine during clear weather to begin."
                : $"Ordered Routine Compliance Inspection on {_turbineId} ({RoutineOrderButtonText}). Safe & park turbine during clear weather to begin.")
            : (res.RejectionReason ?? "Compliance inspection order rejected.");
    }

    private void DispatchComponentInspection(WorkOrderSubsystem subsystem)
    {
        if (OpenDispatchDialogRequested is not null)
        {
            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: "pw-nacelle-inspection",
                LocationId: _turbineId,
                Priority: DispatchPriority.SCHEDULE,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
                OperatorNotes: $"Target focus: {subsystem}",
                SourceContextBadge: $"From {_turbineId} Detail"));
            DispatchStatus = $"Opened Dispatch Console (Scheduled) to inspect {subsystem} on {_turbineId}.";
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-insp-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["targetSubsystem"] = subsystem.ToString(),
                ["workType"] = nameof(WorkOrderType.LONGEVITY_INSPECTION),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }));

        DispatchStatus = res.IsValid
            ? $"Dispatched inspection crew to {_turbineId} ({subsystem}). Inspection report will arrive on completion."
            : (res.RejectionReason ?? "Inspection dispatch rejected.");
    }

    private void DispatchComponentService(WorkOrderSubsystem subsystem, bool isUrgent)
    {
        var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _turbineId);
        bool majorOverhaul = unit is not null && (unit.CatastrophicFailure || unit.NacelleFireActive) && subsystem == WorkOrderSubsystem.DRIVETRAIN_GEARBOX;

        if (OpenDispatchDialogRequested is not null)
        {
            string templateId = majorOverhaul
                ? "ec-major-drivetrain-overhaul"
                : subsystem switch
                {
                    WorkOrderSubsystem.DRIVETRAIN_GEARBOX => "pw-gearbox-oil-service",
                    WorkOrderSubsystem.ROTOR_BLADES_PITCH => "pw-rotor-blade-service",
                    WorkOrderSubsystem.GENERATOR_STATOR => "pw-generator-service",
                    WorkOrderSubsystem.BRAKING_SPEED => "pw-brake-service",
                    WorkOrderSubsystem.YAW_TOWER_NACELLE => "pw-yaw-nacelle-service",
                    WorkOrderSubsystem.NACELLE_HOUSING_SEAL => "pw-nacelle-seal-repair",
                    WorkOrderSubsystem.CONVERTER_ELECTRICAL => "pw-converter-electrical-repair",
                    WorkOrderSubsystem.CMS_ANCILLARY => "pw-cms-sensor-calibration",
                    _ => "pw-yaw-nacelle-service"
                };

            var resource = majorOverhaul ? DispatchResourceType.EXTERNAL_CONTRACTOR : DispatchResourceType.PLANT_WORKFORCE;
            var priority = (isUrgent || majorOverhaul) ? DispatchPriority.EMERGENCY : DispatchPriority.SCHEDULE;

            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: resource,
                TemplateId: templateId,
                LocationId: _turbineId,
                Priority: priority,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
                SourceContextBadge: $"From {_turbineId} Detail"));
            DispatchStatus = $"Opened Dispatch Console for {subsystem} on {_turbineId} ({priority}).";
            return;
        }

        WorkOrderType workType = majorOverhaul
            ? WorkOrderType.MAJOR_COMPONENT_SWAP
            : (isUrgent ? WorkOrderType.CORRECTIVE : WorkOrderType.PREVENTIVE);

        WorkSchedulingMode mode = isUrgent
            ? WorkSchedulingMode.EMERGENCY_EXPEDITED
            : WorkSchedulingMode.PLANNED_WINDOW;

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-svc-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.CREATE_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["targetSubsystem"] = subsystem.ToString(),
                ["workType"] = workType.ToString(),
                ["schedulingMode"] = mode.ToString()
            }));

        DispatchStatus = res.IsValid
            ? $"Dispatched {workType} crew ({mode}) for {subsystem} on {_turbineId}."
            : (res.RejectionReason ?? "Service crew dispatch rejected.");
    }

    private void SetBladeHeaterMode(string? rawMode)
    {
        if (!CanControlBladeHeaters) return;
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<BladeHeaterMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-heat-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_BLADE_HEATER_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHeaterMode = parsed;
            DispatchStatus = $"[{_turbineId}] Blade Heater mode → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Blade heater command rejected.";
        }
    }

    private void SetHighWindMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HighWindOperationMode>(rawMode, true, out var parsed))
        {
            return;
        }
        if (parsed == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH ? !CanSetHighWindHwrt : !CanSetHighWindStd)
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-hwrt-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_HIGH_WIND_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHighWindMode = parsed;
            DispatchStatus = $"[{_turbineId}] High-Wind Operation → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "High-wind mode command rejected.";
        }
    }

    private void SetReactiveMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<ReactivePowerMode>(rawMode, true, out var parsed))
        {
            return;
        }
        bool allowed = parsed switch
        {
            ReactivePowerMode.UNITY_PF => CanSetReactiveUnity,
            ReactivePowerMode.STOPPED_ROTOR_STATCOM => CanSetReactiveStatcom,
            _ => CanSetReactiveOnline
        };
        if (!allowed)
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-react-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_REACTIVE_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingReactiveMode = parsed;
            DispatchStatus = $"[{_turbineId}] Reactive power mode → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Reactive mode command rejected.";
        }
    }

    private void RefreshEnvironmentalOverridesAndRetrofits(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        TurbineComponentTelemetry tel,
        TurbineModelCapabilities modelCaps)
    {
        var ov = unit.SafeEnvironmentalOverrides;
        EnvOverrideCustomEnabled = !ov.InheritFleet;
        CanChangeEnvCustomOverrides = CanChangeEnvOverrides && EnvOverrideCustomEnabled;
        CanChangeShadowOverrides = (CanChangeEnvOverrides || ShowRemoteLockoutScrim) && EnvOverrideCustomEnabled;
        string unitScope = _turbineId.ToUpperInvariant();
        bool inheritPending = _session.ActionButtons.TryGetPendingByMutex($"{unitScope}:ENV_INHERIT", out _);
        bool nightPending = _session.ActionButtons.TryGetPendingByMutex($"{unitScope}:ENV_NIGHT", out _);
        bool shadowPending = _session.ActionButtons.TryGetPendingByMutex($"{unitScope}:ENV_SHADOW", out _);
        bool batPending = _session.ActionButtons.TryGetPendingByMutex($"{unitScope}:ENV_BAT", out _);
        EnvInheritActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:INHERIT", _turbineId, !inheritPending && ov.InheritFleet);
        EnvCustomActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:CUSTOM", _turbineId, !inheritPending && !ov.InheritFleet);
        NightNoiseOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_ON", _turbineId, !nightPending && ov.NightLowNoiseEnabled);
        NightNoiseOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_OFF", _turbineId, !nightPending && !ov.NightLowNoiseEnabled);
        ShadowOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_ON", _turbineId, !shadowPending && !ov.InheritFleet && ov.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_ON);
        ShadowOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_OFF", _turbineId, !shadowPending && !ov.InheritFleet && ov.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_OFF);
        BatOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_ON", _turbineId, !batPending && !ov.InheritFleet && ov.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_ON);
        BatOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_OFF", _turbineId, !batPending && !ov.InheritFleet && ov.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_OFF);
        OnPropertyChanged(nameof(EnvInheritActionState));
        OnPropertyChanged(nameof(EnvCustomActionState));
        OnPropertyChanged(nameof(NightNoiseOnActionState));
        OnPropertyChanged(nameof(NightNoiseOffActionState));
        OnPropertyChanged(nameof(ShadowOnActionState));
        OnPropertyChanged(nameof(ShadowOffActionState));
        OnPropertyChanged(nameof(BatOnActionState));
        OnPropertyChanged(nameof(BatOffActionState));


        bool isNight = snapshot.WeatherSite.MinuteOfDay < 360 || snapshot.WeatherSite.MinuteOfDay >= 1320;
        bool onshoreLoud = isNight && snapshot.WeatherSite.SiteAccessMode == SiteAccessMode.ONSHORE && unit.ActivePowerMw > 0.1 && tel.AcousticNoiseDba > 100.0;
        string policyTxt = ov.InheritFleet ? "Inherit Fleet Policy" : $"Unit Override (Shadow: {ov.ShadowFlickerOverride}, Bat: {ov.BatCurtailmentOverride})";
        EnvOverrideStatusText = $"Policy: {policyTxt}  •  Night Low-Noise: {(ov.NightLowNoiseEnabled ? "ON" : "OFF")}  •  Live Acoustic: {tel.AcousticNoiseDba:F1} dBA (Night Limit 100.0 dBA)";
        EnvOverrideStatusBrush = onshoreLoud ? WarningBrush : (ov.NightLowNoiseEnabled ? InfoBrush : NominalBrush);

        var openRetrofitWos = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .Where(w => string.Equals(w.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED)
            .Select(static w => w.MajorComponentName ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nextRetrofits = new List<TurbineRetrofitItemViewModel>();
        foreach (string rId in modelCaps.EligibleRetrofits ?? Array.Empty<string>())
        {
            var spec = TurbineRetrofitCatalog.Find(rId);
            if (spec is null) continue;
            bool installed = unit.HasRetrofit(spec.RetrofitId);
            bool inProgress = !installed && openRetrofitWos.Contains(spec.RetrofitId);
            string capturedId = spec.RetrofitId;
            nextRetrofits.Add(new TurbineRetrofitItemViewModel(
                RetrofitId: spec.RetrofitId,
                DisplayName: spec.DisplayName,
                BenefitSummary: spec.BenefitSummary,
                CostDisplay: $"${spec.CapexUsd:N0}",
                StatusLabel: installed ? "INSTALLED" : (inProgress ? "WO ACTIVE" : "AVAILABLE"),
                StatusBrush: installed ? NominalBrush : (inProgress ? InfoBrush : WarningBrush),
                CanOrder: !installed && !inProgress,
                OrderButtonText: installed ? "Installed" : (inProgress ? "In Progress" : $"Order (${spec.CapexUsd / 1000.0:F0}k)"),
                OrderCommand: new RelayCommand(_ => OrderRetrofit(capturedId)),
                OrderActionState: _session.ResolveOneShot($"ACTION_BTN:TURBINE:RETROFIT:{spec.RetrofitId.ToUpperInvariant()}", _turbineId, false)));
        }
        SyncListInPlace(AvailableRetrofits, nextRetrofits);

        // Populate BL-100 compact read-only Tab 6 badges (Installed Retrofits, OEM Factory Capabilities, Active WO, Repower Salvage).
        _turbineModels.TryGetValue(unit.ModelId, out var currentModelPreset);
        var installedPills = new List<string>();
        var oemPills = new List<string>();
        var catalogRetrofits = UpgradeCatalog.All.Where(static i => i.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT).ToList();
        foreach (var item in catalogRetrofits)
        {
            if (unit.HasRetrofit(item.Id))
            {
                string shortTitle = item.Name.Split(" (", StringSplitOptions.None)[0];
                installedPills.Add($"● {item.ShortCode} - {shortTitle}");
            }
            else if (UpgradeCatalog.IsFactoryEquippedOnUnit(unit, currentModelPreset, item))
            {
                oemPills.Add($"◆ OEM: {item.ShortCode}");
            }
        }
        SyncListInPlace(InstalledRetrofitPills, installedPills);
        SyncListInPlace(FactoryOemPills, oemPills);
        HasNoInstalledRetrofits = installedPills.Count == 0;

        string? activeRtr = openRetrofitWos.FirstOrDefault(static r => !string.IsNullOrWhiteSpace(r));
        if (!string.IsNullOrWhiteSpace(activeRtr))
        {
            var rItem = catalogRetrofits.FirstOrDefault(i => string.Equals(i.Id, activeRtr, StringComparison.OrdinalIgnoreCase));
            ActiveRetrofitSummaryText = $"◐ Installing {(rItem?.ShortCode ?? activeRtr)}";
            HasActiveRetrofit = true;
        }
        else
        {
            ActiveRetrofitSummaryText = string.Empty;
            HasActiveRetrofit = false;
        }

        double salvageUsd = (_mapPreset is not null && currentModelPreset is not null)
            ? ExpansionPricingPolicy.ComputeTurbineSalvageCreditUsd(currentModelPreset, _mapPreset, unit.OverallHealthPct)
            : 0.0;
        EstimatedRepowerSalvageDisplay = $"${salvageUsd:N0}";
    }

    private void SetEnvOverride(bool? inheritFleet = null, bool? nightLowNoise = null, string? shadowOverride = null, string? batOverride = null)
    {
        bool isShadowOnly = inheritFleet is null && nightLowNoise is null && batOverride is null && !string.IsNullOrWhiteSpace(shadowOverride);
        if (!isShadowOnly && !CanChangeEnvOverrides) return;
        if (!string.IsNullOrWhiteSpace(shadowOverride) && !CanChangeShadowOverrides) return;
        if (!string.IsNullOrWhiteSpace(batOverride) && !CanChangeEnvCustomOverrides) return;
        var payload = new Dictionary<string, string>();
        if (inheritFleet.HasValue) payload["inheritFleet"] = inheritFleet.Value ? "true" : "false";
        if (nightLowNoise.HasValue) payload["nightLowNoiseEnabled"] = nightLowNoise.Value ? "true" : "false";
        if (!string.IsNullOrWhiteSpace(shadowOverride)) payload["shadowFlickerOverride"] = shadowOverride;
        if (!string.IsNullOrWhiteSpace(batOverride)) payload["batCurtailmentOverride"] = batOverride;

        string envTag = inheritFleet.HasValue
            ? (inheritFleet.Value ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:INHERIT" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:CUSTOM")
            : (nightLowNoise.HasValue
                ? (nightLowNoise.Value ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_ON" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_OFF")
                : (!string.IsNullOrWhiteSpace(shadowOverride)
                    ? (string.Equals(shadowOverride, "FORCE_ON", StringComparison.OrdinalIgnoreCase) ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_ON" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_OFF")
                    : (string.Equals(batOverride, "FORCE_ON", StringComparison.OrdinalIgnoreCase) ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_ON" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_OFF")));
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-envov-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_ENV_OVERRIDES,
            Payload: payload,
            ActionBtnTag: envTag));

        DispatchStatus = res.IsValid
            ? $"[{_turbineId}] Environmental compliance override updated."
            : (res.RejectionReason ?? "Environmental override command rejected.");
        if (res.IsValid) ApplySnapshot(_session.CurrentSnapshot);
    }

    private void OrderRetrofit(string retrofitId)
    {
        var spec = TurbineRetrofitCatalog.Find(retrofitId);
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-rtrf-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.ORDER_TURBINE_RETROFIT,
            Payload: new Dictionary<string, string> { ["retrofitId"] = retrofitId }));

        DispatchStatus = res.IsValid
            ? $"[{_turbineId}] Ordered OEM Hardware Retrofit [{spec?.DisplayName ?? retrofitId}] (${spec?.CapexUsd:N0}; requires Turbine LOTO)."
            : (res.RejectionReason ?? "Retrofit order rejected.");
        if (res.IsValid) ApplySnapshot(_session.CurrentSnapshot);
    }

    private void SetHvacMode(string? rawMode)
    {
        if (!CanControlIntakeDamper) return;
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HvacRecirculationMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-hvac-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_HVAC_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHvacMode = parsed;
            DispatchStatus = $"[{_turbineId}] Nacelle HVAC mode → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "HVAC mode command rejected.";
        }
    }

    private void SetHvacCoolingMode(string? rawMode)
    {
        if (!CanControlActiveChiller) return;
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HvacCoolingMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-hvac-cool-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_HVAC_COOLING_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHvacCoolingMode = parsed;
            DispatchStatus = parsed == HvacCoolingMode.ECO_OFF
                ? $"[{_turbineId}] Active HVAC Chiller → ECO-OFF (0 kW draw; saves mild-weather chiller wear)."
                : $"[{_turbineId}] Active HVAC Chiller → AUTO (engages >= 22°C or during SMOKE RECIRC).";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Active cooling mode command rejected.";
        }
    }

    private void SetYawOffset(string? rawDeg)
    {
        if (!CanChangeYawOffset) return;
        if (string.IsNullOrWhiteSpace(rawDeg)
            || !double.TryParse(rawDeg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double deg))
        {
            return;
        }

        double clamped = Math.Clamp(deg, -15.0, 15.0);
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-yaw-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_WAKE_STEERING_OFFSET,
            Payload: new Dictionary<string, string>
            {
                ["offsetDeg"] = clamped.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
            }));

        if (res.IsValid)
        {
            _pendingYawOffsetDeg = clamped;
            DispatchStatus = $"[{_turbineId}] Yaw wake-steering offset → {clamped:+0;-0;0}° queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Yaw offset command rejected.";
        }
    }

    private void ExecuteYawUntwist()
    {
        if (!CanYawUntwist) return;
        var snap = _session.CurrentSnapshot;
        var unit = snap.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase));
        if (unit is null || unit.IsYawUntwistSequenceActive)
        {
            return;
        }

        bool willTakeUnitOffline = unit.BreakerClosed
            || unit.ActivePowerMw > 0.01
            || unit.SafeTelemetry.RotorRpm > 0.1
            || unit.TransitionPhase is TurbineTransitionPhase.STARTING_YAW_ALIGNMENT or TurbineTransitionPhase.STARTING_BRAKE_RELEASE or TurbineTransitionPhase.STARTING_GRID_SYNC
            || (!unit.ParkedByOperator && unit.OperationalState is TurbineOperationalState.NOMINAL
                or TurbineOperationalState.POWER_MAX
                or TurbineOperationalState.DERATED
                or TurbineOperationalState.CURTAILMENT
                or TurbineOperationalState.HIGH_WIND_WARN);

        if (willTakeUnitOffline
            && ConfirmYawUntwistOffline is not null
            && !ConfirmYawUntwistOffline(_turbineId, unit.ActivePowerMw, unit.SafeTelemetry.CableTwistTurns))
        {
            DispatchStatus = $"Down-tower cable untwist on {_turbineId} cancelled.";
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-untwist-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.COMMAND_YAW_UNTWIST,
            Payload: new Dictionary<string, string>()));

        DispatchStatus = res.IsValid
            ? $"[{_turbineId}] Down-tower cable untwist cycle commanded (~15 min)."
            : (res.RejectionReason ?? "Yaw untwist command rejected.");
        if (res.IsValid)
        {
            ApplySnapshot(_session.CurrentSnapshot);
        }
    }

    private static string FormatServiceDay(int lastDay, int currentDay)
    {
        int daysAgo = Math.Max(0, currentDay - lastDay);
        return daysAgo == 0 ? $"Day {lastDay} (Today)" : $"Day {lastDay} ({daysAgo}d ago)";
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
