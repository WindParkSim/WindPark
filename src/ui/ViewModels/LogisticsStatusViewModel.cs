using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class PartsShipmentRowViewModel : ObservableBase
{
    private readonly Action<PartsShipmentRowViewModel> _expediteAction;
    private bool _pendingExpedite;
    private int _deliveryTicksRemaining;
    private bool _expedited;
    private double _expediteFeeUsd;
    private bool _arrived;

    public PartsShipmentRowViewModel(
        PartsShipmentRecord record,
        Action<PartsShipmentRowViewModel> expediteAction,
        bool pendingExpedite = false)
    {
        _expediteAction = expediteAction;
        ShipmentId = record.ShipmentId;
        WorkOrderId = record.WorkOrderId;
        TargetEntityId = record.TargetEntityId;
        ComponentName = record.ComponentName;
        _deliveryTicksRemaining = record.DeliveryTicksRemaining;
        _expedited = record.Expedited;
        _expediteFeeUsd = record.ExpediteFeeUsd;
        _arrived = record.Arrived;
        _pendingExpedite = pendingExpedite && !record.Expedited && !record.Arrived;
        ExpediteCommand = new RelayCommand(_ =>
        {
            if (!CanExpedite) return;
            _pendingExpedite = true;
            OnPropertyChanged(nameof(CanExpedite));
            OnPropertyChanged(nameof(ExpediteButtonLabel));
            ExpediteCommand?.RaiseCanExecuteChanged();
            _expediteAction(this);
        }, _ => CanExpedite);
    }

    public string ShipmentId { get; }
    public string WorkOrderId { get; }
    public string TargetEntityId { get; }
    public string ComponentName { get; }
    public int DeliveryTicksRemaining => _deliveryTicksRemaining;
    public bool Expedited => _expedited;
    public double ExpediteFeeUsd => _expediteFeeUsd;
    public bool Arrived => _arrived;

    public RelayCommand ExpediteCommand { get; }

    public bool CanExpedite => !Arrived && !Expedited && !_pendingExpedite && ExpediteFeeUsd > 0.0;

    public string StatusDisplay => Arrived
        ? "DELIVERED ON SITE"
        : (Expedited
            ? $"EXPEDITED • {DeliveryTicksRemaining / 60.0:F1}h ETA"
            : $"IN TRANSIT • {DeliveryTicksRemaining / 60.0:F1}h ETA");

    public Brush StatusBrush => Arrived
        ? ScadaThemeManager.CurrentPalette.AccentNominal
        : (Expedited ? ScadaThemeManager.CurrentPalette.AccentInfo : ScadaThemeManager.CurrentPalette.AccentWarn);

    public string ExpediteButtonLabel => Arrived
        ? "Delivered"
        : (_pendingExpedite
            ? "Expediting..."
            : (Expedited ? "Expedited ✓" : $"Expedite (+${ExpediteFeeUsd:N0})"));

    public void UpdateFrom(PartsShipmentRecord record, bool pendingExpedite)
    {
        bool nextPending = (pendingExpedite || _pendingExpedite) && !record.Expedited && !record.Arrived;
        bool changed = false;
        if (_deliveryTicksRemaining != record.DeliveryTicksRemaining) { _deliveryTicksRemaining = record.DeliveryTicksRemaining; changed = true; }
        if (_expedited != record.Expedited) { _expedited = record.Expedited; changed = true; }
        if (!_expediteFeeUsd.Equals(record.ExpediteFeeUsd)) { _expediteFeeUsd = record.ExpediteFeeUsd; changed = true; }
        if (_arrived != record.Arrived) { _arrived = record.Arrived; changed = true; }
        if (_pendingExpedite != nextPending) { _pendingExpedite = nextPending; changed = true; }

        OnPropertyChanged(nameof(StatusBrush));
        if (changed)
        {
            OnPropertyChanged(nameof(DeliveryTicksRemaining));
            OnPropertyChanged(nameof(Expedited));
            OnPropertyChanged(nameof(ExpediteFeeUsd));
            OnPropertyChanged(nameof(Arrived));
            OnPropertyChanged(nameof(CanExpedite));
            OnPropertyChanged(nameof(StatusDisplay));
            OnPropertyChanged(nameof(ExpediteButtonLabel));
            ExpediteCommand.RaiseCanExecuteChanged();
        }
    }
}

public sealed class CraneBookingRowViewModel : ObservableBase
{
    private CraneBookingStatus _status;
    private int _mobilizationTicksRemaining;
    private double _dailyStandbyRateUsd;
    private double _accruedStandbyFeesUsd;

    public CraneBookingRowViewModel(CraneBookingRecord record)
    {
        BookingId = record.BookingId;
        WorkOrderId = record.WorkOrderId;
        TargetEntityId = record.TargetEntityId;
        AssetLabel = record.AssetLabel;
        _status = record.Status;
        _mobilizationTicksRemaining = record.MobilizationTicksRemaining;
        _dailyStandbyRateUsd = record.DailyStandbyRateUsd;
        _accruedStandbyFeesUsd = record.AccruedStandbyFeesUsd;
        IsOffshoreJackUp = record.IsOffshoreJackUp;
    }

    public string BookingId { get; }
    public string WorkOrderId { get; }
    public string TargetEntityId { get; }
    public string AssetLabel { get; }
    public CraneBookingStatus Status => _status;
    public int MobilizationTicksRemaining => _mobilizationTicksRemaining;
    public double DailyStandbyRateUsd => _dailyStandbyRateUsd;
    public double AccruedStandbyFeesUsd => _accruedStandbyFeesUsd;
    public bool IsOffshoreJackUp { get; }

    public string StatusDisplay => Status switch
    {
        CraneBookingStatus.MOBILIZING => $"MOBILIZING ({MobilizationTicksRemaining / 60.0:F1}h ETA)",
        CraneBookingStatus.READY => "READY FOR LIFT",
        CraneBookingStatus.WEATHER_STANDBY => "WEATHER STANDBY (BILLING)",
        CraneBookingStatus.LIFTING => "ACTIVE LIFTING",
        _ => "RELEASED"
    };

    public Brush StatusBrush => Status switch
    {
        CraneBookingStatus.READY or CraneBookingStatus.LIFTING => ScadaThemeManager.CurrentPalette.AccentNominal,
        CraneBookingStatus.WEATHER_STANDBY => ScadaThemeManager.CurrentPalette.AccentCrit,
        CraneBookingStatus.MOBILIZING => ScadaThemeManager.CurrentPalette.AccentInfo,
        _ => ScadaThemeManager.CurrentPalette.TextMuted
    };

    public string StandbyRateDisplay => $"${DailyStandbyRateUsd:N0}/day";
    public string AccruedFeesDisplay => $"${AccruedStandbyFeesUsd:N0}";

    public void UpdateFrom(CraneBookingRecord record)
    {
        bool changed = false;
        if (_status != record.Status) { _status = record.Status; changed = true; }
        if (_mobilizationTicksRemaining != record.MobilizationTicksRemaining) { _mobilizationTicksRemaining = record.MobilizationTicksRemaining; changed = true; }
        if (!_dailyStandbyRateUsd.Equals(record.DailyStandbyRateUsd)) { _dailyStandbyRateUsd = record.DailyStandbyRateUsd; changed = true; }
        if (!_accruedStandbyFeesUsd.Equals(record.AccruedStandbyFeesUsd)) { _accruedStandbyFeesUsd = record.AccruedStandbyFeesUsd; changed = true; }

        OnPropertyChanged(nameof(StatusBrush));
        if (changed)
        {
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(MobilizationTicksRemaining));
            OnPropertyChanged(nameof(DailyStandbyRateUsd));
            OnPropertyChanged(nameof(AccruedStandbyFeesUsd));
            OnPropertyChanged(nameof(StatusDisplay));
            OnPropertyChanged(nameof(StandbyRateDisplay));
            OnPropertyChanged(nameof(AccruedFeesDisplay));
        }
    }
}

public sealed class LogisticsStatusViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private readonly HashSet<string> _pendingExpediteWorkOrderIds = new(StringComparer.OrdinalIgnoreCase);

    private string _windWindowSummary = string.Empty;
    private Brush _windWindowBrush = Brushes.LightGray;
    private string _activeShipmentsSummary = "0 in transit";
    private string _activeCranesSummary = "0 booked";
    private string _totalStandbyFeesDisplay = "$0";
    private string _standbyFeesLabel = "ACTIVE WEATHER STANDBY FEES";
    private int _selectedFilterIndex;
    private ScadaSnapshot? _lastSnapshot;
    private string _statusMessage = "Major capital parts and Heavy Cranes / Jack-Up Vessels are booked automatically on dispatch.";

    public LogisticsStatusViewModel(ISimulationSessionHost session)
    {
        _session = session;
        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public ObservableCollection<PartsShipmentRowViewModel> Shipments { get; } = new();
    public ObservableCollection<CraneBookingRowViewModel> Cranes { get; } = new();

    /// <summary>0 = Active (default), 1 = Completed/Released, 2 = All.</summary>
    public int SelectedFilterIndex
    {
        get => _selectedFilterIndex;
        set
        {
            int clamped = Math.Clamp(value, 0, 2);
            if (SetProperty(ref _selectedFilterIndex, clamped) && _lastSnapshot is not null)
            {
                RefreshFromSnapshot(_lastSnapshot);
            }
        }
    }

    public string WindWindowSummary { get => _windWindowSummary; private set => SetProperty(ref _windWindowSummary, value); }
    public Brush WindWindowBrush { get => _windWindowBrush; private set => SetProperty(ref _windWindowBrush, value); }
    public string ActiveShipmentsSummary { get => _activeShipmentsSummary; private set => SetProperty(ref _activeShipmentsSummary, value); }
    public string ActiveCranesSummary { get => _activeCranesSummary; private set => SetProperty(ref _activeCranesSummary, value); }
    public string TotalStandbyFeesDisplay { get => _totalStandbyFeesDisplay; private set => SetProperty(ref _totalStandbyFeesDisplay, value); }
    public string StandbyFeesLabel { get => _standbyFeesLabel; private set => SetProperty(ref _standbyFeesLabel, value); }
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

    public Visibility NoShipmentsVisibility => Shipments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoCranesVisibility => Cranes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public void RefreshFromSnapshot(ScadaSnapshot snap)
    {
        _lastSnapshot = snap;
        var weather = snap.WeatherSite;
        bool offshore = weather.SiteAccessMode == SiteAccessMode.OFFSHORE;
        string liftAsset = offshore ? "Offshore WTIV Jack-Up Vessel" : "Heavy Crawler Crane";

        if (weather.CraneMobilizationAllowed)
        {
            WindWindowSummary = $"LIFT WINDOW OPEN • {liftAsset} Safe ({weather.FreeStreamWindSpeedMps:F1} m/s wind)";
            WindWindowBrush = ScadaThemeManager.CurrentPalette.AccentNominal;
        }
        else
        {
            WindWindowSummary = $"WEATHER STANDBY HOLD • {liftAsset} Blocked ({weather.FreeStreamWindSpeedMps:F1} m/s wind) • Standby Fees Accruing";
            WindWindowBrush = ScadaThemeManager.CurrentPalette.AccentCrit;
        }

        var shipments = snap.WorkEmergency.SafePartsShipments;
        var cranes = snap.WorkEmergency.SafeCraneBookings;

        foreach (var s in shipments)
        {
            if (s.Expedited || s.Arrived)
            {
                _pendingExpediteWorkOrderIds.Remove(s.WorkOrderId);
            }
        }

        var filteredShipments = _selectedFilterIndex switch
        {
            0 => shipments.Where(static x => !x.Arrived),
            1 => shipments.Where(static x => x.Arrived),
            _ => shipments
        };
        var orderedShipments = filteredShipments
            .OrderBy(static x => x.Arrived)
            .ThenBy(static x => x.DeliveryTicksRemaining)
            .ToList();
        ObservableCollectionSync.SyncByKey(
            Shipments,
            orderedShipments,
            sourceKey: static s => s.ShipmentId,
            rowKey: static r => r.ShipmentId,
            createRow: s => new PartsShipmentRowViewModel(s, RequestExpedite, _pendingExpediteWorkOrderIds.Contains(s.WorkOrderId)),
            updateRow: (row, s) => row.UpdateFrom(s, _pendingExpediteWorkOrderIds.Contains(s.WorkOrderId)),
            keyComparer: StringComparer.OrdinalIgnoreCase);

        var filteredCranes = _selectedFilterIndex switch
        {
            0 => cranes.Where(static x => x.Status != CraneBookingStatus.RELEASED),
            1 => cranes.Where(static x => x.Status == CraneBookingStatus.RELEASED),
            _ => cranes
        };
        var orderedCranes = filteredCranes
            .OrderBy(static x => x.Status == CraneBookingStatus.RELEASED)
            .ThenBy(static x => x.BookingId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ObservableCollectionSync.SyncByKey(
            Cranes,
            orderedCranes,
            sourceKey: static c => c.BookingId,
            rowKey: static r => r.BookingId,
            createRow: static c => new CraneBookingRowViewModel(c),
            updateRow: static (row, c) => row.UpdateFrom(c),
            keyComparer: StringComparer.OrdinalIgnoreCase);

        int inTransit = shipments.Count(static s => !s.Arrived);
        int activeCranes = cranes.Count(static c => c.Status != CraneBookingStatus.RELEASED);
        int standbyCranes = cranes.Count(static c => c.Status == CraneBookingStatus.WEATHER_STANDBY);
        double activeStandby = cranes.Where(static c => c.Status != CraneBookingStatus.RELEASED).Sum(static c => c.AccruedStandbyFeesUsd);
        double allStandby = cranes.Sum(static c => c.AccruedStandbyFeesUsd);

        ActiveShipmentsSummary = inTransit == 0 ? "0 in transit" : $"{inTransit} major part(s) in transit";
        ActiveCranesSummary = activeCranes == 0
            ? "0 active bookings"
            : $"{activeCranes} booked ({standbyCranes} on weather standby)";
        StandbyFeesLabel = _selectedFilterIndex == 0
            ? "ACTIVE WEATHER STANDBY FEES"
            : (_selectedFilterIndex == 1 ? "COMPLETED STANDBY FEES" : "TOTAL STANDBY FEES");
        TotalStandbyFeesDisplay = _selectedFilterIndex == 0
            ? $"${activeStandby:N0}"
            : (_selectedFilterIndex == 1
                ? $"${Math.Max(0.0, allStandby - activeStandby):N0}"
                : $"${allStandby:N0}");

        OnPropertyChanged(nameof(NoShipmentsVisibility));
        OnPropertyChanged(nameof(NoCranesVisibility));
    }

    public void RequestExpedite(PartsShipmentRowViewModel row)
    {
        if (!_pendingExpediteWorkOrderIds.Add(row.WorkOrderId)) return;

        var snap = _session.CurrentSnapshot;
        var result = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"exp-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: row.WorkOrderId,
            CommandType: CommandType.EXPEDITE_WORK_ORDER,
            Payload: new Dictionary<string, string> { ["workOrderId"] = row.WorkOrderId }));

        if (!result.IsValid)
        {
            _pendingExpediteWorkOrderIds.Remove(row.WorkOrderId);
        }

        StatusMessage = result.IsValid
            ? $"Command queued: Expedited freight ordered for {row.ComponentName} ({row.WorkOrderId})."
            : $"Expedite rejected: {result.RejectionReason}";
    }
}
