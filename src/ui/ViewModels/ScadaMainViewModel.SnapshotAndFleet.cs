using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class ScadaMainViewModel
{
    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        // Keep speed indicator & active outline synchronized with the session host (including auto-1X slowdowns).
        SyncPlaybackState();

        int mins = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);
        int hh = mins / 60;
        int mm = mins % 60;
        TickDisplay = _session.IsStandbyMode
            ? "STANDBY // OFFLINE"
            : $"Day {snapshot.WeatherSite.DayNumber} {hh:D2}:{mm:D2} (T+{snapshot.Tick:D4})";
        WindDisplay = $"{snapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s @ {snapshot.WeatherSite.WindDirectionDeg:F0}°";
        string skyCode = NwsWeatherBulletinFormatter.FormatSkyCoverCode(snapshot.WeatherSite.CloudCoverPct);
        WeatherSummaryDisplay = $"{snapshot.WeatherSite.AmbientTempC:F1}°C • RH {snapshot.WeatherSite.RelativeHumidityPct:F0}% • {skyCode} {snapshot.WeatherSite.CloudCoverPct:F0}%";

        double precip = snapshot.WeatherSite.PrecipitationMmph;
        if (precip >= 18.0)
        {
            RainDisplay = $"FLOOD {precip:F1} mm/h";
            RainBrush = CriticalBrush;
        }
        else if (precip >= 12.0)
        {
            RainDisplay = $"SEVERE RAIN {precip:F1} mm/h";
            RainBrush = CriticalBrush;
        }
        else if (precip >= 5.0)
        {
            RainDisplay = $"RAIN {precip:F1} mm/h";
            RainBrush = WarningBrush;
        }
        else if (precip >= 1.0)
        {
            RainDisplay = $"LIGHT RAIN {precip:F1} mm/h";
            RainBrush = InfoAccentBrush;
        }
        else
        {
            RainDisplay = $"DRY ({precip:F1} mm/h)";
            RainBrush = OfflineBrush;
        }

        PoiDisplay = snapshot.PlantBessGrid.PoiImportMw > 0.05
            ? $"IMPORT {snapshot.PlantBessGrid.PoiImportMw:F1} / {snapshot.PlantBessGrid.GridDemandMw:F1} MW"
            : $"{snapshot.PlantKpis.TotalOutputMw:F1} / {snapshot.PlantBessGrid.GridDemandMw:F1} MW";
        var pGrid = snapshot.PlantBessGrid;
        int calendarDoy = SeasonalClimateMath.ResolveCalendarDayOfYear(
            snapshot.WeatherSite.DayNumber,
            snapshot.WeatherSite.SeasonStartDayOfYear);
        string seasonLabel = SeasonalClimateMath.ResolveFourSeasonLabel(calendarDoy);
        string baseloadTag = !string.IsNullOrWhiteSpace(pGrid.ActiveBaseloadEventLabel)
            ? $"  •  ISO CALL: {pGrid.ActiveBaseloadEventLabel}"
            : string.Empty;
        string importTag = pGrid.PoiImportMw > 0.05
            ? $"  •  BESS Grid Import: {pGrid.PoiImportMw:F1} MW"
            : string.Empty;
        MarketKpiSummaryDisplay =
            $"Season: {seasonLabel}  •  Demand: {pGrid.GridDemandMw:F1} MW (Wind {pGrid.PoiExportMw:F1} + Ext {pGrid.ExternalGridFeedMw:F1})  •  Spot: ${pGrid.SpotPriceUsdPerMwh:F1}/MWh{importTag}{baseloadTag}";
        string curtCauseLabel = pGrid.ActiveCurtailmentCause switch
        {
            CurtailmentCause.AGC_GRID_ORDER => "AGC ORDER",
            CurtailmentCause.TRANSMISSION_CONGESTION => "TX CONGESTION",
            CurtailmentCause.ECONOMIC_FLOOR => "ECONOMIC FLOOR",
            CurtailmentCause.MANUAL_POI_CAP => "MANUAL CAP",
            _ => "NONE"
        };
        MarketCurtailmentStatusDisplay =
            $"POI Cap: {pGrid.MaxExportMw:F1} MW ({curtCauseLabel})  •  Econ Floor: {(pGrid.EconomicCurtailmentEnabled ? $"${pGrid.EconomicCurtailmentFloorUsdPerMwh:F0}/MWh" : "OFF")}  •  BESS Cap: {pGrid.BessCapturedCurtailmentMwh:F1} MWh  •  Spilled: {pGrid.SpilledExcessMwh:F1} MWh";
        MarketCurtailmentBrush = pGrid.ActiveCurtailmentCause != CurtailmentCause.NONE
            ? WarningBrush
            : (pGrid.SpotPriceUsdPerMwh < 0.0 ? CriticalBrush : NominalBrush);
        MarketMaintenanceHintDisplay = BuildMaintenanceWindowHint(pGrid.SafeForecast24h);
        var cashMetrics = PlantOverviewMetricsCalculator.ComputeCashBalance(snapshot, IsStandbyMode);
        CashDisplay = cashMetrics.FormattedBalance;
        AvailabilityDisplay = $"{snapshot.PlantKpis.PlantAvailabilityPct:F1}%";

        int totalModules = snapshot.SystemHealth.Count;
        int okModules = snapshot.SystemHealth.Count(h => h.HealthState == SupervisionHealthState.ONLINE);
        WatchdogDisplay = totalModules == 0 ? "WATCHDOG: STANDBY" : $"WATCHDOG: {okModules}/{totalModules} OK";
        WatchdogBrush = (totalModules > 0 && okModules < totalModules) ? CriticalBrush : NominalBrush;

        _lastAppliedSnapshot = snapshot;
        var turbineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in snapshot.TurbineFleet.Turbines)
        {
            turbineIds.Add(t.TurbineId);
        }

        int visibleTurbineCap = _bootVisibleTurbineLimit.HasValue
            ? Math.Clamp(_bootVisibleTurbineLimit.Value, 0, snapshot.TurbineFleet.Turbines.Count)
            : snapshot.TurbineFleet.Turbines.Count;

        var nextTurbines = new List<TurbineRowItem>(visibleTurbineCap);
        for (int ti = 0; ti < visibleTurbineCap; ti++)
        {
            nextTurbines.Add(BuildTurbineRowItem(snapshot.TurbineFleet.Turbines[ti], snapshot));
        }
        SyncCollectionInPlace(Turbines, nextTurbines);

        UpdateTurbineMatrixCountAndSelection(snapshot);

        // Preserve selected alarm and read/seen status across live ticks without acknowledging alarms
        // and sync in place so hover/scroll/selection remain jitter-free across live ticks.
        string? prevAlarmId = _selectedAlarmId;
        var activeAlarmIds = new HashSet<string>(snapshot.ActiveAlarms.Select(static a => a.EventId), StringComparer.OrdinalIgnoreCase);
        _readAlarmEventIds.IntersectWith(activeAlarmIds);

        var nextAlarms = new List<AlarmRowItem>(snapshot.ActiveAlarms.Count);
        foreach (var alarm in snapshot.ActiveAlarms)
        {
            nextAlarms.Add(BuildAlarmRowItem(alarm, turbineIds, _readAlarmEventIds.Contains(alarm.EventId)));
        }
        SyncAlarmsInPlace(ActiveAlarms, nextAlarms);

        _audioService?.ProcessSnapshotAlarms(snapshot.ActiveAlarms);

        _selectedAlarm = prevAlarmId is not null
            ? ActiveAlarms.FirstOrDefault(a => a.EventId == prevAlarmId)
            : null;
        _selectedAlarmId = _selectedAlarm?.EventId;
        OnPropertyChanged(nameof(SelectedAlarm));
        OnPropertyChanged(nameof(AlarmDetailVisibility));
        OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));

        var nextAckAlarms = new List<AlarmHistoryRowItem>(snapshot.AcknowledgedAlarms?.Count ?? 0);
        if (snapshot.AcknowledgedAlarms is not null)
        {
            foreach (var ack in snapshot.AcknowledgedAlarms)
            {
                string sensorSrc = ResolveSensorSource(ack.Alarm);
                string code = string.IsNullOrWhiteSpace(ack.Alarm.AlarmCode) ? "EVT-000" : ack.Alarm.AlarmCode;
                string unit = string.IsNullOrWhiteSpace(ack.Alarm.TargetEntityId) ? "PLANT-WIDE" : ack.Alarm.TargetEntityId;
                var palette = ResolveAlarmPalette(ack.Alarm, code);
                string capturedEventId = ack.Alarm.EventId;
                string capturedCode = code;

                nextAckAlarms.Add(new AlarmHistoryRowItem(
                    EventId: ack.Alarm.EventId,
                    RaisedTickDisplay: $"T+{ack.Alarm.Tick:D4}",
                    AckTickDisplay: $"T+{ack.AcknowledgedAtTick:D4}",
                    AlarmCode: code,
                    Severity: ack.Alarm.Severity.ToString(),
                    Unit: unit,
                    SensorSource: sensorSrc,
                    HeaderLineDisplay: $"Raised T+{ack.Alarm.Tick:D4}  •  Ack T+{ack.AcknowledgedAtTick:D4}  •  Unit: {unit}  •  {sensorSrc}",
                    Summary: ack.Alarm.Summary,
                    RowBackgroundBrush: palette.UnreadBg,
                    RowBorderBrush: palette.UnreadBorder,
                    CodeForegroundBrush: palette.UnreadCodeFg,
                    ReactivateCommand: new RelayCommand(_ => ReactivateAlarm(capturedEventId, capturedCode))));
            }
        }
        SyncAlarmHistoryInPlace(AcknowledgedAlarms, nextAckAlarms);

        var nextWorkOrders = new List<WorkOrderRowItem>();
        if (snapshot.WorkEmergency.WorkOrders is not null)
        {
            foreach (var wo in snapshot.WorkEmergency.WorkOrders
                .OrderByDescending(static o => o.ArrivalSequence)
                .ThenByDescending(static o => o.CreatedAtTick)
                .ThenByDescending(static o => o.WorkOrderId, StringComparer.OrdinalIgnoreCase))
            {
                nextWorkOrders.Add(BuildWorkOrderRow(
                    wo,
                    snapshot.Tick,
                    snapshot.PlantBessGrid.PlantEmergencyActive,
                    snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining));
            }
        }
        SyncCollectionInPlace(WorkOrders, nextWorkOrders);
        RefreshWorkOrdersViewAndCount();
        RefreshInspections(snapshot);

        RefreshPlantCrewSummary(snapshot);
        RefreshElectricalAssets(snapshot);
        RefreshPlantWideOverview(snapshot);
        RefreshScadaSensors(snapshot);

        var nextLog = new List<OperationalLogRowItem>(snapshot.OperationalLog?.Count ?? 0);
        if (snapshot.OperationalLog is not null)
        {
            foreach (var entry in snapshot.OperationalLog)
            {
                nextLog.Add(BuildOperationalLogRow(entry));
            }
        }
        SyncCollectionInPlace(OperationalLog, nextLog);

        RefreshSelectedTurbineDetails(snapshot);
    }

    private static void SyncAlarmsInPlace(ObservableCollection<AlarmRowItem> target, IReadOnlyList<AlarmRowItem> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            var candidate = next[i];
            if (i < target.Count)
            {
                var existing = target[i];
                bool same = string.Equals(existing.EventId, candidate.EventId, StringComparison.OrdinalIgnoreCase)
                    && existing.IsRead == candidate.IsRead
                    && string.Equals(existing.TickDisplay, candidate.TickDisplay, StringComparison.Ordinal)
                    && string.Equals(existing.AlarmCodeDisplay, candidate.AlarmCodeDisplay, StringComparison.Ordinal)
                    && string.Equals(existing.SeverityLabel, candidate.SeverityLabel, StringComparison.Ordinal)
                    && string.Equals(existing.Summary, candidate.Summary, StringComparison.Ordinal);
                if (!same)
                {
                    target[i] = candidate;
                }
            }
            else
            {
                target.Add(candidate);
            }
        }

        while (target.Count > next.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static void SyncAlarmHistoryInPlace(ObservableCollection<AlarmHistoryRowItem> target, IReadOnlyList<AlarmHistoryRowItem> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            var candidate = next[i];
            if (i < target.Count)
            {
                var existing = target[i];
                bool same = string.Equals(existing.EventId, candidate.EventId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.AckTickDisplay, candidate.AckTickDisplay, StringComparison.Ordinal)
                    && string.Equals(existing.AlarmCode, candidate.AlarmCode, StringComparison.Ordinal)
                    && string.Equals(existing.Summary, candidate.Summary, StringComparison.Ordinal);
                if (!same)
                {
                    target[i] = candidate;
                }
            }
            else
            {
                target.Add(candidate);
            }
        }

        while (target.Count > next.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static string ResolveSensorSource(EventEnvelope ev)
    {
        if (ev.Metadata is not null
            && ev.Metadata.TryGetValue("sensorSource", out string? explicitSource)
            && !string.IsNullOrWhiteSpace(explicitSource))
        {
            return explicitSource;
        }

        return ev.SourceEngine switch
        {
            EngineId.WEATHER_SITE => "Site Meteorological Monitor",
            EngineId.TURBINE_SUBSYSTEMS => "Turbine SCADA / PLC Telemetry",
            EngineId.PLANT_BESS_GRID => "Plant PPC / Substation Relay",
            EngineId.WORK_FLEET_EMERGENCY => "Operations & Dispatch Log",
            _ => "SCADA System Monitor"
        };
    }

    private readonly record struct AlarmRowPalette(
        Brush UnreadBg,
        Brush UnreadBorder,
        Brush UnreadCodeFg,
        Brush UnreadTickFg,
        Brush ReadBg,
        Brush ReadBorder,
        Brush ReadCodeFg,
        Brush ReadTickFg);

    private static AlarmRowPalette ResolveAlarmPalette(EventEnvelope ev, string code)
    {
        bool isCriticalOrSevere = ev.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY
            || code.StartsWith("ELEC-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("SYS-", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("WX-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("GEAR-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("GEAR-5", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("FIRE-9", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("EMS-9", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("AUTH-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("SENS-4", StringComparison.OrdinalIgnoreCase);

        bool isCautionOrWarning = !isCriticalOrSevere
            && (ev.Severity == AlarmSeverity.WARNING
                || code.StartsWith("WX-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("GEAR-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("MAINT-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("AUTH-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("CREW-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("SENS-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("WO-3", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "LOTO-200", StringComparison.OrdinalIgnoreCase));

        if (isCriticalOrSevere)
        {
            return new AlarmRowPalette(
                UnreadCriticalBgBrush, UnreadCriticalBorderBrush, WhiteBrush, UnreadCriticalTickBrush,
                ReadCriticalBgBrush, ReadCriticalBorderBrush, ReadCriticalCodeBrush, ReadCriticalTickBrush);
        }
        if (isCautionOrWarning)
        {
            return new AlarmRowPalette(
                UnreadWarningBgBrush, UnreadWarningBorderBrush, UnreadWarningCodeBrush, UnreadWarningTickBrush,
                ReadWarningBgBrush, ReadWarningBorderBrush, ReadWarningCodeBrush, ReadWarningTickBrush);
        }
        if (code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase))
        {
            return new AlarmRowPalette(
                UnreadLotoBgBrush, UnreadLotoBorderBrush, WhiteBrush, UnreadLotoTickBrush,
                ReadLotoBgBrush, ReadLotoBorderBrush, ReadLotoCodeBrush, ReadLotoTickBrush);
        }
        if (ev.Severity == AlarmSeverity.INFO
            || code.StartsWith("WX-1", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("MAINT-1", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("USR-", StringComparison.OrdinalIgnoreCase))
        {
            return new AlarmRowPalette(
                UnreadInfoBgBrush, UnreadInfoBorderBrush, UnreadInfoCodeBrush, UnreadInfoTickBrush,
                ReadInfoBgBrush, ReadInfoBorderBrush, ReadInfoCodeBrush, ReadInfoTickBrush);
        }

        return new AlarmRowPalette(
            UnreadAdvisoryBgBrush, UnreadAdvisoryBorderBrush, UnreadAdvisoryCodeBrush, UnreadAdvisoryTickBrush,
            ReadAdvisoryBgBrush, ReadAdvisoryBorderBrush, ReadAdvisoryCodeBrush, ReadAdvisoryTickBrush);
    }

    private void ReactivateAlarm(string eventId, string alarmCode)
    {
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.REACTIVATE_ALARM,
            Payload: new Dictionary<string, string> { ["eventId"] = eventId }));

        LastCommandStatus = res.IsValid
            ? $"Moved alarm [{alarmCode}] back to Active SCADA Alarms for ongoing tracking."
            : (res.RejectionReason ?? "Unable to reactivate alarm.");
    }

    private static AlarmRowItem BuildAlarmRowItem(EventEnvelope ev, HashSet<string> turbineIds, bool isRead)
    {
        string code = string.IsNullOrWhiteSpace(ev.AlarmCode) ? "EVT-000" : ev.AlarmCode;
        var palette = ResolveAlarmPalette(ev, code);

        string sensorSource = ResolveSensorSource(ev);
        var extraMeta = ev.Metadata?
            .Where(kv => !string.Equals(kv.Key, "sensorSource", StringComparison.OrdinalIgnoreCase))
            .Select(kv => $"{kv.Key}: {kv.Value}")
            .ToList();
        string metadataText = extraMeta is { Count: > 0 } ? string.Join(" • ", extraMeta) : "None";

        string? matchingTurbineId = !string.IsNullOrWhiteSpace(ev.TargetEntityId) && turbineIds.Contains(ev.TargetEntityId)
            ? ev.TargetEntityId
            : null;

        return new AlarmRowItem(
            eventId: ev.EventId,
            tickDisplay: $"T+{ev.Tick:D4}",
            alarmCodeDisplay: code,
            severityLabel: ev.Severity.ToString(),
            sourceEngineLabel: ev.SourceEngine.ToString(),
            sensorSourceDisplay: sensorSource,
            impactedUnitDisplay: string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "PLANT-WIDE" : ev.TargetEntityId,
            targetTurbineId: matchingTurbineId,
            eventType: ev.EventType,
            summary: ev.Summary,
            metadataDisplay: metadataText,
            unreadBackgroundBrush: palette.UnreadBg,
            unreadBorderBrush: palette.UnreadBorder,
            unreadCodeForegroundBrush: palette.UnreadCodeFg,
            unreadTickForegroundBrush: palette.UnreadTickFg,
            readBackgroundBrush: palette.ReadBg,
            readBorderBrush: palette.ReadBorder,
            readCodeForegroundBrush: palette.ReadCodeFg,
            readTickForegroundBrush: palette.ReadTickFg,
            rawEvent: ev,
            isRead: isRead);
    }

    private void RefreshSelectedTurbineDetails(ScadaSnapshot snapshot)
    {
        OnPropertyChanged(nameof(HasCommissionedTurbinesVisibility));
        OnPropertyChanged(nameof(EmptyFleetPlaceholderVisibility));

        bool isStandby = snapshot.TurbineFleet.Turbines.Count == 0 && snapshot.PlantBessGrid.SubstationTier <= 0 && snapshot.Tick == 0;
        bool plantEmergActive = snapshot.PlantBessGrid.PlantEmergencyActive;
        var plantEmergPhase = snapshot.PlantBessGrid.PlantEmergencyPhase;
        bool safetyInspPassed = snapshot.PlantBessGrid.PlantSafetyInspectionPassed;
        var activeSafetyInsp = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>()).FirstOrDefault(static o =>
            string.Equals(o.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));

        if (_pendingPlantEmergencyTarget.HasValue)
        {
            bool reconciled = _pendingPlantEmergencyTarget.Value
                ? plantEmergActive
                : (!plantEmergActive || plantEmergPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING);
            if (reconciled)
            {
                _pendingPlantEmergencyTarget = null;
            }
        }

        var pausedOrExec = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;

        if (_pendingPlantEmergencyTarget == true && !plantEmergActive)
        {
            IsPlantEmergencyActive = true;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // GENERAL ALARM: EVACUATION & SEQUENTIAL ISOLATION IN PROGRESS";
            PlantEmergencyButtonLabel = "ISOLATING PLANT...";
            CanPlantEmergencyStop = false;
            PlantEmergencyActionState = pausedOrExec;
            PlantEmergencyStopToolTip = "Plant Emergency Shutdown queued. General alarm, crew evacuation, and sequential isolation starting.";
        }
        else if ((_pendingPlantEmergencyTarget == false || plantEmergPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING) && plantEmergActive)
        {
            IsPlantEmergencyActive = true;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = true;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // SYS ARM INTERLOCK VERIFICATION IN PROGRESS...";
            PlantEmergencyButtonLabel = "SYS ARM";
            CanPlantEmergencyStop = false;
            PlantEmergencyActionState = pausedOrExec;
            PlantEmergencyStopToolTip = "Plant Emergency SYS ARM sequence running across substations, BESS, and fleet interlocks.";
        }
        else if (plantEmergActive)
        {
            IsPlantEmergencyActive = true;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            bool resetReady = plantEmergPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET && safetyInspPassed;
            IsPlantEmergencyResetReady = resetReady;

            if (resetReady)
            {
                PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION PASSED • SYS ARM REQUIRED";
                PlantEmergencyButtonLabel = "SYS ARM";
                CanPlantEmergencyStop = true;
                PlantEmergencyActionState = ActionButtonLifecycleState.IDLE;
                PlantEmergencyStopToolTip = "Execute Plant SYS ARM sequence, release contractor shelter-in-place holds, and re-arm plant operations.";
            }
            else if (plantEmergPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION)
            {
                if (activeSafetyInsp is not null && !string.IsNullOrWhiteSpace(activeSafetyInsp.SafetyInspectionZoneLabel))
                {
                    int areaNum = Math.Clamp(activeSafetyInsp.SafetyInspectionZoneIndex + 1, 1, 7);
                    PlantEmergencyBannerText = $"PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION IN PROGRESS ({activeSafetyInsp.SafetyInspectionZoneLabel} • Area {areaNum}/7)";
                    PlantEmergencyButtonLabel = $"INSPECTING ({areaNum}/7)";
                }
                else if (activeSafetyInsp is not null)
                {
                    PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION DISPATCHED (CREW MOBILIZING)";
                    PlantEmergencyButtonLabel = "INSPECTION QUEUED";
                }
                else
                {
                    PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // PLANT-WIDE SAFETY INSPECTION REQUIRED BEFORE SYS ARM";
                    PlantEmergencyButtonLabel = "INSPECTION REQUIRED";
                }
                CanPlantEmergencyStop = false;
                PlantEmergencyActionState = ActionButtonLifecycleState.LOCKED_RED;
                PlantEmergencyStopToolTip = "Plant Emergency Shutdown active. Dispatch and complete a Plant-Wide Safety Inspection (7 areas) via Dispatch Console before SYS ARM unlocks.";
            }
            else
            {
                PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // GENERAL ALARM: EVACUATION & SEQUENTIAL ISOLATION IN PROGRESS";
                PlantEmergencyButtonLabel = "ISOLATING PLANT...";
                CanPlantEmergencyStop = false;
                PlantEmergencyActionState = pausedOrExec;
                PlantEmergencyStopToolTip = "Plant Emergency Shutdown isolation sequence in progress (evacuation -> BESS idle -> turbine spin-down -> switchyard isolation -> fleet normalization).";
            }
        }
        else
        {
            IsPlantEmergencyActive = false;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Collapsed;
            PlantEmergencyBannerText = string.Empty;
            PlantEmergencyButtonLabel = "PLANT EMERGENCY";
            CanPlantEmergencyStop = !isStandby;
            PlantEmergencyActionState = ActionButtonLifecycleState.IDLE;
            PlantEmergencyStopToolTip = isStandby
                ? "Plant Emergency Shutdown unavailable in standby mode."
                : "Initiate Plant Emergency Shutdown (GENERAL ALARM klaxon, evacuate Plant Crews, shelter contractors, BESS IDLE, Spin-Down / Park turbines, isolate electrical stations, normalize controls). Requires 7-area Plant-Wide Safety Inspection before SYS ARM.";
        }
        PlantEmergencyStopCommand.RaiseCanExecuteChanged();
        UpdateOnlinePlantStatusBar(snapshot);

        var unit = snapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _selectedTurbineId)
            ?? snapshot.TurbineFleet.Turbines.FirstOrDefault();
        if (unit is null)
        {
            _selectedEval = null;
            CanToggleLoto = false;
            CanRestartSelectedUnit = false;
            CanParkSelectedUnit = false;
            CanRebootSelectedPlc = false;
            CanEmergencyStopSelectedUnit = false;
            DerateTurbineCommand.RaiseCanExecuteChanged();
            ParkTurbineCommand.RaiseCanExecuteChanged();
            ToggleLotoCommand.RaiseCanExecuteChanged();
            RestartTurbineCommand.RaiseCanExecuteChanged();
            RebootControllerCommand.RaiseCanExecuteChanged();
            EmergencyStopTurbineCommand.RaiseCanExecuteChanged();
            SelectedTurbineClueSummary = "No turbines commissioned. Open Construction... to build Pad #1.";
            return;
        }
        if (!string.Equals(_selectedTurbineId, unit.TurbineId, StringComparison.Ordinal))
        {
            _selectedTurbineId = unit.TurbineId;
            OnPropertyChanged(nameof(SelectedTurbineId));
        }

        var tel = unit.SafeTelemetry;
        double wakePct = snapshot.WeatherSite.TurbineWindSamples.TryGetValue(unit.TurbineId, out var sample)
            ? sample.WakeDeficitRatio * 100.0
            : 0.0;
        bool isDirectDrive = unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;

        PendingTurbineAction? pendingAction = ResolveAndReconcilePendingTurbineAction(unit, snapshot.Tick);
        var eval = TurbineSupervisoryEligibility.Evaluate(
            unit,
            snapshot.WorkEmergency.ActiveConstructionProject,
            pendingDeratePct: pendingAction?.TargetDeratePct,
            pendingLotoLocked: pendingAction?.TargetLoto,
            pendingEmergencyStop: pendingAction?.IsEmergencyStop == true);
        _selectedEval = eval;
        bool isLoto = eval.IsLotoLocked;

        SelectedTelemetryBoxBackground = isLoto ? LotoSurfaceBgBrush : DefaultPanelAltBrush;
        SelectedTelemetryBoxBorderBrush = isLoto ? LotoBorderBrush : DefaultPanelBorderBrush;
        if (pendingAction?.TargetLoto is bool targetLoto)
        {
            LotoButtonLabel = targetLoto ? "Engaging LOTO..." : "Removing LOTO...";
            CanToggleLoto = false;
        }
        else
        {
            LotoButtonLabel = isLoto ? "Remove LOTO" : "Engage LOTO";
            CanToggleLoto = eval.CanToggleLoto;
        }
        CanRestartSelectedUnit = eval.CanRestart;
        CanParkSelectedUnit = eval.CanPark;
        CanRebootSelectedPlc = eval.CanRebootPlc;
        CanEmergencyStopSelectedUnit = eval.CanEmergencyStop;

        DerateTurbineCommand.RaiseCanExecuteChanged();
        ParkTurbineCommand.RaiseCanExecuteChanged();
        ToggleLotoCommand.RaiseCanExecuteChanged();
        RestartTurbineCommand.RaiseCanExecuteChanged();
        RebootControllerCommand.RaiseCanExecuteChanged();
        EmergencyStopTurbineCommand.RaiseCanExecuteChanged();

        SelectedStateDisplay = isLoto
            ? "LOTO (LOCKED OUT)"
            : unit.TransitionPhase switch
            {
                TurbineTransitionPhase.SPINNING_DOWN_PITCH => "SPINNING DOWN (PITCH)",
                TurbineTransitionPhase.SPINNING_DOWN_BREAKER => "BREAKER TRIPPING",
                TurbineTransitionPhase.SPINNING_DOWN_BRAKE => "ENGAGING BRAKE",
                TurbineTransitionPhase.STARTING_BRAKE_RELEASE => "RELEASING BRAKE",
                TurbineTransitionPhase.STARTING_GRID_SYNC => "SYNCHRONIZING GRID",
                TurbineTransitionPhase.PLC_REBOOTING => "PLC REBOOTING",
                _ => pendingAction is not null ? pendingAction.BadgeText : unit.OperationalState.ToString()
            };
        SelectedStateBrush = isLoto
            ? LotoBrush
            : (unit.TransitionPhase != TurbineTransitionPhase.NONE
                ? InfoAccentBrush
                : (pendingAction is not null
                    ? (pendingAction.IsEmergencyStop ? CriticalBrush : InfoAccentBrush)
                    : GetStateBrush(unit.OperationalState)));
        SelectedPowerHealthDisplay = $"{unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW";

        (SelectedExposureDisplay, SelectedExposureBrush) = unit.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => ($"LEADING EDGE (Wake -{wakePct:F1}%)", WarningBrush),
            WindExposureTier.MID_ARRAY => ($"MID-ARRAY (Wake -{wakePct:F1}%)", InfoAccentBrush),
            _ => ($"TRAILING WAKE (Wake -{wakePct:F1}%)", NominalBrush)
        };

        // Header: "TURBINE // {ID} - {NAME}" (truncating Name cleanly in XAML)
        _turbineModels.TryGetValue(unit.ModelId, out var modelPreset);
        string resolvedUnitName = !string.IsNullOrWhiteSpace(unit.CustomName)
            ? unit.CustomName.Trim()
            : (modelPreset?.DisplayName ?? unit.ModelId);
        SelectedTurbineHeaderPrefix = $"TURBINE // {unit.TurbineId.ToUpperInvariant()}";
        SelectedTurbineHeaderName = $"- {resolvedUnitName}";

        // Exception-only active unit alarm badge
        int unitAlarmCount = 0;
        bool unitHasCriticalAlarm = false;
        foreach (var alarm in snapshot.ActiveAlarms)
        {
            if (string.Equals(alarm.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase))
            {
                unitAlarmCount++;
                if (alarm.Severity >= AlarmSeverity.CRITICAL)
                {
                    unitHasCriticalAlarm = true;
                }
            }
        }
        SelectedUnitAlarmBadgeText = unitAlarmCount > 0 ? $"⚠ {unitAlarmCount}" : string.Empty;
        SelectedUnitAlarmBadgeVisibility = unitAlarmCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectedUnitAlarmBadgeBrush = unitHasCriticalAlarm ? CriticalBrush : WarningBrush;

        // Active Output vs. Rated Max (NO Health %, NO Wear multiplier)
        bool plcOk = unit.PlcHeartbeatOk;
        bool isFaulted = unit.OperationalState == TurbineOperationalState.FAULT_TRIP
            || unit.CatastrophicFailure
            || unit.NacelleFireActive
            || unit.EmergencyStopLockout
            || !plcOk;
        bool isCapped = plcOk && unit.DerateCapPct < 99.5;
        double ratedMw = Math.Max(0.1, unit.RatedPowerMw);
        int outputPct = (int)Math.Round((unit.ActivePowerMw / ratedMw) * 100.0);

        SelectedActivePowerNumber = plcOk ? $"{unit.ActivePowerMw:F2}" : "---";
        SelectedRatedPowerSuffix = $"/ {unit.RatedPowerMw:F1} MW";
        SelectedActivePowerBrush = isFaulted ? CriticalBrush : WhiteBrush;
        SelectedOutputPctLabel = !plcOk
            ? "NO DATA"
            : (isCapped ? $"CAPPED {unit.DerateCapPct:F0}%" : (outputPct > 100 ? $"BOOST {outputPct}%" : $"{outputPct}% OF RATED"));
        SelectedOutputPctBrush = !plcOk
            ? CriticalBrush
            : (isCapped ? WarningBrush : (outputPct > 100 ? NominalBrush : MutedTextBrush));
        SelectedOutputBarPct = plcOk ? Math.Clamp((unit.ActivePowerMw / ratedMw) * 100.0, 0.0, 100.0) : 0.0;
        SelectedOutputBarBrush = isFaulted ? CriticalBrush : (isCapped ? WarningBrush : NominalBrush);

        double localWindMps = sample?.EffectiveWindSpeedMps ?? snapshot.WeatherSite.FreeStreamWindSpeedMps;
        IsSelectedTransitionExecuting = unit.TransitionPhase != TurbineTransitionPhase.NONE || pendingAction is not null;
        if (pendingAction is not null && unit.TransitionPhase == TurbineTransitionPhase.NONE)
        {
            SelectedStatusBadge = pendingAction.BadgeText;
            SelectedStatusDetailText = pendingAction.StatusText;
            SelectedStatusBannerBrush = pendingAction.IsEmergencyStop ? CriticalBrush : NominalBrush;
            SelectedStatusBadgeBg = pendingAction.IsEmergencyStop ? CriticalBgBrush : InfoBgBrush;
        }
        else
        {
            var statusBanner = TurbineStatusFormatter.Evaluate(unit, localWindMps);
            SelectedStatusBadge = statusBanner.BadgeText;
            SelectedStatusDetailText = statusBanner.StatusText;
            SelectedStatusBannerBrush = statusBanner.AccentBrush;
            SelectedStatusBadgeBg = statusBanner.BadgeBackgroundBrush;
        }

        // Compact 3-metric basic telemetry (Local Wind, Rotor Speed, Blade Pitch)
        SelectedLocalWindDisplay = plcOk ? $"{localWindMps:F1} m/s" : "---";
        SelectedRotorRpmDisplay = plcOk ? $"{tel.RotorRpm:F1} RPM" : "---";
        SelectedBladePitchDisplay = !plcOk
            ? "---"
            : (tel.PitchAngleDeg >= 80.0 ? $"{tel.PitchAngleDeg:F0}° FEATH" : $"{tel.PitchAngleDeg:F1}°");

        // Compact Interlock Pills (quiet slate when normal; highlight ONLY on open/locked/fault)
        if (!plcOk)
        {
            SelectedBreakerPillText = "BRK: UNKNOWN";
            (SelectedBreakerPillBg, SelectedBreakerPillBorder, SelectedBreakerPillFg) = (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush);
        }
        else if (unit.BreakerClosed)
        {
            SelectedBreakerPillText = "BRK: CLOSED";
            (SelectedBreakerPillBg, SelectedBreakerPillBorder, SelectedBreakerPillFg) = (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush);
        }
        else
        {
            SelectedBreakerPillText = "BRK: OPEN";
            (SelectedBreakerPillBg, SelectedBreakerPillBorder, SelectedBreakerPillFg) = (StatusWarnBgBrush, WarningBrush, StatusWarnFgBrush);
        }

        if (isLoto)
        {
            SelectedLotoPillText = "LOTO: LOCKED";
            (SelectedLotoPillBg, SelectedLotoPillBorder, SelectedLotoPillFg) = (LotoPillBgBrush, LotoBrush, WhiteBrush);
        }
        else
        {
            SelectedLotoPillText = "LOTO: CLEAR";
            (SelectedLotoPillBg, SelectedLotoPillBorder, SelectedLotoPillFg) = (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush);
        }

        if (plcOk)
        {
            SelectedPlcPillText = "PLC: OK";
            (SelectedPlcPillBg, SelectedPlcPillBorder, SelectedPlcPillFg) = (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush);
        }
        else
        {
            SelectedPlcPillText = "PLC: FAULT";
            (SelectedPlcPillBg, SelectedPlcPillBorder, SelectedPlcPillFg) = (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush);
        }

        SelectedOilTitleDisplay = isDirectDrive ? "Main Bearing Lube (Direct-Drive)" : "Gearbox Oil Reservoir";
        SelectedOilLevelPct = Math.Clamp(tel.GearboxOilLevelPct, 0.0, 100.0);
        SelectedOilDetailDisplay = $"{tel.GearboxOilLevelPct:F1}%  •  {tel.GearboxOilTempC:F1} °C  •  {tel.GearboxOilPressureBar:F2} bar";
        SelectedOilBrush = (unit.NacelleFireActive || unit.CatastrophicFailure || tel.GearboxOilLevelPct <= 15.0)
            ? CriticalBrush
            : (tel.GearboxOilLevelPct <= 30.0 ? WarningBrush : NominalBrush);

        SelectedComponentTempsDisplay = $"Rotor {tel.RotorRpm:F1} RPM ({tel.PitchAngleDeg:F0}°) • Stator {tel.StatorWindingTempC:F0}°C • Conv {tel.ConverterTempC:F0}°C";
        SelectedProtectionDisplay = $"Breaker: {(unit.BreakerClosed ? "CLOSED" : "OPEN")} • LOTO: {(unit.LotoLocked ? "LOCKED" : "CLEAR")} • PLC: {(unit.PlcHeartbeatOk ? "OK" : "COMMS LOSS")}";

        string structureInfo = unit.InspectedSealIntegrityPct.HasValue
            ? (unit.InspectedSealIntegrityPct.Value < 75.0
                ? $"Defect Found ({unit.InspectedSealIntegrityPct.Value:F0}%)"
                : "Inspected OK")
            : "Nominal";
        SelectedSealDisplay = $"Nacelle Structure: {structureInfo} • Moisture: {(unit.NacelleMoistureAlert ? "ALERT" : "NORMAL")}";

        int lastMin = Math.Clamp(unit.LastServiceMinuteOfDay, 0, 1439);
        string compLabel = unit.LastComplianceInspectionDay == 0 ? "Day 0" : $"Day {unit.LastComplianceInspectionDay}";
        SelectedLastServiceDisplay = $"Service: Day {unit.LastServiceDay} {lastMin / 60:D2}:{lastMin % 60:D2} • Comp: {compLabel} (Due D{unit.NextComplianceDueDay})";

        if (unit.NacelleFireActive)
        {
            SelectedHazardText = "EMERGENCY: NACELLE / GEARBOX FIRE ACTIVE";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.EmergencyStopLockout)
        {
            string insp = unit.EmergencyInspectionCompleted ? "DONE" : "REQ";
            string rep = unit.EmergencyRepairCompleted ? "DONE" : "REQ";
            SelectedHazardText = $"E-STOP CONTROL LOCKOUT | Inspection: {insp} • Mechanical Repair: {rep}";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.CatastrophicFailure)
        {
            SelectedHazardText = "CATASTROPHIC DRIVETRAIN SEIZURE | UNIT OFFLINE";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (!plcOk)
        {
            SelectedHazardText = "CONTROLLER COMMS LOSS: Nacelle PLC is offline. Try a remote PLC Reboot in View Details or dispatch a crew.";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (tel.GearboxOilLevelPct <= 15.0)
        {
            SelectedHazardText = $"CRITICAL OIL LEVEL ({tel.GearboxOilLevelPct:F1}%) | Seizure/Fire Risk";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (tel.GearboxOilLevelPct <= 30.0)
        {
            SelectedHazardText = $"LOW GEAR OIL ({tel.GearboxOilLevelPct:F1}%) | Schedule Lubrication Service";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardWarnBgBrush, WarningBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.NacelleMoistureAlert)
        {
            SelectedHazardText = "NACELLE MOISTURE ALERT | Inspect Enclosure & Weather Seals in View Details";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardWarnBgBrush, WarningBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.InspectedSealIntegrityPct.HasValue && unit.InspectedSealIntegrityPct.Value < 75.0)
        {
            SelectedHazardText = $"WEATHER SEAL DEFECT ({unit.InspectedSealIntegrityPct.Value:F0}%) | Schedule Enclosure Reseal";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardWarnBgBrush, WarningBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else
        {
            SelectedHazardText = string.Empty;
            SelectedHazardVisibility = Visibility.Collapsed;
        }

        SelectedTurbineClueSummary =
            $"State: {unit.OperationalState} | Power: {unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW | " +
            $"Wind: {localWindMps:F1} m/s | Rotor: {tel.RotorRpm:F1} RPM | Pitch: {tel.PitchAngleDeg:F1}°";
    }

    private void RefreshPlantCrewSummary(ScadaSnapshot snapshot)
    {
        var roster = snapshot.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster();
        var plantCrews = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        if (plantCrews.Count == 0)
        {
            PlantCrewSummaryDisplay = "Plant Workforce: No active crews";
            PlantCrewSummaryBrush = OfflineBrush;
            return;
        }

        var primary = plantCrews[0];
        int ready = plantCrews.Count(static c => c.Status == CrewOperationalStatus.NOMINAL);
        string primaryStatusLabel = primary.Status == CrewOperationalStatus.CREW_REST ? "CREW REST" : primary.Status.ToString();
        PlantCrewSummaryDisplay = plantCrews.Count == 1
            ? $"{primary.DisplayName}: {primaryStatusLabel} (Stamina {primary.FatiguePct:F0}%)"
            : $"Plant Crews Ready: {ready}/{plantCrews.Count} (Avg Stamina {snapshot.WorkEmergency.CrewFatiguePct:F0}%)";
        PlantCrewSummaryBrush = primary.Status switch
        {
            CrewOperationalStatus.EMERGENCY => CriticalBrush,
            CrewOperationalStatus.FATIGUED => WarningBrush,
            CrewOperationalStatus.WORKING => InfoAccentBrush,
            CrewOperationalStatus.UNAVAILABLE or CrewOperationalStatus.CREW_REST => LotoBrush,
            _ => NominalBrush
        };
    }

    private void RefreshElectricalAssets(ScadaSnapshot snapshot)
    {
        var assets = snapshot.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();
        var rows = new List<ElectricalAssetRowItem>(assets.Count);
        foreach (var a in assets)
        {
            string capturedId = a.AssetId;
            string capturedName = a.DisplayName;
            bool isLoto = a.LotoLocked;
            bool isIsolated = !a.BreakerClosed;

            // Reconcile pending breaker or Electrical LOTO transitions strictly on engine confirmation, interlock/emergency block, or tracker rejection.
            string assetScope = a.AssetId.ToUpperInvariant();
            string breakerMutex = $"{assetScope}:BREAKER";
            string lotoMutex = $"{assetScope}:ELEC_LOTO";
            var activeActuators = snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>();
            bool breakerRejectedOnSnapshot = activeActuators.Any(r =>
                string.Equals(r.MutexGroupKey, breakerMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);
            bool lotoRejectedOnSnapshot = activeActuators.Any(r =>
                string.Equals(r.MutexGroupKey, lotoMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);

            bool? pendingBreakerTarget = null;
            if (_pendingBreakerTargets.TryGetValue(a.AssetId, out var pb))
            {
                bool isBessEmergencyReconnect = string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                    && snapshot.PlantBessGrid.PlantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                        or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                        or PlantEmergencyPhase.STEP_9_SYS_ARMING;
                bool blockedByEmergency = snapshot.PlantBessGrid.PlantEmergencyActive && !isBessEmergencyReconnect;
                bool blockedByBlackout = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    && !(pb.TargetClosed && string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase) && snapshot.PlantBessGrid.BessSocPct > 10.0 && !snapshot.PlantBessGrid.BessThermalLockoutActive);
                bool blocked = blockedByBlackout
                    || (pb.TargetClosed && (blockedByEmergency || a.LotoLocked || a.Faulted || a.EmergencyLockout || a.FireActive));
                bool settledOnLaterTick = snapshot.Tick > pb.IssuedTick
                    && !_session.ActionButtons.TryGetPendingByMutex(breakerMutex, out _);
                if (a.BreakerClosed == pb.TargetClosed || breakerRejectedOnSnapshot || (snapshot.Tick > pb.IssuedTick && blocked) || settledOnLaterTick)
                {
                    _pendingBreakerTargets.Remove(a.AssetId);
                }
                else
                {
                    pendingBreakerTarget = pb.TargetClosed;
                }
            }

            bool? pendingLotoTarget = null;
            if (_pendingElectricalLotoTargets.TryGetValue(a.AssetId, out var pl))
            {
                bool blocked = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    || (pl.TargetLocked && a.BreakerClosed);
                bool settledOnLaterTick = snapshot.Tick > pl.IssuedTick
                    && !_session.ActionButtons.TryGetPendingByMutex(lotoMutex, out _);
                if (a.LotoLocked == pl.TargetLocked || lotoRejectedOnSnapshot || (snapshot.Tick > pl.IssuedTick && blocked) || settledOnLaterTick)
                {
                    _pendingElectricalLotoTargets.Remove(a.AssetId);
                }
                else
                {
                    pendingLotoTarget = pl.TargetLocked;
                }
            }

            var (statusLabel, statusBrush, rowBg) = a.FireActive
                ? ("FIRE!", CriticalBrush, CriticalBgBrush)
                : (a.Faulted || a.EmergencyLockout
                    ? ("FAULT LOCKOUT", CriticalBrush, NeutralRowBgBrush)
                    : (pendingLotoTarget.HasValue
                        ? (pendingLotoTarget.Value ? ("LOCKING LOTO...", InfoAccentBrush, InfoBgBrush) : ("REMOVING LOTO...", InfoAccentBrush, InfoBgBrush))
                        : (pendingBreakerTarget.HasValue
                            ? (pendingBreakerTarget.Value ? ("CLOSING...", InfoAccentBrush, InfoBgBrush) : ("OPENING...", InfoAccentBrush, InfoBgBrush))
                            : (isLoto
                                ? ("LOTO (LOCKED)", LotoBrush, LotoSurfaceBgBrush)
                                : (isIsolated
                                    ? ("ISOLATED", WarningBrush, Brushes.Transparent)
                                    : ("ENERGIZED", NominalBrush, Brushes.Transparent))))));

            string isolateBtnLabel = pendingBreakerTarget.HasValue
                ? (pendingBreakerTarget.Value ? "Closing..." : "Opening...")
                : (a.BreakerClosed ? "Isolate / Open" : "Restore / Close");
            bool canIsolateOrRestore = !pendingBreakerTarget.HasValue
                && !pendingLotoTarget.HasValue
                && (a.BreakerClosed || (!a.LotoLocked && !a.Faulted && !a.EmergencyLockout && !a.FireActive));

            string lotoBtnLabel = pendingLotoTarget.HasValue
                ? (pendingLotoTarget.Value ? "Engaging LOTO..." : "Removing LOTO...")
                : (isLoto ? "Remove LOTO" : "Engage LOTO");
            bool canToggleLoto = !pendingLotoTarget.HasValue
                && !pendingBreakerTarget.HasValue
                && (isLoto || isIsolated);

            rows.Add(new ElectricalAssetRowItem(
                AssetId: a.AssetId,
                DisplayName: a.DisplayName,
                VoltageClass: a.VoltageClass,
                ScopeDisplay: a.LinkedFeederOrScope,
                StatusLabel: statusLabel,
                StatusBrush: statusBrush,
                RowBackgroundBrush: rowBg,
                IsolateButtonLabel: isolateBtnLabel,
                CanIsolateOrRestore: canIsolateOrRestore,
                LotoButtonLabel: lotoBtnLabel,
                CanToggleLoto: canToggleLoto,
                IsolateOrRestoreCommand: new RelayCommand(_ => ToggleElectricalIsolation(capturedId, a.BreakerClosed)),
                ToggleLotoCommand: new RelayCommand(_ => ToggleElectricalLoto(capturedId, capturedName, isLoto))));
        }

        SyncCollectionInPlace(ElectricalAssets, rows);

        // Update quick System-Level Grid Breaker & BESS controls in WP-DETAIL-CARD (with immediate pending feedback).
        (string Label, Brush Brush) FormatQuickBreaker(string prefix, ElectricalAssetState? a)
        {
            if (a is null) return ($"{prefix}: CLOSED", NominalBrush);
            if (a.FireActive) return ($"{prefix}: FIRE!", CriticalBrush);
            if (a.Faulted || a.EmergencyLockout) return ($"{prefix}: FAULT", CriticalBrush);
            if (_pendingElectricalLotoTargets.TryGetValue(a.AssetId, out var pl))
            {
                return (pl.TargetLocked ? $"{prefix}: LOCKING..." : $"{prefix}: UNLOCKING...", InfoAccentBrush);
            }
            if (_pendingBreakerTargets.TryGetValue(a.AssetId, out var pb))
            {
                return (pb.TargetClosed ? $"{prefix}: CLOSING..." : $"{prefix}: OPENING...", InfoAccentBrush);
            }
            if (a.LotoLocked) return ($"{prefix}: LOTO", LotoBrush);
            return a.BreakerClosed ? ($"{prefix}: CLOSED", NominalBrush) : ($"{prefix}: OPEN", WarningBrush);
        }

        var sub = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        var fa = assets.FirstOrDefault(a => string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase));
        var fb = assets.FirstOrDefault(a => string.Equals(a.AssetId, "FDR-002", StringComparison.OrdinalIgnoreCase));
        var bess = assets.FirstOrDefault(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));

        (SubstationBreakerLabel, SubstationBreakerBrush) = FormatQuickBreaker("138kV POI", sub);
        (FeederABreakerLabel, FeederABreakerBrush) = FormatQuickBreaker("Feeder A", fa);
        (FeederBBreakerLabel, FeederBBreakerBrush) = FormatQuickBreaker("Feeder B", fb);
        (BessBreakerLabel, BessBreakerBrush) = FormatQuickBreaker("BESS Brk", bess);

        var plant = snapshot.PlantBessGrid;
        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        bool bessHealthyAndClosed = hasBess
            && (bess is null || (bess.BreakerClosed && !bess.LotoLocked && !bess.Faulted && !bess.EmergencyLockout && !bess.FireActive));
        bool bessAvailable = bessHealthyAndClosed && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED;
        bool plantEmergencyAllowsBess = !plant.PlantEmergencyActive
            || plant.PlantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                or PlantEmergencyPhase.STEP_9_SYS_ARMING;
        bool canBlackStartFromBess = bessHealthyAndClosed
            && plantEmergencyAllowsBess
            && !plant.BessThermalLockoutActive
            && plant.BessSocPct > 10.0;

        CanCommandBess = (bessAvailable && plantEmergencyAllowsBess) || canBlackStartFromBess;
        CanCommandBessEmergencyCapableModes = bessAvailable
            && plantEmergencyAllowsBess
            && plant.AuxBusSource != AuxBusSource.BESS_ISLANDED_PCS;
        CanCommandBessNormalModes = CanCommandBessEmergencyCapableModes && !plant.PlantEmergencyActive;

        // Reconcile pending BESS PCS mode strictly once the engine confirms, locks out, or rejects.
        if (_pendingBessMode.HasValue)
        {
            string pendingBessTag = $"ACTION_BTN:BESS:PCS_MODE:{_pendingBessMode.Value.ToString().ToUpperInvariant()}";
            var trackerState = _session.ActionButtons.ResolveState(
                pendingBessTag,
                "BES-001",
                isConfirmedOnSnapshot: plant.BessPcsMode == _pendingBessMode.Value);
            bool trackerRejected = trackerState == ActionButtonLifecycleState.REJECTED;
            if (!bessAvailable || plant.BessPcsMode == _pendingBessMode.Value || trackerRejected)
            {
                _pendingBessMode = null;
            }
        }

        string auxShort = plant.AuxBusSource switch
        {
            AuxBusSource.BESS_ISLANDED_PCS => "BESS ISLAND",
            AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL GEN",
            AuxBusSource.UPS_BATTERY => "UPS",
            AuxBusSource.DE_ENERGIZED => "DEAD BUS",
            _ => "GRID AUX"
        };

        bool bessSwitching = _pendingBessMode.HasValue && _pendingBessMode.Value != plant.BessPcsMode;
        BessPcsMode displayBessMode = _pendingBessMode ?? plant.BessPcsMode;

        string modeShort = bessSwitching
            ? $"SWITCHING → {FormatBessModeShort(_pendingBessMode!.Value)}..."
            : plant.BessPcsMode switch
            {
                BessPcsMode.AUTO_PLANT_BALANCE => $"AUTO ({plant.AutoBalanceSubState})",
                BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => plant.PoiImportMw > 0.05
                    ? $"CHARGING (GRID IMPORT {plant.PoiImportMw:0.#} MW)"
                    : $"CHARGING (-{plant.BessRatedPowerMw:0.#} MW)",
                BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => $"DISCHARGING (+{plant.BessRatedPowerMw:0.#} MW)",
                BessPcsMode.ISLANDED_BLACK_START => "BLACK-START AUX",
                BessPcsMode.FAULT_ISOLATED => "ISOLATED / LOTO",
                _ => "IDLE STANDBY"
            };
        BessSystemSummaryDisplay = !hasBess
            ? (plant.SubstationTier <= 0
                ? "NO SUBSTATION / NO BESS INSTALLED • Open Construction..."
                : $"NO BESS INSTALLED • Open Construction... to add BESS • {auxShort}")
            : $"BESS {plant.BessSocPct:F1}% ({plant.BessRatedPowerMw:F0}MW/{plant.BessCapacityMwh:F0}MWh) • {modeShort} • {auxShort}";
        BessSystemBrush = !hasBess
            ? MutedTickBrush
            : (!bessAvailable
                ? (bess?.LotoLocked == true ? LotoBrush : WarningBrush)
                : (bessSwitching
                    ? InfoAccentBrush
                    : (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE && plant.AutoBalanceSubState == BessAutoBalanceSubState.INHIBITED
                        ? WarningBrush
                        : (plant.BessSocPct < 20.0 ? WarningBrush : (plant.BessPcsMode == BessPcsMode.IDLE ? InfoAccentBrush : NominalBrush)))));

        bool autoActive = displayBessMode == BessPcsMode.AUTO_PLANT_BALANCE;
        bool idleActive = displayBessMode == BessPcsMode.IDLE;
        bool chargeActive = displayBessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT;
        bool dischargeActive = displayBessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE;
        bool blkStartActive = displayBessMode == BessPcsMode.ISLANDED_BLACK_START;

        BessAutoBorder = autoActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessIdleBorder = idleActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessChargeBorder = chargeActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessDischargeBorder = dischargeActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessBlackStartBorder = blkStartActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;

        ScadaButtonVisualState activeState = bessSwitching ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected;
        BessAutoVisualState = _errorBessMode == BessPcsMode.AUTO_PLANT_BALANCE
            ? ScadaButtonVisualState.Error
            : (autoActive ? activeState : ScadaButtonVisualState.Normal);
        BessIdleVisualState = _errorBessMode == BessPcsMode.IDLE
            ? ScadaButtonVisualState.Error
            : (idleActive ? activeState : ScadaButtonVisualState.Normal);
        BessChargeVisualState = _errorBessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
            ? ScadaButtonVisualState.Error
            : (chargeActive ? activeState : ScadaButtonVisualState.Normal);
        BessDischargeVisualState = _errorBessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE
            ? ScadaButtonVisualState.Error
            : (dischargeActive ? activeState : ScadaButtonVisualState.Normal);
        BessBlackStartVisualState = _errorBessMode == BessPcsMode.ISLANDED_BLACK_START
            ? ScadaButtonVisualState.Error
            : (blkStartActive ? activeState : ScadaButtonVisualState.Normal);
        _errorBessMode = null;
    }

    private void RefreshPlantWideOverview(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        var wx = snapshot.WeatherSite;
        var turbines = snapshot.TurbineFleet.Turbines;
        var kpis = snapshot.PlantKpis;

        int totalUnits = turbines.Count;
        int onlineUnits = turbines.Count(static t =>
            t.OperationalState is TurbineOperationalState.NOMINAL
                or TurbineOperationalState.POWER_MAX
                or TurbineOperationalState.DERATED
                or TurbineOperationalState.CURTAILMENT);
        int curtailedUnits = turbines.Count(static t => t.OperationalState == TurbineOperationalState.CURTAILMENT);
        int lotoUnits = turbines.Count(static t => t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE);
        int faultUnits = turbines.Count(static t =>
            t.OperationalState == TurbineOperationalState.FAULT_TRIP
            || t.CatastrophicFailure
            || t.NacelleFireActive
            || t.EmergencyStopLockout);
        double fleetRatedMw = turbines.Sum(static t => t.RatedPowerMw);

        PlantOverviewBadgeDisplay = plant.SubstationTier <= 0
            ? $"NO SUBSTATION (TIER 0)  •  {onlineUnits}/{totalUnits} ONLINE"
            : $"SUB TIER {plant.SubstationTier}  •  {onlineUnits}/{totalUnits} ONLINE";
        PlantOverviewBadgeBrush = faultUnits > 0 || plant.UtilityBlackoutActive
            ? CriticalBrush
            : (lotoUnits > 0 || curtailedUnits > 0 ? WarningBrush : NominalBrush);

        PlantStatGenValue = $"{kpis.TotalOutputMw:F1} / {fleetRatedMw:F0} MW";
        PlantStatGenSub = $"Avail {kpis.PlantAvailabilityPct:F0}% • CF {kpis.CapacityFactorPct:F0}%";

        PlantStatDemandValue = $"{plant.GridDemandMw:F1} MW";
        PlantStatDemandSub = $"Cap {plant.MaxExportMw:F0} • Ext {plant.ExternalGridFeedMw:F1} MW";

        double netPerHourUsd = (plant.TickRevenueUsd - plant.TickOpexUsd) * 60.0;
        string netSign = netPerHourUsd >= 0.0 ? "+" : "-";
        PlantStatMarketValue = $"${plant.SpotPriceUsdPerMwh:F1}/MWh";
        PlantStatMarketSub = $"Net {netSign}${Math.Abs(netPerHourUsd):N0}/hr • PPA {plant.PpaShareRatio * 100.0:F0}%";
        PlantStatMarketBrush = plant.SpotPriceUsdPerMwh < 0.0
            ? CriticalBrush
            : (plant.SpotPriceUsdPerMwh < 15.0 ? WarningBrush : NominalBrush);

        PlantStatFleetValue = $"{onlineUnits} / {totalUnits} Online";
        PlantStatFleetSub = $"Curt {curtailedUnits} • LOTO {lotoUnits} • Flt {faultUnits}";
        PlantStatFleetBrush = faultUnits > 0
            ? CriticalBrush
            : (lotoUnits > 0 || curtailedUnits > 0 ? WarningBrush : NominalBrush);

        string auxShort = plant.AuxBusSource switch
        {
            AuxBusSource.BESS_ISLANDED_PCS => "BESS ISL",
            AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL",
            AuxBusSource.UPS_BATTERY => "UPS",
            AuxBusSource.DE_ENERGIZED => "DEAD BUS",
            _ => "GRID AUX"
        };
        bool hasInstalledBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        PlantStatBessValue = hasInstalledBess
            ? $"{plant.BessSocPct:F0}% ({plant.BessRatedPowerMw:F0} MW)"
            : "Not Built";
        PlantStatBessSub = hasInstalledBess
            ? $"SoH {plant.BessSohPct:F1}% • {auxShort}"
            : "Use Construction...";
        PlantStatBessBrush = !hasInstalledBess
            ? MutedTickBrush
            : (plant.BessOffGasDetected || plant.BessThermalLockoutActive || plant.AuxBusSource == AuxBusSource.DE_ENERGIZED
                ? CriticalBrush
                : (plant.BessHvacFaulted || plant.BessSocPct < 20.0 ? WarningBrush : NominalBrush));

        string curtShort = plant.ActiveCurtailmentCause switch
        {
            CurtailmentCause.AGC_GRID_ORDER => "AGC",
            CurtailmentCause.TRANSMISSION_CONGESTION => "CONG",
            CurtailmentCause.ECONOMIC_FLOOR => "ECON",
            CurtailmentCause.MANUAL_POI_CAP => "MANUAL",
            _ => (wx.WildlifeCurtailmentActive ? "WILDLIFE"
                : (wx.ShadowFlickerWindowActive && wx.ShadowFlickerCurtailmentEnabled ? "FLICKER" : "NONE"))
        };
        PlantStatWeatherValue = $"{wx.AmbientTempC:F1}°C • {wx.FreeStreamWindSpeedMps:F1} m/s";
        PlantStatWeatherSub = $"WO {snapshot.WorkEmergency.ActiveWorkOrderCount} • Curt: {curtShort}";

        var assets = plant.ElectricalAssets is { Count: > 0 }
            ? plant.ElectricalAssets
            : DispatchPricingPolicy.CreateDefaultElectricalAssets();
        var abnormal = new List<string>();
        bool anyCritical = plant.UtilityBlackoutActive;
        bool anyLotoOnly = false;
        foreach (var a in assets)
        {
            if (a.FireActive) { abnormal.Add($"{a.AssetId}[FIRE]"); anyCritical = true; }
            else if (a.Faulted || a.EmergencyLockout) { abnormal.Add($"{a.AssetId}[FAULT]"); anyCritical = true; }
            else if (a.LotoLocked) { abnormal.Add($"{a.AssetId}[LOTO]"); anyLotoOnly = true; }
            else if (!a.BreakerClosed) { abnormal.Add($"{a.AssetId}[OPEN]"); }
        }

        if (plant.UtilityBlackoutActive)
        {
            PlantSwitchyardSummary = abnormal.Count > 0
                ? $"138kV UTILITY BLACKOUT  •  {string.Join(", ", abnormal)}"
                : "138 kV UTILITY BLACKOUT | Aux Bus and Ramp-In available in BESS & Switchyard";
            PlantSwitchyardBrush = CriticalBrush;
        }
        else if (abnormal.Count > 0)
        {
            PlantSwitchyardSummary = $"Switchyard Isolation: {string.Join(", ", abnormal)}  •  Manage in BESS & Switchyard";
            PlantSwitchyardBrush = anyCritical ? CriticalBrush : (anyLotoOnly ? LotoBrush : WarningBrush);
        }
        else
        {
            int feederCount = assets.Count(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase));
            PlantSwitchyardSummary = $"Switchyard: ALL BREAKERS CLOSED (POI, BESS, {feederCount} Feeders)  •  Alarm Rail: {kpis.ActiveAlarmCount} active";
            PlantSwitchyardBrush = NominalBrush;
        }

        // Compute BL-068 / BL-086 Hero KPIs, Hybrid 1 Moving-Pip Power Balance, Split-Color Price & Calm Status Strip
        var balance = PlantOverviewMetricsCalculator.ComputePowerBalance(snapshot);
        var price = PlantOverviewMetricsCalculator.ComputeMarketPrice(snapshot);
        var strip = PlantOverviewMetricsCalculator.ComputeStatusStrip(snapshot);
        var cash = PlantOverviewMetricsCalculator.ComputeCashBalance(snapshot, IsStandbyMode);
        _latestPowerBalance = balance;
        _latestMarketPrice = price;

        PlantOverviewFleetBadgeText = strip.FleetBadgeText;
        PlantOverviewBadgeBrush = strip.FleetBadgeSeverity switch
        {
            OverviewStatusSeverity.CRITICAL => CriticalBrush,
            OverviewStatusSeverity.WARNING => WarningBrush,
            _ => NominalBrush
        };

        PlantHeroGenNumber = $"{balance.GenerationMw:F1}";
        PlantHeroGenBrush = balance.IsBlackout
            ? CriticalBrush
            : (balance.IsCurtailed ? WarningBrush : WhiteBrush);
        PlantHeroGenPipBrush = balance.ZoneKind == PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS || balance.IsBlackout
            ? CriticalBrush
            : (balance.IsCurtailed ? WarningBrush : NominalBrush);
        PlantHeroGenBorderBrush = balance.IsBlackout
            ? CriticalBrush
            : (balance.IsCurtailed ? WarningBrush : HeroNeutralBorderBrush);

        PlantHeroDemandNumber = $"{balance.GridDemandMw:F1}";
        PlantHeroCashRateText = cash.FormattedNetPerHour;
        PlantHeroCashRateBrush = IsStandbyMode
            ? MutedTextBrush
            : (cash.IsNegativeCashflow ? CriticalBrush : NominalBrush);
        (PlantHeroCashBgBrush, PlantHeroCashBorderBrush, PlantHeroCashValueBrush) = cash.Severity switch
        {
            OverviewStatusSeverity.CRITICAL => (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush),
            OverviewStatusSeverity.WARNING => (StatusWarnBgBrush, WarningBrush, StatusWarnFgBrush),
            _ => (HeroTileBgBrush, HeroNeutralBorderBrush, WhiteBrush)
        };
        PlantBalanceHeaderText = balance.HeaderContextText;
        PlantBalanceBadgeText = balance.BalanceBadgeText;
        PlantBalanceBadgeBrush = balance.ZoneKind switch
        {
            PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS or PowerBalanceZoneKind.BLACKOUT_OFFLINE => CriticalBrush,
            PowerBalanceZoneKind.DEFICIT_EXTERNAL => SkyBlueBrush,
            _ => NominalBrush
        };

        PlantHeroPriceNumber = price.FormattedPrice;
        PlantHeroPriceTierLabel = price.TierLabel;
        PlantHeroPriceBrush = price.Tier switch
        {
            MarketPriceTier.NEGATIVE => CriticalBrush,
            MarketPriceTier.LOW or MarketPriceTier.HIGH => WarningBrush,
            MarketPriceTier.GRID_OFFLINE => OfflineBrush,
            _ => NominalBrush
        };
        // Restrained exception border: ONLY Market Price card border turns red on negative LMP (or amber on high >= $85).
        PlantHeroPriceBorderBrush = price.ShowRedCardBorder
            ? CriticalBrush
            : (price.ShowAmberCardBorder ? WarningBrush : HeroNeutralBorderBrush);

        PlantStatusStripText = strip.SummaryText;
        (PlantStatusStripBgBrush, PlantStatusStripBorderBrush, PlantStatusStripFgBrush) = strip.Severity switch
        {
            OverviewStatusSeverity.CRITICAL => (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush),
            OverviewStatusSeverity.WARNING => (StatusWarnBgBrush, WarningBrush, StatusWarnFgBrush),
            _ => (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush)
        };
    }

    private static string FormatBessModeShort(BessPcsMode mode) => mode switch
    {
        BessPcsMode.AUTO_PLANT_BALANCE => "AUTO",
        BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => "CHARGE",
        BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => "DISCHARGE",
        BessPcsMode.ISLANDED_BLACK_START => "BLACK-START",
        BessPcsMode.FAULT_ISOLATED => "ISOLATED",
        _ => "IDLE"
    };
}
