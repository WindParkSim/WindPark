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
    private void ExecuteToggleLoto()
    {
        var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _selectedTurbineId);
        if (unit is null) return;

        if (!unit.LotoLocked)
        {
            DispatchUnitCommand(
                CommandType.ENGAGE_TURBINE_LOTO,
                new Dictionary<string, string>(),
                $"Lock-Out / Tag-Out (LOTO) engaged on {_selectedTurbineId}.");
            return;
        }

        if (ConfirmRemoveLoto is not null && !ConfirmRemoveLoto(_selectedTurbineId))
        {
            LastCommandStatus = $"LOTO removal on {_selectedTurbineId} cancelled.";
            return;
        }

        DispatchUnitCommand(
            CommandType.REMOVE_TURBINE_LOTO,
            new Dictionary<string, string>(),
            $"Lock-Out / Tag-Out (LOTO) removed from {_selectedTurbineId}.");
    }

    private void ExecuteUnitEmergencyStop()
    {
        if (!CanEmergencyStopSelectedUnit) return;
        double windMps = _session.CurrentSnapshot.WeatherSite.FreeStreamWindSpeedMps;
        if (ConfirmUnitEmergencyStop is not null && !ConfirmUnitEmergencyStop(_selectedTurbineId, windMps))
        {
            LastCommandStatus = $"Unit Emergency Stop on {_selectedTurbineId} cancelled.";
            return;
        }

        DispatchUnitCommand(
            CommandType.EMERGENCY_STOP_TURBINE,
            new Dictionary<string, string>(),
            $"Command queued: Unit Emergency Stop sent to {_selectedTurbineId}.");
    }

    private void ExecutePlantEmergencyStop()
    {
        var snap = _session.CurrentSnapshot;
        if (snap.PlantBessGrid.PlantEmergencyActive)
        {
            bool resetReady = snap.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                && snap.PlantBessGrid.PlantSafetyInspectionPassed;
            if (!resetReady)
            {
                LastCommandStatus = "Emergency system reset locked. Complete a Plant-Wide Safety Inspection (7 areas) first.";
                return;
            }

            var resetReq = new FleetSupervisoryConfirmRequest(
                Action: FleetSupervisoryAction.RESTART,
                DialogTitle: "CONFIRM PLANT SYS ARM",
                TargetLine: "PLANT EMERGENCY SYSTEM  ->  SYS ARM TO NORMAL DISPATCH",
                ImpactSummary: "Execute multi-system Plant SYS ARM verification, release External Contractor jobs from shelter-in-place hold, and unlock turbine starts, breaker closes, and plant crew dispatch. Electrical isolation breakers and parked turbines remain isolated until manually restored.",
                IsHighRisk: false,
                AffectedCount: snap.TurbineFleet.Turbines.Count,
                SkippedCount: 0,
                EligibleTurbineIds: snap.TurbineFleet.Turbines.Select(static t => t.TurbineId).ToList());

            if (ConfirmFleetEmergencyStop is not null && !ConfirmFleetEmergencyStop(resetReq))
            {
                LastCommandStatus = "Plant SYS ARM cancelled.";
                return;
            }

            var resetRes = _session.SubmitAction(new CommandEnvelope(
                CommandId: NextCommandId(),
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "SUB-001",
                CommandType: CommandType.RESET_PLANT_EMERGENCY,
                Payload: new Dictionary<string, string>(),
                ActionBtnTag: "ACTION_BTN:PLANT:SYS_ARM",
                ActionBtnControlId: "WP_ACT_PLANT_EMERGENCY"));

            if (resetRes.IsValid)
            {
                _pendingPlantEmergencyTarget = false;
                _pendingPlantEmergencyIssuedTick = snap.Tick;
                PlantEmergencyButtonLabel = "SYS ARM";
                CanPlantEmergencyStop = false;
                IsPlantEmergencyResetReady = false;
                IsPlantEmergencyArming = true;
                PlantEmergencyActionState = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
                LastCommandStatus = "Command queued: Plant Emergency SYS ARM sequence initiated.";
            }
            else
            {
                LastCommandStatus = resetRes.RejectionReason ?? "Plant SYS ARM rejected.";
            }
            return;
        }

        int totalUnits = snap.TurbineFleet.Turbines.Count;
        int lotoUnits = snap.TurbineFleet.Turbines.Count(static t => t.LotoLocked);
        int affectedUnits = Math.Max(0, totalUnits - lotoUnits);
        double windMps = snap.WeatherSite.FreeStreamWindSpeedMps;
        var eligibleIds = snap.TurbineFleet.Turbines.Where(static t => !t.LotoLocked).Select(static t => t.TurbineId).ToList();
        var confirmReq = new FleetSupervisoryConfirmRequest(
            Action: FleetSupervisoryAction.EMERGENCY_STOP,
            DialogTitle: "CONFIRM PLANT EMERGENCY SHUTDOWN",
            TargetLine: $"PLANT EMERGENCY SHUTDOWN  ->  ALL PLANT SYSTEMS ({affectedUnits} TURBINE(S))",
            ImpactSummary: "Sound GENERAL ALARM evacuation klaxon, evacuate Plant Crews (active projects fail with abandonment damage risk; field crews return to maintenance bay), shelter External Contractors in place (911 responses remain active), then sequentially place BESS in IDLE, Spin-Down / Park all turbines, isolate all electrical stations, and normalize fleet controls while preserving existing LOTO locks. Requires a 7-area Plant-Wide Safety Inspection before reset.",
            IsHighRisk: true,
            AffectedCount: affectedUnits,
            SkippedCount: lotoUnits,
            EligibleTurbineIds: eligibleIds);

        if (ConfirmFleetEmergencyStop is not null)
        {
            if (!ConfirmFleetEmergencyStop(confirmReq))
            {
                LastCommandStatus = "Plant Emergency Shutdown cancelled.";
                return;
            }
        }
        else if (ConfirmPlantEmergencyStop is not null && !ConfirmPlantEmergencyStop(affectedUnits, windMps))
        {
            LastCommandStatus = "Plant Emergency Shutdown cancelled.";
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.PLANT_EMERGENCY_STOP,
            Payload: new Dictionary<string, string>(),
            ActionBtnTag: "ACTION_BTN:PLANT:EMERGENCY_STOP",
            ActionBtnControlId: "WP_ACT_PLANT_EMERGENCY"));

        if (res.IsValid)
        {
            _pendingPlantEmergencyTarget = true;
            _pendingPlantEmergencyIssuedTick = snap.Tick;
            IsPlantEmergencyActive = true;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // GENERAL ALARM: EVACUATION & SEQUENTIAL ISOLATION IN PROGRESS";
            PlantEmergencyButtonLabel = "ISOLATING PLANT...";
            CanPlantEmergencyStop = false;
            PlantEmergencyActionState = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;

            // SimulationSessionHost raises the canonical EMERG-400 SCADA alarm synchronously inside SubmitCommand,
            // so ApplySnapshot updates WP-ALARMS-LIST and triggers the ANSI S3.41 klaxon simultaneously at t = 0 ms.
            var latestSnap = _session.CurrentSnapshot;
            bool hasLiveEmerg400 = latestSnap.ActiveAlarms.Any(static a =>
                string.Equals(a.AlarmCode, "EMERG-400", StringComparison.OrdinalIgnoreCase));
            if (hasLiveEmerg400)
            {
                if (ActiveAlarms.All(static a => !string.Equals(a.AlarmCodeDisplay, "EMERG-400", StringComparison.OrdinalIgnoreCase)))
                {
                    ApplySnapshot(latestSnap);
                }
            }
            else
            {
                _audioService?.TriggerImmediateGeneralEvacuationAlarm();
            }

            LastCommandStatus = "GENERAL ALARM: Plant Emergency Shutdown initiated. Crews evacuating; sequential plant isolation in progress.";
        }
        else
        {
            LastCommandStatus = res.RejectionReason ?? "Plant Emergency Shutdown rejected.";
        }
    }

    public void SubmitBuiltDispatchCommand(CommandEnvelope command)
    {
        var res = _session.SubmitCommand(command);
        LastCommandStatus = res.IsValid
            ? $"Dispatch submitted for {command.TargetEntityId ?? "site"} ({command.CommandType})."
            : (res.RejectionReason ?? "Dispatch command rejected.");
    }

    public void AcknowledgeAuthorityFine(string noticeId)
    {
        _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.ACKNOWLEDGE_AUTHORITY_FINE,
            Payload: new Dictionary<string, string> { ["noticeId"] = noticeId }));
    }

    public void AcknowledgeCrewResignation(string noticeId)
    {
        _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.ACKNOWLEDGE_CREW_RESIGNATION,
            Payload: new Dictionary<string, string> { ["noticeId"] = noticeId }));
    }

    private void ToggleElectricalIsolation(string assetId, bool currentlyClosed)
    {
        if (_pendingBreakerTargets.ContainsKey(assetId))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var cmdType = currentlyClosed ? CommandType.ISOLATE_ELECTRICAL_ASSET : CommandType.RESTORE_ELECTRICAL_ASSET;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));
        if (res.IsValid)
        {
            _audioService?.PlayBreakerSwitchCue();
            _pendingBreakerTargets[assetId] = (TargetClosed: !currentlyClosed, IssuedTick: snap.Tick);
            RefreshElectricalAssets(snap);
        }
        LastCommandStatus = res.IsValid
            ? (currentlyClosed ? $"Ordered breaker OPEN / isolation for {assetId} (switchgear actuating)." : $"Ordered breaker CLOSE / restore for {assetId} (switchgear actuating).")
            : (res.RejectionReason ?? "Command rejected.");
    }

    private void ToggleElectricalLoto(string assetId, string displayName, bool currentlyLocked)
    {
        if (_pendingElectricalLotoTargets.ContainsKey(assetId))
        {
            return;
        }

        if (currentlyLocked)
        {
            if (ConfirmRemoveElectricalLoto is not null && !ConfirmRemoveElectricalLoto(assetId))
            {
                LastCommandStatus = $"Electrical LOTO removal on {assetId} cancelled.";
                return;
            }
        }

        var snap = _session.CurrentSnapshot;
        var cmdType = currentlyLocked ? CommandType.REMOVE_ELECTRICAL_LOTO : CommandType.ENGAGE_ELECTRICAL_LOTO;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));
        if (res.IsValid)
        {
            _audioService?.PlayBreakerSwitchCue();
            _pendingElectricalLotoTargets[assetId] = (TargetLocked: !currentlyLocked, IssuedTick: snap.Tick);
            RefreshElectricalAssets(snap);
        }
        LastCommandStatus = res.IsValid
            ? (currentlyLocked ? $"Ordered Electrical LOTO removal on {displayName} (awaiting confirmation)." : $"Ordered Electrical LOTO engagement on {displayName} (awaiting confirmation).")
            : (res.RejectionReason ?? "Command rejected.");
    }

    public void SetStatusMessage(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            LastCommandStatus = message;
        }
    }

    /// <summary>
    /// Purely UI-layer boot reveal helper: progressively exposes turbine matrix rows without
    /// mutating simulation state, auto-selecting the first available turbine once built.
    /// Pass null to restore normal full-fleet display.
    /// </summary>
    public void SetBootVisibleTurbineLimit(int? maxVisibleTurbines)
    {
        _bootVisibleTurbineLimit = maxVisibleTurbines;
        var snapshot = _lastAppliedSnapshot ?? _session.CurrentSnapshot;
        var allUnits = snapshot.TurbineFleet.Turbines;
        int targetCount = maxVisibleTurbines.HasValue
            ? Math.Clamp(maxVisibleTurbines.Value, 0, allUnits.Count)
            : allUnits.Count;

        if (targetCount < Turbines.Count)
        {
            while (Turbines.Count > targetCount)
            {
                Turbines.RemoveAt(Turbines.Count - 1);
            }
        }
        else if (targetCount > Turbines.Count)
        {
            for (int ti = Turbines.Count; ti < targetCount; ti++)
            {
                Turbines.Add(BuildTurbineRowItem(allUnits[ti], snapshot));
            }
        }

        UpdateTurbineMatrixCountAndSelection(snapshot);
    }

    internal static TurbineRowItem BuildTurbineRowItem(TurbineUnitState t, ScadaSnapshot snapshot)
    {
        double wakePct = snapshot.WeatherSite.TurbineWindSamples.TryGetValue(t.TurbineId, out var sample)
            ? sample.WakeDeficitRatio * 100.0
            : 0.0;

        var clues = new List<string>();
        if (t.NacelleFireActive) clues.Add("FIRE!");
        else if (t.EmergencyStopLockout) clues.Add("E-LOCKOUT");
        else if (t.CatastrophicFailure) clues.Add("SEIZURE");
        if (t.SafeTelemetry.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelCriticalPct) clues.Add("CRIT-OIL");
        else if (t.SafeTelemetry.GearboxOilLevelPct <= TurbineSensorDescriptors.OilLevelWarningPct) clues.Add("LOW-OIL");
        if (t.ComplianceFineLeviedForCycle) clues.Add("FINE");
        else if (t.ComplianceRequestRaisedDay is not null) clues.Add("MAINT-DUE");
        if (t.GroundFaultAlarm) clues.Add("ELEC-402");
        if (t.NacelleMoistureAlert) clues.Add("MOISTURE");
        if (t.LotoLocked) clues.Add("LOTO");
        if (!t.PlcHeartbeatOk) clues.Add("PLC-LOSS");
        if (t.ThermalDerateActive)
        {
            if (t.SafeTelemetry.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempDerateC) clues.Add("THERM-202");
            else if (t.SafeTelemetry.ConverterTempC >= TurbineSensorDescriptors.ConverterTempDerateC) clues.Add("CONV-203");
            else clues.Add("THERM-203");
        }

        string stateLabel = TurbineStatusFormatter.GetUnitStateLabel(t);
        Brush statusBrush = TurbineStatusFormatter.ResolveTierTextBrush(TurbineStatusFormatter.ClassifyVisualTier(t));
        return new TurbineRowItem(
            TurbineId: t.TurbineId,
            ModelId: t.ModelId,
            ArchetypeShort: t.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Direct-Drive" : "Geared DFIG",
            FeederId: t.FeederId,
            StateLabel: stateLabel,
            PowerDisplay: $"{t.ActivePowerMw:F2} MW",
            WakeDisplay: $"{wakePct:F1}%",
            DerateDisplay: $"{t.DerateCapPct:F0}%",
            CluesDisplay: clues.Count > 0 ? string.Join(", ", clues) : "Nominal",
            StatusBrush: statusBrush,
            CluesBrush: clues.Count > 0 ? PrimaryTextBrush : MutedTextBrush,
            RawState: t);
    }

    private void UpdateTurbineMatrixCountAndSelection(ScadaSnapshot snapshot)
    {
        int matrixTotal = snapshot.TurbineFleet.Turbines.Count;
        if (_bootVisibleTurbineLimit.HasValue && matrixTotal > 0 && Turbines.Count < matrixTotal)
        {
            TurbineMatrixCountDisplay = $"Syncing {Turbines.Count} / {matrixTotal}...";
        }
        else
        {
            int matrixOnline = snapshot.TurbineFleet.Turbines.Count(static t =>
                t.OperationalState is TurbineOperationalState.NOMINAL
                    or TurbineOperationalState.POWER_MAX
                    or TurbineOperationalState.DERATED
                    or TurbineOperationalState.CURTAILMENT
                || (t.BreakerClosed
                    && t.ActivePowerMw > 0.01
                    && t.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.STARTING_GRID_SYNC));
            TurbineMatrixCountDisplay = matrixTotal == 0
                ? "0 Turbines"
                : $"{matrixOnline} / {matrixTotal} Online";
        }

        string? prevSelectedId = _selectedTurbine?.TurbineId;
        _selectedTurbine = Turbines.FirstOrDefault(t => t.TurbineId == _selectedTurbineId) ?? Turbines.FirstOrDefault();
        if (_selectedTurbine is not null)
        {
            bool idChanged = !string.Equals(_selectedTurbineId, _selectedTurbine.TurbineId, StringComparison.Ordinal);
            _selectedTurbineId = _selectedTurbine.TurbineId;
            if (idChanged || !string.Equals(prevSelectedId, _selectedTurbine.TurbineId, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(SelectedTurbineId));
            }
        }
        OnPropertyChanged(nameof(SelectedTurbine));
    }

    public void AddOperationalLogNote(string targetEntityId, string noteText)
    {
        if (string.IsNullOrWhiteSpace(noteText)) return;
        string? normalizedTarget = string.Equals(targetEntityId, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase)
            ? null
            : targetEntityId;

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: normalizedTarget,
            CommandType: CommandType.ADD_OPERATIONAL_LOG_NOTE,
            Payload: new Dictionary<string, string> { ["note"] = noteText.Trim() }));

        LastCommandStatus = res.IsValid
            ? $"Added operator note to Operational Log ({targetEntityId})."
            : (res.RejectionReason ?? "Unable to save note.");
    }

    public static WorkOrderRowItem BuildWorkOrderRow(
        WorkOrderRecord wo,
        long currentTick,
        bool plantEmergencyActive = false,
        int plantEmergencyHoldMinutes = 0,
        IReadOnlyList<CraneBookingRecord>? craneBookings = null)
    {
        string resourceAbbrev = DispatchPricingPolicy.ResolveResourcePrefix(wo);
        Brush resBrush = wo.IsCapitalExpansion
            ? InfoAccentBrush
            : wo.ResourceType switch
            {
                DispatchResourceType.EXTERNAL_CONTRACTOR => InfoAccentBrush,
                DispatchResourceType.EMERGENCY_SERVICES => CriticalBrush,
                _ => NominalBrush
            };

        Brush priBrush = wo.Priority switch
        {
            DispatchPriority.EMERGENCY => CriticalBrush,
            DispatchPriority.NORMAL => WarningBrush,
            _ => NominalBrush
        };

        var statusPres = WorkOrderStatusFormatter.Format(wo, plantEmergencyActive, plantEmergencyHoldMinutes);
        Brush statusBrush = statusPres.ForegroundBrush;

        string etaDisplay;
        int totalMobTicks = wo.RemainingStagingTicks + wo.RemainingTravelTicks;
        if (wo.Status == WorkOrderStatus.PENDING_APPROVAL)
        {
            etaDisplay = "Pending Approval";
        }
        else if (wo.Status == WorkOrderStatus.SCHEDULED && wo.ScheduledArrivalTick.HasValue)
        {
            long remTicks = Math.Max(0, wo.ScheduledArrivalTick.Value - currentTick);
            etaDisplay = remTicks >= 1440
                ? $"{remTicks / 1440.0:F1}d"
                : $"{remTicks / 60.0:F1}h";
        }
        else if (wo.Status == WorkOrderStatus.DEMOBILIZING)
        {
            int rem = wo.RemainingDemobTicks + wo.RemainingReturnTicks;
            etaDisplay = rem >= 120 ? $"{rem / 60.0:F1}h" : $"{rem}m";
        }
        else if (wo.Status == WorkOrderStatus.RETURNING)
        {
            etaDisplay = wo.RemainingReturnTicks >= 120 ? $"{wo.RemainingReturnTicks / 60.0:F1}h" : $"{wo.RemainingReturnTicks}m";
        }
        else if (totalMobTicks > 0)
        {
            etaDisplay = totalMobTicks >= 120
                ? $"{totalMobTicks / 60.0:F1}h"
                : $"{totalMobTicks}m";
        }
        else
        {
            etaDisplay = "--";
        }

        string costDisplay = wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            ? "$0 (911)"
            : (wo.IsCapitalExpansion && !wo.IsMasterWorkOrder
                ? "(In Master)"
                : $"${wo.EstimatedCostUsd:N0}");

        string baseTitle = wo.DisplayTitle ?? $"{wo.WorkType} ({wo.TargetSubsystem})";
        string titleDisplay = wo.IsMasterWorkOrder
            ? $"[MASTER] {baseTitle}"
            : baseTitle;

        bool hasAssignedUnit = !string.IsNullOrWhiteSpace(wo.AssignedUnitCallsign);
        bool isCapitalContractor = wo.IsCapitalExpansion && wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;
        string assignedUnitDisplay = hasAssignedUnit
            ? wo.AssignedUnitCallsign!
            : (isCapitalContractor ? "Ext. Contractor" : "Pending");
        Brush assignedUnitBrush = hasAssignedUnit
            ? (isCapitalContractor ? InfoAccentBrush : PrimaryTextBrush)
            : (isCapitalContractor ? InfoAccentBrush : MutedTextBrush);

        bool isTerminal = wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;

        string statusDisplay = statusPres.GridLabel;
        string statusTooltip = statusPres.DetailTooltip;

        string workDisplay = wo.Status switch
        {
            WorkOrderStatus.PENDING_APPROVAL => "Pending Approval",
            WorkOrderStatus.DEMOBILIZING => $"Demob {wo.RemainingDemobTicks}m",
            WorkOrderStatus.RETURNING => "To Bay",
            WorkOrderStatus.IN_PROGRESS when wo.EmergencyAgency == EmergencyAgencyType.FIRE && wo.FireSuppressionCompleted =>
                wo.FireOverhaulTicksRemaining >= 120
                    ? $"Overhaul {wo.FireOverhaulTicksRemaining / 60.0:F1}h"
                    : $"Overhaul {wo.FireOverhaulTicksRemaining}m",
            _ => wo.RemainingWorkTicks >= 120
                ? $"{wo.RemainingWorkTicks / 60.0:F1}h"
                : (wo.RemainingWorkTicks > 0 ? $"{wo.RemainingWorkTicks}m" : "--")
        };

        string unifiedTimeDisplay;
        CraneBookingRecord? matchingCrane = null;
        if (craneBookings is { Count: > 0 })
        {
            string lookupId = !string.IsNullOrWhiteSpace(wo.ExpansionProjectId) ? wo.ExpansionProjectId : wo.WorkOrderId;
            matchingCrane = craneBookings.FirstOrDefault(c =>
                c.Status != CraneBookingStatus.RELEASED
                && (string.Equals(c.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.WorkOrderId, lookupId, StringComparison.OrdinalIgnoreCase)));
        }

        if (wo.Status == WorkOrderStatus.WAITING_PARTS_OR_CRANE
            && matchingCrane is { Status: CraneBookingStatus.MOBILIZING, MobilizationTicksRemaining: > 0 })
        {
            unifiedTimeDisplay = matchingCrane.MobilizationTicksRemaining >= 120
                ? $"Crn {matchingCrane.MobilizationTicksRemaining / 60.0:F1}h"
                : $"Crn {matchingCrane.MobilizationTicksRemaining}m";
        }
        else if (wo.Status == WorkOrderStatus.IN_PROGRESS)
        {
            unifiedTimeDisplay = workDisplay != "--" ? workDisplay : etaDisplay;
        }
        else if (wo.Status == WorkOrderStatus.DEMOBILIZING)
        {
            int remDemob = wo.RemainingDemobTicks > 0 ? wo.RemainingDemobTicks : wo.RemainingWorkTicks;
            unifiedTimeDisplay = remDemob >= 120 ? $"Dem {remDemob / 60.0:F1}h" : (remDemob > 0 ? $"Dem {remDemob}m" : "--");
        }
        else if (wo.Status == WorkOrderStatus.RETURNING)
        {
            unifiedTimeDisplay = wo.RemainingReturnTicks >= 120
                ? $"Ret {wo.RemainingReturnTicks / 60.0:F1}h"
                : (wo.RemainingReturnTicks > 0 ? $"Ret {wo.RemainingReturnTicks}m" : "To Bay");
        }
        else if (etaDisplay is not "--" and not "Pending Approval")
        {
            unifiedTimeDisplay = etaDisplay;
        }
        else if (wo.Status == WorkOrderStatus.PENDING_APPROVAL)
        {
            unifiedTimeDisplay = "Appr";
        }
        else
        {
            unifiedTimeDisplay = workDisplay;
        }

        return new WorkOrderRowItem(
            WorkOrderId: wo.WorkOrderId,
            TitleDisplay: titleDisplay,
            TargetEntityId: wo.TargetEntityId,
            ResourceDisplay: resourceAbbrev,
            ResourceBrush: resBrush,
            PriorityDisplay: DispatchPriorityFormatter.FormatGridLabel(wo),
            PriorityBrush: priBrush,
            CrewDisplay: assignedUnitDisplay,
            CrewBrush: assignedUnitBrush,
            StatusDisplay: statusDisplay,
            StatusBrush: statusBrush,
            EtaDisplay: etaDisplay,
            WorkDisplay: workDisplay,
            CostDisplay: costDisplay,
            IsTerminal: isTerminal,
            StatusTooltip: statusTooltip,
            UnifiedTimeDisplay: unifiedTimeDisplay);
    }

    internal static OperationalLogRowItem BuildOperationalLogRow(OperationalLogEntry entry)
    {
        var (label, fg, bg, border) = entry.Category switch
        {
            OperationalLogCategory.EMERGENCY => ("EMERGENCY", WhiteBrush, CriticalBgBrush, CriticalBrush),
            OperationalLogCategory.PLANT_POSTURE => ("POSTURE", WarningBrush, WarningBgBrush, WarningBrush),
            OperationalLogCategory.ADJUSTMENT => ("ADJUST", InfoCodeBrush, InfoBgBrush, InfoBorderBrush),
            OperationalLogCategory.WORK_ORDER => ("WORK ORDER", InfoAccentBrush, InfoBgBrush, InfoAccentBrush),
            OperationalLogCategory.OPERATOR_NOTE => ("OP NOTE", NominalBrush, Freeze(Color.FromRgb(12, 42, 44)), NominalBrush),
            OperationalLogCategory.SYSTEM_MILESTONE => ("MILESTONE", MutedTickBrush, NeutralRowBgBrush, NeutralRowBorderBrush),
            _ => ("COMMAND", NominalBrush, NeutralRowBgBrush, NeutralRowBorderBrush)
        };

        int mins = Math.Clamp(entry.MinuteOfDay, 0, 1439);
        string shortClock = $"{mins / 60:D2}:{mins % 60:D2}";
        string clock = $"Day {entry.DayNumber} {shortClock} (T+{entry.Tick:D4})";
        return new OperationalLogRowItem(
            EntryId: entry.EntryId,
            CategoryLabel: label,
            CategoryBrush: fg,
            BadgeBackgroundBrush: bg,
            CardBorderBrush: border,
            HeaderLineDisplay: $"{clock}  •  {entry.Actor}  •  Target: {entry.TargetEntityId}",
            Summary: entry.Summary,
            ShowInLeftRailLog: ScadaEventRouter.ShouldShowInLeftRailLog(entry),
            ShortClockDisplay: shortClock,
            TargetEntityId: entry.TargetEntityId);
    }

    private void DispatchUnitCommand(CommandType type, Dictionary<string, string> payload, string okText)
    {
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _selectedTurbineId,
            CommandType: type,
            Payload: payload));
        if (res.IsValid)
        {
            if (type is CommandType.ENGAGE_TURBINE_LOTO
                or CommandType.REMOVE_TURBINE_LOTO
                or CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK
                or CommandType.COMMAND_TURBINE_RESTART)
            {
                _audioService?.PlayBreakerSwitchCue();
            }

            var latestSnap = _session.CurrentSnapshot;
            if (type == CommandType.EMERGENCY_STOP_TURBINE
                && latestSnap.ActiveAlarms.Any(a =>
                    string.Equals(a.AlarmCode, "EMERG-401", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.TargetEntityId, _selectedTurbineId, StringComparison.OrdinalIgnoreCase))
                && ActiveAlarms.All(a =>
                    !string.Equals(a.AlarmCodeDisplay, "EMERG-401", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(a.RawEvent.TargetEntityId, _selectedTurbineId, StringComparison.OrdinalIgnoreCase)))
            {
                ApplySnapshot(latestSnap);
            }

            PendingTurbineAction? pending = BuildPendingTurbineAction(type, payload, snap.Tick);
            if (pending is not null)
            {
                _pendingTurbineActions[_selectedTurbineId] = pending;
                RefreshSelectedTurbineDetails(latestSnap);
            }
        }
        LastCommandStatus = res.IsValid ? okText : (res.RejectionReason ?? "Command rejected.");
    }

    private static PendingTurbineAction? BuildPendingTurbineAction(CommandType type, Dictionary<string, string> payload, long tick) => type switch
    {
        CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => new("SPIN-DOWN ORDERED", "Command queued: Spin-down and park sent. Awaiting PLC blade feathering.", tick),
        CommandType.COMMAND_TURBINE_RESTART => new("RESTART ORDERED", "Command queued: Restart and grid sync sent. Awaiting brake release.", tick),
        CommandType.ENGAGE_TURBINE_LOTO => new("LOCKING LOTO", "Command queued: Engage LOTO sent. Awaiting interlock confirmation.", tick, TargetLoto: true),
        CommandType.REMOVE_TURBINE_LOTO => new("REMOVING LOTO", "Command queued: Remove LOTO sent. Awaiting interlock confirmation.", tick, TargetLoto: false),
        CommandType.REBOOT_TURBINE_CONTROLLER => new("REBOOTING PLC", "Command queued: Remote PLC reboot sent. Awaiting controller cycle.", tick),
        CommandType.EMERGENCY_STOP_TURBINE => new("E-STOP ORDERED", "Command queued: Unit Emergency Stop sent. Engaging emergency brake and lockout.", tick, IsEmergencyStop: true),
        CommandType.SET_TURBINE_DERATE_CAP when payload.TryGetValue("derateCapPct", out string? raw)
            && double.TryParse(raw, CultureInfo.InvariantCulture, out double pct)
            => new($"DERATE -> {pct:F0}%", $"Command queued: Derate cap {pct:F0}% sent. Awaiting PLC ramp.", tick, TargetDeratePct: pct),
        _ => null
    };

    private PendingTurbineAction? ResolveAndReconcilePendingTurbineAction(TurbineUnitState unit, long currentTick)
    {
        if (!_pendingTurbineActions.TryGetValue(unit.TurbineId, out var pending))
        {
            return null;
        }

        bool confirmed = unit.TransitionPhase != TurbineTransitionPhase.NONE
            || (pending.TargetLoto.HasValue && unit.LotoLocked == pending.TargetLoto.Value)
            || (pending.TargetDeratePct.HasValue && (Math.Abs(unit.DerateCapPct - pending.TargetDeratePct.Value) < 0.5 || unit.TargetDerateCapPct.HasValue))
            || (pending.IsEmergencyStop && unit.EmergencyStopLockout)
            || !unit.PlcHeartbeatOk;

        if (confirmed)
        {
            _pendingTurbineActions.Remove(unit.TurbineId);
            return null;
        }

        return pending;
    }

    public void DetachAudioHandlers() => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        _session.PlantNameChanged -= OnPlantNameChanged;
        _session.ActiveLocaleChanged -= OnActiveLocaleChanged;
        _session.UserAlarmRulesChanged -= OnSensorAlertConfigChanged;
        _session.SilencedSensorAlertsChanged -= OnSensorAlertConfigChanged;
        if (_audioService is not null)
        {
            _audioService.StateChanged -= RefreshAudioButtonStates;
        }
        UiDispatcher.DisableSynchronization(
            ActiveAlarms,
            ActiveMessages,
            ScadaSensors,
            OperationalLog,
            WorkOrders,
            AcknowledgedAlarms,
            Inspections,
            Turbines,
            ElectricalAssets,
            Watchlist,
            SensorCategoryFilters,
            SensorLocationFilters,
            SensorComponentFilters);
    }

    private void RefreshAudioButtonStates() =>
        UiDispatcher.Marshal(_ownerDispatcher, RefreshAudioButtonStatesCore, () => _disposed);

    private void RefreshAudioButtonStatesCore()
    {
        OnPropertyChanged(nameof(IsHornActive));
        OnPropertyChanged(nameof(SilenceHornButtonLabel));
        OnPropertyChanged(nameof(SilenceHornBackgroundBrush));
        OnPropertyChanged(nameof(SilenceHornBorderBrush));
        OnPropertyChanged(nameof(SilenceHornForegroundBrush));
        OnPropertyChanged(nameof(SilenceHornBorderThickness));
        OnPropertyChanged(nameof(SilenceHornFontWeight));
        OnPropertyChanged(nameof(IsAudioMuted));
        OnPropertyChanged(nameof(AudioMuteButtonLabel));
        OnPropertyChanged(nameof(AudioMuteBorderBrush));
        OnPropertyChanged(nameof(AudioMuteForegroundBrush));
    }

    private void DispatchWorkCommand(CommandType type, Dictionary<string, string> payload, string okText)
    {
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _selectedTurbineId,
            CommandType: type,
            Payload: payload));
        LastCommandStatus = res.IsValid ? okText : (res.RejectionReason ?? "Command rejected.");
    }

    private string NextCommandId() => $"ui-cmd-{Interlocked.Increment(ref _commandCounter)}";

    public static string BuildMaintenanceWindowHint(IReadOnlyList<MarketForecastSlot> forecast)
    {
        if (forecast is null || forecast.Count == 0)
        {
            return "Maintenance Window Hint: 24-hour regional market forecast pending.";
        }

        var nextGood = forecast.FirstOrDefault(static s => s.IsGoodMaintenanceWindow);
        if (nextGood is not null)
        {
            string reason = nextGood.ForecastSpotPriceUsdPerMwh < 0.0
                ? $"Negative Spot ${nextGood.ForecastSpotPriceUsdPerMwh:F1}/MWh"
                : nextGood.ExpectedCurtailmentCause != CurtailmentCause.NONE
                    ? $"Curtailed ({nextGood.ExpectedCurtailmentCause}), Spot ${nextGood.ForecastSpotPriceUsdPerMwh:F1}/MWh"
                    : $"Off-Peak Spot ${nextGood.ForecastSpotPriceUsdPerMwh:F1}/MWh";
            return nextGood.HourOffset == 0
                ? $"Off-Peak Maintenance Window ACTIVE ({nextGood.HourOfDay:00}:00 • {reason})."
                : $"Next Off-Peak Maintenance Window: +{nextGood.HourOffset}h ({nextGood.HourOfDay:00}:00 • {reason}).";
        }

        var lowest = forecast.OrderBy(static s => s.ForecastSpotPriceUsdPerMwh).First();
        return $"Elevated 24h Market: lowest forecasted spot ${lowest.ForecastSpotPriceUsdPerMwh:F1}/MWh at {lowest.HourOfDay:00}:00 (+{lowest.HourOffset}h).";
    }

    public static Brush GetUnitStateBrush(TurbineUnitState unit) =>
        TurbineStatusFormatter.ResolveTierTextBrush(TurbineStatusFormatter.ClassifyVisualTier(unit));

    public static Brush GetStateBrush(TurbineOperationalState state) => state switch
    {
        TurbineOperationalState.POWER_MAX or TurbineOperationalState.NOMINAL => PrimaryTextBrush,
        TurbineOperationalState.CURTAILMENT
            or TurbineOperationalState.DERATED
            or TurbineOperationalState.YAW_CABLE_UNTWIST => InfoAccentBrush,
        TurbineOperationalState.LOTO_MAINTENANCE => ScadaThemeManager.CurrentPalette.LotoSleepText,
        TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.HIGH_WIND_WARN => CriticalBrush,
        _ => MutedTextBrush
    };

    private static SolidColorBrush Freeze(Color color) => Theme.ScadaThemePalette.Freeze(color);
}
