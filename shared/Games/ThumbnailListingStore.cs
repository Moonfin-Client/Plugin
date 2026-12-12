using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Moonfin.Games;

internal enum ListingState
{
    /// <summary>No listing is held yet (fetch pending or failed, nothing stored).</summary>
    Unavailable,
    Available,
    /// <summary>The provider has no listing for this folder (HTTP 404), or it kept failing to load.</summary>
    Absent,
}

internal readonly record struct ListingSnapshot(ListingState State, ThumbnailListing? Listing, bool IsRefreshPending = false);

/// <summary>The sorted, de-duplicated art names of one provider folder.</summary>
internal sealed class ThumbnailListing
{
    private readonly HashSet<string> _names;
    private readonly Dictionary<string, List<string>> _byKey = new(StringComparer.Ordinal);

    internal ThumbnailListing(IEnumerable<string> names)
    {
        Names = names.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        _names = new HashSet<string>(Names, StringComparer.Ordinal);
        foreach (var name in Names)
        {
            if (TryAliasKey(name, out var key))
            {
                if (!_byKey.TryGetValue(key, out var list))
                {
                    _byKey[key] = list = new List<string>(1);
                }

                list.Add(name);
            }
        }
    }

    internal IReadOnlyList<string> Names { get; }

    internal string JoinedNames => string.Join('\n', Names);

    internal string Digest => GamesCompat.LowerHex(GamesCompat.Sha256(Encoding.UTF8.GetBytes(JoinedNames)));

    internal bool Contains(string name) => _names.Contains(name);

    /// <summary>
    /// The one listed spelling of the same title and trailing groups as <paramref name="sanitizedName"/>,
    /// or null when the name is already listed or zero or several spellings share its key.
    /// </summary>
    internal string? FindAlias(string sanitizedName)
    {
        if (_names.Contains(sanitizedName) || !TryAliasKey(sanitizedName, out var key))
        {
            return null;
        }

        return _byKey.TryGetValue(key, out var matches) && matches.Count == 1 ? matches[0] : null;
    }

    private static bool TryAliasKey(string name, out string key)
    {
        try
        {
            var title = RdbIdentity.TitleKey(name);
            key = title + "|" + RdbIdentity.TrailingGroupText(name);
            return title.Length > 0;
        }
        catch (ArgumentException)
        {
            key = string.Empty;
            return false;
        }
    }
}

/// <summary>
/// Holds the provider's art listing per (platform, folder). Reads never wait on the network: the
/// first need starts one background fetch, and a stored copy serves until it succeeds.
/// </summary>
internal sealed class ThumbnailListingStore
{
    private const long MaxListingBytes = 32L * 1024 * 1024;

    // After this many failed fetches in a row a listing stops holding games back from Missing.
    // Fetching still retries on the backoff, so a provider that recovers is picked up later.
    private const int MaxPendingFetchFailures = 3;

    // GitHub's reset is never more than an hour away, so a later one isn't trusted.
    private static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;
    private readonly Func<string?> _dataFolder;
    private readonly ConcurrentDictionary<(string Platform, string Folder), Entry> _entries = new();

    internal TimeSpan FetchRetryBackoffForTests { get; set; } = TimeSpan.FromMinutes(5);

    internal ThumbnailListingStore(IHttpClientFactory httpClientFactory, ILogger logger, Func<string?> dataFolder)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _dataFolder = dataFolder;
    }

    internal ListingSnapshot Get(string platform, GameThumbService.ThumbKind kind)
    {
        var folder = GameArtworkStore.FolderFor(kind);
        var entry = _entries.GetOrAdd((platform, folder), key => new Entry(key.Platform, key.Folder, LoadStored(key.Platform, key.Folder)));
        lock (entry)
        {
            if (!entry.Succeeded && !entry.Absent && entry.InFlight == null && DateTime.UtcNow >= entry.RetryAfterUtc)
            {
                var generation = entry.Generation;
                entry.InFlight = Task.Run(() => FetchAsync(entry, kind, generation));
            }

            var gaveUp = entry.FailedFetches >= MaxPendingFetchFailures;
            return entry.Absent || (entry.Listing == null && gaveUp)
                ? new ListingSnapshot(ListingState.Absent, null)
                : entry.Listing != null
                    ? new ListingSnapshot(ListingState.Available, entry.Listing, !entry.Succeeded && !gaveUp)
                    : new ListingSnapshot(ListingState.Unavailable, null);
        }
    }

    /// <summary>Makes every listing fetch again on its next read; the held copy serves until then.</summary>
    internal void Invalidate()
    {
        foreach (var entry in _entries.Values)
        {
            lock (entry)
            {
                entry.Generation++;
                entry.Succeeded = false;
                entry.Absent = false;
                entry.FailedFetches = 0;
                entry.RetryAfterUtc = default;
            }
        }
    }

    /// <summary>Test seam: the fetch currently running for a key, if any.</summary>
    internal Task? InFlightForTests(string platform, GameThumbService.ThumbKind kind)
    {
        if (!_entries.TryGetValue((platform, GameArtworkStore.FolderFor(kind)), out var entry))
        {
            return null;
        }

        lock (entry)
        {
            return entry.InFlight;
        }
    }

    private async Task FetchAsync(Entry entry, GameThumbService.ThumbKind kind, int generation)
    {
        ThumbnailListing? fetched = null;
        var notFound = false;
        DateTime? rateLimitedUntil = null;
        try
        {
            (fetched, notFound, rateLimitedUntil) = await DownloadAsync(entry, kind).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Fetching the {Folder} listing for {Platform} failed", entry.Folder, entry.Platform);
        }

        lock (entry)
        {
            // A fetch that started before Invalidate may still update the copy but never ends or delays the refetch.
            var current = entry.Generation == generation;
            if (fetched != null)
            {
                entry.Listing = fetched;
                entry.Succeeded = current;
                entry.FailedFetches = 0;
            }
            else if (notFound && current)
            {
                entry.Listing = null;
                entry.Absent = true;
            }
            else if (current)
            {
                // GitHub allows 60 listing calls an hour without a token. Waiting that out isn't a
                // failure, so it never lets games fall through to Missing early.
                var retryAfter = DateTime.UtcNow + FetchRetryBackoffForTests;
                entry.RetryAfterUtc = rateLimitedUntil > retryAfter ? rateLimitedUntil.Value : retryAfter;
                if (rateLimitedUntil == null)
                {
                    entry.FailedFetches++;
                }
            }
        }

        if (fetched != null)
        {
            TryPersist(entry, fetched);
        }

        lock (entry)
        {
            entry.InFlight = null;
        }
    }

    private async Task<(ThumbnailListing? Listing, bool NotFound, DateTime? RateLimitedUntil)> DownloadAsync(Entry entry, GameThumbService.ThumbKind kind)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Moonfin/1.0");

        using var response = await client
            .GetAsync(GameArtworkStore.BuildListingUrl(entry.Platform, kind), HttpCompletionOption.ResponseHeadersRead, cts.Token)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return (null, true, null);
        }

        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxListingBytes)
        {
            return (null, false, RateLimitedUntil(response));
        }

        using var body = new MemoryStream();
        var source = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, cts.Token).ConfigureAwait(false)) > 0)
            {
                if (body.Length + read > MaxListingBytes)
                {
                    return (null, false, null);
                }

                body.Write(buffer, 0, read);
            }
        }

        var names = ParseTree(body.GetBuffer().AsMemory(0, (int)body.Length));
        return (names == null ? null : new ThumbnailListing(names), false, null);
    }

    /// <summary>The .png names in one folder of a GitHub tree response, or null when it's cut short or isn't a tree.</summary>
    internal static List<string>? ParseTree(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("tree", out var tree) || tree.ValueKind != JsonValueKind.Array
                || root.TryGetProperty("truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var names = new List<string>();
            foreach (var item in tree.EnumerateArray())
            {
                // Symlinks are blobs too, and the download follows them.
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("type", out var type) && type.ValueEquals("blob")
                    && item.TryGetProperty("path", out var path) && path.GetString() is { } file
                    && GameArtworkStore.IsPngName(file) && !file.Contains('\n') && !file.Contains('\r'))
                {
                    names.Add(file[..^4]);
                }
            }

            return names;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static DateTime? RateLimitedUntil(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden && response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            return null;
        }

        DateTime? until = null;
        if (GameArtworkStore.RetryDelayFor(response) is { } delay)
        {
            until = DateTime.UtcNow + delay;
        }
        else if (response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.FirstOrDefault() == "0"
            && response.Headers.TryGetValues("x-ratelimit-reset", out var reset)
            && long.TryParse(reset.FirstOrDefault(), out var epoch))
        {
            until = DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime;
        }

        var latest = DateTime.UtcNow + MaxRateLimitWait;
        return until > latest ? latest : until;
    }

    private ThumbnailListing? LoadStored(string platform, string folder)
    {
        try
        {
            var (namesPath, sidecarPath) = StoredPaths(platform, folder);
            if (namesPath == null || sidecarPath == null || !File.Exists(namesPath) || !File.Exists(sidecarPath))
            {
                return null;
            }

            var text = File.ReadAllText(namesPath, Encoding.UTF8);
            using var sidecar = JsonDocument.Parse(File.ReadAllBytes(sidecarPath));
            var listing = new ThumbnailListing(text.Length == 0 ? Array.Empty<string>() : text.Split('\n'));
            var root = sidecar.RootElement;
            return root.TryGetProperty("sha256", out var sha) && string.Equals(sha.GetString(), listing.Digest, StringComparison.Ordinal)
                && root.TryGetProperty("count", out var count) && count.TryGetInt32(out var n) && n == listing.Names.Count
                    ? listing
                    : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Reading the stored {Folder} listing for {Platform} failed", folder, platform);
            return null;
        }
    }

    private void TryPersist(Entry entry, ThumbnailListing listing)
    {
        try
        {
            var (namesPath, sidecarPath) = StoredPaths(entry.Platform, entry.Folder);
            if (namesPath == null || sidecarPath == null)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(namesPath)!);
            var sidecar = JsonSerializer.Serialize(new
            {
                fetchedUtc = DateTime.UtcNow.ToString("O"),
                sha256 = listing.Digest,
                count = listing.Names.Count,
            });
            WriteAtomic(namesPath, listing.JoinedNames);
            WriteAtomic(sidecarPath, sidecar);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Storing the {Folder} listing for {Platform} failed", entry.Folder, entry.Platform);
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            GamesCompat.MoveOverwrite(temp, path);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private (string? Names, string? Sidecar) StoredPaths(string platform, string folder)
    {
        var dataFolder = _dataFolder();
        if (string.IsNullOrWhiteSpace(dataFolder))
        {
            return (null, null);
        }

        var stem = Path.Combine(dataFolder, "gamemeta", "listings", Uri.EscapeDataString(platform) + "__" + folder);
        return (stem + ".txt", stem + ".json");
    }

    private sealed class Entry
    {
        internal Entry(string platform, string folder, ThumbnailListing? stored)
        {
            Platform = platform;
            Folder = folder;
            Listing = stored;
        }

        internal string Platform { get; }

        internal string Folder { get; }

        // The fields below are guarded by lock (this).
        internal ThumbnailListing? Listing { get; set; }

        internal bool Absent { get; set; }

        internal bool Succeeded { get; set; }

        internal Task? InFlight { get; set; }

        internal DateTime RetryAfterUtc { get; set; }

        internal int FailedFetches { get; set; }

        internal int Generation { get; set; }
    }
}
