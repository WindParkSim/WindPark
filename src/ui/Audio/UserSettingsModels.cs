using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.UI.Audio;

public sealed class PerSoundAudioSetting
{
    public bool Enabled { get; set; } = true;
    public int VolumePct { get; set; } = 80;

    public PerSoundAudioSetting Clone() => new()
    {
        Enabled = Enabled,
        VolumePct = Math.Clamp(VolumePct, 0, 100)
    };
}

public sealed class ScadaAudioSettings
{
    public bool MasterEnabled { get; set; } = true;
    public int MasterVolumePct { get; set; } = 75;
    public Dictionary<string, PerSoundAudioSetting> PerSound { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static ScadaAudioSettings CreateDefault()
    {
        var settings = new ScadaAudioSettings
        {
            MasterEnabled = true,
            MasterVolumePct = 75
        };

        foreach (var def in ScadaAudioCatalog.All)
        {
            settings.PerSound[def.Key] = new PerSoundAudioSetting
            {
                Enabled = true,
                VolumePct = def.DefaultVolumePct
            };
        }

        return settings;
    }

    public void EnsureAllSoundsPopulated()
    {
        MasterVolumePct = Math.Clamp(MasterVolumePct, 0, 100);
        PerSound ??= new Dictionary<string, PerSoundAudioSetting>(StringComparer.OrdinalIgnoreCase);

        // Normalize dictionary to case-insensitive comparer if deserialized with default comparer.
        if (PerSound.Comparer != StringComparer.OrdinalIgnoreCase)
        {
            var normalized = new Dictionary<string, PerSoundAudioSetting>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in PerSound)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                {
                    normalized[kv.Key] = kv.Value.Clone();
                }
            }
            PerSound = normalized;
        }

        foreach (var def in ScadaAudioCatalog.All)
        {
            if (!PerSound.TryGetValue(def.Key, out var entry) || entry is null)
            {
                PerSound[def.Key] = new PerSoundAudioSetting
                {
                    Enabled = true,
                    VolumePct = def.DefaultVolumePct
                };
            }
            else
            {
                entry.VolumePct = Math.Clamp(entry.VolumePct, 0, 100);
            }
        }
    }

    public PerSoundAudioSetting GetSoundSetting(ScadaAudioSoundId id)
    {
        EnsureAllSoundsPopulated();
        var def = ScadaAudioCatalog.Get(id);
        return PerSound[def.Key];
    }

    public bool IsSoundEffectivelyEnabled(ScadaAudioSoundId id)
    {
        if (!MasterEnabled || MasterVolumePct <= 0) return false;
        var entry = GetSoundSetting(id);
        return entry.Enabled && entry.VolumePct > 0;
    }

    public double ComputeEffectiveVolume01(ScadaAudioSoundId id, bool ignoreMasterEnable = false)
    {
        if (!ignoreMasterEnable && !MasterEnabled) return 0.0;
        var entry = GetSoundSetting(id);
        if (!ignoreMasterEnable && !entry.Enabled) return 0.0;
        return Math.Clamp((MasterVolumePct / 100.0) * (entry.VolumePct / 100.0), 0.0, 1.0);
    }

    public ScadaAudioSettings Clone()
    {
        EnsureAllSoundsPopulated();
        var copy = new ScadaAudioSettings
        {
            MasterEnabled = MasterEnabled,
            MasterVolumePct = MasterVolumePct
        };
        foreach (var kv in PerSound)
        {
            copy.PerSound[kv.Key] = kv.Value.Clone();
        }
        return copy;
    }
}

public sealed class AutosavePreferences
{
    public bool Enabled { get; set; } = true;
    public int IntervalHours { get; set; } = 6;
    public bool SaveOnExit { get; set; } = true;

    public void EnsureDefaults()
    {
        IntervalHours = IntervalHours is 3 or 6 or 12 or 24 ? IntervalHours : Math.Clamp(IntervalHours, 1, 48);
    }

    public AutosavePreferences Clone()
    {
        EnsureDefaults();
        return new AutosavePreferences
        {
            Enabled = Enabled,
            IntervalHours = IntervalHours,
            SaveOnExit = SaveOnExit
        };
    }
}

public sealed class DeveloperPreferences
{
    public bool DebugAndTestModeEnabled { get; set; } = false;

    public DeveloperPreferences Clone() => new()
    {
        DebugAndTestModeEnabled = DebugAndTestModeEnabled
    };
}

public sealed class StartupPreferences
{
    public bool EnableStartupOnlineSequence { get; set; } = true;
    public bool HasSeenWelcomeMessage { get; set; } = false;
    public bool HasShownInitialScadaAlarm { get; set; } = false;

    public StartupPreferences Clone() => new()
    {
        EnableStartupOnlineSequence = EnableStartupOnlineSequence,
        HasSeenWelcomeMessage = HasSeenWelcomeMessage,
        HasShownInitialScadaAlarm = HasShownInitialScadaAlarm
    };
}

public sealed class TooltipPreferences
{
    public const int DefaultHoverDelayMs = 4000;
    public const int MinHoverDelayMs = 500;
    public const int MaxHoverDelayMs = 10000;

    public bool Enabled { get; set; } = false;
    public int HoverDelayMs { get; set; } = DefaultHoverDelayMs;

    public void EnsureDefaults()
    {
        HoverDelayMs = HoverDelayMs <= 0
            ? DefaultHoverDelayMs
            : Math.Clamp(HoverDelayMs, MinHoverDelayMs, MaxHoverDelayMs);
    }

    public TooltipPreferences Clone()
    {
        EnsureDefaults();
        return new TooltipPreferences
        {
            Enabled = Enabled,
            HoverDelayMs = HoverDelayMs
        };
    }
}

public sealed class WalkthroughPreferences
{
    public bool Enabled { get; set; } = true;
    public List<string> CompletedSurfaceIds { get; set; } = new();

    public void EnsureDefaults()
    {
        CompletedSurfaceIds ??= new List<string>();
        var distinct = new List<string>(CompletedSurfaceIds.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in CompletedSurfaceIds)
        {
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id.Trim()))
            {
                distinct.Add(id.Trim());
            }
        }
        CompletedSurfaceIds = distinct;
    }

    public bool IsCompleted(string surfaceId)
    {
        EnsureDefaults();
        return CompletedSurfaceIds.Any(id => string.Equals(id, surfaceId, StringComparison.OrdinalIgnoreCase));
    }

    public bool MarkCompleted(string surfaceId)
    {
        EnsureDefaults();
        if (string.IsNullOrWhiteSpace(surfaceId) || IsCompleted(surfaceId))
        {
            return false;
        }
        CompletedSurfaceIds.Add(surfaceId.Trim());
        return true;
    }

    public void ResetAll()
    {
        CompletedSurfaceIds = new List<string>();
    }

    public WalkthroughPreferences Clone()
    {
        EnsureDefaults();
        return new WalkthroughPreferences
        {
            Enabled = Enabled,
            CompletedSurfaceIds = new List<string>(CompletedSurfaceIds)
        };
    }
}

public sealed class WindowPreferences
{
    public bool HasSavedState { get; set; } = false;
    public bool IsMaximized { get; set; } = true;
    public double Width { get; set; } = 1540.0;
    public double Height { get; set; } = 880.0;
    public double? Left { get; set; }
    public double? Top { get; set; }

    public void EnsureDefaults()
    {
        if (!double.IsFinite(Width) || Width <= 0.0)
        {
            Width = 1540.0;
        }
        if (!double.IsFinite(Height) || Height <= 0.0)
        {
            Height = 880.0;
        }
        if (Left.HasValue && !double.IsFinite(Left.Value))
        {
            Left = null;
        }
        if (Top.HasValue && !double.IsFinite(Top.Value))
        {
            Top = null;
        }
    }

    public WindowPreferences Clone()
    {
        EnsureDefaults();
        return new WindowPreferences
        {
            HasSavedState = HasSavedState,
            IsMaximized = IsMaximized,
            Width = Width,
            Height = Height,
            Left = Left,
            Top = Top
        };
    }
}

[JsonConverter(typeof(UiThemeModeJsonConverter))]
public enum UiThemeMode
{
    GraphiteDark = 0,
    WinCcLight = 1,
    Warm = 2
}

/// <summary>
/// Backward-compatible JSON converter supporting legacy enum names (GraphiteDark/WinCcLight),
/// Rev 6 theme names (Dark/Warm/Light), and integer values.
/// </summary>
public sealed class UiThemeModeJsonConverter : JsonConverter<UiThemeMode>
{
    public override UiThemeMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            return num switch
            {
                1 => UiThemeMode.WinCcLight,
                2 => UiThemeMode.Warm,
                _ => UiThemeMode.GraphiteDark
            };
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            string raw = (reader.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            return raw switch
            {
                "light" or "wincclight" or "wincc-light" or "wincc light" => UiThemeMode.WinCcLight,
                "warm" or "warmsoft" or "warm-soft" or "warm soft" => UiThemeMode.Warm,
                _ => UiThemeMode.GraphiteDark
            };
        }

        return UiThemeMode.GraphiteDark;
    }

    public override void Write(Utf8JsonWriter writer, UiThemeMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public sealed class AppearancePreferences
{
    public UiThemeMode Theme { get; set; } = UiThemeMode.GraphiteDark;

    public AppearancePreferences Clone() => new()
    {
        Theme = Theme
    };
}

/// <summary>
/// Persisted default filter preset strictly for the Left Rail Sensors summary tab.
/// Does NOT alter the Sensors Directory default filters in ReportsDetailWindow.
/// </summary>
public sealed class SensorsSummaryDefaultViewPreferences
{
    public string Category { get; set; } = "All Categories";
    public string Location { get; set; } = "All Locations";
    public string Component { get; set; } = "All Components";
    public string AlertFilter { get; set; } = "Alert Filter: Off";
    public bool AlertsOnly { get; set; } = false;
    public bool WatchedOnly { get; set; } = false;
    public string SearchText { get; set; } = string.Empty;

    public void EnsureDefaults()
    {
        if (string.IsNullOrWhiteSpace(Category)) Category = "All Categories";
        if (string.IsNullOrWhiteSpace(Location)) Location = "All Locations";
        if (string.IsNullOrWhiteSpace(Component)) Component = "All Components";
        if (string.IsNullOrWhiteSpace(AlertFilter)) AlertFilter = "Alert Filter: Off";
        SearchText ??= string.Empty;
    }

    public SensorsSummaryDefaultViewPreferences Clone()
    {
        EnsureDefaults();
        return new SensorsSummaryDefaultViewPreferences
        {
            Category = Category,
            Location = Location,
            Component = Component,
            AlertFilter = AlertFilter,
            AlertsOnly = AlertsOnly,
            WatchedOnly = WatchedOnly,
            SearchText = SearchText
        };
    }
}

/// <summary>
/// Extensible multi-section local user settings document persisted in %LOCALAPPDATA%\WindPark\user-settings.json.
/// Designed so SettingsWindow pages (Audio, Plant &amp; Career, Autosave, Developer/Debug) plug in as sibling sections.
/// </summary>
public sealed class UserSettingsDocument
{
    public const string CurrentSchemaVersion = "1.7.0";

    public string SchemaVersion { get; set; } = CurrentSchemaVersion;
    public ScadaAudioSettings Audio { get; set; } = ScadaAudioSettings.CreateDefault();
    public AutosavePreferences Autosave { get; set; } = new();
    public DeveloperPreferences Developer { get; set; } = new();
    public StartupPreferences Startup { get; set; } = new();
    public TooltipPreferences Tooltips { get; set; } = new();
    public WalkthroughPreferences Walkthrough { get; set; } = new();
    public WindowPreferences Window { get; set; } = new();
    public AppearancePreferences Appearance { get; set; } = new();
    public SensorsSummaryDefaultViewPreferences SensorsSummaryDefaultView { get; set; } = new();

    public void EnsureDefaults()
    {
        if (string.IsNullOrWhiteSpace(SchemaVersion))
        {
            SchemaVersion = CurrentSchemaVersion;
        }
        Audio ??= ScadaAudioSettings.CreateDefault();
        Audio.EnsureAllSoundsPopulated();
        Autosave ??= new AutosavePreferences();
        Autosave.EnsureDefaults();
        Developer ??= new DeveloperPreferences();
        Startup ??= new StartupPreferences();
        Tooltips ??= new TooltipPreferences();
        Tooltips.EnsureDefaults();
        Walkthrough ??= new WalkthroughPreferences();
        Walkthrough.EnsureDefaults();
        Window ??= new WindowPreferences();
        Window.EnsureDefaults();
        Appearance ??= new AppearancePreferences();
        SensorsSummaryDefaultView ??= new SensorsSummaryDefaultViewPreferences();
        SensorsSummaryDefaultView.EnsureDefaults();
    }

    public UserSettingsDocument Clone()
    {
        EnsureDefaults();
        return new UserSettingsDocument
        {
            SchemaVersion = SchemaVersion,
            Audio = Audio.Clone(),
            Autosave = Autosave.Clone(),
            Developer = Developer.Clone(),
            Startup = Startup.Clone(),
            Tooltips = Tooltips.Clone(),
            Walkthrough = Walkthrough.Clone(),
            Window = Window.Clone(),
            Appearance = Appearance.Clone(),
            SensorsSummaryDefaultView = SensorsSummaryDefaultView.Clone()
        };
    }
}

public sealed class UserSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;
    private readonly object _ioLock = new();

    public UserSettingsStore(string? settingsFilePath = null)
    {
        _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindPark",
                "user-settings.json")
            : settingsFilePath;
    }

    public string SettingsFilePath => _settingsFilePath;

    public UserSettingsDocument Load()
    {
        lock (_ioLock)
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    string json = File.ReadAllText(_settingsFilePath);
                    var doc = JsonSerializer.Deserialize<UserSettingsDocument>(json, JsonOptions);
                    if (doc is not null)
                    {
                        doc.EnsureDefaults();
                        return doc;
                    }
                }
            }
            catch
            {
                // Corrupt or unreadable settings file safely falls back to defaults.
            }

            var defaults = new UserSettingsDocument();
            defaults.EnsureDefaults();
            return defaults;
        }
    }

    public void Save(UserSettingsDocument document)
    {
        document.EnsureDefaults();
        lock (_ioLock)
        {
            string? dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";
            string json = JsonSerializer.Serialize(document, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
    }
}
