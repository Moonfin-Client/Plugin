using System;
using System.Collections.Generic;
using System.Linq;

namespace Moonfin.Reclaimerr;

/// <summary>The Reclaimerr connection an admin configured, already checked for usable values.</summary>
public sealed class ReclaimerrSettings
{
    private ReclaimerrSettings(
        string baseUrl,
        string token,
        int cacheMinutes,
        bool includeCandidates,
        bool adminsOnly)
    {
        BaseUrl = baseUrl;
        Token = token;
        CacheMinutes = cacheMinutes;
        IncludeCandidates = includeCandidates;
        AdminsOnly = adminsOnly;
    }

    public string BaseUrl { get; }

    public string Token { get; }

    public int CacheMinutes { get; }

    public bool IncludeCandidates { get; }

    public bool AdminsOnly { get; }

    internal string Signature =>
        BaseUrl + "\n" + Token + "\n" + (IncludeCandidates ? "1" : "0");

    /// <summary>Null unless Reclaimerr is enabled and both the address and token are usable.</summary>
    public static ReclaimerrSettings? From(
        bool enabled,
        string? url,
        string? token,
        int cacheMinutes = 5,
        bool includeCandidates = true,
        bool adminsOnly = false)
    {
        if (!enabled)
        {
            return null;
        }

        return FromConnection(url, token, cacheMinutes, includeCandidates, adminsOnly);
    }

    /// <summary>Null unless the address and token are usable, ignoring the enabled flag (for admin test).</summary>
    public static ReclaimerrSettings? FromConnection(
        string? url,
        string? token,
        int cacheMinutes = 5,
        bool includeCandidates = true,
        bool adminsOnly = false)
    {
        var baseUrl = ReclaimerrClient.NormalizeBaseUrl(url);
        var normalizedToken = ReclaimerrClient.NormalizeToken(token);
        if (baseUrl == null || normalizedToken == null)
        {
            return null;
        }

        var clampedCache = cacheMinutes < 0 ? 0 : (cacheMinutes > 1440 ? 1440 : cacheMinutes);
        return new ReclaimerrSettings(baseUrl, normalizedToken, clampedCache, includeCandidates, adminsOnly);
    }
}

/// <summary>One media server item reference returned by Reclaimerr.</summary>
public sealed class ReclaimerrServerItemId : IEquatable<ReclaimerrServerItemId>
{
    public ReclaimerrServerItemId(string serverType, string itemId)
    {
        ServerType = serverType ?? string.Empty;
        ItemId = itemId ?? string.Empty;
    }

    /// <summary>Lowercase server type ("jellyfin", "emby", "plex") or empty when unspecified.</summary>
    public string ServerType { get; }

    public string ItemId { get; }

    public bool MatchesServer(string expectedServerType)
    {
        if (string.IsNullOrWhiteSpace(ItemId))
        {
            return false;
        }

        if (string.IsNullOrEmpty(ServerType))
        {
            return true;
        }

        return string.Equals(ServerType, expectedServerType, StringComparison.OrdinalIgnoreCase);
    }

    public bool Equals(ReclaimerrServerItemId? other) =>
        other != null &&
        string.Equals(ServerType, other.ServerType, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ItemId, other.ItemId, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as ReclaimerrServerItemId);

    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(ServerType) ^
        StringComparer.OrdinalIgnoreCase.GetHashCode(ItemId);
}

/// <summary>One normalized movie or series leaving soon or flagged as a cleanup candidate in Reclaimerr.</summary>
public sealed class ReclaimerrEntry
{
    public const string StatusScheduled = "scheduled";
    public const string StatusCandidate = "candidate";

    public const string MediaTypeMovie = "movie";
    public const string MediaTypeSeries = "series";

    public ReclaimerrEntry(
        string mediaType,
        string title,
        int? year,
        string status,
        string? sourceType,
        DateTimeOffset? deleteAt,
        int? daysRemaining,
        string? ruleName,
        string? reason,
        string? scope,
        long? sizeBytes,
        string? tmdbId,
        string? tvdbId,
        string? imdbId,
        IReadOnlyList<ReclaimerrServerItemId> serverItemIds)
    {
        MediaType = mediaType;
        Title = title;
        Year = year;
        Status = status;
        SourceType = sourceType;
        DeleteAt = deleteAt;
        DaysRemaining = daysRemaining;
        RuleName = ruleName;
        Reason = reason;
        Scope = scope;
        SizeBytes = sizeBytes;
        TmdbId = tmdbId;
        TvdbId = tvdbId;
        ImdbId = imdbId;
        ServerItemIds = serverItemIds ?? Array.Empty<ReclaimerrServerItemId>();
    }

    /// <summary>"movie" or "series".</summary>
    public string MediaType { get; }

    public string Title { get; }

    public int? Year { get; }

    /// <summary>"scheduled" when a deletion countdown exists, otherwise "candidate".</summary>
    public string Status { get; }

    public string? SourceType { get; }

    public DateTimeOffset? DeleteAt { get; }

    public int? DaysRemaining { get; }

    public string? RuleName { get; }

    public string? Reason { get; }

    public string? Scope { get; }

    public long? SizeBytes { get; }

    public string? TmdbId { get; }

    public string? TvdbId { get; }

    public string? ImdbId { get; }

    public IReadOnlyList<ReclaimerrServerItemId> ServerItemIds { get; }

    public bool IsScheduled => string.Equals(Status, StatusScheduled, StringComparison.OrdinalIgnoreCase);

    public IEnumerable<string> ItemIdsForServer(string serverType) =>
        ServerItemIds.Where(s => s.MatchesServer(serverType)).Select(s => s.ItemId);
}

/// <summary>Result of testing the admin-configured Reclaimerr connection.</summary>
public sealed class ReclaimerrCheckResult
{
    public ReclaimerrCheckResult(bool ok, string? version = null, int? itemCount = null, string? error = null)
    {
        Ok = ok;
        Version = version;
        ItemCount = itemCount;
        Error = error;
    }

    public bool Ok { get; }

    public string? Version { get; }

    public int? ItemCount { get; }

    public string? Error { get; }
}

/// <summary>Shared access checks for Reclaimerr endpoints.</summary>
public static class ReclaimerrAccess
{
    public const string AdminsOnlyError = "Reclaimerr is restricted to server administrators";

    public static string? Refusal(bool adminsOnly, bool isAdmin) =>
        adminsOnly && !isAdmin ? AdminsOnlyError : null;
}
