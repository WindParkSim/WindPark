using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class WorkOrderDetailViewModel : ObservableBase
{
    private static readonly Brush TealBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush TealBgBrush = Freeze(Color.FromRgb(12, 42, 44));
    private static readonly Brush BlueBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush BlueBgBrush = Freeze(Color.FromRgb(15, 41, 66));
    private static readonly Brush AmberBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush AmberBgBrush = Freeze(Color.FromRgb(54, 42, 12));
    private static readonly Brush RedBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush RedBgBrush = Freeze(Color.FromRgb(74, 17, 29));
    private static readonly Brush GreyBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush GreyBgBrush = Freeze(Color.FromRgb(54, 62, 74));
    private static readonly Brush DefaultBorderBrush = Freeze(Color.FromRgb(51, 70, 92));
    private static readonly Brush NeutralCardBorderBrush = Freeze(Color.FromRgb(38, 52, 69));

    private readonly ISimulationSessionHost _session;
    private readonly DispatchCatalogPreset _catalog;
    private readonly string _workOrderId;

    private WorkOrderRecord? _order;
    private PartsShipmentRecord? _shipment;
    private CraneBookingRecord? _crane;
    private bool _pendingExpedite;
    private DispatchPriority _selectedPriority = DispatchPriority.NORMAL;
    private int _scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays;
    private string _operatorNotes = string.Empty;
    private bool _editInputsInitialized;

    public WorkOrderDetailViewModel(ISimulationSessionHost session, string workOrderId)
    {
        _session = session;
        _catalog = DispatchCatalog.LoadDefault();
        _workOrderId = workOrderId;

        SelectPriorityCommand = new RelayCommand(p =>
        {
            if (!CanEditPriority) return;
            if (p is string raw && Enum.TryParse<DispatchPriority>(raw, out var parsed))
            {
                SelectedPriority = parsed;
            }
        });

        AdjustLeadDaysCommand = new RelayCommand(p =>
        {
            if (!CanEditPriority) return;
            if (p is string raw && int.TryParse(raw, out int delta))
            {
                ScheduledLeadDays = Math.Clamp(
                    ScheduledLeadDays + delta,
                    DispatchPricingPolicy.MinScheduledLeadDays,
                    DispatchPricingPolicy.MaxScheduledLeadDays);
            }
        });

        ExpediteShipmentCommand = new RelayCommand(_ =>
        {
            if (!CanExpediteShipment || _order is null) return;
            _pendingExpedite = true;
            OnPropertyChanged(nameof(CanExpediteShipment));
            OnPropertyChanged(nameof(ExpediteShipmentButtonLabel));
            var snap = _session.CurrentSnapshot;
            _session.SubmitCommand(new CommandEnvelope(
                CommandId: $"woexp-{snap.Tick}-{Guid.NewGuid():N}"[..24],
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: _order.WorkOrderId,
                CommandType: CommandType.EXPEDITE_WORK_ORDER,
                Payload: new Dictionary<string, string> { ["workOrderId"] = _order.WorkOrderId }));
        });

        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public RelayCommand SelectPriorityCommand { get; }
    public RelayCommand AdjustLeadDaysCommand { get; }
    public RelayCommand ExpediteShipmentCommand { get; }

    public bool CanExpediteShipment => _shipment is not null && !_shipment.Arrived && !_shipment.Expedited && !_pendingExpedite && _shipment.ExpediteFeeUsd > 0.0;
    public Visibility LogisticsBannerVisibility => (_shipment is not null || _crane is not null) ? Visibility.Visible : Visibility.Collapsed;
    public string LogisticsBannerText
    {
        get
        {
            var parts = new List<string>();
            if (_shipment is not null)
            {
                parts.Add(_shipment.Arrived
                    ? $"Parts: {_shipment.ComponentName} DELIVERED"
                    : $"Parts: {_shipment.ComponentName} ({(_shipment.Expedited ? "EXPEDITED" : "IN TRANSIT")}, {_shipment.DeliveryTicksRemaining / 60.0:F1}h ETA)");
            }
            if (_crane is not null)
            {
                parts.Add($"Lift: {_crane.AssetLabel} [{_crane.Status}] (Standby Accrued: ${_crane.AccruedStandbyFeesUsd:N0})");
            }
            return string.Join("  •  ", parts);
        }
    }
    public string ExpediteShipmentButtonLabel => _pendingExpedite
        ? "EXPEDITING..."
        : (_shipment is { Expedited: true }
            ? "EXPEDITED ✓"
            : $"EXPEDITE FREIGHT (+${(_shipment?.ExpediteFeeUsd ?? 0):N0})");

    public string WorkOrderId => _workOrderId;
    public WorkOrderRecord? CurrentOrder => _order;

    public DispatchPriority SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            if (SetProperty(ref _selectedPriority, value))
            {
                NotifyEditPreview();
            }
        }
    }

    public int ScheduledLeadDays
    {
        get => _scheduledLeadDays;
        set
        {
            int clamped = Math.Clamp(value, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
            if (SetProperty(ref _scheduledLeadDays, clamped))
            {
                NotifyEditPreview();
            }
        }
    }

    public string OperatorNotes
    {
        get => _operatorNotes;
        set => SetProperty(ref _operatorNotes, value);
    }

    // Header & status display
    public string ProviderBadge { get; private set; } = "PLANT WORKFORCE";
    public Brush ProviderBrush { get; private set; } = TealBrush;
    public Brush ProviderBg { get; private set; } = TealBgBrush;

    public string StatusBadge { get; private set; } = "UNKNOWN";
    public Brush StatusBrush { get; private set; } = GreyBrush;
    public Brush StatusBg { get; private set; } = GreyBgBrush;

    public string LotoBadge { get; private set; } = "NO LOTO";
    public Brush LotoBrush { get; private set; } = GreyBrush;
    public Brush LotoBg { get; private set; } = GreyBgBrush;

    public string TitleDisplay { get; private set; } = "Work Order Details";
    public string DescriptionDisplay { get; private set; } = string.Empty;
    public string LocationDisplay { get; private set; } = string.Empty;
    public string OrientationDisplay { get; private set; } = string.Empty;
    public string AssignedCrewDisplay { get; private set; } = string.Empty;
    public string ScheduleAndEtaDisplay { get; private set; } = string.Empty;
    public string CurrentCostDisplay { get; private set; } = "$0";
    public string SensorTargetDisplay { get; private set; } = string.Empty;
    public Visibility SensorTargetVisibility => string.IsNullOrWhiteSpace(SensorTargetDisplay) ? Visibility.Collapsed : Visibility.Visible;

    // Edit & Cancel gates
    public bool IsEmergencyServiceOrder => _order?.ResourceType == DispatchResourceType.EMERGENCY_SERVICES;
    public bool IsNonRecallableSentry => _order is not null
        && string.Equals(_order.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase)
        && _order.Status is WorkOrderStatus.STAGING or WorkOrderStatus.EN_ROUTE_STAGING or WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS;
    public bool IsTerminalOrder => _order is null
        || _order.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;
    public bool IsNotYetStarted => _order is not null && DispatchPricingPolicy.IsWorkOrderNotYetStarted(_order.Status);

    public bool IsCapitalExpansionOrder => _order?.IsCapitalExpansion == true;
    public bool IsMasterOrder => _order?.IsMasterWorkOrder == true;
    public bool IsCapitalFinalTieInLocked
    {
        get
        {
            if (_order is null || !_order.IsCapitalExpansion) return false;
            var snap = _session.CurrentSnapshot.WorkEmergency;
            string projId = _order.ExpansionProjectId ?? _order.ParentWorkOrderId ?? _order.WorkOrderId;
            if (snap.ActiveConstructionProject is { } con && string.Equals(con.ProjectId, projId, StringComparison.OrdinalIgnoreCase))
            {
                return con.Stage == ConstructionStage.ELECTRICAL_TIE_IN;
            }
            if (snap.ActiveSubstationUpgrade is { } upg && string.Equals(upg.UpgradeId, projId, StringComparison.OrdinalIgnoreCase))
            {
                return upg.TicksRemaining < 5;
            }
            return false;
        }
    }

    public bool CanEditPriority => _order is not null && !IsEmergencyServiceOrder && !IsNonRecallableSentry && !IsCapitalExpansionOrder && !IsMasterOrder && IsNotYetStarted;
    public bool CanCancelOrder => _order is not null
        && !IsTerminalOrder
        && !IsNonRecallableSentry
        && (IsEmergencyServiceOrder
            || (IsCapitalExpansionOrder && !IsCapitalFinalTieInLocked)
            || IsMasterOrder
            || IsNotYetStarted);

    public string LockReasonDisplay
    {
        get
        {
            if (_order is null) return "Work order is no longer present in the active queue.";
            if (IsTerminalOrder) return $"Order is {_order.Status}. Read-only audit record.";
            if (IsNonRecallableSentry) return "Active Security Sentry cannot be recalled. Crew holds post through completion (up to 3 hours).";
            if (IsCapitalExpansionOrder)
            {
                return IsCapitalFinalTieInLocked
                    ? "Capital expansion priority is locked and cancellation is disabled once Electrical Tie-In has begun."
                    : "Capital expansion priority is locked (CapEx contract). You may cancel prior to Electrical Tie-In (10% demobilization fee).";
            }
            if (IsMasterOrder) return "Plant-Wide Master ticket rolls up live status from its linked child tickets. Cancelling the master cancels all unstarted child tickets.";
            if (IsEmergencyServiceOrder) return "Emergency Services (911) orders are locked to EMERGENCY priority. You may stand down the response free of charge (false-dispatch policy still applies).";
            if (!IsNotYetStarted) return $"Order is {_order.Status}. Priority changes and cancellation disabled during active work or demobilization.";
            return $"Order unstarted. Priority, lead time ({DispatchPricingPolicy.MinScheduledLeadDays} to {DispatchPricingPolicy.MaxScheduledLeadDays} days), and cancellation unlocked.";
        }
    }

    public Visibility PriorityEditSectionVisibility => CanEditPriority ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SchedulePanelVisibility => CanEditPriority && SelectedPriority == DispatchPriority.SCHEDULE ? Visibility.Visible : Visibility.Collapsed;

    public bool CanDecrementLeadDays => ScheduledLeadDays > DispatchPricingPolicy.MinScheduledLeadDays;
    public bool CanIncrementLeadDays => ScheduledLeadDays < DispatchPricingPolicy.MaxScheduledLeadDays;
    public string ScheduledLeadDaysDisplay => $"{ScheduledLeadDays} Days (Range {DispatchPricingPolicy.MinScheduledLeadDays} to {DispatchPricingPolicy.MaxScheduledLeadDays}d)";

    public string ScheduledLeadDiscountDisplay
    {
        get
        {
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(ScheduledLeadDays) * 100.0;
            double totalOffPct = (1.0 - (DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - (extraPct / 100.0)))) * 100.0;
            return extraPct > 0.0
                ? $"Extra -{extraPct:F1}% Lead Discount (-{totalOffPct:F1}% Total Off Base • Max -10% Extra at 7d+)"
                : "Base Scheduled Rate (-20.0% Off Base • Add lead days for up to -10% extra off at 7d+)";
        }
    }

    public Brush SchedulePriorityBorder => SelectedPriority == DispatchPriority.SCHEDULE ? TealBrush : DefaultBorderBrush;
    public Brush NormalPriorityBorder => SelectedPriority == DispatchPriority.NORMAL ? TealBrush : DefaultBorderBrush;
    public Brush EmergencyPriorityBorder => SelectedPriority == DispatchPriority.EMERGENCY ? TealBrush : DefaultBorderBrush;

    public ScadaButtonVisualState SchedulePriorityVisualState => SelectedPriority == DispatchPriority.SCHEDULE ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState NormalPriorityVisualState => SelectedPriority == DispatchPriority.NORMAL ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState EmergencyPriorityVisualState => SelectedPriority == DispatchPriority.EMERGENCY ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

    // Exception-only outer summary card border: neutral dark slate unless Emergency or Aborted
    public Brush SummaryCardBorderBrush =>
        (IsEmergencyServiceOrder || _order?.Status == WorkOrderStatus.ABORTED_FAILED)
            ? RedBrush
            : NeutralCardBorderBrush;

    public string UpdatedCostPreviewDisplay
    {
        get
        {
            if (_order is null || IsEmergencyServiceOrder) return "$0 (FREE Public Emergency Service)";
            double newCost = ComputePreviewUpdatedCost(_order, SelectedPriority, ScheduledLeadDays);
            double delta = newCost - _order.EstimatedCostUsd;
            string sign = delta >= 0 ? "+" : "-";
            return $"Updated Estimate: ${newCost:N0} ({sign}${Math.Abs(delta):N0} vs current ${_order.EstimatedCostUsd:N0})";
        }
    }

    public string CancelButtonLabel => IsEmergencyServiceOrder
        ? "STAND DOWN 911 ($0)"
        : (IsCapitalExpansionOrder
            ? "CANCEL PROJECT (10% DEMOB FEE)"
            : (IsMasterOrder
                ? "CANCEL MASTER & UNSTARTED CHILDREN"
                : (ComputedCancellationFeeUsd > 0.0
                    ? $"CANCEL ORDER (10% FEE: ${ComputedCancellationFeeUsd:N0})"
                    : "CANCEL WORK ORDER ($0)")));

    public double ComputedCancellationFeeUsd => _order is null ? 0.0 : DispatchPricingPolicy.ComputeCancellationFeeUsd(_order);

    public string CancelConfirmationSummary
    {
        get
        {
            if (_order is null) return string.Empty;
            if (IsEmergencyServiceOrder)
            {
                return $"Stand down {_order.AssignedCrewName ?? _order.EmergencyAgency.ToString()} ({_order.WorkOrderId}) at {_order.TargetEntityId}. Stand-down fee: $0. Rolling 30-day needless-dispatch tracking remains active.";
            }

            double fee = ComputedCancellationFeeUsd;
            if (fee > 0.0)
            {
                return $"Cancel work order {_order.WorkOrderId} ({_order.DisplayTitle ?? _order.WorkType.ToString()}) at {_order.TargetEntityId}. Incur 10% mobilization fee: ${fee:N0}.";
            }

            return $"Cancel unstarted work order {_order.WorkOrderId} ({_order.DisplayTitle ?? _order.WorkType.ToString()}) at {_order.TargetEntityId}. Cancellation fee: $0.";
        }
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _order = snapshot.WorkEmergency.WorkOrders?
            .FirstOrDefault(o => string.Equals(o.WorkOrderId, _workOrderId, StringComparison.OrdinalIgnoreCase));

        if (_order is not null && !_editInputsInitialized)
        {
            _selectedPriority = _order.Priority;
            _scheduledLeadDays = Math.Clamp(
                _order.ScheduledLeadDays,
                DispatchPricingPolicy.MinScheduledLeadDays,
                DispatchPricingPolicy.MaxScheduledLeadDays);
            _operatorNotes = _order.OperatorNotes ?? string.Empty;
            _editInputsInitialized = true;
        }

        if (_order is not null)
        {
            var template = DispatchCatalog.FindTemplate(_order.TemplateId, _catalog);
            var location = DispatchCatalog.FindLocation(_order.TargetEntityId, snapshot.TurbineFleet.Turbines, _catalog);

            (ProviderBadge, ProviderBrush, ProviderBg) = _order.ResourceType switch
            {
                DispatchResourceType.EXTERNAL_CONTRACTOR => ("EXTERNAL CONTRACTOR", BlueBrush, BlueBgBrush),
                DispatchResourceType.EMERGENCY_SERVICES => ("EMERGENCY SERVICES (911)", RedBrush, RedBgBrush),
                _ => ("PLANT WORKFORCE", TealBrush, TealBgBrush)
            };

            (StatusBadge, StatusBrush, StatusBg) = _order.Status switch
            {
                WorkOrderStatus.SCHEDULED => ("SCHEDULED", TealBrush, TealBgBrush),
                WorkOrderStatus.STAGING => ("STAGING", BlueBrush, BlueBgBrush),
                WorkOrderStatus.EN_ROUTE_STAGING => ("EN ROUTE", BlueBrush, BlueBgBrush),
                WorkOrderStatus.QUEUED => ("QUEUED", AmberBrush, AmberBgBrush),
                WorkOrderStatus.WAITING_OFFLINE_WINDOW => ("WAITING LOTO", AmberBrush, AmberBgBrush),
                WorkOrderStatus.WAITING_WEATHER_GATE => ("WEATHER HOLD", AmberBrush, AmberBgBrush),
                WorkOrderStatus.EMERGENCY_HOLD => ("EMERGENCY HOLD", RedBrush, RedBgBrush),
                WorkOrderStatus.LOTO_ISOLATION => ("LOTO ENTRY", BlueBrush, BlueBgBrush),
                WorkOrderStatus.IN_PROGRESS when !_order.RequiresVehicleExit && _order.ResourceType != DispatchResourceType.EMERGENCY_SERVICES => ("ON SITE", TealBrush, TealBgBrush),
                WorkOrderStatus.IN_PROGRESS => ("IN PROGRESS", TealBrush, TealBgBrush),
                WorkOrderStatus.DEMOBILIZING => _order.RequiresLoto
                    ? ("DEMOBILIZING", AmberBrush, AmberBgBrush)
                    : ("DEMOBILIZING", BlueBrush, BlueBgBrush),
                WorkOrderStatus.RETURNING => ("EN ROUTE TO BAY", BlueBrush, BlueBgBrush),
                WorkOrderStatus.COMPLETED => ("COMPLETED", GreyBrush, GreyBgBrush),
                WorkOrderStatus.CANCELLED => ("CANCELLED", GreyBrush, GreyBgBrush),
                WorkOrderStatus.ABORTED_FAILED => ("ABORTED", RedBrush, RedBgBrush),
                _ => (_order.Status.ToString(), GreyBrush, GreyBgBrush)
            };

            if (_order.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
            {
                LotoBadge = "EMERGENCY ACCESS";
                LotoBrush = RedBrush;
                LotoBg = RedBgBrush;
            }
            else if (_order.RequiresLoto && _order.LotoScope == LotoScope.ELECTRICAL_ASSET)
            {
                LotoBadge = "REQUIRES ELECTRICAL LOTO";
                LotoBrush = AmberBrush;
                LotoBg = AmberBgBrush;
            }
            else if (_order.RequiresLoto)
            {
                LotoBadge = "REQUIRES TURBINE LOTO";
                LotoBrush = AmberBrush;
                LotoBg = AmberBgBrush;
            }
            else
            {
                LotoBadge = "NO LOTO REQUIRED";
                LotoBrush = GreyBrush;
                LotoBg = GreyBgBrush;
            }

            TitleDisplay = _order.IsCapitalExpansion
                ? $"{(_order.IsMasterWorkOrder ? "★ [MASTER] " : "")}{_order.DisplayTitle ?? _order.WorkType.ToString()}  [CAPEX]"
                : $"{(_order.IsMasterWorkOrder ? "★ [MASTER] " : "")}{_order.DisplayTitle ?? _order.WorkType.ToString()}  [{_order.Priority}]";
            string baseDesc = template?.Description ?? $"Subsystem: {_order.TargetSubsystem} • Type: {_order.WorkType}";
            var descParts = new List<string> { baseDesc };
            if (!string.IsNullOrWhiteSpace(_order.ParentWorkOrderId))
            {
                descParts.Add($"Parent Master Order: {_order.ParentWorkOrderId}");
            }
            if (!string.IsNullOrWhiteSpace(_order.TargetControllerModuleId))
            {
                descParts.Add($"Target OT Controller: {_order.TargetControllerModuleId}");
            }
            if (!string.IsNullOrWhiteSpace(_order.GateBlockedReason))
            {
                descParts.Add($"ACTIVE GATE / BLOCKER: {_order.GateBlockedReason}");
            }
            DescriptionDisplay = string.Join("\n", descParts);
            LocationDisplay = location is not null
                ? $"{location.DisplayName} ({location.LocationId} • {location.CompassSector})"
                : _order.TargetEntityId;
            OrientationDisplay = location?.RelativeOrientationNote ?? "Plant asset / operational area";
            AssignedCrewDisplay = !string.IsNullOrWhiteSpace(_order.AssignedUnitCallsign)
                ? $"Assigned Unit: {_order.AssignedUnitCallsign} ({_order.AssignedCrewName ?? _order.AssignedCrewId})"
                : (!string.IsNullOrWhiteSpace(_order.AssignedCrewName)
                    ? $"Assigned Unit: {_order.AssignedCrewName} ({_order.AssignedCrewId})"
                    : "Assigned Unit: Pending (assigned when scheduled to execute)");

            static string FormatMinutes(int mins) => mins >= 120 ? $"{mins / 60.0:F1} hr" : $"{mins} min";

            if (_order.Status == WorkOrderStatus.SCHEDULED && _order.ScheduledArrivalTick.HasValue)
            {
                long ticksLeft = Math.Max(0, _order.ScheduledArrivalTick.Value - snapshot.Tick);
                double hoursLeft = ticksLeft / 60.0;
                double daysLeft = hoursLeft / 24.0;
                ScheduleAndEtaDisplay = $"Scheduled Arrival: ~{daysLeft:F1} days ({hoursLeft:F1} hr remaining) • Work Duration: {FormatMinutes(_order.RemainingWorkTicks)}";
            }
            else if (_order.Status == WorkOrderStatus.STAGING && _order.RemainingStagingTicks > 0)
            {
                int totalEta = _order.RemainingStagingTicks + _order.RemainingTravelTicks;
                ScheduleAndEtaDisplay = $"Staging: ~{FormatMinutes(_order.RemainingStagingTicks)} • On-Site ETA: ~{FormatMinutes(totalEta)} • Work Duration: {FormatMinutes(_order.RemainingWorkTicks)}";
            }
            else if (_order.Status == WorkOrderStatus.DEMOBILIZING)
            {
                string lotoStatus = _order.RequiresLoto
                    ? " • LOTO Zone Occupied: Equipment Pack-Up Active"
                    : string.Empty;
                ScheduleAndEtaDisplay = $"Demobilizing / Packing Up: ~{FormatMinutes(_order.RemainingDemobTicks)} • Return Transit: ~{FormatMinutes(_order.RemainingReturnTicks)}{lotoStatus}";
            }
            else if (_order.Status == WorkOrderStatus.RETURNING)
            {
                string lotoStatus = _order.RequiresLoto ? " • LOTO Zone Clear: Crew Departed Site" : string.Empty;
                ScheduleAndEtaDisplay = $"En Route to Maintenance Bay: ~{FormatMinutes(_order.RemainingReturnTicks)}{lotoStatus}";
            }
            else if (_order.RemainingTravelTicks > 0)
            {
                ScheduleAndEtaDisplay = $"En Route ETA: ~{FormatMinutes(_order.RemainingTravelTicks)} • Work Duration: {FormatMinutes(_order.RemainingWorkTicks)}";
            }
            else
            {
                string phaseLabel = !_order.RequiresVehicleExit && _order.Status == WorkOrderStatus.IN_PROGRESS
                    ? "Remaining On-Site Time"
                    : "Remaining Active Work";
                ScheduleAndEtaDisplay = $"{phaseLabel}: {FormatMinutes(_order.RemainingWorkTicks)} • Current Status: {StatusBadge}";
            }

            CurrentCostDisplay = _order.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
                ? "$0 (FREE Public Emergency Service)"
                : $"${_order.EstimatedCostUsd:N0}";
            SensorTargetDisplay = !string.IsNullOrWhiteSpace(_order.TargetSensorId)
                ? $"Target SCADA Sensor: {_order.TargetSensorId}"
                : string.Empty;
            _shipment = snapshot.WorkEmergency.SafePartsShipments.FirstOrDefault(s => string.Equals(s.WorkOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase));
            _crane = snapshot.WorkEmergency.SafeCraneBookings.FirstOrDefault(c => string.Equals(c.WorkOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase));
            if (_shipment is null || _shipment.Expedited || _shipment.Arrived)
            {
                _pendingExpedite = false;
            }
        }

        NotifyAllDisplayProperties();
    }

    public CommandEnvelope? BuildUpdatePriorityCommand()
    {
        if (!CanEditPriority || _order is null) return null;
        var snap = _session.CurrentSnapshot;
        var payload = new Dictionary<string, string>
        {
            ["workOrderId"] = _order.WorkOrderId,
            ["dispatchPriority"] = SelectedPriority.ToString(),
            ["scheduledLeadDays"] = ScheduledLeadDays.ToString(CultureInfo.InvariantCulture),
            ["operatorNotes"] = OperatorNotes?.Trim() ?? string.Empty
        };

        return new CommandEnvelope(
            CommandId: $"wopri-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.UPDATE_WORK_ORDER_PRIORITY,
            Payload: payload);
    }

    public CommandEnvelope? BuildCancelCommand()
    {
        if (!CanCancelOrder || _order is null) return null;
        var snap = _session.CurrentSnapshot;
        return new CommandEnvelope(
            CommandId: $"wocxl-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.CANCEL_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["workOrderId"] = _order.WorkOrderId
            });
    }

    private double ComputePreviewUpdatedCost(WorkOrderRecord order, DispatchPriority priority, int leadDays)
    {
        var template = DispatchCatalog.FindTemplate(order.TemplateId, _catalog);
        if (template is not null)
        {
            return DispatchPricingPolicy.ComputeEstimatedCostUsd(template, priority, leadDays);
        }

        double baseCost = order.BaseCostUsd > 0.0 ? order.BaseCostUsd : order.EstimatedCostUsd;
        double mult = priority switch
        {
            DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(leadDays)),
            DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
            _ => DispatchPricingPolicy.NormalCostMultiplier
        };
        return Math.Round(baseCost * mult, 2);
    }

    private void NotifyEditPreview()
    {
        OnPropertyChanged(nameof(SchedulePanelVisibility));
        OnPropertyChanged(nameof(CanDecrementLeadDays));
        OnPropertyChanged(nameof(CanIncrementLeadDays));
        OnPropertyChanged(nameof(ScheduledLeadDaysDisplay));
        OnPropertyChanged(nameof(ScheduledLeadDiscountDisplay));
        OnPropertyChanged(nameof(SchedulePriorityBorder));
        OnPropertyChanged(nameof(NormalPriorityBorder));
        OnPropertyChanged(nameof(EmergencyPriorityBorder));
        OnPropertyChanged(nameof(SchedulePriorityVisualState));
        OnPropertyChanged(nameof(NormalPriorityVisualState));
        OnPropertyChanged(nameof(EmergencyPriorityVisualState));
        OnPropertyChanged(nameof(UpdatedCostPreviewDisplay));
    }

    private void NotifyAllDisplayProperties()
    {
        OnPropertyChanged(nameof(ProviderBadge));
        OnPropertyChanged(nameof(ProviderBrush));
        OnPropertyChanged(nameof(ProviderBg));
        OnPropertyChanged(nameof(SummaryCardBorderBrush));
        OnPropertyChanged(nameof(StatusBadge));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusBg));
        OnPropertyChanged(nameof(LotoBadge));
        OnPropertyChanged(nameof(LotoBrush));
        OnPropertyChanged(nameof(LotoBg));
        OnPropertyChanged(nameof(TitleDisplay));
        OnPropertyChanged(nameof(DescriptionDisplay));
        OnPropertyChanged(nameof(LocationDisplay));
        OnPropertyChanged(nameof(OrientationDisplay));
        OnPropertyChanged(nameof(AssignedCrewDisplay));
        OnPropertyChanged(nameof(ScheduleAndEtaDisplay));
        OnPropertyChanged(nameof(CurrentCostDisplay));
        OnPropertyChanged(nameof(SensorTargetDisplay));
        OnPropertyChanged(nameof(SensorTargetVisibility));
        OnPropertyChanged(nameof(CanEditPriority));
        OnPropertyChanged(nameof(CanCancelOrder));
        OnPropertyChanged(nameof(LockReasonDisplay));
        OnPropertyChanged(nameof(PriorityEditSectionVisibility));
        OnPropertyChanged(nameof(CancelButtonLabel));
        OnPropertyChanged(nameof(LogisticsBannerVisibility));
        OnPropertyChanged(nameof(LogisticsBannerText));
        OnPropertyChanged(nameof(CanExpediteShipment));
        OnPropertyChanged(nameof(ExpediteShipmentButtonLabel));
        NotifyEditPreview();
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
