using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.UI.Audio;

using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class AudioSoundSettingRowViewModel : ObservableBase
{
    private static Brush EmergencyBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush EmergencyBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush SecurityBrush => ScadaThemeManager.CurrentPalette.ProceedBorder;
    private static Brush SecurityBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush WeatherBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush WeatherBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush InfoBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush TactileBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush TactileBg => ScadaThemeManager.CurrentPalette.BgToolbar;

    private static Brush UserWavBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush PackWavBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush SynthBrush => ScadaThemeManager.CurrentPalette.TextSecondary;

    private readonly AudioSettingsViewModel _parent;
    private readonly ScadaAudioSoundDefinition _definition;
    private bool _enabled;
    private int _volumePct;
    private ScadaAudioSourceKind _sourceKind;
    private bool _suppressNotification;

    public AudioSoundSettingRowViewModel(
        AudioSettingsViewModel parent,
        ScadaAudioSoundDefinition definition,
        PerSoundAudioSetting initialSetting,
        ScadaAudioSourceKind initialSourceKind)
    {
        _parent = parent;
        _definition = definition;
        _enabled = initialSetting.Enabled;
        _volumePct = Math.Clamp(initialSetting.VolumePct, 0, 100);
        _sourceKind = initialSourceKind;

        (CategoryBrush, CategoryBgBrush) = definition.SoundId switch
        {
            ScadaAudioSoundId.LOCKDOWN_ARMED_THREAT or ScadaAudioSoundId.FIRE_EMERGENCY or ScadaAudioSoundId.EMS_LIFE_SAFETY
                => (EmergencyBrush, EmergencyBg),
            ScadaAudioSoundId.HV_BREAKER_TRIP or ScadaAudioSoundId.CRITICAL_ALARM
                => (EmergencyBrush, EmergencyBg),
            ScadaAudioSoundId.SECURITY_INTRUSION
                => (SecurityBrush, SecurityBg),
            ScadaAudioSoundId.SEVERE_WEATHER_EMERGENCY
                => (WeatherBrush, WeatherBg),
            ScadaAudioSoundId.WARNING_ALARM
                => (WarningBrush, WarningBg),
            ScadaAudioSoundId.INFO_ADVISORY
                => (InfoBrush, InfoBg),
            _ => (TactileBrush, TactileBg)
        };
    }

    public ScadaAudioSoundId SoundId => _definition.SoundId;
    public string Key => _definition.Key;
    public string DisplayName => _definition.DisplayName;
    public string CategoryLabel => _definition.CategoryLabel;
    public string WavFileName => _definition.WavFileName;
    public string TriggersSummary => $"Triggers: {_definition.TriggersSummary}";
    public string AcousticDescription => $"Sound: {_definition.AcousticDescription}";
    public string CadenceBadge => _definition.RepeatsWhenActive
        ? $"REPEATS {_definition.RepeatIntervalMs / 1000.0:F1}s"
        : "ONE-SHOT";

    public Brush CategoryBrush { get; }
    public Brush CategoryBgBrush { get; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                OnPropertyChanged(nameof(IsSliderEnabled));
                OnPropertyChanged(nameof(EffectiveVolumeDisplay));
                if (!_suppressNotification)
                {
                    _parent.OnRowSettingChanged(this);
                }
            }
        }
    }

    public int VolumePct
    {
        get => _volumePct;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _volumePct, clamped))
            {
                OnPropertyChanged(nameof(VolumeDisplay));
                OnPropertyChanged(nameof(EffectiveVolumeDisplay));
                if (!_suppressNotification)
                {
                    _parent.OnRowSettingChanged(this);
                }
            }
        }
    }

    public string VolumeDisplay => $"{_volumePct}%";

    public string EffectiveVolumeDisplay
    {
        get
        {
            if (!_parent.MasterEnabled || !_enabled)
            {
                return "Muted";
            }
            int eff = (int)Math.Round((_parent.MasterVolumePct / 100.0) * _volumePct);
            return $"Out: {eff}%";
        }
    }

    public bool IsSliderEnabled => _parent.MasterEnabled && _enabled;

    public ScadaAudioSourceKind SourceKind
    {
        get => _sourceKind;
        private set
        {
            if (SetProperty(ref _sourceKind, value))
            {
                OnPropertyChanged(nameof(SourceBadgeText));
                OnPropertyChanged(nameof(SourceBadgeBrush));
                OnPropertyChanged(nameof(RevertVisibility));
            }
        }
    }

    public string SourceBadgeText => _sourceKind switch
    {
        ScadaAudioSourceKind.USER_WAV => "USER WAV",
        ScadaAudioSourceKind.PACK_WAV => "PACK WAV",
        _ => "BUILT-IN SYNTH"
    };

    public Brush SourceBadgeBrush => _sourceKind switch
    {
        ScadaAudioSourceKind.USER_WAV => UserWavBrush,
        ScadaAudioSourceKind.PACK_WAV => PackWavBrush,
        _ => SynthBrush
    };

    public Visibility RevertVisibility =>
        _sourceKind == ScadaAudioSourceKind.USER_WAV ? Visibility.Visible : Visibility.Collapsed;

    public void NotifyMasterChanged()
    {
        OnPropertyChanged(nameof(IsSliderEnabled));
        OnPropertyChanged(nameof(EffectiveVolumeDisplay));
    }

    public void ApplySettingSilently(PerSoundAudioSetting setting, ScadaAudioSourceKind sourceKind)
    {
        _suppressNotification = true;
        try
        {
            Enabled = setting.Enabled;
            VolumePct = setting.VolumePct;
            SourceKind = sourceKind;
        }
        finally
        {
            _suppressNotification = false;
        }
    }

    public void UpdateSourceKind(ScadaAudioSourceKind sourceKind) => SourceKind = sourceKind;

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class AudioSettingsViewModel : ObservableBase
{
    private readonly ScadaAudioService _audioService;
    private readonly Action<string> _reportStatus;
    private bool _masterEnabled;
    private int _masterVolumePct;
    private bool _suppressPersist;

    public AudioSettingsViewModel(ScadaAudioService audioService, Action<string> reportStatus)
    {
        _audioService = audioService;
        _reportStatus = reportStatus;

        var current = _audioService.CurrentAudioSettings;
        _masterEnabled = current.MasterEnabled;
        _masterVolumePct = current.MasterVolumePct;

        foreach (var def in ScadaAudioCatalog.All)
        {
            var setting = current.GetSoundSetting(def.SoundId);
            var resolved = _audioService.AssetResolver.Resolve(def.SoundId);
            var row = new AudioSoundSettingRowViewModel(this, def, setting, resolved.SourceKind);
            if (def.Channel == ScadaAudioChannel.ANNUNCIATOR_ALARM)
            {
                AlarmSounds.Add(row);
            }
            else
            {
                TactileSounds.Add(row);
            }
        }
    }

    public ObservableCollection<AudioSoundSettingRowViewModel> AlarmSounds { get; } = new();
    public ObservableCollection<AudioSoundSettingRowViewModel> TactileSounds { get; } = new();

    public string UserAudioDirectory => _audioService.AssetResolver.UserAudioDirectory;
    public string PackAudioDirectory => _audioService.AssetResolver.PackAudioDirectory;
    public string AudioOverrideHint =>
        $"Custom WAV priority: (1) User Uploads [{UserAudioDirectory}]  →  (2) Distributed Pack [data\\audio]  →  (3) Built-In PCM Synth";

    public bool MasterEnabled
    {
        get => _masterEnabled;
        set
        {
            if (SetProperty(ref _masterEnabled, value))
            {
                OnPropertyChanged(nameof(MasterVolumeDisplay));
                NotifyAllRowsMasterChanged();
                if (!_suppressPersist)
                {
                    PersistCurrentSettings($"Master SCADA audio {(value ? "enabled" : "disabled")}.");
                }
            }
        }
    }

    public int MasterVolumePct
    {
        get => _masterVolumePct;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _masterVolumePct, clamped))
            {
                OnPropertyChanged(nameof(MasterVolumeDisplay));
                NotifyAllRowsMasterChanged();
                if (!_suppressPersist)
                {
                    PersistCurrentSettings($"Master audio volume set to {clamped}%.");
                }
            }
        }
    }

    public string MasterVolumeDisplay => $"{_masterVolumePct}%";

    public void PreviewRow(AudioSoundSettingRowViewModel row)
    {
        int eff = (int)Math.Round((_masterVolumePct / 100.0) * row.VolumePct);
        if (eff <= 0)
        {
            _reportStatus($"Cannot preview '{row.DisplayName}' while Master or Alert volume is 0%.");
            return;
        }

        _audioService.PreviewSound(row.SoundId);
        _reportStatus($"Previewing '{row.DisplayName}' [{row.SourceBadgeText}] at {eff}% effective volume.");
    }

    public void StopPreview()
    {
        _audioService.StopPreview();
        _reportStatus("Audio preview stopped.");
    }

    public void InstallCustomWav(AudioSoundSettingRowViewModel row, string sourceWavPath)
    {
        if (_audioService.TryInstallUserWav(row.SoundId, sourceWavPath, out string message))
        {
            var resolved = _audioService.AssetResolver.Resolve(row.SoundId);
            row.UpdateSourceKind(resolved.SourceKind);
            _reportStatus(message);
        }
        else
        {
            _reportStatus(message);
        }
    }

    public void RevertCustomWav(AudioSoundSettingRowViewModel row)
    {
        _audioService.RemoveUserWav(row.SoundId, out string message);
        var resolved = _audioService.AssetResolver.Resolve(row.SoundId);
        row.UpdateSourceKind(resolved.SourceKind);
        _reportStatus(message);
    }

    public string ExportBuiltInWavs(string? destinationDirectory = null)
    {
        string target = string.IsNullOrWhiteSpace(destinationDirectory)
            ? System.IO.Path.Combine(_audioService.AssetResolver.EnsureUserAudioDirectoryExists(), "exported-defaults")
            : destinationDirectory;

        int exported = _audioService.AssetResolver.ExportBuiltInWavs(target);
        _reportStatus($"Exported all {exported} built-in WAV files to: {target}");
        return target;
    }

    public string EnsureUserAudioDirectory()
    {
        string dir = _audioService.AssetResolver.EnsureUserAudioDirectoryExists();
        _reportStatus($"Opened custom audio folder: {dir}");
        return dir;
    }

    public void ResetToDefaults()
    {
        var defaults = _audioService.ResetAudioDefaults();
        _suppressPersist = true;
        try
        {
            MasterEnabled = defaults.MasterEnabled;
            MasterVolumePct = defaults.MasterVolumePct;
            foreach (var row in AllRows())
            {
                var setting = defaults.GetSoundSetting(row.SoundId);
                var resolved = _audioService.AssetResolver.Resolve(row.SoundId);
                row.ApplySettingSilently(setting, resolved.SourceKind);
            }
            NotifyAllRowsMasterChanged();
        }
        finally
        {
            _suppressPersist = false;
        }

        _reportStatus("Reset Master and all per-alert volumes & enable states to defaults (custom WAV files kept).");
    }

    internal void OnRowSettingChanged(AudioSoundSettingRowViewModel row)
    {
        if (_suppressPersist) return;
        string state = row.Enabled ? $"{row.VolumePct}%" : "Disabled";
        PersistCurrentSettings($"Updated '{row.DisplayName}': {state}.");
    }

    private void PersistCurrentSettings(string status)
    {
        var updated = new ScadaAudioSettings
        {
            MasterEnabled = _masterEnabled,
            MasterVolumePct = _masterVolumePct
        };

        foreach (var row in AllRows())
        {
            updated.PerSound[row.Key] = new PerSoundAudioSetting
            {
                Enabled = row.Enabled,
                VolumePct = row.VolumePct
            };
        }

        _audioService.UpdateAudioSettings(updated);
        _reportStatus(status);
    }

    private void NotifyAllRowsMasterChanged()
    {
        foreach (var row in AllRows())
        {
            row.NotifyMasterChanged();
        }
    }

    private IEnumerable<AudioSoundSettingRowViewModel> AllRows() => AlarmSounds.Concat(TactileSounds);
}
