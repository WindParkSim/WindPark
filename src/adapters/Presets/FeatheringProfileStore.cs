using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Contracts.Domains;

namespace WindPark.Adapters.Presets;

public sealed record SavedFeatheringProfile(
    string ProfileName,
    string Description,
    Dictionary<string, PitchFeatherAlgorithm> TurbineAlgorithms,
    Dictionary<string, double>? TurbineYawOffsetsDeg = null,
    bool IsBuiltIn = false);

/// <summary>
/// Persists and recalls operator-saved fleet prop-feathering algorithm mixes
/// alongside the hard-coded, non-deletable "OEM Default" profile.
/// </summary>
public sealed class FeatheringProfileStore
{
    public const string OemDefaultProfileName = "OEM Default";

    private static readonly (string Name, string Description)[] LegacySeededDefaults =
    [
        ("High Wind Advisory", "High-wind load shedding across all turbines to protect bearings & gearboxes."),
        ("Low Demand", "Conservative low-wear feathering to reduce output during overnight troughs & extend equipment life."),
        ("Wake-Balanced Fleet", "Leading-edge low-wind capture upwind paired with wake-shadow recovery downwind."),
        ("Peak Demand Over-Boost", "Aggressive max-yield across fleet for peak spot prices (creates wider/deeper wakes & faster wear).")
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath;
    private readonly List<SavedFeatheringProfile> _profiles = new();

    public FeatheringProfileStore(string? storageFilePath = null)
    {
        _filePath = storageFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindPark",
            "feathering-profiles.json");
        Load();
        EnsureBuiltInOemDefault([]);
    }

    public IReadOnlyList<SavedFeatheringProfile> Profiles => _profiles;

    public static bool IsReservedBuiltInName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && string.Equals(name.Trim(), OemDefaultProfileName, StringComparison.OrdinalIgnoreCase);

    public void EnsureDefaultProfiles(IEnumerable<string> turbineIds)
    {
        EnsureBuiltInOemDefault(turbineIds);
    }

    private void EnsureBuiltInOemDefault(IEnumerable<string> turbineIds)
    {
        var ids = turbineIds
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var oemAlgorithms = ids.ToDictionary(
            static id => id,
            static _ => PitchFeatherAlgorithm.BALANCED_NOMINAL,
            StringComparer.Ordinal);
        var oemYawOffsets = ids.ToDictionary(
            static id => id,
            static _ => 0.0,
            StringComparer.Ordinal);

        var builtIn = new SavedFeatheringProfile(
            ProfileName: OemDefaultProfileName,
            Description: "Built-in OEM factory baseline: Balanced Nominal pitch program and 0° neutral yaw steer across all turbines.",
            TurbineAlgorithms: oemAlgorithms,
            TurbineYawOffsetsDeg: oemYawOffsets,
            IsBuiltIn: true);

        _profiles.RemoveAll(p => IsReservedBuiltInName(p.ProfileName) || p.IsBuiltIn);
        _profiles.Insert(0, builtIn);
    }

    public SavedFeatheringProfile SaveProfile(
        string name,
        string description,
        IReadOnlyDictionary<string, PitchFeatherAlgorithm> turbineAlgorithms,
        IReadOnlyDictionary<string, double>? turbineYawOffsetsDeg = null)
    {
        string trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("Profile name cannot be empty.", nameof(name));
        }

        if (IsReservedBuiltInName(trimmed))
        {
            throw new InvalidOperationException($"'{OemDefaultProfileName}' is a built-in profile and cannot be overwritten.");
        }

        var copy = new Dictionary<string, PitchFeatherAlgorithm>(turbineAlgorithms, StringComparer.Ordinal);
        Dictionary<string, double>? yawCopy = turbineYawOffsetsDeg is not null
            ? turbineYawOffsetsDeg.ToDictionary(
                static kv => kv.Key,
                static kv => Math.Round(Math.Clamp(kv.Value, -15.0, 15.0), 1),
                StringComparer.Ordinal)
            : null;
        var profile = new SavedFeatheringProfile(
            trimmed,
            string.IsNullOrWhiteSpace(description) ? "Custom operator feathering mix." : description.Trim(),
            copy,
            yawCopy,
            IsBuiltIn: false);

        int existingIdx = _profiles.FindIndex(p => !p.IsBuiltIn && string.Equals(p.ProfileName, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            _profiles[existingIdx] = profile;
        }
        else
        {
            _profiles.Add(profile);
        }

        SaveSafe();
        return profile;
    }

    public bool DeleteProfile(string name)
    {
        if (IsReservedBuiltInName(name))
        {
            return false;
        }

        int removed = _profiles.RemoveAll(p => !p.IsBuiltIn && string.Equals(p.ProfileName, name, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveSafe();
            return true;
        }
        return false;
    }

    public SavedFeatheringProfile? Find(string name) =>
        _profiles.FirstOrDefault(p => string.Equals(p.ProfileName, name, StringComparison.OrdinalIgnoreCase));

    private void Load()
    {
        _profiles.Clear();
        if (!File.Exists(_filePath)) return;

        try
        {
            string json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<List<SavedFeatheringProfile>>(json, JsonOptions);
            if (loaded is not null)
            {
                bool prunedLegacy = false;
                foreach (var p in loaded)
                {
                    if (p is null || string.IsNullOrWhiteSpace(p.ProfileName)) continue;
                    if (p.IsBuiltIn || IsReservedBuiltInName(p.ProfileName))
                    {
                        prunedLegacy = true;
                        continue;
                    }
                    if (IsLegacySeededDefault(p))
                    {
                        prunedLegacy = true;
                        continue;
                    }
                    _profiles.Add(p with { IsBuiltIn = false });
                }

                if (prunedLegacy)
                {
                    SaveSafe();
                }
            }
        }
        catch
        {
            // Ignore corrupted local user profile cache cleanly.
        }
    }

    private static bool IsLegacySeededDefault(SavedFeatheringProfile profile) =>
        LegacySeededDefaults.Any(d =>
            string.Equals(d.Name, profile.ProfileName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(d.Description, profile.Description, StringComparison.Ordinal));

    private void SaveSafe()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var customOnly = _profiles.Where(static p => !p.IsBuiltIn && !IsReservedBuiltInName(p.ProfileName)).ToList();
            string json = JsonSerializer.Serialize(customOnly, JsonOptions);
            File.WriteAllText(_filePath, json);
        }
        catch
        {
            // Keep in-memory profiles working even if local profile path is read-only.
        }
    }
}
