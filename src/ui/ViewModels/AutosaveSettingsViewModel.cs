using WindPark.Adapters.Session;
using WindPark.UI.Audio;

namespace WindPark.UI.ViewModels;

public sealed record AutosaveIntervalOption(int Hours, string Label);

/// <summary>
/// BL-043 Autosave &amp; Persistence Settings section persisted to %LOCALAPPDATA%\WindPark\user-settings.json
/// and synchronized live into the active SimulationSessionHost scheduler.
/// </summary>
public sealed class AutosaveSettingsViewModel : ObservableBase
{
    private readonly UserSettingsStore _store;
    private readonly ISimulationSessionHost? _session;
    private readonly Action<string> _reportStatus;
    private bool _autosaveEnabled;
    private AutosaveIntervalOption _selectedInterval;
    private bool _saveOnExit;

    public static readonly IReadOnlyList<AutosaveIntervalOption> IntervalOptions =
    [
        new(3, "Every 3 simulated hours"),
        new(6, "Every 6 simulated hours (Recommended)"),
        new(12, "Every 12 simulated hours"),
        new(24, "Every 24 simulated hours (Daily)")
    ];

    public AutosaveSettingsViewModel(
        UserSettingsStore store,
        ISimulationSessionHost? session,
        Action<string> reportStatus)
    {
        _store = store;
        _session = session;
        _reportStatus = reportStatus;

        var doc = _store.Load();
        _autosaveEnabled = doc.Autosave.Enabled;
        _saveOnExit = doc.Autosave.SaveOnExit;
        _selectedInterval = IntervalOptions.FirstOrDefault(o => o.Hours == doc.Autosave.IntervalHours)
            ?? IntervalOptions[1];

        SaveNowCommand = new RelayCommand(_ => ExecuteSaveNow(), _ => _session is not null);
    }

    public IReadOnlyList<AutosaveIntervalOption> AvailableIntervals => IntervalOptions;
    public bool HasActiveSession => _session is not null;
    public RelayCommand SaveNowCommand { get; }

    public bool AutosaveEnabled
    {
        get => _autosaveEnabled;
        set
        {
            if (SetProperty(ref _autosaveEnabled, value))
            {
                PersistAndApply();
            }
        }
    }

    public AutosaveIntervalOption SelectedInterval
    {
        get => _selectedInterval;
        set
        {
            if (value is not null && SetProperty(ref _selectedInterval, value))
            {
                PersistAndApply();
            }
        }
    }

    public bool SaveOnExit
    {
        get => _saveOnExit;
        set
        {
            if (SetProperty(ref _saveOnExit, value))
            {
                PersistAndApply();
            }
        }
    }

    private void PersistAndApply()
    {
        var doc = _store.Load();
        doc.Autosave.Enabled = _autosaveEnabled;
        doc.Autosave.IntervalHours = _selectedInterval.Hours;
        doc.Autosave.SaveOnExit = _saveOnExit;
        _store.Save(doc);

        _session?.ConfigureAutosave(_autosaveEnabled, _selectedInterval.Hours, _saveOnExit);
        _reportStatus(
            $"Autosave preferences saved: Periodic={(_autosaveEnabled ? $"ON ({_selectedInterval.Hours}h)" : "OFF")}, Save-on-Exit={(_saveOnExit ? "ON" : "OFF")}.");
    }

    private void ExecuteSaveNow()
    {
        if (_session is null) return;
        bool ok = _session.SaveNow();
        _reportStatus(ok
            ? $"Saved active career slot ({_session.ActiveSaveSlotId ?? "slot-1"}) immediately."
            : "No writable save slot configured for this session.");
    }
}
