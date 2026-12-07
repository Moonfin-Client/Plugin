using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Moonfin.Reclaimerr;

/// <summary>
/// Parses Reclaimerr JSON payloads across `/api/v1/leaving-soon`, `/api/v1/candidates`, and
/// `/api/version` / `/api/v1/system`, tolerating schema differences across Reclaimerr versions.
/// </summary>
public static class ReclaimerrParser
{
    public sealed class PageResult
    {
        public PageResult(List<ReclaimerrEntry> items, bool hasMore, int? total)
        {
            Items = items;
            HasMore = hasMore;
            Total = total;
        }

        public List<ReclaimerrEntry> Items { get; }

        public bool HasMore { get; }

        public int? Total { get; }
    }

    public static PageResult ParsePage(
        JsonElement root,
        DateTimeOffset nowUtc,
        bool defaultCandidate,
        int requestedPage,
        int requestedPageSize)
    {
        var list = ExtractItemsArray(root);
        if (list == null)
        {
            return new PageResult(new List<ReclaimerrEntry>(), false, null);
        }

        var entries = new List<ReclaimerrEntry>();
        foreach (var item in list.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var parsed = ParseEntry(item, nowUtc, defaultCandidate);
            if (parsed != null)
            {
                entries.Add(parsed);
            }
        }

        int? total = null;
        var hasMore = false;
        if (root.ValueKind == JsonValueKind.Object)
        {
            total = TryGetInt(root, "total") ?? TryGetInt(root, "total_count") ?? TryGetInt(root, "count");
            var pages = TryGetInt(root, "pages") ?? TryGetInt(root, "total_pages");
            var currentPage = TryGetInt(root, "page") ?? requestedPage;
            var explicitHasNext = TryGetBool(root, "has_next") ?? TryGetBool(root, "has_more");

            if (explicitHasNext.HasValue)
            {
                hasMore = explicitHasNext.Value;
            }
            else if (pages.HasValue)
            {
                hasMore = currentPage < pages.Value;
            }
            else if (total.HasValue && requestedPageSize > 0)
            {
                hasMore = currentPage * requestedPageSize < total.Value;
            }
            else
            {
                hasMore = list.Value.GetArrayLength() >= requestedPageSize && requestedPageSize > 0;
            }
        }

        return new PageResult(entries, hasMore, total);
    }

    public static string? ParseVersion(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.String)
        {
            var raw = root.GetString()?.Trim();
            return string.IsNullOrEmpty(raw) ? null : raw;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var direct = TryGetString(root, "version")
            ?? TryGetString(root, "app_version")
            ?? TryGetString(root, "reclaimerr_version");
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct!.Trim();
        }

        if (TryGetObject(root, "system", out var system))
        {
            return TryGetString(system, "version")?.Trim();
        }

        return null;
    }

    /// <summary>
    /// Combines Leaving Soon items and Candidates into a single deduplicated list ordered by
    /// earliest deletion deadline first, followed by unscheduled candidates alphabetically.
    /// </summary>
    public static List<ReclaimerrEntry> MergeAndSort(
        IEnumerable<ReclaimerrEntry> leavingSoon,
        IEnumerable<ReclaimerrEntry> candidates,
        DateTimeOffset nowUtc)
    {
        var merged = new List<ReclaimerrEntry>();

        foreach (var entry in leavingSoon.Concat(candidates))
        {
            if (entry == null)
            {
                continue;
            }

            var existingIndex = FindMatchingIndex(merged, entry);
            if (existingIndex < 0)
            {
                merged.Add(NormalizeDays(entry, nowUtc));
            }
            else
            {
                merged[existingIndex] = MergeEntries(merged[existingIndex], entry, nowUtc);
            }
        }

        merged.Sort(CompareEntries);
        return merged;
    }

    internal static int ComputeDaysRemaining(DateTimeOffset deleteAt, DateTimeOffset nowUtc)
    {
        var days = (deleteAt.ToUniversalTime().Date - nowUtc.ToUniversalTime().Date).Days;
        return days < 0 ? 0 : days;
    }

    private static JsonElement? ExtractItemsArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var prop in new[] { "items", "candidates", "results", "data", "leaving_soon" })
        {
            if (root.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                return arr;
            }
        }

        return null;
    }

    private static ReclaimerrEntry? ParseEntry(JsonElement item, DateTimeOffset nowUtc, bool defaultCandidate)
    {
        // Skip protected / held / completed / cancelled entries if explicitly marked as such.
        if (TryGetBool(item, "is_protected") == true ||
            TryGetBool(item, "protected") == true ||
            TryGetBool(item, "skipped") == true ||
            TryGetBool(item, "is_blocked") == true ||
            TryGetBool(item, "blocked") == true)
        {
            return null;
        }

        var rawState = TryGetString(item, "status") ?? TryGetString(item, "state");
        if (IsInactiveStatus(rawState))
        {
            return null;
        }

        // Gather nested contexts that Reclaimerr uses to hold scope / media identifiers.
        var contexts = new List<JsonElement> { item };
        foreach (var nestedName in new[] { "scope", "media", "item", "media_item", "target", "ids", "external_ids" })
        {
            if (TryGetObject(item, nestedName, out var nested))
            {
                contexts.Add(nested);
            }
        }

        var rawMediaType = FirstString(contexts, "media_type", "mediaType", "type", "item_type", "kind");
        var scopeKind = TryGetString(item, "scope") ?? FirstString(contexts, "scope_type", "scopeType", "target_type");
        var mediaType = NormalizeMediaType(rawMediaType, scopeKind);
        if (mediaType == null)
        {
            return null;
        }

        var title = FirstString(contexts, "series_title", "seriesTitle", "show_title", "title", "name") ?? string.Empty;
        var year = FirstInt(contexts, "year", "production_year", "release_year");

        var tmdbId = NormalizeNumericId(FirstId(contexts, "tmdb_id", "tmdbId", "series_tmdb_id", "seriesTmdbId"));
        var tvdbId = NormalizeNumericId(FirstId(contexts, "tvdb_id", "tvdbId", "series_tvdb_id", "seriesTvdbId"));
        var imdbId = NormalizeImdbId(FirstString(contexts, "imdb_id", "imdbId", "series_imdb_id"));

        var serverItemIds = ExtractServerItemIds(item, contexts);

        // Must have at least one identifier or title to be usable.
        if (serverItemIds.Count == 0 && tmdbId == null && tvdbId == null && imdbId == null && string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var deleteAt = FirstDate(
            contexts,
            "delete_at",
            "deleteAt",
            "scheduled_delete_at",
            "scheduledDeleteAt",
            "scheduled_for",
            "scheduledFor",
            "scheduled_date",
            "scheduledDate",
            "auto_delete_at",
            "autoDeleteAt",
            "auto_delete_eligible_at",
            "autoDeleteEligibleAt",
            "eligible_at",
            "eligibleAt",
            "expires_at",
            "expiresAt");

        var explicitDays = FirstInt(contexts, "days_remaining", "daysRemaining", "days_until_delete", "daysUntilDelete", "days_left", "daysLeft");
        int? daysRemaining = deleteAt.HasValue
            ? ComputeDaysRemaining(deleteAt.Value, nowUtc)
            : (explicitDays.HasValue ? Math.Max(0, explicitDays.Value) : (int?)null);

        var sourceType = FirstString(contexts, "source_type", "sourceType", "source", "origin");
        var status = DetermineStatus(deleteAt, daysRemaining, sourceType, rawState, defaultCandidate);

        var ruleName = FirstString(contexts, "rule_name", "ruleName", "matched_rule", "rule");
        if (ruleName == null && TryGetObject(item, "rule", out var ruleObj))
        {
            ruleName = TryGetString(ruleObj, "name") ?? TryGetString(ruleObj, "title");
        }
        if (ruleName == null && item.TryGetProperty("rules", out var rulesArr) && rulesArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in rulesArr.EnumerateArray())
            {
                if (r.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString()))
                {
                    ruleName = r.GetString()!.Trim();
                    break;
                }
                if (r.ValueKind == JsonValueKind.Object)
                {
                    var name = TryGetString(r, "name") ?? TryGetString(r, "title");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        ruleName = name!.Trim();
                        break;
                    }
                }
            }
        }

        var reason = FirstString(contexts, "reason", "description", "note");
        var sizeBytes = FirstLong(contexts, "size_bytes", "sizeBytes", "media_size_bytes", "mediaSizeBytes", "file_size_bytes");
        var scopeLabel = BuildScopeLabel(contexts, rawMediaType, scopeKind);

        return new ReclaimerrEntry(
            mediaType: mediaType,
            title: title.Trim(),
            year: year,
            status: status,
            sourceType: sourceType ?? (defaultCandidate ? "candidate" : null),
            deleteAt: deleteAt?.ToUniversalTime(),
            daysRemaining: daysRemaining,
            ruleName: ruleName,
            reason: reason,
            scope: scopeLabel,
            sizeBytes: sizeBytes,
            tmdbId: tmdbId,
            tvdbId: tvdbId,
            imdbId: imdbId,
            serverItemIds: serverItemIds);
    }

    private static string DetermineStatus(
        DateTimeOffset? deleteAt,
        int? daysRemaining,
        string? sourceType,
        string? rawState,
        bool defaultCandidate)
    {
        if (deleteAt.HasValue || daysRemaining.HasValue)
        {
            return ReclaimerrEntry.StatusScheduled;
        }

        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            var src = sourceType!.Trim().ToLowerInvariant();
            if (src.Contains("scheduled") || src.Contains("delete_request") || src.Contains("approved"))
            {
                return ReclaimerrEntry.StatusScheduled;
            }
        }

        if (!string.IsNullOrWhiteSpace(rawState))
        {
            var st = rawState!.Trim().ToLowerInvariant();
            if (st == "scheduled" || st == "pending_deletion" || st == "approved")
            {
                return ReclaimerrEntry.StatusScheduled;
            }
        }

        return defaultCandidate ? ReclaimerrEntry.StatusCandidate : ReclaimerrEntry.StatusCandidate;
    }

    private static bool IsInactiveStatus(string? rawState)
    {
        if (string.IsNullOrWhiteSpace(rawState))
        {
            return false;
        }

        switch (rawState!.Trim().ToLowerInvariant())
        {
            case "deleted":
            case "completed":
            case "cancelled":
            case "canceled":
            case "denied":
            case "rejected":
            case "protected":
            case "skipped":
            case "ignored":
                return true;
            default:
                return false;
        }
    }

    private static string? NormalizeMediaType(string? rawMediaType, string? scopeKind)
    {
        var token = (rawMediaType ?? scopeKind)?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        if (token == "movie" || token == "movies" || token == "film" || token == "movie_version")
        {
            return ReclaimerrEntry.MediaTypeMovie;
        }

        if (token == "series" || token == "show" || token == "shows" || token == "tv" ||
            token == "season" || token == "episode")
        {
            return ReclaimerrEntry.MediaTypeSeries;
        }

        return null;
    }

    private static string? BuildScopeLabel(List<JsonElement> contexts, string? rawMediaType, string? scopeKind)
    {
        var season = FirstInt(contexts, "season_number", "seasonNumber", "season");
        var episode = FirstInt(contexts, "episode_number", "episodeNumber", "episode");
        if (season.HasValue && episode.HasValue)
        {
            return string.Format(CultureInfo.InvariantCulture, "S{0:D2}E{1:D2}", season.Value, episode.Value);
        }

        if (season.HasValue)
        {
            return string.Format(CultureInfo.InvariantCulture, "S{0:D2}", season.Value);
        }

        var token = (scopeKind ?? rawMediaType)?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(token) ? null : token;
    }

    private static List<ReclaimerrServerItemId> ExtractServerItemIds(JsonElement root, List<JsonElement> contexts)
    {
        var results = new List<ReclaimerrServerItemId>();
        var seen = new HashSet<ReclaimerrServerItemId>();

        void Add(string serverType, string? rawId)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                return;
            }

            var cleaned = rawId!.Trim();
            var detectedType = serverType;

            // Handle URI-prefixed IDs such as "plex://12345", "jellyfin://abc", "emby://123"
            var schemeIdx = cleaned.IndexOf("://", StringComparison.Ordinal);
            if (schemeIdx > 0)
            {
                var scheme = cleaned.Substring(0, schemeIdx).ToLowerInvariant();
                var rest = cleaned.Substring(schemeIdx + 3).Trim();
                if (scheme == "plex" || scheme == "jellyfin" || scheme == "emby")
                {
                    if (string.IsNullOrEmpty(detectedType))
                    {
                        detectedType = scheme;
                    }
                    cleaned = rest;
                }
            }

            if (string.IsNullOrEmpty(cleaned))
            {
                return;
            }

            var entry = new ReclaimerrServerItemId(detectedType.ToLowerInvariant(), cleaned);
            if (seen.Add(entry))
            {
                results.Add(entry);
            }
        }

        foreach (var ctx in contexts)
        {
            var serverType = TryGetString(ctx, "server_type")
                ?? TryGetString(ctx, "serverType")
                ?? TryGetString(ctx, "media_server_type")
                ?? TryGetString(ctx, "provider")
                ?? string.Empty;

            // Prefer series-level ID when the candidate is a season or episode so Moonfin opens the Series card.
            Add(serverType, TryGetId(ctx, "series_media_server_item_id") ?? TryGetId(ctx, "series_server_item_id"));
            Add("jellyfin", TryGetId(ctx, "jellyfin_item_id") ?? TryGetId(ctx, "jellyfinId") ?? TryGetId(ctx, "jellyfin_id"));
            Add("emby", TryGetId(ctx, "emby_item_id") ?? TryGetId(ctx, "embyId") ?? TryGetId(ctx, "emby_id"));
            Add("plex", TryGetId(ctx, "plex_rating_key") ?? TryGetId(ctx, "rating_key") ?? TryGetId(ctx, "plex_id"));

            var genericId = TryGetId(ctx, "media_server_item_id")
                ?? TryGetId(ctx, "mediaServerItemId")
                ?? TryGetId(ctx, "server_item_id")
                ?? TryGetId(ctx, "serverItemId")
                ?? TryGetId(ctx, "provider_item_id");
            Add(serverType, genericId);
        }

        // Also inspect arrays of per-server item references (e.g. `media_server_items`, `media_servers`, `targets`).
        foreach (var arrName in new[] { "media_server_items", "mediaServerItems", "server_items", "targets" })
        {
            if (!root.TryGetProperty(arrName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var elem in arr.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var st = TryGetString(elem, "server_type")
                    ?? TryGetString(elem, "serverType")
                    ?? TryGetString(elem, "type")
                    ?? string.Empty;
                var id = TryGetId(elem, "series_item_id")
                    ?? TryGetId(elem, "media_server_item_id")
                    ?? TryGetId(elem, "item_id")
                    ?? TryGetId(elem, "itemId")
                    ?? TryGetId(elem, "rating_key");
                Add(st, id);
            }
        }

        return results;
    }

    private static int FindMatchingIndex(List<ReclaimerrEntry> list, ReclaimerrEntry candidate)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (IsSameMedia(list[i], candidate))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsSameMedia(ReclaimerrEntry a, ReclaimerrEntry b)
    {
        if (!string.Equals(a.MediaType, b.MediaType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (a.TmdbId != null && b.TmdbId != null)
        {
            return string.Equals(a.TmdbId, b.TmdbId, StringComparison.OrdinalIgnoreCase);
        }

        if (a.TvdbId != null && b.TvdbId != null)
        {
            return string.Equals(a.TvdbId, b.TvdbId, StringComparison.OrdinalIgnoreCase);
        }

        if (a.ImdbId != null && b.ImdbId != null)
        {
            return string.Equals(a.ImdbId, b.ImdbId, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var idA in a.ServerItemIds)
        {
            if (b.ServerItemIds.Contains(idA))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(a.Title) && !string.IsNullOrWhiteSpace(b.Title) &&
            string.Equals(a.Title, b.Title, StringComparison.OrdinalIgnoreCase) &&
            (!a.Year.HasValue || !b.Year.HasValue || a.Year == b.Year))
        {
            return true;
        }

        return false;
    }

    private static ReclaimerrEntry NormalizeDays(ReclaimerrEntry entry, DateTimeOffset nowUtc)
    {
        if (!entry.DeleteAt.HasValue)
        {
            return entry;
        }

        var days = ComputeDaysRemaining(entry.DeleteAt.Value, nowUtc);
        if (entry.DaysRemaining == days && entry.IsScheduled)
        {
            return entry;
        }

        return new ReclaimerrEntry(
            entry.MediaType,
            entry.Title,
            entry.Year,
            ReclaimerrEntry.StatusScheduled,
            entry.SourceType,
            entry.DeleteAt,
            days,
            entry.RuleName,
            entry.Reason,
            entry.Scope,
            entry.SizeBytes,
            entry.TmdbId,
            entry.TvdbId,
            entry.ImdbId,
            entry.ServerItemIds);
    }

    private static ReclaimerrEntry MergeEntries(ReclaimerrEntry a, ReclaimerrEntry b, DateTimeOffset nowUtc)
    {
        DateTimeOffset? earliestDeleteAt;
        if (a.DeleteAt.HasValue && b.DeleteAt.HasValue)
        {
            earliestDeleteAt = a.DeleteAt.Value <= b.DeleteAt.Value ? a.DeleteAt : b.DeleteAt;
        }
        else
        {
            earliestDeleteAt = a.DeleteAt ?? b.DeleteAt;
        }

        int? daysRemaining;
        if (earliestDeleteAt.HasValue)
        {
            daysRemaining = ComputeDaysRemaining(earliestDeleteAt.Value, nowUtc);
        }
        else if (a.DaysRemaining.HasValue && b.DaysRemaining.HasValue)
        {
            daysRemaining = Math.Min(a.DaysRemaining.Value, b.DaysRemaining.Value);
        }
        else
        {
            daysRemaining = a.DaysRemaining ?? b.DaysRemaining;
        }

        var status = earliestDeleteAt.HasValue || daysRemaining.HasValue || a.IsScheduled || b.IsScheduled
            ? ReclaimerrEntry.StatusScheduled
            : ReclaimerrEntry.StatusCandidate;

        var combinedIds = new List<ReclaimerrServerItemId>(a.ServerItemIds);
        foreach (var id in b.ServerItemIds)
        {
            if (!combinedIds.Contains(id))
            {
                combinedIds.Add(id);
            }
        }

        // Prefer metadata from whichever entry has the earlier deadline.
        var primary = b.DeleteAt.HasValue && (!a.DeleteAt.HasValue || b.DeleteAt.Value < a.DeleteAt.Value) ? b : a;
        var secondary = ReferenceEquals(primary, a) ? b : a;

        long? sizeBytes = primary.SizeBytes ?? secondary.SizeBytes;
        if (primary.SizeBytes.HasValue && secondary.SizeBytes.HasValue)
        {
            sizeBytes = Math.Max(primary.SizeBytes.Value, secondary.SizeBytes.Value);
        }

        return new ReclaimerrEntry(
            mediaType: primary.MediaType,
            title: !string.IsNullOrWhiteSpace(primary.Title) ? primary.Title : secondary.Title,
            year: primary.Year ?? secondary.Year,
            status: status,
            sourceType: primary.SourceType ?? secondary.SourceType,
            deleteAt: earliestDeleteAt,
            daysRemaining: daysRemaining,
            ruleName: primary.RuleName ?? secondary.RuleName,
            reason: primary.Reason ?? secondary.Reason,
            scope: primary.Scope ?? secondary.Scope,
            sizeBytes: sizeBytes,
            tmdbId: primary.TmdbId ?? secondary.TmdbId,
            tvdbId: primary.TvdbId ?? secondary.TvdbId,
            imdbId: primary.ImdbId ?? secondary.ImdbId,
            serverItemIds: combinedIds);
    }

    private static int CompareEntries(ReclaimerrEntry a, ReclaimerrEntry b)
    {
        var aHasCountdown = a.DeleteAt.HasValue || a.DaysRemaining.HasValue;
        var bHasCountdown = b.DeleteAt.HasValue || b.DaysRemaining.HasValue;
        if (aHasCountdown != bHasCountdown)
        {
            return aHasCountdown ? -1 : 1;
        }

        if (a.DeleteAt.HasValue && b.DeleteAt.HasValue)
        {
            var cmp = a.DeleteAt.Value.CompareTo(b.DeleteAt.Value);
            if (cmp != 0)
            {
                return cmp;
            }
        }
        else if (a.DaysRemaining.HasValue && b.DaysRemaining.HasValue)
        {
            var cmp = a.DaysRemaining.Value.CompareTo(b.DaysRemaining.Value);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        if (a.IsScheduled != b.IsScheduled)
        {
            return a.IsScheduled ? -1 : 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
    }

    private static bool TryGetObject(JsonElement element, string name, out JsonElement obj)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Object)
        {
            obj = value;
            return true;
        }

        obj = default;
        return false;
    }

    private static string? TryGetString(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            var str = value.GetString();
            return string.IsNullOrWhiteSpace(str) ? null : str!.Trim();
        }

        return null;
    }

    private static string? TryGetId(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var str = value.GetString();
            return string.IsNullOrWhiteSpace(str) ? null : str!.Trim();
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var num) && num > 0)
        {
            return num.ToString(CultureInfo.InvariantCulture);
        }

        return null;
    }

    private static int? TryGetInt(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var num))
        {
            return num;
        }

        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static long? TryGetLong(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var num) && num >= 0)
        {
            return num;
        }

        if (value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= 0)
        {
            return parsed;
        }

        return null;
    }

    private static bool? TryGetBool(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        if (value.ValueKind == JsonValueKind.False)
        {
            return false;
        }

        return null;
    }

    private static DateTimeOffset? TryGetDate(JsonElement element, string name)
    {
        var raw = TryGetString(element, name);
        if (raw == null)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dto))
        {
            return dto;
        }

        return null;
    }

    private static string? FirstString(List<JsonElement> contexts, params string[] names)
    {
        foreach (var ctx in contexts)
        {
            foreach (var name in names)
            {
                var value = TryGetString(ctx, name);
                if (value != null)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string? FirstId(List<JsonElement> contexts, params string[] names)
    {
        foreach (var ctx in contexts)
        {
            foreach (var name in names)
            {
                var value = TryGetId(ctx, name);
                if (value != null)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static int? FirstInt(List<JsonElement> contexts, params string[] names)
    {
        foreach (var ctx in contexts)
        {
            foreach (var name in names)
            {
                var value = TryGetInt(ctx, name);
                if (value.HasValue)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static long? FirstLong(List<JsonElement> contexts, params string[] names)
    {
        foreach (var ctx in contexts)
        {
            foreach (var name in names)
            {
                var value = TryGetLong(ctx, name);
                if (value.HasValue)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static DateTimeOffset? FirstDate(List<JsonElement> contexts, params string[] names)
    {
        foreach (var ctx in contexts)
        {
            foreach (var name in names)
            {
                var value = TryGetDate(ctx, name);
                if (value.HasValue)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string? NormalizeNumericId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw!.Trim();
        return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) && num > 0
            ? num.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    private static string? NormalizeImdbId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw!.Trim();
        return trimmed.StartsWith("tt", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 2
            ? trimmed.ToLowerInvariant()
            : null;
    }
}
