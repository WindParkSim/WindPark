using WindPark.Adapters.Session;

namespace WindPark.UI.ViewModels;

/// <summary>
/// BL-043 Plant &amp; Career Identity Settings section allowing operators to rename
/// their active wind park cleanly across the SCADA header, Operational Log, and Save Slots.
/// </summary>
public sealed class PlantSettingsViewModel : ObservableBase
{
    private readonly ISimulationSessionHost? _session;
    private readonly Action<string> _reportStatus;
    private string _plantNameInput;
    private string _defaultMapTitle;

    public PlantSettingsViewModel(ISimulationSessionHost? session, Action<string> reportStatus)
    {
        _session = session;
        _reportStatus = reportStatus;
        _defaultMapTitle = session?.MapTitle ?? "No Active Career Loaded";
        _plantNameInput = session?.EffectivePlantName ?? string.Empty;

        ApplyPlantNameCommand = new RelayCommand(_ => ApplyPlantName(), _ => HasActiveSession);
        ResetPlantNameCommand = new RelayCommand(_ => ResetPlantName(), _ => HasActiveSession);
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

    public RelayCommand ApplyPlantNameCommand { get; }
    public RelayCommand ResetPlantNameCommand { get; }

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
