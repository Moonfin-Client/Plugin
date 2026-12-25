using System.Globalization;
using System.Text.Json.Serialization;

namespace Moonfin.LeavingSoon;

/// <summary>
/// The admin's Leaving Soon settings, clamped. Null from <see cref="From"/> when the feature is off.
/// </summary>
public sealed class LeavingSoonSettings
{
    public const int DefaultInactiveDays = 90;
    public const int MinInactiveDays = 1;
    public const int MaxInactiveDays = 3650;
    public const int DefaultGraceDays = 14;
    public const int MinGraceDays = 1;
    public const int MaxGraceDays = 365;

    private readonly HashSet<string>? _libraries;

    private LeavingSoonSettings(int inactiveDays, int graceDays, bool keepAdminsOnly, HashSet<string>? libraries)
    {
        InactiveDays = inactiveDays;
        GraceDays = graceDays;
        KeepAdminsOnly = keepAdminsOnly;
        _libraries = libraries;
    }

    /// <summary>Days a title has had no add, play or Keep before its countdown starts, counted from when Moonbase first saw it at the earliest.</summary>
    public int InactiveDays { get; }

    /// <summary>How long the countdown runs.</summary>
    public int GraceDays { get; }

    public bool KeepAdminsOnly { get; }

    /// <summary>The libraries the row covers, in the server's library id spelling, or null for every library.</summary>
    public IReadOnlyCollection<string>? LibraryIds => _libraries;

    /// <summary>A library id no library has, so a pick that matches nothing covers nothing.</summary>
    public const string NoLibrary = "none";

    /// <summary>
    /// The libraries to pass to <see cref="From"/>: the ones that were found among what the admin
    /// <paramref name="picked"/>. When something was picked and none of it is found, a library
    /// that no title is in, so a stale pick never widens to every library. Nothing picked stays empty.
    /// </summary>
    public static IReadOnlyCollection<string> ResolvedLibraries(IEnumerable<string>? picked, IEnumerable<string> resolved)
    {
        var found = resolved.Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
        return found.Count == 0 && (picked ?? Enumerable.Empty<string>()).Any(id => !string.IsNullOrWhiteSpace(id))
            ? new[] { NoLibrary }
            : found;
    }

    /// <param name="libraryIds">Already in the spelling the server's scan writes on each title.</param>
    public static LeavingSoonSettings? From(bool enabled, int inactiveDays, int graceDays, bool keepAdminsOnly, IEnumerable<string>? libraryIds)
    {
        if (!enabled)
        {
            return null;
        }

        var libraries = new HashSet<string>(
            (libraryIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.OrdinalIgnoreCase);
        return new LeavingSoonSettings(
            Math.Clamp(inactiveDays, MinInactiveDays, MaxInactiveDays),
            Math.Clamp(graceDays, MinGraceDays, MaxGraceDays),
            keepAdminsOnly,
            libraries.Count == 0 ? null : libraries);
    }

    /// <summary>Whether a title in these libraries is covered.</summary>
    public bool Covers(IReadOnlyCollection<string>? titleLibraries) =>
        _libraries == null || (titleLibraries != null && titleLibraries.Any(_libraries.Contains));
}

/// <summary>
/// One movie or series as the last scan saw it. A series counts as one title: its newest episode
/// counts as its add, and a play of any episode as its play.
/// </summary>
/// <remarks>
/// A server's add date is often a file's old date, so a library that held a title for years would
/// list it the day the feature went on. <see cref="Seen"/> is when this plugin first saw the title,
/// which counts as an add as well.
/// </remarks>
public sealed class LeavingSoonTitle
{
    /// <summary>The server's own key for the item: Jellyfin's GUID without dashes, Emby's item number.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("added")]
    public DateTime Added { get; set; }

    /// <summary>
    /// When a scan first saw the title, kept from scan to scan. A scan leaves it null and the
    /// tracker fills it in.
    /// </summary>
    [JsonPropertyName("seen")]
    public DateTime? Seen { get; set; }

    /// <summary>The newest play by any user, or null when nobody played it.</summary>
    [JsonPropertyName("lastPlayed")]
    public DateTime? LastPlayed { get; set; }

    /// <summary>The libraries holding it, in the same spelling as <see cref="LeavingSoonSettings.LibraryIds"/>.</summary>
    [JsonPropertyName("libraries")]
    public List<string> Libraries { get; set; } = new List<string>();
}

/// <summary>What the last scan found, saved so a restart doesn't need a new one.</summary>
public sealed class LeavingSoonSnapshot
{
    [JsonPropertyName("scannedAt")]
    public DateTime ScannedAt { get; set; }

    [JsonPropertyName("titles")]
    public List<LeavingSoonTitle> Titles { get; set; } = new List<LeavingSoonTitle>();
}

/// <summary>The calling user, as each server's plugin knows them from the auth context.</summary>
/// <param name="Visible">
/// The items among the keys given that this user can see, given their libraries, parental rating
/// and blocked tags, keyed by the key asked for. Never called with an empty list.
/// </param>
/// <param name="Libraries">
/// The libraries this user can open, in the spelling the scan writes on each title. Titles in
/// other libraries are dropped before any item query, and can be neither answered nor kept. Null,
/// or an answer of null, when the server can't tell: that user sees and keeps nothing.
/// </param>
/// <param name="UserId">The user's id, in one spelling per server, which keeps their deletion requests apart from other users'.</param>
/// <param name="UserName">The name the admin's queue shows next to a request.</param>
public sealed record LeavingSoonViewer(
    bool IsAdmin,
    Func<IReadOnlyList<string>, IReadOnlyDictionary<string, LeavingSoonVisibleItem>> Visible,
    Func<IReadOnlyCollection<string>?>? Libraries = null,
    string UserId = "",
    string UserName = "");

/// <summary>An item the viewer can see: the id its card carries, and a builder for the card.</summary>
public sealed record LeavingSoonVisibleItem(string ClientId, Func<object> Card);

/// <summary>
/// The Leaving Soon Home row for one user: the same card DTO the other row endpoints return, and
/// when each title leaves, soonest first.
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
    /// <summary>The id exactly as the item's card writes it on this server.</summary>
    [JsonPropertyName("itemId")]
    public string ItemId { get; set; } = string.Empty;

    /// <summary>UTC, in <see cref="LeavingSoonClock.Format"/>'s spelling.</summary>
    [JsonPropertyName("leavingAt")]
    public string LeavingAt { get; set; } = string.Empty;

    [JsonPropertyName("canKeep")]
    public bool CanKeep { get; set; }
}

// The nullable members are written as null on purpose: Jellyfin's API leaves nulls out by default
// and Emby's MoonfinJson does too, so without this the two would answer differently.
public class LeavingSoonItemResponse
{
    [JsonPropertyName("leaving")]
    public bool Leaving { get; set; }

    [JsonPropertyName("leavingAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? LeavingAt { get; set; }

    [JsonPropertyName("canKeep")]
    public bool CanKeep { get; set; }

    /// <summary>Whether the user may ask for this title to be deleted: requests are on, and they have none open for it.</summary>
    [JsonPropertyName("canRequestDelete")]
    public bool CanRequestDelete { get; set; }

    /// <summary>The user's own request for this title, once they made one.</summary>
    [JsonPropertyName("requestState")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public LeavingSoonRequestState? RequestState { get; set; }
}

/// <summary>The answer to Keep.</summary>
public class LeavingSoonKeepResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    /// <summary>When the title's countdown could start again, if nobody adds to or plays it.</summary>
    [JsonPropertyName("keptUntil")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? KeptUntil { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Error { get; set; }
}

/// <summary>The countdown arithmetic, kept apart so it can be tested on its own.</summary>
public static class LeavingSoonClock
{
    // Past this, adding the longest countdown would overflow DateTime.
    private static readonly DateTime Latest = DateTime.MaxValue.AddDays(-(LeavingSoonSettings.MaxInactiveDays + LeavingSoonSettings.MaxGraceDays + 1));

    /// <summary>Where the countdown is measured from: the newest of the add, when it was first seen, the last play and the last Keep.</summary>
    public static DateTime Start(LeavingSoonTitle title, DateTime? keptAt)
    {
        var start = title.Added;
        if (title.Seen is { } seen && seen > start) start = seen;
        if (title.LastPlayed is { } played && played > start) start = played;
        if (keptAt is { } kept && kept > start) start = kept;
        return start;
    }

    /// <summary>
    /// When the title's countdown reaches zero, or null while it hasn't started. It starts once
    /// <see cref="LeavingSoonSettings.InactiveDays"/> passed since <paramref name="start"/>. Past
    /// that date the title leaves the row, but nothing is deleted.
    /// </summary>
    public static DateTime? LeavingAt(DateTime start, LeavingSoonSettings settings, DateTime now)
    {
        if (start > Latest)
        {
            return null;
        }

        var opens = start.AddDays(settings.InactiveDays);
        return now >= opens ? opens.AddDays(settings.GraceDays) : (DateTime?)null;
    }

    /// <summary>A UTC time in the ISO form both servers write, such as 2026-12-20T08:30:00Z.</summary>
    public static string Format(DateTime utc) =>
        AsUtc(utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// A server's date as UTC. Takes object because the servers type their dates differently,
    /// DateTime on Jellyfin and DateTimeOffset on Emby; null for anything else, or a date too
    /// early to be real.
    /// </summary>
    public static DateTime? Utc(object? value)
    {
        DateTime? utc = value switch
        {
            DateTimeOffset offset => offset.UtcDateTime,
            DateTime date => AsUtc(date),
            _ => null
        };

        return utc is { Year: > 1970 } ? utc : null;
    }

    private static DateTime AsUtc(DateTime date) =>
        date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc);
}
