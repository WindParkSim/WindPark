using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.Persistence;

public static class SaveGameSerializer
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(SaveGameDocument document) =>
        JsonSerializer.Serialize(document, JsonOptions);

    public static SaveGameDocument Deserialize(string json)
    {
        var raw = JsonSerializer.Deserialize<SaveGameDocument>(json, JsonOptions)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        return SaveGameMigrator.MigrateToCurrent(raw);
    }
}
