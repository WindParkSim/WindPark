using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Persistence;

namespace WindPark.Adapters.Session;

public sealed partial class SimulationSessionHost
{
    public CommandValidationResult SubmitCommand(CommandEnvelope command)
    {
        var validation = CommandRouter.CommandRouter.Validate(command);
        if (!validation.IsValid)
        {
            _actionButtons.RecordImmediateRejection(command, validation.RejectionReason);
            return validation;
        }

        if (command.CommandType == CommandType.ADD_OPERATIONAL_LOG_NOTE)
        {
            if (!command.Payload.TryGetValue("note", out string? noteText) || string.IsNullOrWhiteSpace(noteText))
            {
                return new CommandValidationResult(false, "Log note text cannot be empty.");
            }

            lock (_bufferLock)
            {
                AppendOperationalLogLocked(
                    tick: _currentSnapshot.Tick,
                    dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                    minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.OPERATOR_NOTE,
                    actor: "Operator Note",
                    targetEntityId: string.IsNullOrWhiteSpace(command.TargetEntityId) ? "PLANT-WIDE" : command.TargetEntityId,
                    summary: noteText.Trim());

                _currentSnapshot = _currentSnapshot with
                {
                    OperationalLog = _operationalLog.ToList()
                };
            }

            SnapshotUpdated?.Invoke(_currentSnapshot);
            return new CommandValidationResult(true);
        }

        if (command.CommandType == CommandType.ACKNOWLEDGE_ALARM)
        {
            lock (_bufferLock)
            {
                long ackTick = _currentSnapshot.Tick;
                string opLogSummary;
                if (command.Payload.TryGetValue("eventId", out string? eventId) && !string.IsNullOrWhiteSpace(eventId))
                {
                    var match = _activeAlarms.FirstOrDefault(a => a.EventId == eventId);
                    if (match is not null)
                    {
                        _activeAlarms.Remove(match);
                        _acknowledgedAlarms.Insert(0, new AcknowledgedAlarmRecord(match, ackTick));
                    }
                    opLogSummary = $"Acknowledged SCADA alarm ({eventId}).";
                }
                else if (command.Payload.TryGetValue("eventIds", out string? rawEventIds) && !string.IsNullOrWhiteSpace(rawEventIds))
                {
                    var targetIds = rawEventIds
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.Ordinal);
                    int ackedCount = 0;
                    for (int i = _activeAlarms.Count - 1; i >= 0; i--)
                    {
                        if (targetIds.Contains(_activeAlarms[i].EventId))
                        {
                            _acknowledgedAlarms.Insert(0, new AcknowledgedAlarmRecord(_activeAlarms[i], ackTick));
                            _activeAlarms.RemoveAt(i);
                            ackedCount++;
                        }
                    }
                    opLogSummary = $"Acknowledged {ackedCount} visible SCADA alarm(s).";
                }
                else if (_activeAlarms.Count > 0)
                {
                    // Move all active alarms to acknowledged history preserving newest-first order.
                    for (int i = _activeAlarms.Count - 1; i >= 0; i--)
                    {
                        _acknowledgedAlarms.Insert(0, new AcknowledgedAlarmRecord(_activeAlarms[i], ackTick));
                    }

                    _activeAlarms.Clear();
                    opLogSummary = "Acknowledged all active SCADA alarms.";
                }
                else
                {
                    opLogSummary = "Acknowledged all active SCADA alarms.";
                }

                if (_acknowledgedAlarms.Count > MaxRetainedAcknowledgedAlarms)
                {
                    _acknowledgedAlarms.RemoveRange(MaxRetainedAcknowledgedAlarms, _acknowledgedAlarms.Count - MaxRetainedAcknowledgedAlarms);
                }

                AppendOperationalLogLocked(
                    tick: _currentSnapshot.Tick,
                    dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                    minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.COMMAND,
                    actor: "Operator",
                    targetEntityId: "SCADA-ALARMS",
                    summary: opLogSummary);

                _currentSnapshot = _currentSnapshot with
                {
                    ActiveAlarms = _activeAlarms.ToList(),
                    AcknowledgedAlarms = _acknowledgedAlarms.ToList(),
                    OperationalLog = _operationalLog.ToList(),
                    PlantKpis = _currentSnapshot.PlantKpis with
                    {
                        ActiveAlarmCount = _activeAlarms.Count,
                        CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
            }

            SnapshotUpdated?.Invoke(_currentSnapshot);
            return new CommandValidationResult(true);
        }

        if (command.CommandType == CommandType.REACTIVATE_ALARM)
        {
            bool restoreAll = command.Payload.TryGetValue("restoreAll", out string? rawAll)
                && string.Equals(rawAll, "true", StringComparison.OrdinalIgnoreCase);
            bool hasSingle = command.Payload.TryGetValue("eventId", out string? eventId)
                && !string.IsNullOrWhiteSpace(eventId);
            bool hasBatch = command.Payload.TryGetValue("eventIds", out string? rawEventIds)
                && !string.IsNullOrWhiteSpace(rawEventIds);

            if (!restoreAll && !hasSingle && !hasBatch)
            {
                return new CommandValidationResult(false, "eventId, eventIds, or restoreAll=true is required to reactivate an acknowledged alarm.");
            }

            lock (_bufferLock)
            {
                string targetEntity = "SCADA-ALARMS";
                string logSummary;

                if (restoreAll)
                {
                    int restoredCount = 0;
                    for (int i = _acknowledgedAlarms.Count - 1; i >= 0; i--)
                    {
                        var alarm = _acknowledgedAlarms[i].Alarm;
                        if (_activeAlarms.All(a => a.EventId != alarm.EventId))
                        {
                            _activeAlarms.Insert(0, alarm);
                        }
                        restoredCount++;
                    }
                    _acknowledgedAlarms.Clear();
                    logSummary = $"Restored {restoredCount} shelved/archived item(s) from History.";
                }
                else if (hasBatch)
                {
                    var targetIds = rawEventIds!
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.Ordinal);
                    int restoredCount = 0;
                    for (int i = _acknowledgedAlarms.Count - 1; i >= 0; i--)
                    {
                        var alarm = _acknowledgedAlarms[i].Alarm;
                        if (!targetIds.Contains(alarm.EventId)) continue;
                        _acknowledgedAlarms.RemoveAt(i);
                        if (_activeAlarms.All(a => a.EventId != alarm.EventId))
                        {
                            _activeAlarms.Insert(0, alarm);
                        }
                        restoredCount++;
                    }
                    logSummary = $"Restored {restoredCount} item(s) from History.";
                }
                else
                {
                    var match = _acknowledgedAlarms.FirstOrDefault(a => a.Alarm.EventId == eventId);
                    if (match is null)
                    {
                        logSummary = string.Empty;
                    }
                    else
                    {
                        _acknowledgedAlarms.Remove(match);
                        if (_activeAlarms.All(a => a.EventId != match.Alarm.EventId))
                        {
                            _activeAlarms.Insert(0, match.Alarm);
                        }
                        targetEntity = string.IsNullOrWhiteSpace(match.Alarm.TargetEntityId) ? "PLANT-WIDE" : match.Alarm.TargetEntityId;
                        logSummary = $"Restored acknowledged alarm [{match.Alarm.AlarmCode ?? "EVT"}] back to Active SCADA Alarms.";
                    }
                }

                if (_activeAlarms.Count > MaxRetainedAlarms)
                {
                    _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                }

                if (!string.IsNullOrEmpty(logSummary))
                {
                    AppendOperationalLogLocked(
                        tick: _currentSnapshot.Tick,
                        dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                        minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                        category: OperationalLogCategory.COMMAND,
                        actor: "Operator",
                        targetEntityId: targetEntity,
                        summary: logSummary);

                    _currentSnapshot = _currentSnapshot with
                    {
                        ActiveAlarms = _activeAlarms.ToList(),
                        AcknowledgedAlarms = _acknowledgedAlarms.ToList(),
                        OperationalLog = _operationalLog.ToList(),
                        PlantKpis = _currentSnapshot.PlantKpis with
                        {
                            ActiveAlarmCount = _activeAlarms.Count,
                            CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                        }
                    };
                }
            }

            SnapshotUpdated?.Invoke(_currentSnapshot);
            return new CommandValidationResult(true);
        }

        // Record every operator/automation command in the Operational Log immediately when dispatched!
        // For PLANT_EMERGENCY_STOP and EMERGENCY_STOP_TURBINE, also raise the canonical EMERG-400 / EMERG-401
        // alarm immediately at t = 0 ms so SCADA Alarms and audible alert cues fire simultaneously (even while paused),
        // and deduplicate the engine's matching event on the next tick.
        EventEnvelope? immediateEmergencyAlarm = null;
        bool slowedTo1xImmediate = false;
        lock (_bufferLock)
        {
            // Deduplicate LOTO-101/LOTO-104 against the authoritative engine completion event so LOTO logs once (Playtest #6/#22).
            if (command.CommandType is not (CommandType.ENGAGE_TURBINE_LOTO
                or CommandType.REMOVE_TURBINE_LOTO
                or CommandType.ENGAGE_ELECTRICAL_LOTO
                or CommandType.REMOVE_ELECTRICAL_LOTO))
            {
                var (cat, summary) = DescribeDispatchedCommand(command);
                AppendOperationalLogLocked(
                    tick: _currentSnapshot.Tick,
                    dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                    minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                    category: cat,
                    actor: command.Issuer == CommandIssuer.PLAYER_OPERATOR ? "Operator" : command.Issuer.ToString(),
                    targetEntityId: string.IsNullOrWhiteSpace(command.TargetEntityId) ? "PLANT-WIDE" : command.TargetEntityId,
                    summary: summary);
            }

            if (command.CommandType == CommandType.PLANT_EMERGENCY_STOP
                && !_currentSnapshot.PlantBessGrid.PlantEmergencyActive
                && !_pendingImmediatePlantEmergencyAlarm)
            {
                immediateEmergencyAlarm = new EventEnvelope(
                    EventId: $"plant-emerg-init-t{_currentSnapshot.Tick}",
                    Tick: _currentSnapshot.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "PLANT_EMERGENCY_SHUTDOWN_INITIATED",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EMERG-400",
                    Summary: "GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi));
                _activeAlarms.Insert(0, immediateEmergencyAlarm);
                if (_activeAlarms.Count > MaxRetainedAlarms)
                {
                    _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                }
                _sensorAlertHistory.RecordEvent(
                    immediateEmergencyAlarm,
                    _currentSnapshot.WeatherSite.DayNumber,
                    _currentSnapshot.WeatherSite.MinuteOfDay);
                _pendingImmediatePlantEmergencyAlarm = true;
                _pendingImmediatePlantEmergencyEventId = immediateEmergencyAlarm.EventId;

                if (!_disableAutoSlowdownOnAlert && !_isPaused && _speedMultiplier > 1)
                {
                    _speedMultiplier = 1;
                    slowedTo1xImmediate = true;
                }
            }
            else if (command.CommandType == CommandType.EMERGENCY_STOP_TURBINE
                && !string.IsNullOrWhiteSpace(command.TargetEntityId))
            {
                var targetUnit = _currentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t =>
                    string.Equals(t.TurbineId, command.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                bool stationAuxBlocked = _currentSnapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    && command.Issuer != CommandIssuer.DEBUG_TOOLS;
                if (targetUnit is not null
                    && !stationAuxBlocked
                    && !targetUnit.LotoLocked
                    && !targetUnit.EmergencyStopLockout
                    && !targetUnit.CatastrophicFailure
                    && !targetUnit.NacelleFireActive
                    && !_pendingImmediateUnitEmergencyAlarms.Contains(targetUnit.TurbineId))
                {
                    immediateEmergencyAlarm = new EventEnvelope(
                        EventId: $"emerg-401-init-{targetUnit.TurbineId}-t{_currentSnapshot.Tick}",
                        Tick: _currentSnapshot.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: targetUnit.TurbineId,
                        EventType: "TURBINE_EMERGENCY_STOP_LOCKOUT",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-401",
                        Summary: "Unit Emergency Stop safety lockout active. Complete mandatory safety inspection, brake/drivetrain repair, and SYS ARM before returning unit to service.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["commandSource"] = "UNIT EMERGENCY",
                            ["sensorSource"] = $"Safety Interlock & E-Stop Panel ({targetUnit.TurbineId})"
                        });
                    _activeAlarms.Insert(0, immediateEmergencyAlarm);
                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }
                    _sensorAlertHistory.RecordEvent(
                        immediateEmergencyAlarm,
                        _currentSnapshot.WeatherSite.DayNumber,
                        _currentSnapshot.WeatherSite.MinuteOfDay);
                    _pendingImmediateUnitEmergencyAlarms.Add(targetUnit.TurbineId);
                    _pendingImmediateUnitEmergencyEventIds[targetUnit.TurbineId] = immediateEmergencyAlarm.EventId;

                    if (!_disableAutoSlowdownOnAlert && !_isPaused && _speedMultiplier > 1)
                    {
                        _speedMultiplier = 1;
                        slowedTo1xImmediate = true;
                    }
                }
            }
            else if (command.CommandType == CommandType.POST_OPEN_POSITION)
            {
                var snap = _currentSnapshot;
                var work = snap.WorkEmergency;
                var plant = snap.PlantBessGrid;
                var roster = work.CrewRoster ?? Array.Empty<CrewUnitState>();
                var postings = work.SafeOpenPositionPostings;
                int maxHireable = work.MaxHireablePlantCrews;
                int activePlantCrews = roster.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);
                int occupied = activePlantCrews + postings.Count + _pendingImmediateOpenPositionUnitCodes.Count;

                command.Payload.TryGetValue("targetTier", out string? rawTier);
                var targetTier = CrewExperiencePolicy.TryParseTier(rawTier, out var parsedTier)
                    ? parsedTier
                    : CrewExperienceTier.WIND_TECH_2;
                var economy = ResolveMapEconomyProfile();
                double escrowedUsd = CrewExperiencePolicy.ComputeScaledOnboardingUsd(targetTier, economy.CrewHiringCostMultiplier);
                double hourlyPayrollUsd = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(targetTier, economy.CrewPayrollMultiplier);

                if (maxHireable > 0 && occupied < maxHireable && plant.CashBalanceUsd >= escrowedUsd)
                {
                    string unitCode = CrewExperiencePolicy.PredictNextPlantUnitCode(roster, postings, _pendingImmediateOpenPositionUnitCodes);
                    string tierTitle = CrewExperiencePolicy.GetDisplayTitle(targetTier);
                    bool hasTrainingBay = plant.HasPlantUpgrade(CrewExperiencePolicy.TrainingCenterUpgradeId);
                    var (minD, maxD) = CrewExperiencePolicy.GetLeadTimeDayBounds(targetTier);
                    double leadScale = hasTrainingBay ? CrewExperiencePolicy.TrainingCenterLeadTimeMultiplier : 1.0;
                    string leadText = hasTrainingBay
                        ? $"{Math.Max(1.0, minD * leadScale):F1}-{Math.Max(Math.Max(1.0, minD * leadScale), maxD * leadScale):F1}"
                        : $"{minD}-{maxD}";

                    immediateEmergencyAlarm = new EventEnvelope(
                        EventId: $"crew-posted-init-{unitCode}-t{snap.Tick}",
                        Tick: snap.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: unitCode,
                        EventType: "CREW_POSITION_POSTED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CREW-107",
                        Summary: $"OPS: Open position posted for {tierTitle} ({unitCode}). Escrow: ${escrowedUsd:N0}. Estimated arrival: {leadText} days. Payroll on arrival: ${hourlyPayrollUsd:F0}/hr.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Site Operations HR & Shift Desk",
                            ["unitCode"] = unitCode,
                            ["targetTier"] = targetTier.ToString(),
                            ["costUsd"] = escrowedUsd.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        });
                    _activeAlarms.Insert(0, immediateEmergencyAlarm);
                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }
                    _sensorAlertHistory.RecordEvent(
                        immediateEmergencyAlarm,
                        snap.WeatherSite.DayNumber,
                        snap.WeatherSite.MinuteOfDay);
                    _pendingImmediateOpenPositionUnitCodes.Add(unitCode);
                    _pendingImmediateOpenPositionEventIds[unitCode] = immediateEmergencyAlarm.EventId;
                }
            }

            _currentSnapshot = immediateEmergencyAlarm is not null
                ? _currentSnapshot with
                {
                    ActiveAlarms = _activeAlarms.ToList(),
                    OperationalLog = _operationalLog.ToList(),
                    PlantKpis = _currentSnapshot.PlantKpis with
                    {
                        ActiveAlarmCount = _activeAlarms.Count,
                        CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                }
                : _currentSnapshot with
                {
                    OperationalLog = _operationalLog.ToList()
                };
        }

        var effectiveCommand = _orchestrator.EnqueueCommandForNextTick(command);
        if (_currentSnapshot.Tick <= effectiveCommand.IssuedAtTick)
        {
            _actionButtons.RecordSubmission(effectiveCommand, _isPaused);
        }
        if (slowedTo1xImmediate && immediateEmergencyAlarm is not null)
        {
            PlaybackStateChanged?.Invoke();
            SpeedAutoResetTo1x?.Invoke(immediateEmergencyAlarm);
        }
        SnapshotUpdated?.Invoke(_currentSnapshot);
        return new CommandValidationResult(true);
    }

    public void SetSpeedMultiplier(int multiplier)
    {
        int prevSpeed = _speedMultiplier;
        bool prevPaused = _isPaused;
        _speedMultiplier = multiplier switch
        {
            <= 0 => 0,
            1 or 10 or 50 or 100 => multiplier,
            _ => Math.Clamp(multiplier, 1, 100)
        };

        if (_speedMultiplier == 0)
        {
            _isPaused = true;
            if (!prevPaused)
            {
                Interlocked.Increment(ref _pauseEpoch);
            }
        }
        else if (_isPaused)
        {
            _isPaused = false;
        }

        _actionButtons.SetPaused(_isPaused);
        if (_speedMultiplier != prevSpeed || _isPaused != prevPaused)
        {
            SignalPacingChange();
            PlaybackStateChanged?.Invoke();
        }
    }

    public void SetPaused(bool paused)
    {
        bool changed = _isPaused != paused;
        _isPaused = paused;
        if (paused && changed)
        {
            Interlocked.Increment(ref _pauseEpoch);
        }
        _actionButtons.SetPaused(paused);
        if (changed)
        {
            SignalPacingChange();
            PlaybackStateChanged?.Invoke();
        }
    }

    private void SignalPacingChange()
    {
        if (_pacingSignal.CurrentCount == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                _pacingSignal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already signaled; another thread woke the pacing loop concurrently.
            }
            catch (ObjectDisposedException)
            {
                // Session is shutting down.
            }
        }
    }

    public void Start()
    {
        if (_backgroundLoopTask is not null)
        {
            return;
        }

        _backgroundLoopTask = Task.Run(() => RunLoopAsync(_loopCts.Token));
    }

    public async Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) =>
        (await StepOnceCoreAsync(requireRunEpoch: null, cancellationToken).ConfigureAwait(false))!;

    private async Task<ScadaSnapshot?> StepOnceCoreAsync(long? requireRunEpoch, CancellationToken cancellationToken)
    {
        await _stepLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireRunEpoch.HasValue
                && (_isPaused || _speedMultiplier <= 0 || Volatile.Read(ref _pauseEpoch) != requireRunEpoch.Value))
            {
                return null;
            }

            var report = await _orchestrator.StepTickAsync(cancellationToken).ConfigureAwait(false);
            IngestOrchestratorReport(
                report,
                out var historianCopy,
                out var alarmsCopy,
                out var ackCopy,
                out var opLogCopy,
                out var autoSlowTrigger,
                out bool customInspectionsReset);

            // Safety auto-slowdown: any player-visible SCADA alert at WARNING or above automatically returns speed to 1X
            // (suppressed only in developer --stress-test sessions so sustained high-speed benchmarks hold requested speed).
            bool slowedTo1x = false;
            if (!_disableAutoSlowdownOnAlert && autoSlowTrigger is not null && !_isPaused && _speedMultiplier > 1)
            {
                _speedMultiplier = 1;
                slowedTo1x = true;
            }

            ScadaSnapshot projected;
            using (WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.SnapshotProjectMs))
            {
                projected = ScadaSnapshotProjector.Project(
                    report.WorldState,
                    alarmsCopy,
                    report.SupervisionRecords,
                    historianCopy,
                    ackCopy,
                    opLogCopy,
                    report.EmittedEvents);
            }

            if (EvaluateAndApplyCustomSensorAlarms(ref projected, report.WorldState, ref autoSlowTrigger))
            {
                if (!_disableAutoSlowdownOnAlert && autoSlowTrigger is not null && !slowedTo1x && !_isPaused && _speedMultiplier > 1)
                {
                    _speedMultiplier = 1;
                    slowedTo1x = true;
                }
                UserAlarmRulesChanged?.Invoke();
            }

            projected = BindLedgerCashBalance(projected);
            lock (_bufferLock)
            {
                var latestAlarms = _activeAlarms.ToList();
                var latestAck = _acknowledgedAlarms.ToList();
                var latestOpLog = _operationalLog.ToList();
                projected = projected with
                {
                    ActiveAlarms = latestAlarms,
                    AcknowledgedAlarms = latestAck,
                    OperationalLog = latestOpLog,
                    PlantKpis = projected.PlantKpis with
                    {
                        ActiveAlarmCount = latestAlarms.Count,
                        CriticalAlarmCount = latestAlarms.Count(static a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
                _currentSnapshot = projected;
            }
            _actionButtons.ReconcileSnapshot(projected);
            _sensorHistory.RecordSnapshot(projected);
            if (_saveRepository is not null
                && _activeSaveSlotId is not null
                && _autosaveEnabled
                && _autosaveIntervalTicks > 0
                && (projected.Tick - Interlocked.Read(ref _lastAutosaveTick)) >= _autosaveIntervalTicks)
            {
                try
                {
                    SaveNowCore(_activeSaveSlotId);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Default.LogWarning("AUTOSAVE", $"Periodic autosave to '{_activeSaveSlotId}' failed: {ex.Message}");
                }
            }
            if (customInspectionsReset)
            {
                CustomInspectionTrackersChanged?.Invoke();
            }
            if (slowedTo1x && autoSlowTrigger is not null)
            {
                SpeedAutoResetTo1x?.Invoke(autoSlowTrigger);
            }
            SnapshotUpdated?.Invoke(projected);
            return projected;
        }
        finally
        {
            _stepLock.Release();
        }
    }

    /// <summary>
    /// Strictly -debug-ui-only deterministic fast-forward jump (+1h = 60, +1d = 1440, +7d = 10080 ticks).
    /// Returns CurrentSnapshot unchanged when DebugUiEnabled is false.
    /// </summary>
    public async Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default)
    {
        if (!DebugUiEnabled || tickCount <= 0)
        {
            return _currentSnapshot;
        }

        int clamped = Math.Clamp(tickCount, 1, 20_160);
        await _stepLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ScadaSnapshot projected = _currentSnapshot;
            bool anyCustomInspectionsReset = false;
            bool anyUserAlarmRulesChanged = false;
            for (int step = 0; step < clamped; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var report = await _orchestrator.StepTickAsync(cancellationToken).ConfigureAwait(false);
                IngestOrchestratorReport(
                    report,
                    out var historianCopy,
                    out var alarmsCopy,
                    out var ackCopy,
                    out var opLogCopy,
                    out var autoSlowIgnored,
                    out bool stepCustomReset);
                if (stepCustomReset)
                {
                    anyCustomInspectionsReset = true;
                }

                // Project full snapshot on final tick and every 60 ticks so compact sensor history & user alarm rules keep sampling cleanly.
                if (step == clamped - 1 || (step % 60) == 59)
                {
                    var candidate = ScadaSnapshotProjector.Project(
                        report.WorldState,
                        alarmsCopy,
                        report.SupervisionRecords,
                        historianCopy,
                        ackCopy,
                        opLogCopy,
                        report.EmittedEvents);
                    if (EvaluateAndApplyCustomSensorAlarms(ref candidate, report.WorldState, ref autoSlowIgnored))
                    {
                        anyUserAlarmRulesChanged = true;
                    }
                    projected = BindLedgerCashBalance(candidate);
                    _sensorHistory.RecordSnapshot(projected);
                }
            }

            lock (_bufferLock)
            {
                AppendOperationalLogLocked(
                    tick: projected.Tick,
                    dayNumber: projected.WeatherSite.DayNumber,
                    minuteOfDay: projected.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.ADJUSTMENT,
                    actor: "DEBUG_TOOLS",
                    targetEntityId: "SIM-CLOCK",
                    summary: $"[DEBUG] Fast-forwarded simulation clock by +{clamped} ticks ({clamped / 60.0:F1} game hours) to Day {projected.WeatherSite.DayNumber}.");
                var latestAlarms = _activeAlarms.ToList();
                var latestAck = _acknowledgedAlarms.ToList();
                projected = projected with
                {
                    ActiveAlarms = latestAlarms,
                    AcknowledgedAlarms = latestAck,
                    OperationalLog = _operationalLog.ToList(),
                    PlantKpis = projected.PlantKpis with
                    {
                        ActiveAlarmCount = latestAlarms.Count,
                        CriticalAlarmCount = latestAlarms.Count(static a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
                _currentSnapshot = projected;
            }

            _actionButtons.ReconcileSnapshot(projected);
            if (anyUserAlarmRulesChanged)
            {
                UserAlarmRulesChanged?.Invoke();
            }
            if (anyCustomInspectionsReset)
            {
                CustomInspectionTrackersChanged?.Invoke();
            }
            SnapshotUpdated?.Invoke(projected);
            return projected;
        }
        finally
        {
            _stepLock.Release();
        }
    }

    private void IngestOrchestratorReport(
        TickExecutionReport report,
        out IReadOnlyList<HistorianSample> historianCopy,
        out IReadOnlyList<EventEnvelope> alarmsCopy,
        out IReadOnlyList<AcknowledgedAlarmRecord> ackCopy,
        out IReadOnlyList<OperationalLogEntry> opLogCopy,
        out EventEnvelope? autoSlowTrigger,
        out bool customInspectionsReset)
    {
        _financialLedger.RecordTick(
            report.WorldState.WeatherSite.DayNumber,
            _orchestrator.SimulatedMinutesPerTick,
            report.WorldState.PlantBessGrid,
            report.EmittedEvents);
        _crewAnalytics.RecordTick(
            report.WorldState.WeatherSite.DayNumber,
            report.WorldState.WeatherSite.MinuteOfDay,
            _orchestrator.SimulatedMinutesPerTick,
            report.WorldState.WorkEmergency,
            report.EmittedEvents);
        double ledgerCashBalance = _financialLedger.CurrentCashBalanceUsd;

        autoSlowTrigger = null;
        lock (_bufferLock)
        {
            RecordHistorianSampleLocked(report.WorldState, ledgerCashBalance);

            foreach (var ev in report.EmittedEvents)
            {
                if (ev.SourceEngine == EngineId.CHAOS_ENGINE)
                {
                    continue; // Enforce strict Chaos Visibility Firewall.
                }

                if (ActionButtonCatalog.TryParseReceiptEvent(ev, out var receipt)
                    && receipt is not null
                    && receipt.ProgressState == ActuatorProgressState.REJECTED)
                {
                    RollbackRejectedOptimisticAlarmLocked(receipt);
                }

                if (ev.Visibility == EventVisibility.PLAYER_SCADA)
                {
                    if (_pendingImmediatePlantEmergencyAlarm
                        && string.Equals(ev.EventType, EventTypes.PlantEmergencyShutdownInitiated, StringComparison.Ordinal)
                        && string.Equals(ev.AlarmCode, "EMERG-400", StringComparison.OrdinalIgnoreCase))
                    {
                        _pendingImmediatePlantEmergencyAlarm = false;
                        _pendingImmediatePlantEmergencyEventId = null;
                        continue; // Already raised instantaneously at t = 0 ms when operator confirmed PLANT EMERGENCY.
                    }
                    if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                        && string.Equals(ev.EventType, EventTypes.TurbineEmergencyStopLockout, StringComparison.Ordinal)
                        && string.Equals(ev.AlarmCode, "EMERG-401", StringComparison.OrdinalIgnoreCase)
                        && _pendingImmediateUnitEmergencyAlarms.Remove(ev.TargetEntityId))
                    {
                        _pendingImmediateUnitEmergencyEventIds.Remove(ev.TargetEntityId);
                        continue; // Already raised instantaneously at t = 0 ms when operator confirmed UNIT EMERGENCY.
                    }
                    if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                        && string.Equals(ev.EventType, EventTypes.CrewPositionPosted, StringComparison.Ordinal)
                        && string.Equals(ev.AlarmCode, "CREW-107", StringComparison.OrdinalIgnoreCase)
                        && _pendingImmediateOpenPositionUnitCodes.Remove(ev.TargetEntityId))
                    {
                        _pendingImmediateOpenPositionEventIds.Remove(ev.TargetEntityId);
                        int existingIdx = _activeAlarms.FindIndex(a =>
                            string.Equals(a.AlarmCode, "CREW-107", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(a.TargetEntityId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                        if (existingIdx >= 0)
                        {
                            _activeAlarms[existingIdx] = _activeAlarms[existingIdx] with
                            {
                                Summary = ev.Summary,
                                Metadata = ev.Metadata
                            };
                        }
                        continue; // Already raised instantaneously at t = 0 ms; updated in place with exact rolled arrival days.
                    }
                    if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                        && string.Equals(ev.EventType, EventTypes.EmergencyStopNacelleFire, StringComparison.Ordinal))
                    {
                        _pendingImmediateUnitEmergencyAlarms.Remove(ev.TargetEntityId);
                        _pendingImmediateUnitEmergencyEventIds.Remove(ev.TargetEntityId);
                    }
                    if (!IsOemSensorEventSilencedLocked(ev))
                    {
                        _activeAlarms.Insert(0, ev);
                        _sensorAlertHistory.RecordEvent(
                            ev,
                            report.WorldState.WeatherSite.DayNumber,
                            report.WorldState.WeatherSite.MinuteOfDay);
                        if (ev.Severity >= AlarmSeverity.WARNING && autoSlowTrigger is null)
                        {
                            autoSlowTrigger = ev;
                        }
                    }
                }

                if (ShouldRecordEventInOperationalLog(ev))
                {
                    bool isNonHumanWorkEvent = ev.EventType is "WORK_ORDER_CREATED"
                        or "WORK_ORDER_APPROVED"
                        or "WORK_ORDER_PENDING_APPROVAL"
                        or "WORK_ORDER_COMPLETED"
                        or "WORK_ORDER_PRIORITY_UPDATED"
                        or "WORK_ORDER_CANCELLED"
                        or "WORK_ORDER_METADATA_UPDATED"
                        or "CRANE_RELEASED"
                        or "CONSTRUCTION_STAGE_ADVANCED"
                        or "TURBINE_COMMISSIONED"
                        or "TURBINE_REPOWERED"
                        or "BESS_RACK_COMMISSIONED"
                        or "SUBSTATION_UPGRADED"
                        or "PLANT_UPGRADE_COMMISSIONED"
                        or "AUTHORIZED_CREW_PACS_ENTRY"
                        or "AUTHORIZED_CREW_PACS_EXIT"
                        or "CREW_PACS_ACCESS";
                    AppendOperationalLogLocked(
                        tick: ev.Tick,
                        dayNumber: report.WorldState.WeatherSite.DayNumber,
                        minuteOfDay: report.WorldState.WeatherSite.MinuteOfDay,
                        category: ev.EventType.StartsWith("WORK_ORDER", StringComparison.Ordinal) || ev.EventType.StartsWith("ROUTINE_", StringComparison.Ordinal)
                            ? OperationalLogCategory.WORK_ORDER
                            : (ev.Severity == AlarmSeverity.EMERGENCY ? OperationalLogCategory.EMERGENCY : OperationalLogCategory.SYSTEM_MILESTONE),
                        actor: isNonHumanWorkEvent
                            ? "Dispatch System"
                            : (ev.SourceEngine == EngineId.WORK_FLEET_EMERGENCY ? "Field Crew" : "SCADA System"),
                        targetEntityId: string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "PLANT-WIDE" : ev.TargetEntityId,
                        summary: ev.Summary);
                }
            }

            customInspectionsReset = TryAutoResetCustomInspectionTrackersLocked(
                report.EmittedEvents,
                report.WorldState.WorkEmergency.WorkOrders,
                report.WorldState.WeatherSite.DayNumber);

            ReconcileUnconfirmedOptimisticAlarmsLocked(report.WorldState);

            if (_activeAlarms.Count > MaxRetainedAlarms)
            {
                _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
            }

            historianCopy = _historian.ToList();
            alarmsCopy = _activeAlarms.ToList();
            ackCopy = _acknowledgedAlarms.ToList();
            opLogCopy = _operationalLog.ToList();
        }
    }

    private void ReconcileUnconfirmedOptimisticAlarmsLocked(Contracts.Domains.SimulationWorldState worldState)
    {
        if (_pendingImmediatePlantEmergencyAlarm && !worldState.PlantBessGrid.PlantEmergencyActive)
        {
            _pendingImmediatePlantEmergencyAlarm = false;
            PurgeOptimisticAlarmEventIdLocked(_pendingImmediatePlantEmergencyEventId);
            _pendingImmediatePlantEmergencyEventId = null;
        }

        if (_pendingImmediateUnitEmergencyAlarms.Count > 0)
        {
            foreach (string uid in _pendingImmediateUnitEmergencyAlarms.ToArray())
            {
                var unit = worldState.TurbineFleet.Turbines.FirstOrDefault(t =>
                    string.Equals(t.TurbineId, uid, StringComparison.OrdinalIgnoreCase));
                if (unit is null || (!unit.EmergencyStopLockout && !unit.NacelleFireActive))
                {
                    _pendingImmediateUnitEmergencyAlarms.Remove(uid);
                    if (_pendingImmediateUnitEmergencyEventIds.Remove(uid, out string? evId))
                    {
                        PurgeOptimisticAlarmEventIdLocked(evId);
                    }
                }
            }
        }

        if (_pendingImmediateOpenPositionUnitCodes.Count > 0)
        {
            var confirmedCodes = worldState.WorkEmergency.SafeOpenPositionPostings
                .Select(static p => p.ReservedUnitCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (string unitCode in _pendingImmediateOpenPositionUnitCodes.ToArray())
            {
                if (!confirmedCodes.Contains(unitCode))
                {
                    _pendingImmediateOpenPositionUnitCodes.Remove(unitCode);
                    if (_pendingImmediateOpenPositionEventIds.Remove(unitCode, out string? evId))
                    {
                        PurgeOptimisticAlarmEventIdLocked(evId);
                    }
                }
            }
        }
    }

    private bool EvaluateAndApplyCustomSensorAlarms(
        ref ScadaSnapshot projected,
        Contracts.Domains.SimulationWorldState worldState,
        ref EventEnvelope? autoSlowTrigger)
    {
        var customAlarmEvents = _userAlarms.Evaluate(projected);
        if (customAlarmEvents.Count == 0)
        {
            return false;
        }

        IReadOnlyList<EventEnvelope> alarmsCopy;
        IReadOnlyList<OperationalLogEntry> opLogCopy;
        lock (_bufferLock)
        {
            foreach (var customEv in customAlarmEvents)
            {
                _activeAlarms.Insert(0, customEv);
                _sensorAlertHistory.RecordEvent(
                    customEv,
                    worldState.WeatherSite.DayNumber,
                    worldState.WeatherSite.MinuteOfDay);
                AppendOperationalLogLocked(
                    tick: customEv.Tick,
                    dayNumber: worldState.WeatherSite.DayNumber,
                    minuteOfDay: worldState.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.SYSTEM_MILESTONE,
                    actor: customEv.AlarmCode ?? "USR-ALARM",
                    targetEntityId: string.IsNullOrWhiteSpace(customEv.TargetEntityId) ? "PLANT-WIDE" : customEv.TargetEntityId,
                    summary: customEv.Summary);

                if (customEv.Severity >= AlarmSeverity.WARNING && autoSlowTrigger is null)
                {
                    autoSlowTrigger = customEv;
                }
            }

            if (_activeAlarms.Count > MaxRetainedAlarms)
            {
                _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
            }

            alarmsCopy = _activeAlarms.ToList();
            opLogCopy = _operationalLog.ToList();
        }

        projected = projected with
        {
            ActiveAlarms = alarmsCopy,
            OperationalLog = opLogCopy,
            PlantKpis = projected.PlantKpis with
            {
                ActiveAlarmCount = alarmsCopy.Count,
                CriticalAlarmCount = alarmsCopy.Count(static a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
            }
        };
        return true;
    }

    private void RollbackRejectedOptimisticAlarmLocked(ActiveActuatorRecord receipt)
    {
        if (receipt.CommandType == CommandType.PLANT_EMERGENCY_STOP)
        {
            _pendingImmediatePlantEmergencyAlarm = false;
            PurgeOptimisticAlarmEventIdLocked(_pendingImmediatePlantEmergencyEventId);
            _pendingImmediatePlantEmergencyEventId = null;
        }
        else if (receipt.CommandType == CommandType.EMERGENCY_STOP_TURBINE
            && !string.IsNullOrWhiteSpace(receipt.TargetEntityId))
        {
            _pendingImmediateUnitEmergencyAlarms.Remove(receipt.TargetEntityId);
            if (_pendingImmediateUnitEmergencyEventIds.Remove(receipt.TargetEntityId, out string? evId))
            {
                PurgeOptimisticAlarmEventIdLocked(evId);
            }
        }
        else if (receipt.CommandType == CommandType.POST_OPEN_POSITION)
        {
            foreach (string evId in _pendingImmediateOpenPositionEventIds.Values)
            {
                PurgeOptimisticAlarmEventIdLocked(evId);
            }
            _pendingImmediateOpenPositionEventIds.Clear();
            _pendingImmediateOpenPositionUnitCodes.Clear();
        }
    }

    private void PurgeOptimisticAlarmEventIdLocked(string? eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return;
        }

        _activeAlarms.RemoveAll(a => string.Equals(a.EventId, eventId, StringComparison.Ordinal));
        _sensorAlertHistory.RemoveEventById(eventId);
    }
}
