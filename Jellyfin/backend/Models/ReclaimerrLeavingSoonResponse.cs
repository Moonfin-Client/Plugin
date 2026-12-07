using System.Text.Json.Serialization;

namespace Moonfin.Server.Models;

/// <summary>
/// The Reclaimerr Leaving Soon Home row for one user. Each item is the standard card DTO shape
/// enriched with Reclaimerr countdown and candidate fields.
/// </summary>
public class ReclaimerrLeavingSoonResponse
{
    [JsonPropertyName("items")]
    public List<Dictionary<string, object?>> Items { get; set; } = new();
}
