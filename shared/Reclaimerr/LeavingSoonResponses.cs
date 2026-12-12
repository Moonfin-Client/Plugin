using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Moonfin.Reclaimerr;

/// <summary>
/// The Leaving Soon Home row for one user: the same card DTO the browse endpoints return, and
/// the date of each, soonest first.
/// </summary>
public class LeavingSoonRowResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; } = true;

    [JsonPropertyName("items")]
    public List<object> Items { get; set; } = new List<object>();

    [JsonPropertyName("schedule")]
    public List<LeavingSoonScheduleEntry> Schedule { get; set; } = new List<LeavingSoonScheduleEntry>();
}

public class LeavingSoonScheduleEntry
{
    /// <summary>The item id as the card DTO writes it, or its GUID without dashes.</summary>
    [JsonPropertyName("itemId")]
    public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("leavingAt")]
    public DateTime LeavingAt { get; set; }

    [JsonPropertyName("canKeep")]
    public bool CanKeep { get; set; }
}

public class LeavingSoonItemResponse
{
    [JsonPropertyName("leaving")]
    public bool Leaving { get; set; }

    [JsonPropertyName("leavingAt")]
    public DateTime? LeavingAt { get; set; }

    [JsonPropertyName("canKeep")]
    public bool CanKeep { get; set; }

    /// <summary>Whether to offer "request deletion", leaving soon or not.</summary>
    [JsonPropertyName("canRequestDelete")]
    public bool CanRequestDelete { get; set; }
}

public class LeavingSoonRequestDeleteBody
{
    /// <summary>The cap on the body. A reason is at most 1,000 characters, which JSON spells in 12 bytes each at worst.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>The answer to Keep or a delete request.</summary>
public class LeavingSoonActionResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("keptUntil")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? KeptUntil { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}
