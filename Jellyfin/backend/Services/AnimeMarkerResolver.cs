using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using Moonfin.Anime;

namespace Moonfin.Server.Services;

/// <summary>
/// Resolves a series to its AnimeFillerList show and the cached episode table for it, if any.
/// </summary>
public class AnimeMarkerResolver
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager? _mediaSourceManager;
    private readonly AnimeFillerListClient _client;
    private readonly AnimeMarkerCacheService _cache;
    private readonly AnimeTitleAliasService _aliases;
    private readonly ILogger<AnimeMarkerResolver> _logger;

    public AnimeMarkerResolver(
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        AnimeFillerListClient client,
        AnimeMarkerCacheService cache,
        AnimeTitleAliasService aliases,
        ILogger<AnimeMarkerResolver> logger)
    {
        _libraryManager = libraryManager;
        _mediaSourceManager = mediaSourceManager;
        _client = client;
        _cache = cache;
        _aliases = aliases;
        _logger = logger;
    }

    /// <summary>
    /// The series that could match an AnimeFillerList show. With no libraries configured the
    /// whole server is scanned. With libraries configured but none of them resolvable,
    /// nothing is scanned and a warning is logged.
    /// </summary>
    public List<Series> GetCandidateSeries() => GetCandidateSeries(GetSelectedLibraryFolderIds());

    /// <summary>
    /// The same, for a caller that has already resolved the library set and would rather
    /// not pay for it twice.
    /// </summary>
    public List<Series> GetCandidateSeries(HashSet<Guid>? libraryIds)
    {
        if (libraryIds == null)
        {
            return QuerySeries(null).ToList();
        }

        // Libraries were selected but none resolved. Scanning the whole server instead
        // would be the opposite of what was asked for, so scan nothing and say so.
        if (libraryIds.Count == 0)
        {
            _logger.LogWarning("Anime markers: libraries are selected but none could be resolved, so nothing was scanned");
            return new List<Series>();
        }

        var candidates = new List<Series>();
        var seen = new HashSet<Guid>();

        foreach (var libraryId in libraryIds)
        {
            foreach (var series in QuerySeries(libraryId))
            {
                if (seen.Add(series.Id))
                {
                    candidates.Add(series);
                }
            }
        }

        return candidates;
    }

    private IEnumerable<Series> QuerySeries(Guid? parentId)
    {
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Series],
            IsVirtualItem = false,
            Recursive = true
        };

        if (parentId != null)
        {
            query.ParentId = parentId.Value;
        }

        return _libraryManager.GetItemsResult(query).Items.OfType<Series>();
    }

    /// <summary>
    /// Returns the configured library folder ids, or null when no libraries are configured.
    /// </summary>
    public HashSet<Guid>? GetSelectedLibraryFolderIds()
    {
        var configuredIds = MoonfinPlugin.Instance?.Configuration?.AnimeMarkerLibraryIds ?? new List<string>();
        if (configuredIds.Count == 0)
        {
            return null;
        }

        var resolved = new HashSet<Guid>();

        foreach (var rawId in configuredIds)
        {
            if (!Guid.TryParse(rawId, out var libraryId))
            {
                continue;
            }

            var item = _libraryManager.GetItemById(libraryId);
            if (item == null)
            {
                // Unknown to the library manager, but the id may still work as a parent.
                // Worst case the query returns nothing.
                resolved.Add(libraryId);
                continue;
            }

            // Only follow the display parent for a view. Doing it for a collection folder
            // would walk up to the media root and pull in the whole server.
            if (item is UserView view && !view.DisplayParentId.Equals(default))
            {
                resolved.Add(view.DisplayParentId);
            }
            else
            {
                resolved.Add(item.Id);
            }
        }

        return resolved;
    }

    /// <summary>
    /// Finds the AnimeFillerList show for a series. Returns null when nothing matches, which
    /// is the right answer for the large majority of a general library.
    /// </summary>
    public AnimeFillerShow? MatchSeries(Series series) => MatchSeriesDetailed(series).Show;

    /// <summary>
    /// The same, along with how it matched. The library name and original title are tried
    /// first, then the English and romaji titles behind the series' provider ids, which is
    /// what finds a show whose library name is localized. Those titles only exist once
    /// <see cref="RefreshAliasesAsync"/> has fetched them.
    /// </summary>
    public SeriesMatchResult MatchSeriesDetailed(Series series)
    {
        var byTitle = MatchByLibraryTitle(series);
        if (byTitle != null)
        {
            return new SeriesMatchResult(byTitle, null, null);
        }

        foreach (var (key, alias) in _aliases.GetAliases(series))
        {
            var show = AnimeTitleMatcher.MatchPrimary(_client.Index, alias.Titles);
            if (show != null)
            {
                return new SeriesMatchResult(show, key, alias.MalId);
            }
        }

        return new SeriesMatchResult(null, null, null);
    }

    private AnimeFillerShow? MatchByLibraryTitle(Series series) =>
        AnimeTitleMatcher.Match(_client.Index, WithProductionYear(series), series.Name, series.OriginalTitle);

    /// <summary>
    /// Fetches the provider-id titles for every series whose library title matches nothing.
    /// Series that already match by title are left alone, so a library that works today
    /// wont change.
    /// </summary>
    public Task<int> RefreshAliasesAsync(IEnumerable<Series> series, CancellationToken cancellationToken) =>
        _aliases.RefreshAsync(
            series.Where(item => MatchByLibraryTitle(item) == null).ToList(),
            cancellationToken);

    /// <summary>
    /// The series' name with its production year appended, when it has one.
    /// </summary>
    private static string? WithProductionYear(Series series) =>
        series.ProductionYear is { } year && !string.IsNullOrWhiteSpace(series.Name)
            ? $"{series.Name} ({year.ToString(System.Globalization.CultureInfo.InvariantCulture)})"
            : null;

    /// <summary>
    /// Every one of these series that matches a show on the site, paired with the show. The
    /// sync task uses it to decide what to fetch.
    /// </summary>
    public List<SeriesMatch> BuildMatches(IEnumerable<Series> candidates)
    {
        var matches = new List<SeriesMatch>();

        foreach (var series in candidates)
        {
            var match = MatchSeriesDetailed(series);
            if (match.Show != null)
            {
                matches.Add(new SeriesMatch(series, match.Show, match.MalId));
            }
        }

        return matches;
    }

    /// <summary>
    /// Markers for one series' episodes, keyed by the Jellyfin episode id in "N" form.
    /// Empty when the series doesnt match a show or its table hasnt been fetched yet.
    /// </summary>
    public SeriesMarkerResult GetMarkersForSeries(Series series, TimeSpan maxAge)
    {
        var result = new SeriesMarkerResult();

        var show = MatchSeries(series);
        if (show == null)
        {
            return result;
        }

        result.Slug = show.Slug;
        result.Title = show.Title;

        var entry = _cache.TryGet(show.Slug, maxAge);
        if (entry == null)
        {
            result.Pending = true;
            return result;
        }

        result.RecapKnown = entry.RecapMalId != null;

        var matched = MatchEpisodes(series, entry);
        result.MatchMode = matched.Match.Mode;

        foreach (var numbered in matched.Numbering.Episodes)
        {
            if (matched.BySlot.TryGetValue(SlotOf(numbered.Episode), out var marker))
            {
                result.Episodes[numbered.Episode.Id.ToString("N")] = marker;
            }
        }

        return result;
    }

    /// <summary>
    /// Pairs a series' episodes with a show's cached table, by absolute number unless the air
    /// dates show the numbers are off. The result is keyed by season and episode number, so
    /// every copy of an episode gets the same marker.
    /// </summary>
    public EpisodeMarkerMatch MatchEpisodes(Series series, AnimeMarkerCacheEntry entry)
    {
        var numbering = BuildNumbering(series);

        var slots = numbering.Episodes
            .GroupBy(numbered => SlotOf(numbered.Episode))
            .OrderBy(group => group.First().AbsoluteNumber)
            .ToList();

        var match = AnimeEpisodeMatcher.Match(
            slots.Select(group => new AnimeEpisodeSlot(
                group.First().AbsoluteNumber,
                group.Select(numbered => numbered.Episode.PremiereDate).FirstOrDefault(date => date != null),
                group.First().Episode.Name)).ToList(),
            entry.Episodes);

        var bySlot = new Dictionary<(int Season, int Index), AnimeMarkerEpisode>();
        for (var i = 0; i < slots.Count; i++)
        {
            if (match.Markers[i] is { } marker)
            {
                bySlot[slots[i].Key] = marker;
            }
        }

        return new EpisodeMarkerMatch(numbering, match, bySlot);
    }

    private static (int Season, int Index) SlotOf(Episode episode) =>
        (episode.ParentIndexNumber!.Value, episode.IndexNumber!.Value);

    public AnimeAudioKind? GetAudioForItem(BaseItem item)
    {
        try
        {
            return AnimeAudioClassifier.Classify(
                AnimeMediaStreamReader.GetAudioLanguages(_mediaSourceManager, item));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Anime markers: audio streams unreadable for {Item}", item.Id);
            return null;
        }
    }

    /// <summary>
    /// True when the item is in a selected library or looks like anime, and so is a candidate
    /// for audio markers. When no libraries are configured, the whole server is scanned.
    /// </summary>
    public bool IsAudioMarkerCandidateItem(BaseItem item) =>
        IsAudioMarkerCandidateItem(item, GetSelectedLibraryFolderIds());

    /// <summary>
    /// The same, for a caller working through a batch that has already resolved the
    /// library set once.
    /// </summary>
    public bool IsAudioMarkerCandidateItem(BaseItem item, HashSet<Guid>? libraryIds)
    {
        // No libraries chosen, so anything that looks like anime counts.
        if (libraryIds == null)
        {
            return LooksLikeAnime(item);
        }

        if (!IsInSelectedLibrary(item, libraryIds))
        {
            return false;
        }

        // Trusting the chosen libraries means everything in them counts as anime, whether
        // or not it matches. That is what an anime-only library wants.
        return TrustsSelectedLibraries || LooksLikeAnime(item);
    }

    /// <summary>
    /// True when no libraries are selected, or the item sits in one of them. A series
    /// outside the selection gets no markers at all, so a library of Japanese dramas or
    /// any other show the admin left out is never matched against the site.
    /// </summary>
    public bool IsInLibrarySelection(BaseItem item) =>
        GetSelectedLibraryFolderIds() is not { } libraryIds || IsInSelectedLibrary(item, libraryIds);

    private static bool TrustsSelectedLibraries =>
        MoonfinPlugin.Instance?.Configuration?.AnimeAudioTrustSelectedLibraries == true;

    private bool IsInSelectedLibrary(BaseItem item, HashSet<Guid> libraryIds)
    {
        try
        {
            foreach (var folder in _libraryManager.GetCollectionFolders(item))
            {
                if (libraryIds.Contains(folder.Id))
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Anime markers: collection folders unreadable for {Item}", item.Id);
        }

        for (var parent = item.GetParent(); parent != null; parent = parent.GetParent())
        {
            if (libraryIds.Contains(parent.Id))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] AnimeProviderKeys =
    {
        "AniList", "AniDB", "AniDb", "Anidb", "AniSearch", "Kitsu", "KitsuIo", "MyAnimeList", "Mal"
    };

    /// <summary>
    /// True when the series looks like anime, based on its provider ids, genres, or tags.
    /// </summary>
    public static bool LooksLikeAnime(BaseItem item)
    {
        // An episode carries almost no provider ids of its own. The anime ids live on the
        // series, so checking the episode alone would call every anime episode not anime.
        if (item is Episode episode)
        {
            var parentSeries = episode.Series;
            if (parentSeries != null && LooksLikeAnimeCore(parentSeries))
            {
                return true;
            }
        }

        return LooksLikeAnimeCore(item);
    }

    private static bool LooksLikeAnimeCore(BaseItem series)
    {
        foreach (var key in AnimeProviderKeys)
        {
            foreach (var providerKey in series.ProviderIds.Keys)
            {
                if (string.Equals(providerKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        foreach (var genre in series.Genres)
        {
            if (genre.Contains("anime", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var tag in series.Tags)
        {
            if (tag.Contains("anime", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly TimeSpan AudioCacheTtl = TimeSpan.FromMinutes(10);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTimeOffset At, AudioMarkerResult Result)>
        AudioCache = new();

    /// <summary>
    /// The subbed/dubbed verdicts for a series' episodes and seasons, from the languages of
    /// the audio tracks in each file. Empty when no episode carries a usable language tag.
    /// </summary>
    public AudioMarkerResult BuildAudioMarkers(Series series)
    {
        if (AudioCache.TryGetValue(series.Id, out var cached) &&
            DateTimeOffset.UtcNow - cached.At < AudioCacheTtl)
        {
            return cached.Result;
        }

        var result = new AudioMarkerResult();

        var episodes = _libraryManager.GetItemsResult(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            ParentId = series.Id,
            IsVirtualItem = false,
            Recursive = true
        }).Items.OfType<Episode>()
            .GroupBy(episode => episode.Id)
            .Select(group => group.First())
            .ToList();

        var bySeason = new Dictionary<Guid, List<AnimeAudioKind?>>();

        foreach (var episode in episodes)
        {
            AnimeAudioKind? kind;
            try
            {
                kind = AnimeAudioClassifier.Classify(
                    AnimeMediaStreamReader.GetAudioLanguages(_mediaSourceManager, episode));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Anime markers: audio streams unreadable for {Episode}", episode.Id);
                kind = null;
            }

            if (kind != null)
            {
                result.Episodes[episode.Id.ToString("N")] = kind.Value;
            }

            var seasonId = episode.SeasonId;
            if (!seasonId.Equals(default))
            {
                if (!bySeason.TryGetValue(seasonId, out var kinds))
                {
                    kinds = new List<AnimeAudioKind?>();
                    bySeason[seasonId] = kinds;
                }

                kinds.Add(kind);
            }
        }

        foreach (var (seasonId, kinds) in bySeason)
        {
            var seasonKind = AnimeAudioClassifier.ClassifySeason(kinds);
            if (seasonKind != null)
            {
                result.Seasons[seasonId.ToString("N")] = seasonKind.Value;
            }
        }

        AudioCache[series.Id] = (DateTimeOffset.UtcNow, result);

        // Trimmed once it grows past the cap, dropping only entries already past their TTL.
        // A burst of browsing inside one TTL window can still run over it.
        if (AudioCache.Count > 200)
        {
            foreach (var stale in AudioCache
                         .Where(pair => DateTimeOffset.UtcNow - pair.Value.At >= AudioCacheTtl)
                         .Select(pair => pair.Key)
                         .ToList())
            {
                AudioCache.TryRemove(stale, out _);
            }
        }

        return result;
    }

    /// <summary>
    /// The cached entry for a series' matched show, or null when the series doesnt match or
    /// its table hasnt been fetched inside <paramref name="maxAge"/>.
    /// </summary>
    public AnimeMarkerCacheEntry? GetCachedEntry(Series series, TimeSpan maxAge)
    {
        var show = MatchSeries(series);
        return show == null ? null : _cache.TryGet(show.Slug, maxAge);
    }

    /// <summary>
    /// Builds a series' absolute numbering from its season and index numbers,
    /// and returns the numbering mode the library is using.
    /// The mode is surfaced because it is the single
    /// most useful thing to see when markers land on the wrong episodes.
    /// </summary>
    public SeriesNumbering BuildNumbering(Series series)
    {
        var episodes = _libraryManager.GetItemsResult(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            ParentId = series.Id,
            IsVirtualItem = false,
            Recursive = true
        }).Items.OfType<Episode>()
            // Season 0 is specials, which the site doesnt list alongside the main run.
            .Where(episode => episode.ParentIndexNumber is > 0 && episode.IndexNumber is > 0)
            // A recursive query under a series matches each episode once per ancestor it
            // has, so an episode inside a season comes back twice. Left in, that doubles
            // the episode count and makes a genuinely absolute-numbered library look like
            // it repeats its index numbers, which picks the wrong numbering scheme.
            .GroupBy(episode => episode.Id)
            .Select(group => group.First())
            .OrderBy(episode => episode.ParentIndexNumber!.Value)
            .ThenBy(episode => episode.IndexNumber!.Value)
            .ToList();

        // Two library items can still legitimately share one season/episode slot, such as a
        // second cut of the same episode. They are one episode as far as the site is
        // concerned, so the numbering is worked out over the distinct slots and every item
        // in a slot then takes that slot's number.
        var slots = episodes
            .Select(episode => (Season: episode.ParentIndexNumber!.Value, Index: episode.IndexNumber!.Value))
            .Distinct()
            .OrderBy(slot => slot.Season)
            .ThenBy(slot => slot.Index)
            .ToList();

        var numbers = AnimeEpisodeNumbering.AssignAbsoluteNumbers(slots);
        var absoluteBySlot = new Dictionary<(int Season, int Index), int>();
        for (var i = 0; i < slots.Count; i++)
        {
            absoluteBySlot[slots[i]] = numbers[i];
        }

        var numbered = episodes
            .Select(episode => new NumberedEpisode(
                episode,
                absoluteBySlot[(episode.ParentIndexNumber!.Value, episode.IndexNumber!.Value)]))
            .ToList();

        return new SeriesNumbering(AnimeEpisodeNumbering.IsAlreadyAbsolute(slots) ? "absolute" : "per-season", numbered);
    }
}

/// <summary>
/// Subbed/dubbed verdicts for one series, keyed by Jellyfin id in "N" form. A season
/// appears only when every episode in it agreed.
/// </summary>
public class AudioMarkerResult
{
    public Dictionary<string, AnimeAudioKind> Episodes { get; } = new();

    public Dictionary<string, AnimeAudioKind> Seasons { get; } = new();
}

/// <summary>
/// One library series and the AnimeFillerList show it matched. The MyAnimeList id is set
/// when the match came from a provider id's titles, and is the entry the recap pass should
/// use, since it is the one that actually named the show.
/// </summary>
public record SeriesMatch(Series Series, AnimeFillerShow Show, int? MalId = null);

/// <summary>
/// The show a series matched, if any, and the provider id key ("anidb:266") whose titles
/// matched it. The key is null for a match on the library title.
/// </summary>
public record SeriesMatchResult(AnimeFillerShow? Show, string? AliasKey, int? MalId);

/// <summary>One library episode and the absolute number the site would use for it.</summary>
public record NumberedEpisode(Episode Episode, int AbsoluteNumber);

/// <summary>
/// The absolute numbering of a series, along with the mode used to determine it.
/// </summary>
public record SeriesNumbering(string Mode, IReadOnlyList<NumberedEpisode> Episodes);

/// <summary>
/// A series' episodes paired with a show's table: the numbering, how the pairing was
/// decided, and the marker for each season/episode slot that matched.
/// </summary>
public record EpisodeMarkerMatch(
    SeriesNumbering Numbering,
    AnimeEpisodeMatchResult Match,
    IReadOnlyDictionary<(int Season, int Index), AnimeMarkerEpisode> BySlot);

/// <summary>What the client gets back for one series.</summary>
public class SeriesMarkerResult
{
    /// <summary>Jellyfin episode id ("N" form) to its marker. Unmatched episodes are absent.</summary>
    public Dictionary<string, AnimeMarkerEpisode> Episodes { get; } = new();

    /// <summary>The matched show's slug, or null when the series didnt match.</summary>
    public string? Slug { get; set; }

    /// <summary>The matched show's title on the site, for the admin readout.</summary>
    public string? Title { get; set; }

    /// <summary>True when the series matched a show whose table hasnt been fetched yet.</summary>
    public bool Pending { get; set; }

    /// <summary>How the episodes were paired with the table: "number" or "airdate".</summary>
    public string? MatchMode { get; set; }

    /// <summary>
    /// True when the recap pass has run for this show. When false, an episode's recap flag
    /// is "not looked up" rather than "not a recap".
    /// </summary>
    public bool RecapKnown { get; set; }
}
