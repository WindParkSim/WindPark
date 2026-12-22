using System.Collections.ObjectModel;
using WindPark.Adapters.Session;
using WindPark.UI.Audio;

namespace WindPark.UI.ViewModels;

/// <summary>
/// Modular section entry registered inside SettingsWindow's left category navigation rail.
/// </summary>
public sealed record SettingsSectionItem(
    string SectionId,
    string Title,
    string Subtitle,
    object ContentViewModel);

public sealed class SettingsViewModel : ObservableBase
{
    private SettingsSectionItem? _selectedSection;
    private string _statusMessage;

    public SettingsViewModel(
        ScadaAudioService audioService,
        string? initialSectionId = null,
        ISimulationSessionHost? activeSession = null,
        Action<bool>? onDebugModeChanged = null)
    {
        AudioSection = new AudioSettingsViewModel(audioService, SetStatusMessage);
        PlantSection = new PlantSettingsViewModel(activeSession, SetStatusMessage, audioService.SettingsStore, onDebugModeChanged);
        AutosaveSection = new AutosaveSettingsViewModel(audioService.SettingsStore, activeSession, SetStatusMessage);

        Sections.Add(new SettingsSectionItem(
            SectionId: "audio",
            Title: "Audio & Alerts",
            Subtitle: "ISA-18.2 alarm tones, volumes, previews & custom WAV overrides",
            ContentViewModel: AudioSection));

        Sections.Add(new SettingsSectionItem(
            SectionId: "plant",
            Title: "Plant & Career",
            Subtitle: "Rename your wind park and toggle Debug & Test mode",
            ContentViewModel: PlantSection));

        Sections.Add(new SettingsSectionItem(
            SectionId: "autosave",
            Title: "Autosave & Persistence",
            Subtitle: "Configure periodic autosave interval (3h to 24h) and save-on-exit",
            ContentViewModel: AutosaveSection));

        _selectedSection = !string.IsNullOrWhiteSpace(initialSectionId)
            ? Sections.FirstOrDefault(s => string.Equals(s.SectionId, initialSectionId, StringComparison.OrdinalIgnoreCase)) ?? Sections.FirstOrDefault()
            : Sections.FirstOrDefault();

        _statusMessage = $"Settings automatically save to {FormatDisplayPath(audioService.SettingsStore.SettingsFilePath)}";
    }

    private static string FormatDisplayPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return @"%LOCALAPPDATA%\WindPark\user-settings.json";
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData) &&
            fullPath.StartsWith(localAppData, StringComparison.OrdinalIgnoreCase))
        {
            return "%LOCALAPPDATA%" + fullPath[localAppData.Length..];
        }

        return fullPath;
    }

    public AudioSettingsViewModel AudioSection { get; }
    public PlantSettingsViewModel PlantSection { get; }
    public AutosaveSettingsViewModel AutosaveSection { get; }
    public ObservableCollection<SettingsSectionItem> Sections { get; } = new();

    public SettingsSectionItem? SelectedSection
    {
        get => _selectedSection;
        set => SetProperty(ref _selectedSection, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public void SetStatusMessage(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            StatusMessage = message;
        }
    }
}
