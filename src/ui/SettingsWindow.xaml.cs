using System.Windows;
using WindPark.Adapters.Session;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class SettingsWindow : Window
{
    private readonly ScadaAudioService _audioService;
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(
        ScadaAudioService audioService,
        string? initialSectionId = null,
        ISimulationSessionHost? activeSession = null,
        Action<bool>? onDebugModeChanged = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "SettingsWindow");

        _audioService = audioService;
        _viewModel = new SettingsViewModel(audioService, initialSectionId, activeSession, onDebugModeChanged);
        DataContext = _viewModel;

        Closing += (_, _) => _audioService.StopPreview();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _audioService.StopPreview();
        Close();
    }
}
