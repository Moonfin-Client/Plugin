using System.Globalization;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moonfin.PosterBadges;
using Moonfin.ReleaseInfo;

namespace Moonfin.Server.Services;

/// <summary>
/// The stored release data of movies and series, keyed by TMDB id as "movie:603" or "tv:1399",
/// in one JSON file.
/// </summary>
public class ReleaseInfoCacheService : FileBackedCacheService<ReleaseInfoEntry>
{
    public ReleaseInfoCacheService(ILogger<ReleaseInfoCacheService> logger)
        : base(logger, "release_info_cache.json", "Release info")
    {
    }

    public ReleaseInfoEntry? Get(string key) => EnsureLoaded().TryGetValue(key, out var entry) ? entry : null;

    // 1 while entries haven't reached disk, so a failed write is tried again by the next save.
    private int _dirty;

    public void Set(string key, ReleaseInfoEntry entry)
    {
        EnsureLoaded()[key] = entry;
        Volatile.Write(ref _dirty, 1);
    }

    // One save at a time: a save that finds another one writing waits for it, then sees whether
    // that write failed and left the entries marked.
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    /// <summary>
    /// Writes the entries when some haven't reached disk yet, keeping them marked when the write
    /// fails or the token ends the wait for another save.
    /// </summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (Interlocked.Exchange(ref _dirty, 0) == 0)
            {
                return;
            }

            if (!await TryFlushAsync(cancellationToken).ConfigureAwait(false))
            {
                Volatile.Write(ref _dirty, 1);
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public int Count => EnsureLoaded().Count;
}

/// <summary>
/// When movies and series come out, read from Seerr through an admin session and kept on the
/// server. Any feature can read it; poster labels are the first. Reading never waits for
/// Seerr: a missing or stale title is queued and fetched in the background.
/// </summary>
public class ReleaseInfoService : IReleaseInfoHost
{
    private readonly ReleaseInfoCacheService _cache;
    private readonly SeerrSessionService _seerr;
    private readonly ILogger<ReleaseInfoService> _logger;

    public ReleaseInfoService(ReleaseInfoCacheService cache, SeerrSessionService seerr, ILogger<ReleaseInfoService> logger)
    {
        _cache = cache;
        _seerr = seerr;
        _logger = logger;
        Queue = new ReleaseInfoQueue(this);
    }

    public ReleaseInfoQueue Queue { get; }

    /// <summary>
    /// Seerr is set up and a poster label reads a release field. Nothing is asked of Seerr
    /// while no one would see the answer.
    /// </summary>
    public bool Enabled
    {
        get
        {
            var config = MoonfinPlugin.Instance?.Configuration;
            return config != null
                && config.SeerrEnabled
                && !string.IsNullOrEmpty(config.GetEffectiveSeerrUrl())
                && PosterBadgeMatcher.UsesReleaseFields(config.PosterBadgeRules);
        }
    }

    public ReleaseLookup Lookup
    {
        get
        {
            var config = MoonfinPlugin.Instance?.Configuration;
            return config == null
                ? new ReleaseLookup()
                : ReleaseLookup.From(config.ReleaseCountry, config.ReleaseCountryFallback, config.ReleaseWorldwideFallback);
        }
    }

    public int StoredCount => _cache.Count;

    public bool HasAdminSession => _seerr.FindAdminSession() != null;

    /// <summary>
    /// The day, the countries and the data's generation, for the poster labels' version, so
    /// clients ask again when a label may have appeared or run out. Null while release data
    /// is off, so the version stays as it was.
    /// </summary>
    public string? VersionStamp()
    {
        // Also while fetching is off: labels still read the stored dates then, and they run out
        // by the day, so clients must still ask again each day.
        if (!PosterBadgeMatcher.UsesReleaseFields(MoonfinPlugin.Instance?.Configuration?.PosterBadgeRules))
        {
            return null;
        }

        var lookup = Lookup;
        return string.Join(
            "|",
            DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            lookup.CountryKey,
            lookup.WorldwideFallback ? "1" : "0",
            Queue.Generation.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>"Movie", "Series", "Season" or "Episode", or null for anything else.</summary>
    public static string? ItemType(BaseItem item) => item switch
    {
        Movie => ReleaseFacts.Movie,
        Series => ReleaseFacts.Series,
        Season => ReleaseFacts.Season,
        Episode => ReleaseFacts.Episode,
        _ => null,
    };

    /// <summary>The key of the title the item's release data comes from: the movie, or the series of a season.</summary>
    public static string? KeyFor(BaseItem item)
    {
        var (owner, mediaType) = item switch
        {
            Movie => (item, ReleaseMediaType.Movie),
            Series => (item, ReleaseMediaType.Tv),
            Season season => ((BaseItem?)season.Series, ReleaseMediaType.Tv),
            _ => ((BaseItem?)null, string.Empty),
        };

        if (owner == null
            || !owner.TryGetProviderId(MetadataProvider.Tmdb, out var id)
            || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId)
            || tmdbId <= 0)
        {
            return null;
        }

        return ReleaseMediaType.Key(mediaType, tmdbId);
    }

    /// <summary>The item's release values today. Their values are unknown until Seerr answered.</summary>
    public ReleaseFacts FactsFor(BaseItem item)
    {
        var key = KeyFor(item);
        var entry = key == null ? null : Queue.Get(key);
        var season = item is Season s ? s.IndexNumber : null;
        return new ReleaseFacts(entry, ItemType(item), season, Lookup, DateTime.Now.Date);
    }

    /// <summary>
    /// A GET through a Seerr admin's session. When Seerr refuses one session, such as one whose
    /// cookie ran out, the next admin's is tried, so one stale sign-in can't stop every fetch.
    /// </summary>
    public async Task<SeerrAnswer?> GetAsync(string path, CancellationToken cancellationToken)
    {
        SeerrAnswer? answer = null;
        foreach (var session in _seerr.FindAdminSessions().ToList())
        {
            var response = await _seerr.RequestWithSessionAsync(session, HttpMethod.Get, path, cancellationToken: cancellationToken).ConfigureAwait(false);
            // The request helper turns a cancelled request into a 502; a cancelled run must stop instead.
            cancellationToken.ThrowIfCancellationRequested();
            answer = new SeerrAnswer
            {
                StatusCode = response.StatusCode,
                Body = response.Body == null ? null : Encoding.UTF8.GetString(response.Body),
            };
            if (answer.StatusCode != 401 && answer.StatusCode != 403)
            {
                break;
            }
        }

        return answer;
    }

    public ReleaseInfoEntry? Get(string key) => _cache.Get(key);

    public void Store(string key, ReleaseInfoEntry entry) => _cache.Set(key, entry);

    public Task FlushAsync(CancellationToken cancellationToken) => _cache.SaveAsync(cancellationToken);

    public void LogInfo(string message) => _logger.LogInformation("{Message}", message);

    public void LogWarning(string message) => _logger.LogWarning("{Message}", message);
}
