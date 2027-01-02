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
        lock (_collectionSync)
        {
            ApplySnapshotCore(snapshot);
        }
    }

    private void ApplySnapshotCore(ScadaSnapshot snapshot)
    {
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        // Keep speed indicator & active outline synchronized with the session host (including auto-1X slowdowns).
        SyncPlaybackState();

        int mins = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);
        int hh = mins / 60;
        int mm = mins % 60;
        TickDisplay = _session.IsStandbyMode
            ? "STANDBY // OFFLINE"
            : (_debugModeEnabled
                ? $"DAY {snapshot.WeatherSite.DayNumber:D2}  {hh:D2}:{mm:D2} (T+{snapshot.Tick:D4})"
                : $"DAY {snapshot.WeatherSite.DayNumber:D2}  {hh:D2}:{mm:D2}");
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

        RefreshTurbineMatrix(snapshot);

        // Preserve selected alarm, expansion, and read/seen status across live ticks without acknowledging alarms
        // and read directly from 3-channel ActiveAlerts + ActiveMessages projections (with legacy fallback for synthetic snapshots).
        string? prevAlarmId = _selectedAlarmId;
        IReadOnlyList<EventEnvelope> alertEvents;
        IReadOnlyList<EventEnvelope> messageEvents;
        bool hasSyntheticActiveAlarms = snapshot.ActiveAlarms is { Count: > 0 }
            && (snapshot.ActiveAlerts is null || snapshot.ActiveAlerts.Count == 0)
            && (snapshot.ActiveMessages is null || snapshot.ActiveMessages.Count == 0);
        if (!hasSyntheticActiveAlarms && (snapshot.ActiveAlerts is not null || snapshot.ActiveMessages is not null))
        {
            alertEvents = snapshot.SafeActiveAlerts;
            messageEvents = snapshot.SafeActiveMessages;
        }
        else
        {
            var splitAlerts = new List<EventEnvelope>();
            var splitMsgs = new List<EventEnvelope>();
            foreach (var ev in snapshot.ActiveAlarms ?? Array.Empty<EventEnvelope>())
            {
                var route = ScadaEventRouter.Classify(ev);
                if (route == ScadaEventRoute.Alert) splitAlerts.Add(ev);
                else if (route == ScadaEventRoute.Message) splitMsgs.Add(ev);
            }
            alertEvents = splitAlerts;
            messageEvents = splitMsgs;
        }

        var activeEventIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < alertEvents.Count; i++)
        {
            activeEventIds.Add(alertEvents[i].EventId);
            if (alertEvents[i].IsRead) _readAlarmEventIds.Add(alertEvents[i].EventId);
        }
        for (int i = 0; i < messageEvents.Count; i++)
        {
            activeEventIds.Add(messageEvents[i].EventId);
            if (messageEvents[i].IsRead) _readAlarmEventIds.Add(messageEvents[i].EventId);
        }
        _readAlarmEventIds.IntersectWith(activeEventIds);

        bool anyNewAlert = false;
        bool anyNewMessage = false;
        if (_hasSeededSessionEvents)
        {
            for (int i = 0; i < alertEvents.Count; i++)
            {
                if (_knownSessionEventIds.Add(alertEvents[i].EventId))
                {
                    anyNewAlert = true;
                }
            }
            for (int i = 0; i < messageEvents.Count; i++)
            {
                if (_knownSessionEventIds.Add(messageEvents[i].EventId))
                {
                    anyNewMessage = true;
                }
            }
        }
        else
        {
            _hasSeededSessionEvents = true;
            foreach (string id in activeEventIds)
            {
                _knownSessionEventIds.Add(id);
            }
        }

        var prevExpandedAlerts = ActiveAlarms.Where(static a => a.IsExpanded).Select(static a => a.EventId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prevExpandedMsgs = ActiveMessages.Where(static m => m.IsExpanded).Select(static m => m.EventId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string activeLocale = _messageCatalog.Locale;

        SyncNewestFirstInPlace(
            ActiveAlarms,
            alertEvents,
            static a => a.EventId,
            static r => r.EventId,
            a =>
            {
                var row = BuildAlarmRowItem(a, snapshot, turbineIds, a.IsRead || _readAlarmEventIds.Contains(a.EventId), _messageCatalog, isMessage: false);
                if (prevExpandedAlerts.Contains(a.EventId)) row.IsExpanded = true;
                return row;
            },
            (existing, src) =>
            {
                if (existing.IsExpanded)
                {
                    existing.Mai = ScadaAlertMaiResolver.TryResolve(existing.Card, snapshot);
                }
                bool nextRead = src.IsRead || _readAlarmEventIds.Contains(src.EventId);
                return !_forceHistoryRebuild
                    && existing.IsRead == nextRead
                    && existing.RawEvent.Tick == src.Tick
                    && existing.RawEvent.LastUpdatedTick == src.LastUpdatedTick
                    && existing.RawEvent.OccurrenceCount == src.OccurrenceCount
                    && string.Equals(existing.RawEvent.AlarmCode, src.AlarmCode, StringComparison.Ordinal)
                    && existing.RawEvent.Severity == src.Severity
                    && string.Equals(existing.RawEvent.Summary, src.Summary, StringComparison.Ordinal);
            });

        SyncNewestFirstInPlace(
            ActiveMessages,
            messageEvents,
            static a => a.EventId,
            static r => r.EventId,
            a =>
            {
                var row = BuildAlarmRowItem(a, snapshot, turbineIds, a.IsRead || _readAlarmEventIds.Contains(a.EventId), _messageCatalog, isMessage: true);
                if (prevExpandedMsgs.Contains(a.EventId)) row.IsExpanded = true;
                return row;
            },
            (existing, src) =>
            {
                bool nextRead = src.IsRead || _readAlarmEventIds.Contains(src.EventId);
                return !_forceHistoryRebuild
                    && existing.IsRead == nextRead
                    && existing.RawEvent.Tick == src.Tick
                    && existing.RawEvent.Message?.Urgency == src.Message?.Urgency
                    && string.Equals(existing.RawEvent.AlarmCode, src.AlarmCode, StringComparison.Ordinal)
                    && string.Equals(existing.RawEvent.Summary, src.Summary, StringComparison.Ordinal);
            });
        _ = activeLocale;

        _audioService?.ProcessSnapshotEvents(alertEvents, messageEvents);

        _selectedAlarm = prevAlarmId is not null
            ? (ActiveAlarms.FirstOrDefault(a => a.EventId == prevAlarmId)
               ?? ActiveMessages.FirstOrDefault(m => m.EventId == prevAlarmId))
            : null;
        _selectedAlarmId = _selectedAlarm?.EventId;
        OnPropertyChanged(nameof(SelectedAlarm));
        OnPropertyChanged(nameof(AlarmDetailVisibility));
        OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));

        RefreshAlarmCounts();

        if (anyNewAlert) NewAlertArrived?.Invoke();
        if (anyNewMessage) NewMessageArrived?.Invoke();

        RefreshAcknowledgedAlarms(snapshot);
        RefreshWorkOrders(snapshot);
        RefreshInspections(snapshot);

        RefreshPlantCrewSummary(snapshot);
        RefreshElectricalAssets(snapshot);
        RefreshPlantWideOverview(snapshot);
        RefreshScadaSensors(snapshot);
        RefreshWatchlist(snapshot);
        RefreshOperationalLog(snapshot);
        _forceHistoryRebuild = false;

        RefreshSelectedTurbineDetails(snapshot);
    }

    private void RefreshAcknowledgedAlarms(ScadaSnapshot snapshot)
    {
        // Always keep Master History synced so the 40px Alerts Browser header pill stays accurate,
        // short-circuiting completely on quiet ticks when monotonic HistoryVersion has not changed.
        _alarmsHistoryRefreshDeferred = false;
        bool forceRebuild = _forceHistoryRebuild;

        bool hasSyntheticAckAlarms = snapshot.AcknowledgedAlarms is { Count: > 0 }
            && (snapshot.MasterHistory is null
                || !snapshot.MasterHistory.Any(e => string.Equals(e.EventId, snapshot.AcknowledgedAlarms[0].Alarm.EventId, StringComparison.Ordinal)));
        bool useMasterHistory = !hasSyntheticAckAlarms && snapshot.MasterHistory is { Count: > 0 };

        if (useMasterHistory)
        {
            if (!forceRebuild
                && snapshot.HistoryVersion > 0
                && snapshot.HistoryVersion == _lastRenderedHistoryVersion)
            {
                return;
            }

            _lastRenderedHistoryVersion = snapshot.HistoryVersion;

            var master = snapshot.SafeMasterHistory;
            int restorable = 0;
            for (int i = 0; i < master.Count; i++)
            {
                if (master[i].InboxState is EventInboxState.SHELVED or EventInboxState.ARCHIVED)
                {
                    restorable++;
                }
            }
            bool countChanged = _restorableHistoryCount != restorable;
            _restorableHistoryCount = restorable;

            bool changed = SyncNewestFirstInPlace(
                AcknowledgedAlarms,
                master,
                static ev => $"{ev.SequenceId}:{ev.EventId}:{ev.InboxState}:{ev.LastUpdatedTick ?? ev.Tick}",
                static row => $"{row.SequenceId}:{row.EventId}:{row.InboxState}:{row.RawEvent?.LastUpdatedTick ?? row.RawEvent?.Tick ?? 0}",
                ev => MasterHistoryRowBuilder.BuildRow(ev, snapshot, _messageCatalog, ReactivateAlarm),
                (_, _) => !forceRebuild);

            if (changed || countChanged || forceRebuild)
            {
                RefreshMasterHistoryFilterView();
            }
            return;
        }

        // Synthetic snapshot fallback for direct ViewModel tests constructing AcknowledgedAlarms without SessionHost.
        _lastRenderedHistoryVersion = -1L;
        var source = snapshot.AcknowledgedAlarms ?? Array.Empty<AcknowledgedAlarmRecord>();
        _restorableHistoryCount = source.Count;
        bool legacyChanged = SyncNewestFirstInPlace(
            AcknowledgedAlarms,
            source,
            static ack => $"{ack.Alarm.EventId}@{ack.AcknowledgedAtTick}",
            static row => $"{row.EventId}@{row.AcknowledgedAtTick}",
            ack =>
            {
                var shelved = ack.Alarm with
                {
                    InboxState = ack.Alarm.Channel == EventChannel.MESSAGE ? EventInboxState.ARCHIVED : EventInboxState.SHELVED,
                    Alert = ack.Alarm.Alert is not null ? ack.Alarm.Alert with { ShelvedAtTick = ack.AcknowledgedAtTick } : ack.Alarm.Alert,
                    Message = ack.Alarm.Message is not null ? ack.Alarm.Message with { ArchivedAtTick = ack.AcknowledgedAtTick } : ack.Alarm.Message
                };
                return MasterHistoryRowBuilder.BuildRow(shelved, snapshot, _messageCatalog, ReactivateAlarm) with
                {
                    AcknowledgedAtTick = ack.AcknowledgedAtTick
                };
            },
            (_, _) => !forceRebuild);
        if (legacyChanged || forceRebuild)
        {
            RefreshMasterHistoryFilterView();
        }
    }

    private void RefreshWorkOrders(ScadaSnapshot snapshot)
    {
        if (!_isWorkOrdersTabVisible)
        {
            _workOrdersRefreshDeferred = true;
            return;
        }

        _workOrdersRefreshDeferred = false;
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
                    snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining,
                    snapshot.WorkEmergency.SafeCraneBookings));
            }
        }
        if (SyncCollectionInPlace(WorkOrders, nextWorkOrders) || WorkOrdersMatchCountDisplay == "0 / 0")
        {
            RefreshWorkOrdersViewAndCount();
        }
    }

    private void RefreshOperationalLog(ScadaSnapshot snapshot)
    {
        bool useMasterHistory = snapshot.MasterHistory is { Count: > 0 }
            && (snapshot.OperationalLog is null
                || snapshot.OperationalLog.Count == 0
                || snapshot.MasterHistory.Any(e => string.Equals(e.EventId, snapshot.OperationalLog[0].EntryId, StringComparison.Ordinal)));

        if (useMasterHistory)
        {
            TrackLeftRailMasterHistoryArrivals(snapshot.SafeMasterHistory);
            if (!_isOperationalLogTabVisible && !_forceHistoryRebuild)
            {
                _operationalLogRefreshDeferred = true;
                return;
            }

            _operationalLogRefreshDeferred = false;
            bool forceRebuild = _forceHistoryRebuild;
            var leftRailNotices = snapshot.SafeMasterHistory
                .Where(MasterHistoryRowBuilder.ShouldShowInLeftRailLog)
                .ToList();
            SyncNewestFirstInPlace(
                OperationalLog,
                leftRailNotices,
                static ev => ev.EventId,
                static row => row.EntryId,
                ev => MasterHistoryRowBuilder.BuildLeftRailOperationalLogRow(ev, snapshot, _messageCatalog),
                (_, _) => !forceRebuild);
            return;
        }

        if (!_isOperationalLogTabVisible)
        {
            _operationalLogRefreshDeferred = true;
            return;
        }

        _operationalLogRefreshDeferred = false;
        var source = snapshot.OperationalLog ?? Array.Empty<OperationalLogEntry>();
        SyncNewestFirstInPlace(
            OperationalLog,
            source,
            static entry => entry.EntryId,
            static row => row.EntryId,
            BuildOperationalLogRow);
        TrackLeftRailLogArrivals(source);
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

    private static AlarmRowItem BuildAlarmRowItem(
        EventEnvelope ev,
        ScadaSnapshot snapshot,
        HashSet<string> turbineIds,
        bool isRead,
        MessageCatalog catalog,
        bool isMessage = false)
    {
        var card = ScadaAlarmPresentation.FromEventEnvelope(ev, snapshot, messageCatalog: catalog);
        var palette = card.Palette;
        var tier = isMessage
            ? MasterHistoryRowBuilder.ResolveHistoryPriorityTier(ev, card.IsLoto)
            : ScadaEventRouter.ResolvePriorityTier(ev, card.IsLoto);
        string sender = isMessage ? ScadaEventRouter.ResolveMessageSender(ev, catalog) : card.AssetDisplay;
        string urgencyBadge = isMessage
            ? (ev.Message?.Urgency) switch
            {
                MessageUrgency.URGENT => "URGENT",
                MessageUrgency.PRIORITY => "PRIORITY",
                _ => string.Empty
            }
            : string.Empty;
        var mai = isMessage ? null : ScadaAlertMaiResolver.TryResolve(card, snapshot);

        var extraMeta = ev.Metadata?
            .Where(kv => !string.Equals(kv.Key, "sensorSource", StringComparison.OrdinalIgnoreCase)
                && !kv.Key.StartsWith("chaos", StringComparison.OrdinalIgnoreCase))
            .Select(kv => $"{kv.Key}: {kv.Value}")
            .ToList();
        string metadataText = extraMeta is { Count: > 0 } ? string.Join(" • ", extraMeta) : "None";

        string? matchingTurbineId = !string.IsNullOrWhiteSpace(ev.TargetEntityId) && turbineIds.Contains(ev.TargetEntityId)
            ? ev.TargetEntityId
            : null;

        return new AlarmRowItem(
            eventId: ev.EventId,
            tickDisplay: card.ShortTimeDisplay,
            alarmCodeDisplay: card.AlarmCode,
            severityLabel: card.SeverityLabel,
            sourceEngineLabel: ev.SourceEngine.ToString(),
            sensorSourceDisplay: card.SourceDisplay,
            impactedUnitDisplay: card.AssetDisplay,
            targetTurbineId: matchingTurbineId,
            eventType: ev.EventType,
            summary: card.Summary,
            metadataDisplay: metadataText,
            unreadBackgroundBrush: palette.UnreadBackground,
            unreadBorderBrush: palette.UnreadBorder,
            unreadCodeForegroundBrush: palette.UnreadCodeForeground,
            unreadTickForegroundBrush: palette.UnreadMetaForeground,
            readBackgroundBrush: palette.ReadBackground,
            readBorderBrush: palette.ReadBorder,
            readCodeForegroundBrush: palette.ReadCodeForeground,
            readTickForegroundBrush: palette.ReadMetaForeground,
            rawEvent: ev,
            card: card,
            isRead: isRead,
            tier: tier,
            isMessage: isMessage,
            senderDisplay: sender,
            mai: mai,
            urgencyBadgeText: urgencyBadge);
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
                    PlantEmergencyButtonLabel = "INSPECTION REQ";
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
        bool? pendingLotoLocked = pendingAction?.TargetLoto;
        if (!pendingLotoLocked.HasValue
            && _session.ActionButtons.TryGetPendingByMutex($"{unit.TurbineId.ToUpperInvariant()}:LOTO", out var lotoAct)
            && lotoAct is not null)
        {
            pendingLotoLocked = lotoAct.CommandType == CommandType.ENGAGE_TURBINE_LOTO;
        }
        var eval = TurbineSupervisoryEligibility.Evaluate(
            unit,
            snapshot.WorkEmergency.ActiveConstructionProject,
            pendingDeratePct: pendingAction?.TargetDeratePct,
            pendingLotoLocked: pendingLotoLocked,
            pendingEmergencyStop: pendingAction?.IsEmergencyStop == true);
        _selectedEval = eval;
        bool isLoto = eval.IsLotoLocked;
        bool isLotoTransitioning = pendingLotoLocked.HasValue && pendingLotoLocked.Value != isLoto;

        SelectedTelemetryBoxBackground = isLoto ? LotoSurfaceBgBrush : DefaultPanelAltBrush;
        SelectedTelemetryBoxBorderBrush = isLoto ? LotoBorderBrush : DefaultPanelBorderBrush;
        if (isLotoTransitioning)
        {
            LotoButtonLabel = pendingLotoLocked!.Value ? "Engaging LOTO..." : "Removing LOTO...";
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

        SelectedStateDisplay = isLotoTransitioning
            ? (pendingLotoLocked!.Value ? "LOCKING LOTO" : "REMOVING LOTO")
            : (isLoto
                ? "LOTO (LOCKED OUT)"
                : unit.TransitionPhase switch
            {
                TurbineTransitionPhase.SPINNING_DOWN_PITCH => "SPINNING DOWN (PITCH)",
                TurbineTransitionPhase.SPINNING_DOWN_BREAKER => "BREAKER TRIPPING",
                TurbineTransitionPhase.SPINNING_DOWN_BRAKE => "ENGAGING BRAKE",
                TurbineTransitionPhase.STARTING_YAW_ALIGNMENT => "ALIGNING YAW",
                TurbineTransitionPhase.STARTING_BRAKE_RELEASE => "RELEASING BRAKE",
                TurbineTransitionPhase.STARTING_GRID_SYNC => "SYNCHRONIZING GRID",
                TurbineTransitionPhase.PLC_REBOOTING => "PLC REBOOTING",
                TurbineTransitionPhase.YAW_UNTWISTING => "YAW UNTWIST",
                _ => pendingAction is not null
                    ? pendingAction.BadgeText
                    : (unit.IsYawUntwistSequenceActive
                        ? "YAW UNTWIST"
                        : TurbineStatusFormatter.GetUnitStateLabel(unit))
            });
        SelectedStateBrush = isLoto
            ? LotoBrush
            : (unit.TransitionPhase != TurbineTransitionPhase.NONE
                ? InfoAccentBrush
                : (pendingAction is not null
                    ? (pendingAction.IsEmergencyStop ? CriticalBrush : InfoAccentBrush)
                    : GetUnitStateBrush(unit)));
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

        // Exception-only active unit alarm badge (driven by canonical ScadaAlarmPalette)
        int unitAlarmCount = 0;
        AlarmSeverity highestSev = AlarmSeverity.INFO;
        bool allLoto = true;
        foreach (var alarm in snapshot.ActiveAlarms)
        {
            if (string.Equals(alarm.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase))
            {
                unitAlarmCount++;
                if (alarm.Severity > highestSev)
                {
                    highestSev = alarm.Severity;
                }
                if (!ScadaAlarmPalette.ResolveIsLoto(alarm.Severity, alarm.AlarmCode, alarm.Metadata))
                {
                    allLoto = false;
                }
            }
        }
        SelectedUnitAlarmBadgeText = unitAlarmCount > 0 ? $"⚠ {unitAlarmCount}" : string.Empty;
        SelectedUnitAlarmBadgeVisibility = unitAlarmCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectedUnitAlarmBadgeBrush = ScadaAlarmPalette.ResolveAccentBrush(highestSev, unitAlarmCount > 0 && allLoto);
        UpdateSelectedUnitRollup(unit, resolvedUnitName, unitAlarmCount, highestSev, unitAlarmCount > 0 && allLoto);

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
        SelectedOutputBarBrush = isFaulted
            ? CriticalBrush
            : (isCapped ? WarningBrush : ScadaThemeManager.CurrentPalette.NominalBar);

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
            var statusBanner = TurbineStatusFormatter.Evaluate(unit, localWindMps, plantEmergencyActive: snapshot.PlantBessGrid.PlantEmergencyActive);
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
        SelectedOilBrush = (unit.NacelleFireActive || unit.CatastrophicFailure || tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct)
            ? CriticalBrush
            : (tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct ? WarningBrush : NominalBrush);

        SelectedComponentTempsDisplay = $"Rotor {tel.RotorRpm:F1} RPM ({tel.PitchAngleDeg:F0}°) • Stator {tel.StatorWindingTempC:F0}°C • Conv {tel.ConverterTempC:F0}°C";
        SelectedProtectionDisplay = $"Breaker: {(unit.BreakerClosed ? "CLOSED" : "OPEN")} • LOTO: {(unit.LotoLocked ? "LOCKED" : "CLEAR")} • PLC: {(unit.PlcHeartbeatOk ? "OK" : "COMMS LOSS")}";

        string structureInfo = unit.InspectedSealIntegrityPct.HasValue
            ? (unit.InspectedSealIntegrityPct.Value < 75.0
                ? $"Defect Found ({unit.InspectedSealIntegrityPct.Value:F0}%)"
                : "Inspected OK")
            : "Nominal";
        SelectedSealDisplay = $"Nacelle Structure: {structureInfo} • Moisture: {(unit.NacelleMoistureAlert ? "ALERT" : "NORMAL")}";

        int lastMin = Math.Clamp(unit.LastServiceMinuteOfDay, 0, 1439);
        int compCurrentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
        string compLabel = unit.LastComplianceInspectionDay == 0
            ? "Pre-Comm"
            : (unit.LastComplianceInspectionDay < 0
                ? $"{Math.Max(1, compCurrentDay - unit.LastComplianceInspectionDay)}d ago"
                : $"Day {unit.LastComplianceInspectionDay}");
        string dueLabel = unit.NextComplianceDueDay <= 0
            ? $"Overdue {Math.Max(1, compCurrentDay - unit.NextComplianceDueDay)}d"
            : $"Due D{unit.NextComplianceDueDay}";
        SelectedLastServiceDisplay = $"Service: Day {unit.LastServiceDay} {lastMin / 60:D2}:{lastMin % 60:D2} • Comp: {compLabel} ({dueLabel})";

        if (unit.NacelleFireActive)
        {
            SelectedHazardText = "EMERGENCY: NACELLE / GEARBOX FIRE ACTIVE";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardCritBgBrush, CriticalBrush, HazardCritFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.EmergencyStopLockout)
        {
            string insp = unit.EmergencyInspectionCompleted ? "DONE" : "REQ";
            string rep = unit.EmergencyRepairCompleted ? "DONE" : "REQ";
            SelectedHazardText = $"E-STOP CONTROL LOCKOUT | Inspection: {insp} • Mechanical Repair: {rep}";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardCritBgBrush, CriticalBrush, HazardCritFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.CatastrophicFailure)
        {
            SelectedHazardText = "CATASTROPHIC DRIVETRAIN SEIZURE | UNIT OFFLINE";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardCritBgBrush, CriticalBrush, HazardCritFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (!plcOk)
        {
            SelectedHazardText = "CONTROLLER COMMS LOSS: Nacelle PLC is offline. Try a remote PLC Reboot in View Details or dispatch a crew.";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardCritBgBrush, CriticalBrush, HazardCritFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct)
        {
            SelectedHazardText = $"CRITICAL OIL LEVEL ({tel.GearboxOilLevelPct:F1}%) | Seizure/Fire Risk";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardCritBgBrush, CriticalBrush, HazardCritFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (tel.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct)
        {
            SelectedHazardText = $"LOW GEAR OIL ({tel.GearboxOilLevelPct:F1}%) | Schedule Lubrication Service";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardWarnBgBrush, WarningBrush, HazardWarnFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.NacelleMoistureAlert)
        {
            SelectedHazardText = "NACELLE MOISTURE ALERT | Inspect Enclosure & Weather Seals in View Details";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardWarnBgBrush, WarningBrush, HazardWarnFgBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.InspectedSealIntegrityPct.HasValue && unit.InspectedSealIntegrityPct.Value < 75.0)
        {
            SelectedHazardText = $"WEATHER SEAL DEFECT ({unit.InspectedSealIntegrityPct.Value:F0}%) | Schedule Enclosure Reseal";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush, SelectedHazardFgBrush) = (HazardWarnBgBrush, WarningBrush, HazardWarnFgBrush);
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
            CrewReadyDisplay = "0 / 0 READY";
            CrewStaminaSubDisplay = "No active crews";
            RefreshOpenWorkOrderCounts(snapshot);
            return;
        }

        var primary = plantCrews[0];
        int ready = plantCrews.Count(static c => c.Status == CrewOperationalStatus.NOMINAL);
        string primaryStatusLabel = primary.Status == CrewOperationalStatus.CREW_REST ? "CREW REST" : primary.Status.ToString();
        PlantCrewSummaryDisplay = plantCrews.Count == 1
            ? $"{primary.DisplayName}: {primaryStatusLabel} (Stamina {primary.FatiguePct:F0}%)"
            : $"Plant Crews Ready: {ready}/{plantCrews.Count} (Avg Stamina {snapshot.WorkEmergency.CrewFatiguePct:F0}%)";
        CrewReadyDisplay = $"{ready} / {plantCrews.Count} READY";
        CrewStaminaSubDisplay = $"Avg Stamina {snapshot.WorkEmergency.CrewFatiguePct:F0}%";
        PlantCrewSummaryBrush = primary.Status switch
        {
            CrewOperationalStatus.EMERGENCY => CriticalBrush,
            CrewOperationalStatus.FATIGUED => WarningBrush,
            CrewOperationalStatus.WORKING => InfoAccentBrush,
            CrewOperationalStatus.UNAVAILABLE or CrewOperationalStatus.CREW_REST => LotoBrush,
            _ => NominalBrush
        };
        RefreshOpenWorkOrderCounts(snapshot);
    }

    private void RefreshTurbineMatrix(ScadaSnapshot snapshot)
    {
        int visibleTurbineCap = _bootVisibleTurbineLimit.HasValue
            ? Math.Clamp(_bootVisibleTurbineLimit.Value, 0, snapshot.TurbineFleet.Turbines.Count)
            : snapshot.TurbineFleet.Turbines.Count;

        if (!_isMatrixTabVisible && !_bootVisibleTurbineLimit.HasValue && Turbines.Count == visibleTurbineCap)
        {
            _matrixRefreshDeferred = true;
            UpdateTurbineMatrixCountAndSelection(snapshot);
            return;
        }

        _matrixRefreshDeferred = false;
        var nextTurbines = new List<TurbineRowItem>(visibleTurbineCap + 1);
        var activeConst = snapshot.WorkEmergency.ActiveConstructionProject;
        for (int ti = 0; ti < visibleTurbineCap; ti++)
        {
            var t = snapshot.TurbineFleet.Turbines[ti];
            var row = BuildTurbineRowItem(t, snapshot);
            if (activeConst is not null
                && string.Equals(activeConst.TurbineId, t.TurbineId, StringComparison.OrdinalIgnoreCase))
            {
                row = row with
                {
                    StateLabel = activeConst.Stage == ConstructionStage.DEMOBILIZING ? "DEMOB" : "BUILDING",
                    PowerDisplay = "—"
                };
            }
            nextTurbines.Add(row);
        }
        // Append synthetic row for greenfield/expansion NEW_PAD turbine not yet commissioned into TurbineFleet (Playtest #11).
        if (activeConst is not null
            && activeConst.ProjectKind == ConstructionProjectKind.NEW_PAD
            && !snapshot.TurbineFleet.Turbines.Any(t => string.Equals(t.TurbineId, activeConst.TurbineId, StringComparison.OrdinalIgnoreCase)))
        {
            var syntheticState = new TurbineUnitState(
                TurbineId: activeConst.TurbineId,
                ModelId: activeConst.ModelId,
                Archetype: DrivetrainArchetype.GEARED_DFIG,
                FeederId: activeConst.FeederId,
                Position: activeConst.Position,
                OperationalState: TurbineOperationalState.LOTO_MAINTENANCE,
                ActivePowerMw: 0.0,
                DerateCapPct: 100.0,
                BreakerClosed: false,
                HousingSealIntegrityPct: 100.0,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                LockoutReasons: TurbineLockoutReason.Loto | TurbineLockoutReason.OperatorParked);
            nextTurbines.Add(new TurbineRowItem(
                TurbineId: activeConst.TurbineId,
                ModelId: activeConst.ModelId,
                ArchetypeShort: "NEW",
                FeederId: activeConst.FeederId,
                StateLabel: activeConst.Stage == ConstructionStage.DEMOBILIZING ? "DEMOB" : "BUILDING",
                PowerDisplay: "—",
                WakeDisplay: "—",
                DerateDisplay: "—",
                CluesDisplay: activeConst.Stage.ToString(),
                StatusBrush: WarningBrush,
                CluesBrush: MutedTextBrush,
                RawState: syntheticState));
        }
        SyncCollectionInPlace(Turbines, nextTurbines);
        UpdateTurbineMatrixCountAndSelection(snapshot);
    }

    private void RefreshAlarmCounts()
    {
        int crit = 0, warn = 0, adv = 0, loto = 0, unreadAlerts = 0, unseenMsgs = 0;
        foreach (var a in ActiveAlarms)
        {
            if (!a.IsRead) unreadAlerts++;
            switch (ClassifyAlarmCounterBucket(a))
            {
                case "LOTO": loto++; break;
                case "CRIT": crit++; break;
                case "WARN": warn++; break;
                case "ADV": adv++; break;
            }
        }
        foreach (var m in ActiveMessages)
        {
            if (!m.IsRead) unseenMsgs++;
        }

        CritAlarmCount = crit;
        WarnAlarmCount = warn;
        AdvAlarmCount = adv;
        InfoAlarmCount = ActiveMessages.Count;
        LotoAlarmCount = loto;
        UnseenMessageCount = unseenMsgs;
        AlarmsHeaderCountDisplay = $"{ActiveAlarms.Count} ACT / {unreadAlerts} UNREAD";
        RefreshAckVisibleButtonState();
        NotifyAlertsBrowserCountsChanged();
    }

    private void RefreshOpenWorkOrderCounts(ScadaSnapshot snapshot)
    {
        var orders = snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        int open = 0, emg = 0, active = 0;
        foreach (var wo in orders)
        {
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                continue;
            }
            open++;
            if (wo.Priority == DispatchPriority.EMERGENCY) emg++;
            if (wo.Status == WorkOrderStatus.IN_PROGRESS) active++;
        }

        OpenWorkOrderCountDisplay = $"{open} OPEN WO{(open == 1 ? string.Empty : "s")}";
        OpenWorkOrderSubDisplay = $"{emg} Emg • {active} Active";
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
                bool canLocalBessBlackStartClose = string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                    && snapshot.PlantBessGrid.BessSocPct > PlantAndBessSensorDescriptors.BessSysSocCriticalPct
                    && !snapshot.PlantBessGrid.BessThermalLockoutActive;
                bool canLocalGenBlackStartClose = string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase);
                bool canLocalSubGridEnergizeClose = string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase)
                    && !snapshot.PlantBessGrid.UtilityBlackoutActive
                    && !snapshot.PlantBessGrid.PlantEmergencyActive;
                bool blockedByBlackout = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    && !(pb.TargetClosed && (canLocalBessBlackStartClose || canLocalGenBlackStartClose || canLocalSubGridEnergizeClose));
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
                // Virtual SCADA LOTO set/remove is permitted at 0 V control power (BL-127 / BL-133).
                bool blocked = pl.TargetLocked && a.BreakerClosed;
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
        UpdateCompactBreakerIndicators(hasBess, sub, fa, fb, bess);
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
            && plant.BessSocPct > PlantAndBessSensorDescriptors.BessSysSocCriticalPct;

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
        string auxRailShort = !plant.IsAtsBuilt
            ? "UNBUILT"
            : plant.AuxBusSource switch
            {
                AuxBusSource.GRID_STATION_SERVICE => "GRID 480V",
                AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL 480V",
                AuxBusSource.BESS_ISLANDED_PCS => "BESS 480V",
                AuxBusSource.UPS_BATTERY => "UPS 125V DC",
                _ => "DARK 0V"
            };
        string poiRailShort = plant.SubstationTier <= 0
            ? "TIER 0"
            : (plant.UtilityBlackoutActive ? "BLACKOUT" : "138 kV ONLINE");
        var railAssets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        int railClosed = railAssets.Count(static a => a.BreakerClosed);
        int railLoto = railAssets.Count(static a => a.LotoLocked);
        bool railDeadAux = plant.IsAtsBuilt && plant.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        SwitchyardRailSummaryDisplay = $"AUX: {auxRailShort} • POI: {poiRailShort} • CB: {railClosed}/{railAssets.Count}";
        SwitchyardRailBrush = (railDeadAux || plant.UtilityBlackoutActive)
            ? CriticalBrush
            : (railAssets.Count == 0 && !plant.IsAtsBuilt
                ? MutedTickBrush
                : (railLoto > 0
                    ? LotoBrush
                    : (railClosed < railAssets.Count || plant.AuxBusSource != AuxBusSource.GRID_STATION_SERVICE ? WarningBrush : NominalBrush)));

        SwitchyardPoiDisplay = plant.SubstationTier <= 0
            ? "TIER 0"
            : (plant.UtilityBlackoutActive ? "BLACKOUT" : (sub?.BreakerClosed == false ? "OPEN" : "CLOSED"));
        SwitchyardPoiSubDisplay = plant.SubstationTier <= 0
            ? "No Substation"
            : $"CB {railClosed}/{railAssets.Count} • {plant.PoiExportMw:F1} MW";
        SwitchyardPoiBrush = plant.UtilityBlackoutActive
            ? CriticalBrush
            : (plant.SubstationTier <= 0
                ? MutedTickBrush
                : (sub?.LotoLocked == true ? LotoBrush : (sub?.BreakerClosed == false ? WarningBrush : NominalBrush)));

        SwitchyardAuxDisplay = auxRailShort;
        SwitchyardAuxSubDisplay = !plant.IsAtsBuilt
            ? "Unbuilt"
            : $"ATS {plant.AtsTransferMode} • {plant.StationAuxLoadKw:F0} kW";
        SwitchyardAuxBrush = railDeadAux
            ? CriticalBrush
            : (!plant.IsAtsBuilt
                ? MutedTickBrush
                : (plant.AuxBusSource != AuxBusSource.GRID_STATION_SERVICE ? WarningBrush : NominalBrush));

        double rpStoredMwh = plant.SafeSubstationTelemetry.SafeRacks.Count > 0
            ? plant.SafeSubstationTelemetry.SafeRacks.Sum(static r => r.StoredEnergyKwh) / 1000.0
            : plant.BessCapacityMwh * (plant.BessSocPct / 100.0);
        bool rpBesLoto = bess is { LotoLocked: true };
        RightPanelBessEnergyDisplay = !hasBess ? "UNBUILT" : $"{rpStoredMwh:F1} / {plant.BessCapacityMwh:F1} MWh";
        RightPanelBessEnergySubDisplay = !hasBess
            ? "No BESS"
            : rpBesLoto
                ? $"{plant.BessSocPct:F0}% SoC • BES-001 LOTO"
                : $"{plant.BessSocPct:F0}% SoC • SoH {plant.BessSohPct:F1}%";
        RightPanelBessEnergyBrush = !hasBess ? MutedTickBrush : (rpBesLoto ? LotoBrush : (plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocCriticalPct ? CriticalBrush : (plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocWarningPct ? WarningBrush : PrimaryTextBrush)));

        double rpNetMw = plant.BessNetPowerMw;
        string rpSrcShort = plant.BessActiveChargeSource switch
        {
            BessChargeSource.PLANT_WIND => "PLANT WIND",
            BessChargeSource.GRID_IMPORT => "GRID IMPORT",
            BessChargeSource.WIND_AND_GRID => "WIND + GRID",
            BessChargeSource.DIESEL_MANUAL => "DIESEL",
            _ => plant.BessThermalLoopState == BessThermalLoopState.HEATING ? $"HEATING {plant.BessThermalLoopLoadKw:F0} kW" : "STANDBY"
        };
        string rpModeShort = plant.BessPcsMode switch
        {
            BessPcsMode.AUTO_PLANT_BALANCE => "AUTO",
            BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => "MANUAL",
            BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => "MANUAL",
            BessPcsMode.ISLANDED_BLACK_START => "BLK-START",
            _ => "IDLE"
        };
        RightPanelBessRateDisplay = !hasBess
            ? "OFFLINE"
            : rpBesLoto
                ? "LOTO 0.0 MW"
                : plant.BessThermalAutoPaused
                    ? "PAUSED 0.0 MW"
                    : plant.BessColdChargeLockoutActive && plant.BessPcsMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
                        ? "LOCKED 0.0 MW"
                        : rpNetMw < -0.05
                            ? $"CHG +{Math.Abs(rpNetMw):F1} MW"
                            : rpNetMw > 0.05
                                ? $"DIS -{rpNetMw:F1} MW"
                                : "IDLE 0.0 MW";
        RightPanelBessRateSubDisplay = !hasBess
            ? "Not Installed"
            : rpBesLoto
                ? "ISOLATED"
                : plant.BessThermalAutoPaused
                    ? $"THERMAL {plant.BessRackTempC:F1}°C"
                    : plant.BessColdChargeLockoutActive
                        ? $"COLD {plant.SystemAvgTempC:F1}°C"
                        : $"{rpSrcShort} • {rpModeShort}";
        RightPanelBessRateBrush = !hasBess
            ? MutedTickBrush
            : rpBesLoto
                ? LotoBrush
                : plant.BessThermalAutoPaused || plant.BessActiveChargeSource == BessChargeSource.DIESEL_MANUAL
                    ? WarningBrush
                    : plant.BessActiveChargeSource == BessChargeSource.GRID_IMPORT || plant.BessColdChargeLockoutActive || plant.BessThermalLoopState == BessThermalLoopState.HEATING
                        ? InfoAccentBrush
                        : (Math.Abs(rpNetMw) > 0.05 ? NominalBrush : PrimaryTextBrush);

        BessSystemSummaryDisplay = !hasBess
            ? (plant.SubstationTier <= 0
                ? "NO SUBSTATION / NO BESS INSTALLED • Open Construction..."
                : $"NO BESS INSTALLED • Open Construction... to add BESS • {auxShort}")
            : $"BESS {plant.BessSocPct:F1}% ({plant.BessRatedPowerMw:F0}MW/{plant.BessCapacityMwh:F0}MWh) • {modeShort} • {auxShort}";

        // Buildings & Assets hero card metrics (compact substation tier, pad buildout, active construction count)
        if (!string.Equals(_cachedMaxPadsMapId, _session.MapId, StringComparison.OrdinalIgnoreCase))
        {
            _cachedMaxPadsMapId = _session.MapId;
            _cachedMaxPads = WindPark.Adapters.Catalog.MapCatalogAdapter.TryGetMapPreset(_session.MapId)?.MaxPads ?? 0;
        }
        int padCount = snapshot.TurbineFleet.Turbines.Count;
        int maxPads = Math.Max(_cachedMaxPads, padCount);
        int activeProjects = CountActiveConstructionProjects(snapshot.WorkEmergency);
        int subTier = Math.Clamp(plant.SubstationTier, 0, ExpansionPricingPolicy.MaxSubstationTier);
        AssetsSubstationTierDisplay = subTier <= 0 ? "UNBUILT" : $"Tier {subTier} / {ExpansionPricingPolicy.MaxSubstationTier}";
        AssetsSubstationTierBrush = subTier <= 0 ? WarningBrush : PrimaryTextBrush;
        AssetsPadBuildoutDisplay = $"{padCount} / {maxPads}";
        AssetsActiveProjectsDisplay = activeProjects == 0 ? "0 ACTIVE" : $"{activeProjects} ACTIVE";
        AssetsActiveProjectsBrush = activeProjects > 0 ? InfoAccentBrush : MutedTickBrush;
        BessSystemBrush = !hasBess
            ? MutedTickBrush
            : (!bessAvailable
                ? (bess?.LotoLocked == true ? LotoBrush : WarningBrush)
                : (bessSwitching
                    ? InfoAccentBrush
                    : (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE && plant.AutoBalanceSubState == BessAutoBalanceSubState.INHIBITED
                        ? WarningBrush
                        : (plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocWarningPct ? WarningBrush : (plant.BessPcsMode == BessPcsMode.IDLE ? InfoAccentBrush : NominalBrush)))));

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

        ActionButtonLifecycleState ResolvePcsState(string tag, bool confirmed)
            => _session.ActionButtons.ResolveState(tag, "BES-001", isConfirmedOnSnapshot: !bessSwitching && confirmed);

        BessAutoActionState = _errorBessMode == BessPcsMode.AUTO_PLANT_BALANCE
            ? ActionButtonLifecycleState.REJECTED
            : ResolvePcsState("ACTION_BTN:BESS:PCS_MODE:AUTO_PLANT_BALANCE", plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE);
        BessIdleActionState = _errorBessMode == BessPcsMode.IDLE
            ? ActionButtonLifecycleState.REJECTED
            : ResolvePcsState("ACTION_BTN:BESS:PCS_MODE:IDLE", plant.BessPcsMode == BessPcsMode.IDLE);
        BessChargeActionState = _errorBessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
            ? ActionButtonLifecycleState.REJECTED
            : ResolvePcsState("ACTION_BTN:BESS:PCS_MODE:CHARGE_ARBITRAGE", plant.BessPcsMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT);
        BessDischargeActionState = _errorBessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE
            ? ActionButtonLifecycleState.REJECTED
            : ResolvePcsState("ACTION_BTN:BESS:PCS_MODE:DISCHARGE_FIRM", plant.BessPcsMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE);
        BessBlackStartActionState = _errorBessMode == BessPcsMode.ISLANDED_BLACK_START
            ? ActionButtonLifecycleState.REJECTED
            : ResolvePcsState("ACTION_BTN:BESS:PCS_MODE:ISLANDED_BLACK_START", plant.BessPcsMode == BessPcsMode.ISLANDED_BLACK_START);
        OnPropertyChanged(nameof(IsBessModeAuto));
        OnPropertyChanged(nameof(IsBessModeIdle));
        OnPropertyChanged(nameof(IsBessModeCharge));
        OnPropertyChanged(nameof(IsBessModeDischarge));
        OnPropertyChanged(nameof(IsBessModeBlackStart));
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
                : (plant.BessHvacFaulted || plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocWarningPct ? WarningBrush : NominalBrush));

        string curtShort = plant.ActiveCurtailmentCause switch
        {
            CurtailmentCause.AGC_GRID_ORDER => "AGC",
            CurtailmentCause.TRANSMISSION_CONGESTION => "CONG",
            CurtailmentCause.ECONOMIC_FLOOR => "ECON",
            CurtailmentCause.MANUAL_POI_CAP => "MANUAL",
            _ => (wx.AvianCurtailmentActive || wx.BatCurtailmentActive ? "WILDLIFE"
                : (wx.ShadowFlickerWindowActive && wx.SafeShadowFlickerAffectedTurbineIds.Count > 0 ? "FLICKER" : "NONE"))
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

    internal static int CountActiveConstructionProjects(WorkEmergencyState work)
    {
        int count = 0;
        if (work.ActiveConstructionProject is not null) count++;
        if (work.ActiveSubstationUpgrade is not null) count++;
        if (work.ActiveBessConstructionProject is not null) count++;
        count += work.SafeActivePlantUpgrades.Count;

        if (work.WorkOrders is { Count: > 0 } orders)
        {
            for (int i = 0; i < orders.Count; i++)
            {
                var wo = orders[i];
                if (!string.Equals(wo.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)) continue;
                if (wo.IsMasterWorkOrder) continue;
                if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED) continue;
                count++;
            }
        }

        return count;
    }
}
