using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class PartsShipmentRowViewModel : ObservableBase
{
    private readonly Action<PartsShipmentRowViewModel> _expediteAction;
    private bool _pendingExpedite;

    public PartsShipmentRowViewModel(PartsShipmentRecord record, Action<PartsShipmentRowViewModel> expediteAction)
    {
        _expediteAction = expediteAction;
        ShipmentId = record.ShipmentId;
        WorkOrderId = record.WorkOrderId;
        TargetEntityId = record.TargetEntityId;
        ComponentName = record.ComponentName;
        DeliveryTicksRemaining = record.DeliveryTicksRemaining;
        Expedited = record.Expedited;
        ExpediteFeeUsd = record.ExpediteFeeUsd;
        Arrived = record.Arrived;
        ExpediteCommand = new RelayCommand(_ =>
        {
            if (!CanExpedite) return;
            _pendingExpedite = true;
            OnPropertyChanged(nameof(CanExpedite));
            OnPropertyChanged(nameof(ExpediteButtonLabel));
            _expediteAction(this);
        });
    }

    public string ShipmentId { get; }
    public string WorkOrderId { get; }
    public string TargetEntityId { get; }
    public string ComponentName { get; }
    public int DeliveryTicksRemaining { get; }
    public bool Expedited { get; }
    public double ExpediteFeeUsd { get; }
    public bool Arrived { get; }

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

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

public sealed class CraneBookingRowViewModel
{
    public CraneBookingRowViewModel(CraneBookingRecord record)
    {
        BookingId = record.BookingId;
        WorkOrderId = record.WorkOrderId;
        TargetEntityId = record.TargetEntityId;
        AssetLabel = record.AssetLabel;
        Status = record.Status;
        MobilizationTicksRemaining = record.MobilizationTicksRemaining;
        DailyStandbyRateUsd = record.DailyStandbyRateUsd;
        AccruedStandbyFeesUsd = record.AccruedStandbyFeesUsd;
        IsOffshoreJackUp = record.IsOffshoreJackUp;
    }

    public string BookingId { get; }
    public string WorkOrderId { get; }
    public string TargetEntityId { get; }
    public string AssetLabel { get; }
    public CraneBookingStatus Status { get; }
    public int MobilizationTicksRemaining { get; }
    public double DailyStandbyRateUsd { get; }
    public double AccruedStandbyFeesUsd { get; }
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

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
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
    private string _statusMessage = "Major capital parts and Heavy Cranes / Jack-Up Vessels are booked automatically on dispatch.";

    public LogisticsStatusViewModel(ISimulationSessionHost session)
    {
        _session = session;
        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public ObservableCollection<PartsShipmentRowViewModel> Shipments { get; } = new();
    public ObservableCollection<CraneBookingRowViewModel> Cranes { get; } = new();

    public string WindWindowSummary { get => _windWindowSummary; private set => SetProperty(ref _windWindowSummary, value); }
    public Brush WindWindowBrush { get => _windWindowBrush; private set => SetProperty(ref _windWindowBrush, value); }
    public string ActiveShipmentsSummary { get => _activeShipmentsSummary; private set => SetProperty(ref _activeShipmentsSummary, value); }
    public string ActiveCranesSummary { get => _activeCranesSummary; private set => SetProperty(ref _activeCranesSummary, value); }
    public string TotalStandbyFeesDisplay { get => _totalStandbyFeesDisplay; private set => SetProperty(ref _totalStandbyFeesDisplay, value); }
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

    public Visibility NoShipmentsVisibility => Shipments.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoCranesVisibility => Cranes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public void RefreshFromSnapshot(ScadaSnapshot snap)
    {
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

        Shipments.Clear();
        foreach (var s in shipments.OrderBy(static x => x.Arrived).ThenBy(static x => x.DeliveryTicksRemaining))
        {
            Shipments.Add(new PartsShipmentRowViewModel(s, RequestExpedite));
        }

        Cranes.Clear();
        foreach (var c in cranes.OrderBy(static x => x.Status == CraneBookingStatus.RELEASED).ThenBy(static x => x.BookingId))
        {
            Cranes.Add(new CraneBookingRowViewModel(c));
        }

        int inTransit = shipments.Count(static s => !s.Arrived);
        int activeCranes = cranes.Count(static c => c.Status != CraneBookingStatus.RELEASED);
        int standbyCranes = cranes.Count(static c => c.Status == CraneBookingStatus.WEATHER_STANDBY);
        double totalStandby = cranes.Sum(static c => c.AccruedStandbyFeesUsd);

        ActiveShipmentsSummary = inTransit == 0 ? "0 in transit" : $"{inTransit} major part(s) in transit";
        ActiveCranesSummary = activeCranes == 0
            ? "0 active bookings"
            : $"{activeCranes} booked ({standbyCranes} on weather standby)";
        TotalStandbyFeesDisplay = $"${totalStandby:N0}";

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

        StatusMessage = result.IsValid
            ? $"Command queued: Expedited freight ordered for {row.ComponentName} ({row.WorkOrderId})."
            : $"Expedite rejected: {result.RejectionReason}";
    }

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
