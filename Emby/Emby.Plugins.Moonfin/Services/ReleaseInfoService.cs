using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;
using Moonfin.PosterBadges;
using Moonfin.ReleaseInfo;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// The stored release data of movies and series, keyed by TMDB id as "movie:603" or "tv:1399",
    /// in one JSON file.
    /// </summary>
    public class ReleaseInfoCacheService : FileBackedCache<ReleaseInfoEntry>
    {
        public ReleaseInfoCacheService(ILogger logger)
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
        private readonly ILogger _logger;

        public ReleaseInfoService(ReleaseInfoCacheService cache, SeerrSessionService seerr, ILogger logger)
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
                var config = Plugin.Instance?.Configuration;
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
                var config = Plugin.Instance?.Configuration;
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
            if (!PosterBadgeMatcher.UsesReleaseFields(Plugin.Instance?.Configuration?.PosterBadgeRules))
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
            Movie _ => ReleaseFacts.Movie,
            Series _ => ReleaseFacts.Series,
            Season _ => ReleaseFacts.Season,
            Episode _ => ReleaseFacts.Episode,
            _ => null,
        };

        /// <summary>The key of the title the item's release data comes from: the movie, or the series of a season.</summary>
        public static string? KeyFor(BaseItem item)
        {
            BaseItem? owner;
            string mediaType;
            switch (item)
            {
                case Movie _:
                    owner = item;
                    mediaType = ReleaseMediaType.Movie;
                    break;
                case Series _:
                    owner = item;
                    mediaType = ReleaseMediaType.Tv;
                    break;
                case Season season:
                    owner = season.Series;
                    mediaType = ReleaseMediaType.Tv;
                    break;
                default:
                    return null;
            }

            string? id = null;
            owner?.ProviderIds?.TryGetValue("Tmdb", out id);
            if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId) || tmdbId <= 0)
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

        public void LogInfo(string message) => _logger.Info(message);

        public void LogWarning(string message) => _logger.Warn(message);
    }

    /// <summary>
    /// Queues the release data of movies and series as they come into the library. Their TMDB id
    /// often arrives with the metadata after the item was added, so updates count too; a title
    /// whose data is fresh is skipped at once.
    /// </summary>
    public class ReleaseInfoLibraryWatcher : IDisposable
    {
        private readonly ILibraryManager _libraryManager;
        private readonly ReleaseInfoService _releaseInfo;
        private readonly ILogger _logger;
        private bool _started;

        public ReleaseInfoLibraryWatcher(ILibraryManager libraryManager, ReleaseInfoService releaseInfo, ILogger logger)
        {
            _libraryManager = libraryManager;
            _releaseInfo = releaseInfo;
            _logger = logger;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _libraryManager.ItemAdded += OnItemChanged;
            _libraryManager.ItemUpdated += OnItemChanged;
        }

        public void Dispose()
        {
            if (!_started) return;
            _started = false;
            _libraryManager.ItemAdded -= OnItemChanged;
            _libraryManager.ItemUpdated -= OnItemChanged;
        }

        private void OnItemChanged(object? sender, ItemChangeEventArgs e)
        {
            try
            {
                var item = e.Item;
                if (item == null || item.IsVirtualItem || (!(item is Movie) && !(item is Series)))
                {
                    return;
                }

                var key = ReleaseInfoService.KeyFor(item);
                if (key != null)
                {
                    // Queues it when missing or stale.
                    _releaseInfo.Queue.Get(key);
                }
            }
            catch (Exception ex)
            {
                _logger.Debug("Release info: could not queue an item: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// Reads the release data of the library's movies and series from Seerr each night, so labels
    /// such as "new on digital" or "new season" are ready before anyone opens an app. Only titles
    /// whose data is missing or stale are asked for.
    /// </summary>
    public class ReleaseInfoSyncTask : IScheduledTask
    {
        private static readonly TimeSpan RunBudget = TimeSpan.FromMinutes(60);

        private const int LibraryPageSize = 2000;

        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _logger;

        public ReleaseInfoSyncTask(ILibraryManager libraryManager, ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _logger = logManager.GetLogger("MoonfinReleaseInfo");
        }

        public string Name => "Moonfin Release Info Sync";

        public string Key => "Moonfin.Seerr.ReleaseInfo";

        public string Description =>
            "Fetches cinema, digital and disc release dates of movies and the season and episode dates of series from Seerr, for poster labels that use them. Runs only while a label reads a release field.";

        public string Category => "Moonfin";

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            // Emby builds scheduled tasks before ServerEntryPoint.Run() sets up the services, so
            // the service is read here and a run that comes too early is skipped.
            var releaseInfo = Plugin.Instance?.ReleaseInfo;
            if (releaseInfo == null || !releaseInfo.Enabled)
            {
                _logger.Debug("Release info sync skipped: Seerr is off or no poster label reads a release field");
                return;
            }

            // Walks the library by item id, so a scan running alongside can't shift the pages
            // and make titles drop out, as paging by offset would.
            InternalItemsQuery Query() => new InternalItemsQuery
            {
                IncludeItemTypes = new[] { "Movie", "Series" },
                IsVirtualItem = false,
                Recursive = true,
            };

            var ids = _libraryManager.GetInternalItemIds(Query());
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var start = 0; start < ids.Length; start += LibraryPageSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = Query();
                query.ItemIds = ids.Skip(start).Take(LibraryPageSize).ToArray();
                foreach (var item in _libraryManager.GetItemsResult(query).Items)
                {
                    var key = ReleaseInfoService.KeyFor(item);
                    if (key != null)
                    {
                        keys.Add(key);
                    }
                }
            }

            var result = await releaseInfo.Queue.RefreshAsync(keys, RunBudget, progress, cancellationToken).ConfigureAwait(false);
            _logger.Info("Release info sync: " + keys.Count + " titles, " + result.Stale + " needed a fetch, " + result.Stored + " stored, " + result.Failed + " failed");
            progress.Report(100);
        }

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            yield return new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerDaily, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks };
        }
    }
}
