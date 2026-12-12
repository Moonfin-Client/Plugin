using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Reclaimerr;

/// <summary>
/// Talks to one Reclaimerr server's external API with a scoped bearer token. Nothing is retried,
/// so a protection is never sent twice after an answer that got lost.
/// </summary>
public sealed class ReclaimerrClient
{
    public const string HttpClientName = "MoonfinReclaimerr";
    public const int PageSize = 200;

    // Guards a runaway listing: 10,000 entries.
    public const int MaxPages = 50;

    public const int MaxResponseBytes = 4 * 1024 * 1024;

    public const int MaxReasonLength = 1000;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions BodyOptions = new JsonSerializerOptions
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly ReclaimerrSettings _settings;

    public ReclaimerrClient(HttpClient http, ReclaimerrSettings settings)
    {
        _http = http;
        _settings = settings;
    }

    /// <summary>The handler every host gives the client, so the token never follows a redirect.</summary>
    public static HttpClientHandler CreateHandler() => new HttpClientHandler { AllowAutoRedirect = false };

    /// <summary>
    /// The leaving-soon feed, with the item ids of the <paramref name="service"/> media server
    /// ("jellyfin" or "emby"). Entries with none are left out.
    /// </summary>
    public Task<List<ReclaimerrEntry>> GetLeavingSoonAsync(string service, CancellationToken cancellationToken) =>
        GetPagesAsync("/api/v1/leaving-soon", string.Empty, element => ParseEntry(element, service), cancellationToken);

    /// <summary>What is protected right now.</summary>
    public Task<List<ReclaimerrTarget>> GetProtectionsAsync(CancellationToken cancellationToken) =>
        GetPagesAsync("/api/v1/protections", "active_only=true&", ParseProtection, cancellationToken);

    /// <summary>
    /// Protects a target until <paramref name="expiresAtUtc"/>. This is the protections endpoint
    /// because the candidate "protect" action takes no expiry and protects forever.
    /// </summary>
    public Task ProtectAsync(ReclaimerrTarget target, DateTime expiresAtUtc, string reason, CancellationToken cancellationToken)
    {
        // Reclaimerr refuses a version on a series and a season or episode on a movie.
        var movie = target.MediaType == "movie";
        return PostAsync(
            "/api/v1/protections",
            new
            {
                media_type = target.MediaType,
                media_id = target.MediaId,
                movie_version_id = movie ? target.MovieVersionId : null,
                season_id = movie ? null : target.SeasonId,
                episode_id = movie ? null : target.EpisodeId,
                reason,
                expires_at = expiresAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            },
            cancellationToken);
    }

    /// <summary>
    /// Files a pending delete request in the name of the user linked to a media server account.
    /// The title is named by the server's own item id, since two titles can share a TMDB id.
    /// </summary>
    /// <param name="mediaType">"movie" or "series".</param>
    /// <param name="itemId">As <see cref="ReclaimerrItemId"/> spells it.</param>
    /// <param name="service">Reclaimerr's name for the media server, "jellyfin" or "emby".</param>
    public Task RequestDeleteAsync(string mediaType, string itemId, string service, Guid userId, string? reason, CancellationToken cancellationToken) =>
        PostAsync(
            "/api/v1/delete-requests",
            new
            {
                media_type = mediaType,
                source_item_id = itemId,
                requester = new { source_service = service, source_user_id = userId.ToString("N") },
                reason = string.IsNullOrWhiteSpace(reason) ? null : reason!.Trim(),
            },
            cancellationToken);

    /// <summary>
    /// Every item and user, in <paramref name="service"/>'s spelling, with a pending delete
    /// request. This needs the delete_requests:read scope; without it Reclaimerr answers 403.
    /// </summary>
    public async Task<HashSet<(string ItemId, Guid UserId)>> GetPendingDeleteRequestsAsync(string service, CancellationToken cancellationToken)
    {
        var pending = await GetPagesAsync("/api/v1/delete-requests", "status=pending&", element => ParsePendingRequest(element, service), cancellationToken).ConfigureAwait(false);
        return new HashSet<(string ItemId, Guid UserId)>(pending.SelectMany(request => request));
    }

    private async Task PostAsync<T>(string path, T body, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Post, path);
        request.Content = new StringContent(JsonSerializer.Serialize(body, BodyOptions), Encoding.UTF8, "application/json");
        await SendAsync(request, path, readBody: false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<T>> GetPagesAsync<T>(string path, string query, Func<JsonElement, T?> parse, CancellationToken cancellationToken)
        where T : class
    {
        var found = new List<T>();
        for (var page = 1; page <= MaxPages; page++)
        {
            using var request = NewRequest(HttpMethod.Get, $"{path}?{query}page={page}&per_page={PageSize}");
            var bytes = await SendAsync(request, path, readBody: true, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                throw new ReclaimerrException(null, path, "answered with something other than a list");
            }

            foreach (var element in items.EnumerateArray())
            {
                var parsed = element.ValueKind == JsonValueKind.Object ? parse(element) : null;
                if (parsed != null)
                {
                    found.Add(parsed);
                }
            }

            var totalPages = Int(root, "total_pages");
            var count = items.GetArrayLength();
            if (count == 0 || (totalPages.HasValue ? page >= totalPages.Value : count < PageSize))
            {
                break;
            }
        }

        return found;
    }

    private async Task<byte[]> SendAsync(HttpRequestMessage request, string path, bool readBody, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);

            // A redirect counts as a failure too.
            if (!response.IsSuccessStatusCode)
            {
                throw new ReclaimerrException((int)response.StatusCode, path, "answered " + (int)response.StatusCode);
            }

            if (!readBody)
            {
                return Array.Empty<byte>();
            }

            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                {
                    throw new ReclaimerrException(null, path, "sent too large an answer");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ReclaimerrException(null, path, "did not answer in time");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
        {
            throw new ReclaimerrException(null, path, "could not be reached", ex);
        }
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string pathAndQuery)
    {
        var request = new HttpRequestMessage(method, _settings.BaseUrl + pathAndQuery);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);
        request.Headers.Accept.ParseAdd("application/json");
        return request;
    }

    private static ReclaimerrEntry? ParseEntry(JsonElement element, string service)
    {
        var target = ParseTarget(element);
        if (target == null ||
            !DateTimeOffset.TryParse(Text(element, "delete_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var leavingAt))
        {
            return null;
        }

        var ids = ItemIds(element, service);
        return ids.Count == 0 ? null : new ReclaimerrEntry(target, Text(element, "source"), Int(element, "candidate_id"), leavingAt.UtcDateTime, ids);
    }

    private static List<(string ItemId, Guid UserId)> ParsePendingRequest(JsonElement element, string service)
    {
        var users = Objects(element, "requested_by_media_identities", service)
            .Select(identity => Guid.TryParse(Text(identity, "source_user_id"), out var id) ? id : (Guid?)null)
            .OfType<Guid>()
            .ToList();
        return ItemIds(element, service).SelectMany(item => users.Select(user => (item, user))).ToList();
    }

    /// <summary>The ids of one media server's items an entry names, each once.</summary>
    private static List<string> ItemIds(JsonElement element, string service) =>
        Objects(element, "media_server_items", service)
            .Select(item => ReclaimerrItemId.Normalize(service, Text(item, "source_item_id")))
            .OfType<string>()
            .Distinct()
            .ToList();

    /// <summary>The objects of a list property that belong to one media server.</summary>
    private static IEnumerable<JsonElement> Objects(JsonElement element, string list, string service)
    {
        if (!element.TryGetProperty(list, out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object &&
                string.Equals(Text(entry, "source_service"), service, StringComparison.OrdinalIgnoreCase))
            {
                yield return entry;
            }
        }
    }

    private static ReclaimerrTarget? ParseProtection(JsonElement element) =>
        element.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.False
            ? null
            : ParseTarget(element);

    private static ReclaimerrTarget? ParseTarget(JsonElement element)
    {
        var mediaType = Text(element, "media_type");
        var mediaId = Int(element, "media_id");
        return (mediaType != "movie" && mediaType != "series") || !mediaId.HasValue
            ? null
            : new ReclaimerrTarget(mediaType, mediaId.Value, Int(element, "movie_version_id"), Int(element, "season_id"), Int(element, "episode_id"));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : (int?)null;
}

/// <summary>A failed Reclaimerr call. The message names the path and status, never the token.</summary>
public sealed class ReclaimerrException : Exception
{
    public ReclaimerrException(int? statusCode, string path, string problem, Exception? inner = null)
        : base("Reclaimerr " + problem + " (" + path + ")", inner)
    {
        StatusCode = statusCode;
    }

    public int? StatusCode { get; }
}
