using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Settings;

public partial class AudioSettingsSection : UserControl
{
    public AudioSettingsSection()
    {
        InitializeComponent();
    }

    private AudioSettingsViewModel? ViewModel => DataContext as AudioSettingsViewModel;

    private void PreviewSound_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Button { Tag: AudioSoundSettingRowViewModel row }) return;
        ViewModel.PreviewRow(row);
    }

    private void UploadWav_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Button { Tag: AudioSoundSettingRowViewModel row }) return;

        var picker = new OpenFileDialog
        {
            Title = $"Select Custom WAV for {row.DisplayName}",
            Filter = "WAV Audio Files (*.wav)|*.wav",
            CheckFileExists = true,
            Multiselect = false
        };

        if (picker.ShowDialog(Window.GetWindow(this)) == true)
        {
            ViewModel.InstallCustomWav(row, picker.FileName);
        }
    }

    private void RevertWav_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Button { Tag: AudioSoundSettingRowViewModel row }) return;
        ViewModel.RevertCustomWav(row);
    }

    private void OpenCustomAudioFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        string dir = ViewModel.EnsureUserAudioDirectory();
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch failures in restricted environments.
        }
    }

    private void ExportBuiltInWavs_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        string exportedDir = ViewModel.ExportBuiltInWavs();
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exportedDir,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch failures in restricted environments.
        }
    }

    private void StopPreview_Click(object sender, RoutedEventArgs e)
    {
        ViewModel?.StopPreview();
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        ViewModel?.ResetToDefaults();
    }
}
