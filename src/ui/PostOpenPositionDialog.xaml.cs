using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public sealed class OpenPositionTierOption : ObservableBase
{
    public CrewExperienceTier Tier { get; init; }
    public string DisplayTitle { get; init; } = string.Empty;
    public string CapabilitySummary { get; init; } = string.Empty;
    public string LeadTimeDisplay { get; init; } = string.Empty;
    public double EscrowUsd { get; init; }
    public string EscrowDisplay { get; init; } = string.Empty;
    public double HourlyPayrollUsd { get; init; }
    public string PayrollDisplay { get; init; } = string.Empty;
    public bool CanAfford { get; init; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(CardBgBrush));
                OnPropertyChanged(nameof(CardBorderBrush));
                OnPropertyChanged(nameof(CardBorderThickness));
            }
        }
    }

    public Brush CardBgBrush => IsSelected
        ? ScadaThemeManager.CurrentPalette.AccentInfoBg
        : ScadaThemeManager.CurrentPalette.BgToolbar;

    public Brush CardBorderBrush => IsSelected
        ? ScadaThemeManager.CurrentPalette.AccentInfo
        : ScadaThemeManager.CurrentPalette.BorderMinor;

    public Thickness CardBorderThickness => IsSelected ? new Thickness(1.5) : new Thickness(1.0);

    public Brush AffordabilityBrush => CanAfford
        ? ScadaThemeManager.CurrentPalette.TextPrimary
        : ScadaThemeManager.CurrentPalette.TextMuted;
}

public sealed class PostOpenPositionViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private readonly double _hiringCostMultiplier;
    private readonly double _payrollMultiplier;

    private int _substationTier;
    private int _activeCrews;
    private int _openPostings;
    private int _maxCrews;
    private double _availableCashUsd;
    private bool _hasTrainingBay;
    private CrewExperienceTier _selectedTier = CrewExperienceTier.WIND_TECH_2;

    private string _slotsDisplay = "0 / 0";
    private string _availableCashDisplay = "$0";
    private string _trainingBaySummary = string.Empty;
    private Visibility _trainingBayVisibility = Visibility.Collapsed;
    private string _noticeText = string.Empty;
    private Brush _noticeBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
    private string _footerHint = "Selected tier reserves one PLT-XX workforce slot until arrival or cancellation.";
    private bool _canProceed;

    public PostOpenPositionViewModel(ISimulationSessionHost session)
    {
        _session = session;
        var economy = ResolveEconomyProfile(session.MapId);
        _hiringCostMultiplier = economy.CrewHiringCostMultiplier;
        _payrollMultiplier = economy.CrewPayrollMultiplier;
        Refresh(session.CurrentSnapshot, pickDefaultTier: true);
    }

    public ObservableCollection<OpenPositionTierOption> TierOptions { get; } = new();

    public CrewExperienceTier SelectedTier => _selectedTier;
    public string SlotsDisplay { get => _slotsDisplay; private set => SetProperty(ref _slotsDisplay, value); }
    public string AvailableCashDisplay { get => _availableCashDisplay; private set => SetProperty(ref _availableCashDisplay, value); }
    public string TrainingBaySummary { get => _trainingBaySummary; private set => SetProperty(ref _trainingBaySummary, value); }
    public Visibility TrainingBayVisibility { get => _trainingBayVisibility; private set => SetProperty(ref _trainingBayVisibility, value); }
    public string NoticeText { get => _noticeText; private set => SetProperty(ref _noticeText, value); }
    public Brush NoticeBrush { get => _noticeBrush; private set => SetProperty(ref _noticeBrush, value); }
    public string FooterHint { get => _footerHint; private set => SetProperty(ref _footerHint, value); }
    public bool CanProceed { get => _canProceed; private set => SetProperty(ref _canProceed, value); }

    public void SelectTier(CrewExperienceTier tier)
    {
        _selectedTier = tier;
        foreach (var opt in TierOptions)
        {
            opt.IsSelected = opt.Tier == tier;
        }
        UpdateEligibilityAndNotice();
    }

    public void Refresh(ScadaSnapshot snap, bool pickDefaultTier = false)
    {
        var work = snap.WorkEmergency;
        var plant = snap.PlantBessGrid;
        var roster = work.CrewRoster ?? Array.Empty<CrewUnitState>();

        _substationTier = plant.SubstationTier;
        _activeCrews = roster.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);
        _openPostings = work.SafeOpenPositionPostings.Count;
        _maxCrews = Math.Max(0, work.MaxHireablePlantCrews);
        _availableCashUsd = plant.CashBalanceUsd;
        _hasTrainingBay = plant.HasPlantUpgrade(CrewExperiencePolicy.TrainingCenterUpgradeId);

        SlotsDisplay = _openPostings > 0
            ? $"{_activeCrews} Active + {_openPostings} Recruiting / {_maxCrews}"
            : $"{_activeCrews} Active / {_maxCrews}";
        AvailableCashDisplay = $"${_availableCashUsd:N0}";

        if (_hasTrainingBay)
        {
            TrainingBaySummary = "Training & Certification Bay Active: -15% recruitment lead time";
            TrainingBayVisibility = Visibility.Visible;
        }
        else
        {
            TrainingBaySummary = string.Empty;
            TrainingBayVisibility = Visibility.Collapsed;
        }

        double leadScale = _hasTrainingBay ? CrewExperiencePolicy.TrainingCenterLeadTimeMultiplier : 1.0;

        TierOptions.Clear();
        CrewExperienceTier[] tiers =
        [
            CrewExperienceTier.WIND_TECH_1,
            CrewExperienceTier.WIND_TECH_2,
            CrewExperienceTier.WIND_TECH_3,
            CrewExperienceTier.WIND_TECH_4
        ];

        foreach (var tier in tiers)
        {
            double speed = CrewExperiencePolicy.GetWorkSpeedMultiplier(tier);
            double dangerPct = CrewExperiencePolicy.GetLowStaminaDangerThresholdPct(tier);
            var (minD, maxD) = CrewExperiencePolicy.GetLeadTimeDayBounds(tier);
            double adjMin = Math.Max(1.0, minD * leadScale);
            double adjMax = Math.Max(adjMin, maxD * leadScale);
            string leadText = _hasTrainingBay
                ? $"{adjMin:F1}-{adjMax:F1} days"
                : $"{minD}-{maxD} days";

            double escrow = CrewExperiencePolicy.ComputeScaledOnboardingUsd(tier, _hiringCostMultiplier);
            double payroll = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(tier, _payrollMultiplier);
            bool afford = _availableCashUsd >= escrow;

            TierOptions.Add(new OpenPositionTierOption
            {
                Tier = tier,
                DisplayTitle = CrewExperiencePolicy.GetDisplayTitle(tier),
                CapabilitySummary = $"{speed:F2}x work speed  |  Low-stamina zone <= {dangerPct:F0}%",
                LeadTimeDisplay = leadText,
                EscrowUsd = escrow,
                EscrowDisplay = $"${escrow:N0}",
                HourlyPayrollUsd = payroll,
                PayrollDisplay = $"${payroll:N0}/hr",
                CanAfford = afford
            });
        }

        if (pickDefaultTier)
        {
            double t2Escrow = CrewExperiencePolicy.ComputeScaledOnboardingUsd(CrewExperienceTier.WIND_TECH_2, _hiringCostMultiplier);
            _selectedTier = _availableCashUsd >= t2Escrow
                ? CrewExperienceTier.WIND_TECH_2
                : CrewExperienceTier.WIND_TECH_1;
        }

        SelectTier(_selectedTier);
    }

    private void UpdateEligibilityAndNotice()
    {
        var selected = TierOptions.FirstOrDefault(o => o.Tier == _selectedTier);
        if (selected is null)
        {
            CanProceed = false;
            NoticeText = "Select a technician tier.";
            NoticeBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
            return;
        }

        if (_substationTier < 1 || _maxCrews <= 0)
        {
            CanProceed = false;
            NoticeText = "Substation Tier 1 must be built before posting plant crew positions.";
            NoticeBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
            FooterHint = "External contractor EXT-04 remains available for field dispatches.";
            return;
        }

        int occupied = _activeCrews + _openPostings;
        if (occupied >= _maxCrews)
        {
            CanProceed = false;
            NoticeText = $"All Substation Tier {_substationTier} workforce slots are occupied ({_activeCrews} active, {_openPostings} recruiting / {_maxCrews} max).";
            NoticeBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
            FooterHint = "Upgrade SUB-001 or wait for capacity before posting another position.";
            return;
        }

        if (_availableCashUsd < selected.EscrowUsd)
        {
            CanProceed = false;
            NoticeText = $"Insufficient funds for {selected.DisplayTitle} escrow (Required: {selected.EscrowDisplay}; Available: ${_availableCashUsd:N0}).";
            NoticeBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
            FooterHint = "100% of onboarding funds are required upfront to post a position.";
            return;
        }

        double refund = CrewExperiencePolicy.ComputeCancelRefundUsd(selected.EscrowUsd);
        double forfeit = selected.EscrowUsd - refund;
        CanProceed = true;
        NoticeText = $"Escrow deducted on submit: {selected.EscrowDisplay}. Cancellation prior to arrival refunds ${refund:N0} (80%) and retains ${forfeit:N0} (20%). Payroll (${selected.HourlyPayrollUsd:N0}/hr) begins on arrival.";
        NoticeBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
        FooterHint = $"Selected: {selected.DisplayTitle} ({selected.LeadTimeDisplay}).";
    }

    private static MapEconomyProfile ResolveEconomyProfile(string mapId) =>
        MapCatalogAdapter.ResolveEconomyProfileSafe(mapId);
}

public partial class PostOpenPositionDialog : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly PostOpenPositionViewModel _viewModel;

    public PostOpenPositionDialog(ISimulationSessionHost session)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "PostOpenPositionDialog");
        _session = session;
        _viewModel = new PostOpenPositionViewModel(session);
        DataContext = _viewModel;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            DataContext = null;
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.Refresh(_session.CurrentSnapshot, pickDefaultTier: false);
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(() => _viewModel.Refresh(_session.CurrentSnapshot, pickDefaultTier: false));
    }

    public PostOpenPositionViewModel ViewModel => _viewModel;
    public string? LastActionStatus { get; private set; }
    public CrewExperienceTier? PostedTier { get; private set; }
    public double PostedEscrowUsd { get; private set; }
    public double PostedHourlyPayrollUsd { get; private set; }
    public string? PostedLeadTimeDisplay { get; private set; }

    private void TierCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OpenPositionTierOption opt })
        {
            _viewModel.SelectTier(opt.Tier);
        }
    }

    private void TierRadio_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OpenPositionTierOption opt })
        {
            _viewModel.SelectTier(opt.Tier);
        }
    }

    private void ProceedButton_Click(object sender, RoutedEventArgs e)
    {
        var snap = _session.CurrentSnapshot;
        _viewModel.Refresh(snap, pickDefaultTier: false);
        if (!_viewModel.CanProceed)
        {
            return;
        }

        var tier = _viewModel.SelectedTier;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"post-pos-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.POST_OPEN_POSITION,
            Payload: new Dictionary<string, string>
            {
                ["targetTier"] = tier.ToString()
            }));

        if (res.IsValid)
        {
            var selectedOpt = _viewModel.TierOptions.FirstOrDefault(o => o.Tier == tier);
            PostedTier = tier;
            PostedEscrowUsd = selectedOpt?.EscrowUsd ?? CrewExperiencePolicy.GetBaseOnboardingUsd(tier);
            PostedHourlyPayrollUsd = selectedOpt?.HourlyPayrollUsd ?? CrewExperiencePolicy.GetBaseHourlyPayrollUsd(tier);
            PostedLeadTimeDisplay = selectedOpt?.LeadTimeDisplay ?? "pending";
            LastActionStatus = $"Command queued: Open position posted for {CrewExperiencePolicy.GetDisplayTitle(tier)}.";
            DialogResult = true;
            Close();
        }
        else
        {
            LastActionStatus = res.RejectionReason ?? "Open position command rejected.";
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
