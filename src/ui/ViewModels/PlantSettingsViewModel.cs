using WindPark.Adapters.Session;
using WindPark.UI.Audio;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;

namespace WindPark.UI.ViewModels;

public sealed record TooltipDelayOption(int DelayMs, string Label);

/// <summary>
/// BL-043 Plant &amp; Career Identity Settings section allowing operators to rename
/// their active wind park cleanly across the SCADA header, Operational Log, and Save Slots,
/// configure hover tooltips &amp; walkthroughs, and toggle playtester Debug &amp; Test mode without requiring CLI flags.
/// </summary>
public sealed class PlantSettingsViewModel : ObservableBase
{
    private readonly ISimulationSessionHost? _session;
    private readonly UserSettingsStore? _settingsStore;
    private readonly Action<string> _reportStatus;
    private readonly Action<bool>? _onDebugModeChanged;
    private readonly Func<bool, Persistence.DiagnosticBundleResult>? _exportDiagnosticsHandler;
    private string _plantNameInput;
    private string _defaultMapTitle;
    private bool _debugAndTestModeEnabled;
    private bool _enableStartupOnlineSequence;
    private bool _enableUiWalkthroughs;
    private bool _enableTooltips;
    private TooltipDelayOption _selectedTooltipDelay;
    private int _completedWalkthroughCount;
    private bool _includeActiveSaveSlotInDiagnostics;
    private string _diagnosticBundleStatusHint =
        $"Offline ZIP export scrubs local Windows user paths automatically. Submit at {Persistence.DiagnosticSanitizer.IssuesUrl} or email {Persistence.DiagnosticSanitizer.MaintainersEmail} if you do not have a GitHub account.";

    public PlantSettingsViewModel(
        ISimulationSessionHost? session,
        Action<string> reportStatus,
        UserSettingsStore? settingsStore = null,
        Action<bool>? onDebugModeChanged = null,
        Func<bool, Persistence.DiagnosticBundleResult>? exportDiagnosticsHandler = null)
    {
        _session = session;
        _settingsStore = settingsStore;
        _reportStatus = reportStatus;
        _onDebugModeChanged = onDebugModeChanged;
        _exportDiagnosticsHandler = exportDiagnosticsHandler;
        _defaultMapTitle = session?.MapTitle ?? "No Active Career Loaded";
        _plantNameInput = session?.EffectivePlantName ?? string.Empty;

        AvailableTooltipDelays =
        [
            new(1500, "1.5 seconds (Quick)"),
            new(3000, "3.0 seconds (Moderate)"),
            new(4000, "4.0 seconds (Recommended)"),
            new(5000, "5.0 seconds (Patient)")
        ];

        var loadedDoc = settingsStore?.Load();
        bool persistedDebug = loadedDoc?.Developer.DebugAndTestModeEnabled ?? false;
        _debugAndTestModeEnabled = session is not null
            ? session.DebugUiEnabled
            : (persistedDebug || DebugTag.IsEnabled);
        _enableStartupOnlineSequence = loadedDoc?.Startup.EnableStartupOnlineSequence ?? true;
        _enableUiWalkthroughs = loadedDoc?.Walkthrough.Enabled ?? true;
        _completedWalkthroughCount = loadedDoc?.Walkthrough.CompletedSurfaceIds.Count ?? 0;

        _enableTooltips = loadedDoc?.Tooltips.Enabled ?? ScadaTooltipController.TooltipsEnabled;
        int delayMs = loadedDoc?.Tooltips.HoverDelayMs ?? ScadaTooltipController.HoverDelayMs;
        _selectedTooltipDelay = AvailableTooltipDelays.FirstOrDefault(o => o.DelayMs == delayMs)
            ?? AvailableTooltipDelays.OrderBy(o => Math.Abs(o.DelayMs - delayMs)).First();

        ApplyPlantNameCommand = new RelayCommand(_ => ApplyPlantName(), _ => HasActiveSession);
        ResetPlantNameCommand = new RelayCommand(_ => ResetPlantName(), _ => HasActiveSession);
        ResetWalkthroughsCommand = new RelayCommand(_ => ResetWalkthroughs());
        ExportDiagnosticBundleCommand = new RelayCommand(_ => ExportDiagnosticBundle());
    }

    public bool HasActiveSession => _session is not null;
    public string DefaultMapTitle => _defaultMapTitle;
    public string ActiveSlotHint => _session is null
        ? "Load or start a career save slot to customize your wind park's display name."
        : $"Active Save Slot: {(_session.ActiveSaveSlotId ?? "Unsaved Session")}  •  Base Map: {_defaultMapTitle}";

    public string PlantNameInput
    {
        get => _plantNameInput;
        set => SetProperty(ref _plantNameInput, value);
    }

    public bool DebugAndTestModeEnabled
    {
        get => _debugAndTestModeEnabled;
        set
        {
            if (SetProperty(ref _debugAndTestModeEnabled, value))
            {
                OnPropertyChanged(nameof(DebugModeStatusHint));
                PersistAndApplyDebugMode(value);
            }
        }
    }

    public string DebugModeStatusHint => _debugAndTestModeEnabled
        ? "Status: Enabled (manage \"Debug...\" and \"Debug Tags\" in the lower-right corner of the main window)."
        : "Status: Off (standard operator console view).";

    public bool EnableStartupOnlineSequence
    {
        get => _enableStartupOnlineSequence;
        set
        {
            if (SetProperty(ref _enableStartupOnlineSequence, value))
            {
                PersistStartupSequence(value);
            }
        }
    }

    private void PersistStartupSequence(bool enabled)
    {
        if (_settingsStore is not null)
        {
            var doc = _settingsStore.Load();
            doc.Startup.EnableStartupOnlineSequence = enabled;
            _settingsStore.Save(doc);
        }

        _reportStatus(enabled
            ? "Staggered SCADA \"Plant Coming Online\" startup hydration enabled."
            : "Staggered startup hydration disabled. Loaded careers will display immediately.");
    }

    public bool EnableUiWalkthroughs
    {
        get => _enableUiWalkthroughs;
        set
        {
            if (SetProperty(ref _enableUiWalkthroughs, value))
            {
                PersistWalkthroughEnabled(value);
            }
        }
    }

    public string WalkthroughProgressHint =>
        $"Completed walkthroughs: {_completedWalkthroughCount} of {Helpers.UiWalkthroughCatalog.AllSurfaces.Count} surfaces.";

    public IReadOnlyList<TooltipDelayOption> AvailableTooltipDelays { get; }

    public bool EnableTooltips
    {
        get => _enableTooltips;
        set
        {
            if (SetProperty(ref _enableTooltips, value))
            {
                PersistAndApplyTooltips();
            }
        }
    }

    public TooltipDelayOption SelectedTooltipDelay
    {
        get => _selectedTooltipDelay;
        set
        {
            if (value is not null && SetProperty(ref _selectedTooltipDelay, value))
            {
                PersistAndApplyTooltips();
            }
        }
    }

    public bool CanIncludeActiveSaveSlot =>
        _session is not null && !_session.IsStandbyMode && !string.IsNullOrWhiteSpace(_session.ActiveSaveSlotId);

    public bool IncludeActiveSaveSlotInDiagnostics
    {
        get => _includeActiveSaveSlotInDiagnostics;
        set => SetProperty(ref _includeActiveSaveSlotInDiagnostics, value);
    }

    public string DiagnosticBundleStatusHint
    {
        get => _diagnosticBundleStatusHint;
        private set => SetProperty(ref _diagnosticBundleStatusHint, value);
    }

    public RelayCommand ApplyPlantNameCommand { get; }
    public RelayCommand ResetPlantNameCommand { get; }
    public RelayCommand ResetWalkthroughsCommand { get; }
    public RelayCommand ExportDiagnosticBundleCommand { get; }

    private void ExportDiagnosticBundle()
    {
        bool attachSave = IncludeActiveSaveSlotInDiagnostics && CanIncludeActiveSaveSlot;
        var result = _exportDiagnosticsHandler is not null
            ? _exportDiagnosticsHandler(attachSave)
            : DiagnosticExportHelper.ExportOfflineBundle(_session, attachSave);

        DiagnosticBundleStatusHint = result.SummaryMessage;
        _reportStatus(result.SummaryMessage);
    }

    private void PersistAndApplyTooltips()
    {
        if (_settingsStore is not null)
        {
            var doc = _settingsStore.Load();
            doc.Tooltips.Enabled = _enableTooltips;
            doc.Tooltips.HoverDelayMs = _selectedTooltipDelay.DelayMs;
            _settingsStore.Save(doc);
        }

        ScadaTooltipController.Apply(_enableTooltips, _selectedTooltipDelay.DelayMs);
        _reportStatus(_enableTooltips
            ? $"Hover tooltips enabled ({_selectedTooltipDelay.DelayMs / 1000.0:0.0} s hover pause)."
            : "Hover tooltips disabled across SCADA controls.");
    }

    private void PersistWalkthroughEnabled(bool enabled)
    {
        if (_settingsStore is not null)
        {
            var doc = _settingsStore.Load();
            doc.Walkthrough.Enabled = enabled;
            _settingsStore.Save(doc);
        }

        _reportStatus(enabled
            ? "Interactive UI walkthroughs enabled for unvisited panels."
            : "Interactive UI walkthroughs disabled.");
    }

    private void ResetWalkthroughs()
    {
        if (_settingsStore is not null)
        {
            var doc = _settingsStore.Load();
            doc.Walkthrough.ResetAll();
            doc.Walkthrough.Enabled = true;
            _settingsStore.Save(doc);
        }

        _completedWalkthroughCount = 0;
        _enableUiWalkthroughs = true;
        OnPropertyChanged(nameof(EnableUiWalkthroughs));
        OnPropertyChanged(nameof(WalkthroughProgressHint));
        _reportStatus("All UI walkthroughs reset. Opening the main console or sub-panels will replay orientation.");
    }

    private void PersistAndApplyDebugMode(bool enabled)
    {
        if (_settingsStore is not null)
        {
            var doc = _settingsStore.Load();
            doc.Developer.DebugAndTestModeEnabled = enabled;
            _settingsStore.Save(doc);
        }

        _session?.SetDebugUiEnabled(enabled);
        DebugTag.SetEnabled(enabled);
        _onDebugModeChanged?.Invoke(enabled);

        _reportStatus(enabled
            ? "Debug and Test mode enabled. Manage the Debug panel and Debug Tags in the lower-right corner of the main window."
            : "Debug and Test mode disabled. Restored standard operator console view.");
    }

    private void ApplyPlantName()
    {
        if (_session is null) return;
        string trimmed = PlantNameInput.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            _reportStatus("Enter a wind park name or click 'Restore Map Default'.");
            return;
        }

        _session.SetCustomPlantName(trimmed);
        PlantNameInput = _session.EffectivePlantName;
        _reportStatus($"Renamed wind park to '{_session.EffectivePlantName}' (persists on next save / autosave).");
    }

    private void ResetPlantName()
    {
        if (_session is null) return;
        _session.SetCustomPlantName(null);
        PlantNameInput = _session.EffectivePlantName;
        _reportStatus($"Restored default wind park name '{_session.EffectivePlantName}'.");
    }
}
