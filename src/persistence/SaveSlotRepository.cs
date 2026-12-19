using WindPark.Contracts.Domains;

namespace WindPark.Persistence;

/// <summary>
/// Manages local versioned save slots (slot-1..slot-5) under %LOCALAPPDATA%\WindPark\saves\
/// (or an injected root directory for deterministic headless tests) using atomic write-and-replace.
/// </summary>
public sealed class SaveSlotRepository
{
    public const int TotalSlots = 5;

    private readonly string _savesDirectory;
    private readonly object _ioLock = new();

    public SaveSlotRepository(string? savesDirectory = null)
    {
        _savesDirectory = string.IsNullOrWhiteSpace(savesDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindPark", "saves")
            : savesDirectory;
    }

    public string SavesDirectory => _savesDirectory;

    public static string NormalizeSlotId(string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId)) return "slot-1";
        string trimmed = slotId.Trim().ToLowerInvariant();
        for (int i = 1; i <= TotalSlots; i++)
        {
            if (trimmed == $"slot-{i}" || trimmed == i.ToString())
            {
                return $"slot-{i}";
            }
        }
        return trimmed;
    }

    public static bool IsSafeSlotId(string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId) || slotId.Length > 64)
        {
            return false;
        }

        foreach (char c in slotId)
        {
            bool allowed = (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9')
                || c == '-'
                || c == '_';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    public string GetSlotFilePath(string slotId)
    {
        string normalized = NormalizeSlotId(slotId);
        if (!IsSafeSlotId(normalized))
        {
            throw new ArgumentException(
                $"Invalid save slot identifier '{slotId}'. Only ASCII letters, digits, hyphens, and underscores are allowed.",
                nameof(slotId));
        }

        string rootFull = Path.GetFullPath(_savesDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidateFull = Path.GetFullPath(Path.Combine(rootFull, $"{normalized}.save.json"));
        string expectedPrefix = rootFull + Path.DirectorySeparatorChar;
        if (!candidateFull.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Save slot path '{candidateFull}' escapes the configured saves directory.",
                nameof(slotId));
        }

        return candidateFull;
    }

    public IReadOnlyList<SaveSlotMetadata> ListAllSlots()
    {
        var result = new List<SaveSlotMetadata>(TotalSlots);
        lock (_ioLock)
        {
            for (int i = 1; i <= TotalSlots; i++)
            {
                string slotId = $"slot-{i}";
                string path = GetSlotFilePath(slotId);
                if (!File.Exists(path))
                {
                    result.Add(CreateBlankSlotMetadata(slotId, i));
                    continue;
                }

                try
                {
                    string json = File.ReadAllText(path);
                    var doc = SaveGameSerializer.Deserialize(json);
                    result.Add(ExtractMetadata(slotId, i, doc));
                }
                catch
                {
                    // Treat corrupted file gracefully as unreadable blank/recoverable entry rather than crashing launch.
                    result.Add(CreateBlankSlotMetadata(slotId, i));
                }
            }
        }

        return result;
    }

    public void SaveSlot(string slotId, SaveGameDocument document)
    {
        string normalized = NormalizeSlotId(slotId);
        var normalizedDoc = document with
        {
            SchemaVersion = SaveGameMigrator.CurrentSchemaVersion,
            SaveId = normalized,
            SavedAtIso = string.IsNullOrWhiteSpace(document.SavedAtIso)
                ? DateTimeOffset.UtcNow.ToString("O")
                : document.SavedAtIso
        };

        string json = SaveGameSerializer.Serialize(normalizedDoc);
        lock (_ioLock)
        {
            Directory.CreateDirectory(_savesDirectory);
            string targetPath = GetSlotFilePath(normalized);
            string tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, targetPath, overwrite: true);
        }
    }

    public SaveGameDocument? LoadSlot(string slotId)
    {
        string normalized = NormalizeSlotId(slotId);
        lock (_ioLock)
        {
            string path = GetSlotFilePath(normalized);
            if (!File.Exists(path))
            {
                return null;
            }

            string json = File.ReadAllText(path);
            return SaveGameSerializer.Deserialize(json);
        }
    }

    public bool DeleteSlot(string slotId)
    {
        string normalized = NormalizeSlotId(slotId);
        lock (_ioLock)
        {
            string path = GetSlotFilePath(normalized);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
    }

    public static SaveSlotMetadata ExtractMetadata(string slotId, int slotNumber, SaveGameDocument doc)
    {
        var turbines = doc.State.TurbineFleet.Turbines;
        int total = turbines.Count;
        int avail = turbines.Count(static t =>
            t.OperationalState is not TurbineOperationalState.FAULT_TRIP
            and not TurbineOperationalState.LOTO_MAINTENANCE);
        double availPct = total > 0 ? Math.Round((avail / (double)total) * 100.0, 1) : 0.0;

        string displayTitle = !string.IsNullOrWhiteSpace(doc.CustomPlantName)
            ? doc.CustomPlantName.Trim()
            : (string.IsNullOrWhiteSpace(doc.MapTitle) ? doc.MapId : doc.MapTitle);

        return new SaveSlotMetadata(
            SlotId: slotId,
            SlotNumber: slotNumber,
            IsOccupied: true,
            MapId: doc.MapId,
            MapTitle: displayTitle,
            SavedAtIso: doc.SavedAtIso,
            DayNumber: Math.Max(1, doc.State.WeatherSite.DayNumber),
            MinuteOfDay: Math.Clamp(doc.State.WeatherSite.MinuteOfDay, 0, 1439),
            CurrentTick: doc.CurrentTick,
            CashBalanceUsd: doc.State.PlantBessGrid.CashBalanceUsd,
            PlantAvailabilityPct: availPct,
            TurbineCount: total,
            CustomPlantName: doc.CustomPlantName);
    }

    private static SaveSlotMetadata CreateBlankSlotMetadata(string slotId, int slotNumber) =>
        new(
            SlotId: slotId,
            SlotNumber: slotNumber,
            IsOccupied: false,
            MapId: string.Empty,
            MapTitle: "Empty Save Slot",
            SavedAtIso: string.Empty,
            DayNumber: 0,
            MinuteOfDay: 0,
            CurrentTick: 0,
            CashBalanceUsd: 0.0,
            PlantAvailabilityPct: 0.0,
            TurbineCount: 0);
}
