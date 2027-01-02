using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class ScadaMainViewModel
{
    private readonly HashSet<string> _knownLeftRailLogIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasSeededLeftRailLog;

    private bool _isLogNoteComposerOpen;
    private string _logNoteDraftText = string.Empty;
    private Visibility _sensorsEmptyStateVisibility = Visibility.Collapsed;

    private ScadaPriorityTier _selectedUnitRollupTier = ScadaPriorityTier.Info;
    private Visibility _selectedUnitRollupVisibility = Visibility.Collapsed;
    private string _selectedUnitMetaDisplay = string.Empty;

    private bool _isBessBuilt;
    private Visibility _bessBuiltVisibility = Visibility.Collapsed;

    private string _poiBreakerText = "POI";
    private Brush _poiBreakerDotBrush = ScadaThemeManager.CurrentPalette.NominalDot;
    private Brush _poiBreakerTextBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
    private bool _poiBreakerOpen;

    private string _feederABreakerText = "FDR-A";
    private Brush _feederABreakerDotBrush = ScadaThemeManager.CurrentPalette.NominalDot;
    private Brush _feederABreakerTextBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
    private bool _feederABreakerOpen;

    private string _feederBBreakerText = "FDR-B";
    private Brush _feederBBreakerDotBrush = ScadaThemeManager.CurrentPalette.NominalDot;
    private Brush _feederBBreakerTextBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
    private bool _feederBBreakerOpen;

    private string _bessBreakerText = "BES";
    private Brush _bessBreakerDotBrush = ScadaThemeManager.CurrentPalette.NominalDot;
    private Brush _bessBreakerTextBrush = ScadaThemeManager.CurrentPalette.TextSecondary;
    private bool _bessBreakerOpen;

    public ICollectionView LeftRailOperationalLogView { get; private set; } = null!;
    public event Action? NewLeftRailLogArrived;

    public RelayCommand ToggleLogNoteComposerCommand { get; private set; } = null!;
    public RelayCommand CancelLogNoteCommand { get; private set; } = null!;
    public RelayCommand PostLogNoteCommand { get; private set; } = null!;

    private void InitializeReportsSummaryCommandsAndViews()
    {
        LeftRailOperationalLogView = UiDispatcher.CreateSynchronizedView(OperationalLog, _collectionSync, item =>
        {
            if (item is not OperationalLogRowItem row) return true;
            return row.ShowInLeftRailLog;
        });

        ToggleLogNoteComposerCommand = new RelayCommand(_ =>
        {
            IsLogNoteComposerOpen = !IsLogNoteComposerOpen;
        });

        CancelLogNoteCommand = new RelayCommand(_ =>
        {
            LogNoteDraftText = string.Empty;
            IsLogNoteComposerOpen = false;
        });

        PostLogNoteCommand = new RelayCommand(
            _ =>
            {
                string trimmed = (LogNoteDraftText ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) return;
                AddOperationalLogNote("PLANT-WIDE", trimmed);
                LogNoteDraftText = string.Empty;
                IsLogNoteComposerOpen = false;
                _audioService?.PlayAckClickCue();
            },
            _ => !string.IsNullOrWhiteSpace(LogNoteDraftText));
    }

    public bool IsLogNoteComposerOpen
    {
        get => _isLogNoteComposerOpen;
        set => SetProperty(ref _isLogNoteComposerOpen, value);
    }

    public string LogNoteDraftText
    {
        get => _logNoteDraftText;
        set
        {
            if (SetProperty(ref _logNoteDraftText, value))
            {
                PostLogNoteCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    public Visibility SensorsEmptyStateVisibility
    {
        get => _sensorsEmptyStateVisibility;
        private set => SetProperty(ref _sensorsEmptyStateVisibility, value);
    }

    public ScadaPriorityTier SelectedUnitRollupTier
    {
        get => _selectedUnitRollupTier;
        private set => SetProperty(ref _selectedUnitRollupTier, value);
    }

    public Visibility SelectedUnitRollupVisibility
    {
        get => _selectedUnitRollupVisibility;
        private set => SetProperty(ref _selectedUnitRollupVisibility, value);
    }

    public string SelectedUnitMetaDisplay
    {
        get => _selectedUnitMetaDisplay;
        private set => SetProperty(ref _selectedUnitMetaDisplay, value);
    }

    public bool IsBessBuilt
    {
        get => _isBessBuilt;
        private set => SetProperty(ref _isBessBuilt, value);
    }

    public Visibility BessBuiltVisibility
    {
        get => _bessBuiltVisibility;
        private set => SetProperty(ref _bessBuiltVisibility, value);
    }

    public string PoiBreakerText { get => _poiBreakerText; private set => SetProperty(ref _poiBreakerText, value); }
    public Brush PoiBreakerDotBrush { get => _poiBreakerDotBrush; private set => SetProperty(ref _poiBreakerDotBrush, value); }
    public Brush PoiBreakerTextBrush { get => _poiBreakerTextBrush; private set => SetProperty(ref _poiBreakerTextBrush, value); }
    public bool PoiBreakerOpen { get => _poiBreakerOpen; private set => SetProperty(ref _poiBreakerOpen, value); }

    public string FeederABreakerText { get => _feederABreakerText; private set => SetProperty(ref _feederABreakerText, value); }
    public Brush FeederABreakerDotBrush { get => _feederABreakerDotBrush; private set => SetProperty(ref _feederABreakerDotBrush, value); }
    public Brush FeederABreakerTextBrush { get => _feederABreakerTextBrush; private set => SetProperty(ref _feederABreakerTextBrush, value); }
    public bool FeederABreakerOpen { get => _feederABreakerOpen; private set => SetProperty(ref _feederABreakerOpen, value); }

    public string FeederBBreakerText { get => _feederBBreakerText; private set => SetProperty(ref _feederBBreakerText, value); }
    public Brush FeederBBreakerDotBrush { get => _feederBBreakerDotBrush; private set => SetProperty(ref _feederBBreakerDotBrush, value); }
    public Brush FeederBBreakerTextBrush { get => _feederBBreakerTextBrush; private set => SetProperty(ref _feederBBreakerTextBrush, value); }
    public bool FeederBBreakerOpen { get => _feederBBreakerOpen; private set => SetProperty(ref _feederBBreakerOpen, value); }

    public string BessBreakerText { get => _bessBreakerText; private set => SetProperty(ref _bessBreakerText, value); }
    public Brush BessBreakerDotBrush { get => _bessBreakerDotBrush; private set => SetProperty(ref _bessBreakerDotBrush, value); }
    public Brush BessBreakerTextBrush { get => _bessBreakerTextBrush; private set => SetProperty(ref _bessBreakerTextBrush, value); }
    public bool BessBreakerOpen { get => _bessBreakerOpen; private set => SetProperty(ref _bessBreakerOpen, value); }

    public void ApplySensorsSummaryDefaultView(SensorsSummaryDefaultViewPreferences prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        prefs.EnsureDefaults();
        EnsureFilterOptionPresent(SensorCategoryFilters, prefs.Category);
        EnsureFilterOptionPresent(SensorLocationFilters, prefs.Location);
        EnsureFilterOptionPresent(SensorComponentFilters, prefs.Component);
        SelectedSensorCategory = prefs.Category;
        SelectedSensorLocation = prefs.Location;
        SelectedSensorComponent = prefs.Component;
        SelectedSensorAlertFilter = prefs.AlertFilter;
        SensorsAlertsOnly = prefs.AlertsOnly;
        SensorsWatchedOnly = prefs.WatchedOnly;
        SensorsFilterText = prefs.SearchText;
    }

    public SensorsSummaryDefaultViewPreferences BuildCurrentSensorsSummaryDefaultView() => new()
    {
        Category = SelectedSensorCategory,
        Location = SelectedSensorLocation,
        Component = SelectedSensorComponent,
        AlertFilter = SelectedSensorAlertFilter,
        AlertsOnly = SensorsAlertsOnly,
        WatchedOnly = SensorsWatchedOnly,
        SearchText = SensorsFilterText
    };

    private void TrackLeftRailMasterHistoryArrivals(IReadOnlyList<EventEnvelope> masterHistory)
    {
        bool anyNewLeftRail = false;
        for (int i = 0; i < masterHistory.Count; i++)
        {
            var ev = masterHistory[i];
            if (!MasterHistoryRowBuilder.ShouldShowInLeftRailLog(ev))
            {
                continue;
            }
            if (_knownLeftRailLogIds.Add(ev.EventId))
            {
                anyNewLeftRail = true;
            }
        }

        if (!_hasSeededLeftRailLog)
        {
            _hasSeededLeftRailLog = true;
            return;
        }

        if (anyNewLeftRail)
        {
            NewLeftRailLogArrived?.Invoke();
        }
    }

    private void TrackLeftRailLogArrivals(IReadOnlyList<OperationalLogEntry> source)
    {
        bool anyNewLeftRail = false;
        for (int i = 0; i < source.Count; i++)
        {
            var entry = source[i];
            if (!ScadaEventRouter.ShouldShowInLeftRailLog(entry))
            {
                continue;
            }
            if (_knownLeftRailLogIds.Add(entry.EntryId))
            {
                anyNewLeftRail = true;
            }
        }

        if (!_hasSeededLeftRailLog)
        {
            _hasSeededLeftRailLog = true;
            return;
        }

        if (anyNewLeftRail)
        {
            NewLeftRailLogArrived?.Invoke();
        }
    }

    internal static readonly SolidColorBrush TransparentBrush = Freeze(Colors.Transparent);

    internal static (Brush Fill, Brush Stroke) ResolveSensorPipFillAndStroke(ScadaSensorHealthLevel level) =>
        ResolveSensorPipFillAndStroke(level, ScadaThemeManager.CurrentPalette);

    internal static (Brush Fill, Brush Stroke) ResolveSensorPipFillAndStroke(ScadaSensorHealthLevel level, ScadaThemePalette p) =>
        level switch
        {
            ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => (p.Priority1Bg, p.Priority1Bg),
            ScadaSensorHealthLevel.WARNING => (p.Priority2Bg, p.Priority2Bg),
            _ => (TransparentBrush, p.BorderMajor)
        };

    internal static Brush ResolveSensorPipBrush(ScadaSensorHealthLevel level) =>
        ResolveSensorPipBrush(level, ScadaThemeManager.CurrentPalette);

    internal static Brush ResolveSensorPipBrush(ScadaSensorHealthLevel level, ScadaThemePalette p) =>
        level switch
        {
            ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => p.Priority1Bg,
            ScadaSensorHealthLevel.WARNING => p.Priority2Bg,
            _ => p.NominalDot
        };

    internal static Brush ResolveWorkOrderPriorityPipBrush(string priorityDisplay)
    {
        if (priorityDisplay.Contains("EMG", StringComparison.OrdinalIgnoreCase)
            || priorityDisplay.Contains("IMM", StringComparison.OrdinalIgnoreCase)
            || priorityDisplay.Contains("CRIT", StringComparison.OrdinalIgnoreCase))
        {
            return Freeze(Color.FromRgb(0x9B, 0x5B, 0x5E));
        }

        if (priorityDisplay.Contains("HIGH", StringComparison.OrdinalIgnoreCase)
            || priorityDisplay.Contains("EXP", StringComparison.OrdinalIgnoreCase)
            || priorityDisplay.Contains("NORM", StringComparison.OrdinalIgnoreCase))
        {
            return Freeze(Color.FromRgb(0x94, 0x77, 0x46));
        }

        return Freeze(Color.FromRgb(0x69, 0x76, 0x82));
    }

    private void UpdateCompactBreakerIndicators(
        bool hasBess,
        ElectricalAssetState? sub,
        ElectricalAssetState? fa,
        ElectricalAssetState? fb,
        ElectricalAssetState? bess)
    {
        IsBessBuilt = hasBess;
        BessBuiltVisibility = hasBess ? Visibility.Visible : Visibility.Collapsed;

        static (string Text, bool Open, Brush Dot, Brush Txt) FormatCompact(string shortName, ElectricalAssetState? a)
        {
            var p = ScadaThemeManager.CurrentPalette;
            if (a is null) return (shortName, false, p.NominalDot, p.TextSecondary);
            if (a.Faulted || a.EmergencyLockout || a.FireActive)
            {
                return ($"{shortName} FLT", true, p.Priority1Bg, p.Priority1Txt);
            }
            if (a.LotoLocked)
            {
                return ($"{shortName} LOTO", true, p.LotoBadgeBg, p.LotoBadgeTxt);
            }
            if (!a.BreakerClosed)
            {
                return ($"{shortName} OPEN", true, p.Priority2Bg, p.Priority2Txt);
            }
            return (shortName, false, p.NominalDot, p.TextSecondary);
        }

        (PoiBreakerText, PoiBreakerOpen, PoiBreakerDotBrush, PoiBreakerTextBrush) = FormatCompact("POI", sub);
        (FeederABreakerText, FeederABreakerOpen, FeederABreakerDotBrush, FeederABreakerTextBrush) = FormatCompact("FDR-A", fa);
        (FeederBBreakerText, FeederBBreakerOpen, FeederBBreakerDotBrush, FeederBBreakerTextBrush) = FormatCompact("FDR-B", fb);
        (BessBreakerText, BessBreakerOpen, BessBreakerDotBrush, BessBreakerTextBrush) = FormatCompact("BES", bess);
    }

    private void UpdateSelectedUnitRollup(
        TurbineUnitState unit,
        string resolvedUnitName,
        int unitAlarmCount,
        AlarmSeverity highestSev,
        bool allLoto)
    {
        SelectedUnitMetaDisplay = string.IsNullOrWhiteSpace(unit.FeederId)
            ? resolvedUnitName
            : $"{resolvedUnitName} · {unit.FeederId}";

        if (unitAlarmCount <= 0)
        {
            SelectedUnitRollupVisibility = Visibility.Collapsed;
            SelectedUnitRollupTier = ScadaPriorityTier.Info;
            return;
        }

        SelectedUnitRollupVisibility = Visibility.Visible;
        if (allLoto)
        {
            SelectedUnitRollupTier = ScadaPriorityTier.Loto;
        }
        else
        {
            SelectedUnitRollupTier = highestSev switch
            {
                AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL => ScadaPriorityTier.Critical,
                AlarmSeverity.WARNING => ScadaPriorityTier.Warning,
                AlarmSeverity.ADVISORY => ScadaPriorityTier.Advisory,
                _ => ScadaPriorityTier.Info
            };
        }
    }
}
