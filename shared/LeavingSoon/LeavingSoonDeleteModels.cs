using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Moonfin.LeavingSoon;

/// <summary>
/// The admin's switches for deletion requests and the scheduled delete. Always has a value, since
/// users may request a deletion while the Leaving Soon row itself is off.
/// </summary>
public sealed class LeavingSoonDeleteSettings
{
    private LeavingSoonDeleteSettings(bool requestsEnabled, bool deleteEnabled, bool dryRun, int graceDays)
    {
        RequestsEnabled = requestsEnabled;
        DeleteEnabled = deleteEnabled;
        DryRun = dryRun;
        GraceDays = graceDays;
    }

    /// <summary>Whether users may ask for a title to be deleted.</summary>
    public bool RequestsEnabled { get; }

    /// <summary>Whether the scheduled task may delete anything at all. Off by default.</summary>
    public bool DeleteEnabled { get; }

    /// <summary>With <see cref="DeleteEnabled"/>, the task only logs what it would delete. On by default.</summary>
    public bool DryRun { get; }

    /// <summary>The countdown length that fills in an approval's date when the admin leaves it empty.</summary>
    public int GraceDays { get; }

    public static LeavingSoonDeleteSettings From(bool requestsEnabled, bool deleteEnabled, bool dryRun, int graceDays) =>
        new LeavingSoonDeleteSettings(
            requestsEnabled,
            deleteEnabled,
            dryRun,
            Math.Clamp(graceDays, LeavingSoonSettings.MinGraceDays, LeavingSoonSettings.MaxGraceDays));
}

/// <summary>Where a deletion request stands.</summary>
public static class LeavingSoonRequestStatus
{
    public const string Pending = "pending";
    public const string Scheduled = "scheduled";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
    public const string Deleted = "deleted";
    public const string Failed = "failed";

    /// <summary>Whether a request still waits for a decision or for its date. A user has one of these per title at most.</summary>
    public static bool IsOpen(string? status) => status == Pending || status == Scheduled;

    public static bool IsKnown(string? status) =>
        status == Pending || status == Scheduled || status == Rejected || status == Cancelled || status == Deleted || status == Failed;
}

/// <summary>One request as the queue keeps it, in <c>requests.json</c>.</summary>
public sealed class LeavingSoonDeleteRequest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>The server's own key for the title, as <see cref="LeavingSoonTitle.Id"/>.</summary>
    [JsonPropertyName("itemId")]
    public string ItemId { get; set; } = string.Empty;

    // What the title was called when it was requested, so the queue still reads once it is gone.
    [JsonPropertyName("itemName")]
    public string ItemName { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("userId")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("userName")]
    public string UserName { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = LeavingSoonRequestStatus.Pending;

    [JsonPropertyName("decidedBy")]
    public string? DecidedBy { get; set; }

    [JsonPropertyName("decidedAt")]
    public DateTime? DecidedAt { get; set; }

    /// <summary>UTC. When a scheduled title is deleted, and when it leaves the Leaving Soon row.</summary>
    [JsonPropertyName("deleteAt")]
    public DateTime? DeleteAt { get; set; }

    [JsonPropertyName("adminNote")]
    public string? AdminNote { get; set; }

    /// <summary>What happened to the title: deleted, or what a dry run would have done.</summary>
    [JsonPropertyName("result")]
    public string? Result { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    internal LeavingSoonDeleteRequest Copy() => (LeavingSoonDeleteRequest)MemberwiseClone();
}

/// <summary>The file the queue is saved in.</summary>
public sealed class LeavingSoonRequestFile
{
    [JsonPropertyName("requests")]
    public List<LeavingSoonDeleteRequest> Requests { get; set; } = new List<LeavingSoonDeleteRequest>();
}

/// <summary>A request as its own user sees it: where it stands, and the date once an admin set one.</summary>
public class LeavingSoonRequestState
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;

    [JsonPropertyName("deleteAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? DeleteAt { get; set; }

    [JsonPropertyName("decidedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? DecidedAt { get; set; }

    [JsonPropertyName("adminNote")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? AdminNote { get; set; }

    internal static LeavingSoonRequestState From(LeavingSoonDeleteRequest request) => new LeavingSoonRequestState
    {
        Id = request.Id,
        Status = request.Status,
        CreatedAt = LeavingSoonClock.Format(request.CreatedAt),
        DeleteAt = request.DeleteAt is { } at ? LeavingSoonClock.Format(at) : null,
        DecidedAt = request.DecidedAt is { } decided ? LeavingSoonClock.Format(decided) : null,
        AdminNote = request.AdminNote
    };
}

/// <summary>The answer to a deletion request.</summary>
public class LeavingSoonRequestResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Error { get; set; }

    [JsonPropertyName("requestState")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public LeavingSoonRequestState? RequestState { get; set; }
}

/// <summary>One request as the admin's queue lists it. Dates are in <see cref="LeavingSoonClock.Format"/>'s spelling.</summary>
public class LeavingSoonRequestEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("itemId")]
    public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("itemName")]
    public string ItemName { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int? Year { get; set; }

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("userId")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("userName")]
    public string UserName { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("decidedBy")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? DecidedBy { get; set; }

    [JsonPropertyName("decidedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? DecidedAt { get; set; }

    [JsonPropertyName("deleteAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? DeleteAt { get; set; }

    [JsonPropertyName("adminNote")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? AdminNote { get; set; }

    [JsonPropertyName("result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Result { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Error { get; set; }

    internal static LeavingSoonRequestEntry From(LeavingSoonDeleteRequest request) => new LeavingSoonRequestEntry
    {
        Id = request.Id,
        ItemId = request.ItemId,
        ItemName = request.ItemName,
        Year = request.Year,
        Type = request.Type,
        UserId = request.UserId,
        UserName = request.UserName,
        Reason = request.Reason,
        CreatedAt = LeavingSoonClock.Format(request.CreatedAt),
        Status = request.Status,
        DecidedBy = request.DecidedBy,
        DecidedAt = request.DecidedAt is { } decided ? LeavingSoonClock.Format(decided) : null,
        DeleteAt = request.DeleteAt is { } at ? LeavingSoonClock.Format(at) : null,
        AdminNote = request.AdminNote,
        Result = request.Result,
        Error = request.Error
    };
}

/// <summary>The admin's queue.</summary>
public class LeavingSoonRequestList
{
    [JsonPropertyName("success")]
    public bool Success { get; set; } = true;

    [JsonPropertyName("requests")]
    public List<LeavingSoonRequestEntry> Requests { get; set; } = new List<LeavingSoonRequestEntry>();

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Error { get; set; }
}

/// <summary>The answer to an admin's approve, reject or cancel.</summary>
public class LeavingSoonAdminActionResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Error { get; set; }

    [JsonPropertyName("request")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public LeavingSoonRequestEntry? Request { get; set; }
}

/// <summary>The body of a deletion request.</summary>
public class LeavingSoonRequestBody
{
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

/// <summary>The body of an approval. An empty date means the countdown length from now.</summary>
public class LeavingSoonApproveBody
{
    [JsonPropertyName("deleteAt")]
    public string? DeleteAt { get; set; }
}

/// <summary>The body of a rejection.</summary>
public class LeavingSoonRejectBody
{
    [JsonPropertyName("note")]
    public string? Note { get; set; }
}

/// <summary>Reads the small JSON bodies of the Leaving Soon routes the same way on both servers.</summary>
public static class LeavingSoonBody
{
    /// <summary>The cap on a body. A reason is at most 1,000 characters, which JSON spells in 12 bytes each at worst.</summary>
    public const int MaxBytes = 16 * 1024;

    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Reads a body in chunks and stops at <see cref="MaxBytes"/>, so a large one is never held.
    /// Null when it is larger. Reads asynchronously, since Emby's request stream forbids synchronous reads.
    /// </summary>
    public static async Task<byte[]?> ReadCappedAsync(Stream? stream, CancellationToken cancellationToken = default)
    {
        if (stream == null)
        {
            return Array.Empty<byte>();
        }

        using var buffered = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffered.Length + read > MaxBytes)
            {
                return null;
            }

            buffered.Write(chunk, 0, read);
        }

        return buffered.ToArray();
    }

    /// <summary>The body as <typeparamref name="T"/>. An empty body is an empty <typeparamref name="T"/>; false for anything that isn't a JSON object.</summary>
    public static bool TryParse<T>(byte[] body, out T value)
        where T : class, new()
    {
        value = new T();
        if (body.Length == 0)
        {
            return true;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<T>(body, Options);
            if (parsed == null)
            {
                return false;
            }

            value = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A date an admin picked, as UTC. Without an offset it counts as UTC.</summary>
    public static bool TryParseDate(string? text, out DateTime utc)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            utc = parsed.UtcDateTime;
            return true;
        }

        utc = default;
        return false;
    }
}
