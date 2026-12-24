using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WindPark.Contracts.Domains;

namespace WindPark.Persistence;

public static class SaveGameSerializer
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters =
        {
            new TurbineLockoutReasonJsonConverter(),
            new JsonStringEnumConverter()
        }
    };

    public static string Serialize(SaveGameDocument document) =>
        JsonSerializer.Serialize(document, JsonOptions);

    public static SaveGameDocument Deserialize(string json)
    {
        var root = JsonNode.Parse(json)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        SaveGameMigrator.PreMigrateRawJsonNode(root);
        var raw = root.Deserialize<SaveGameDocument>(JsonOptions)
            ?? throw new InvalidDataException("Save file JSON deserialized to null.");
        return SaveGameMigrator.MigrateToCurrent(raw);
    }
}
