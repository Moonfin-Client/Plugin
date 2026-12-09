using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using Moonfin.SmartSearch;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Feeds the shared smart search engine from this Emby library: movies, shows, the people
    /// credited on them, music artists and albums, books and, when turned on, episodes.
    /// </summary>
    public class SmartSearchIndexService
    {
        private const int PageSize = 1000;

        private readonly ILibraryManager _libraryManager;
        private readonly ILogger _logger;
        private readonly SemaphoreSlim _buildGate = new SemaphoreSlim(1, 1);

        // Built on first use, so a server with smart search turned off never loads the index files.
        private readonly Lazy<SmartSearchEngine> _engine;

        public SmartSearchIndexService(ILibraryManager libraryManager, string dataFolder, ILogger logger)
        {
            _libraryManager = libraryManager;
            _logger = logger;
            _engine = new Lazy<SmartSearchEngine>(() => new SmartSearchEngine(
                dataFolder,
                () => SmartModel.Named(Plugin.Instance?.Configuration?.SmartSearchModel)));
        }

        public static bool Enabled => Plugin.Instance?.Configuration?.SmartSearchEnabled == true;

        public SmartSearchEngine Engine => _engine.Value;

        public async Task RebuildAsync(IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (!await _buildGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                _logger.Info("Smart search: a rebuild is already running");
                return;
            }

            try
            {
                using var http = MoonfinHttp.CreateClient(TimeSpan.FromSeconds(100), "Moonfin/1.0");
                await Engine.EnsureModelAsync(http, cancellationToken).ConfigureAwait(false);
                progress.Report(5);

                var started = DateTime.UtcNow;
                var library = CollectLibrary(cancellationToken);
                var items = library.Build(Engine.KnownFor);
                var collected = DateTime.UtcNow;
                var counts = Engine.RebuildLibrary(items, new Progress<double>(p => progress.Report(5 + 45 * p)), cancellationToken);
                _logger.Info(
                    "Smart search: library index has {0} entries ({1}s reading the library, {2}s embedding): {3}",
                    items.Count,
                    (int)(collected - started).TotalSeconds,
                    (int)(DateTime.UtcNow - collected).TotalSeconds,
                    counts);
                progress.Report(50);

                var apiKey = Plugin.Instance?.Configuration?.TmdbApiKey;
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    _logger.Info("Smart search: no server-wide TMDB key, so there are no Seerr suggestions");
                }
                else
                {
                    started = DateTime.UtcNow;
                    counts = await Engine.RebuildCatalogAsync(http, apiKey!, new Progress<double>(p => progress.Report(50 + 45 * p)), cancellationToken).ConfigureAwait(false);
                    _logger.Info("Smart search: catalog index has {0} titles ({1}s): {2}", Engine.CatalogCount, (int)(DateTime.UtcNow - started).TotalSeconds, counts);

                    // People's texts name what the catalog says they're known for, so they're redone
                    // against the fresh catalog. Unchanged entries keep their vectors, so this is quick.
                    started = DateTime.UtcNow;
                    counts = Engine.RebuildLibrary(library.Build(Engine.KnownFor), null, cancellationToken);
                    _logger.Info("Smart search: people redone against the fresh catalog ({0}s): {1}", (int)(DateTime.UtcNow - started).TotalSeconds, counts);
                }

                progress.Report(100);
            }
            finally
            {
                _buildGate.Release();
            }
        }

        /// <summary>The library item a hit stands for, or null when it's gone. People are looked up by name.</summary>
        public BaseItem? Resolve(SmartEntry entry)
        {
            if (entry.Kind == SmartQuery.Person)
            {
                return _libraryManager.GetItemsResult(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { "Person" },
                    Name = entry.Title,
                    Limit = 1
                }).Items.FirstOrDefault();
            }

            return Guid.TryParse(entry.Key, out var id) ? _libraryManager.GetItemById(id) : null;
        }

        private SmartLibrary CollectLibrary(CancellationToken cancellationToken)
        {
            var library = new SmartLibrary();
            var gameRoots = Plugin.Instance?.Games?.GetGameLibraries().SelectMany(l => l.Locations).ToList() ?? new List<string>();
            var peopleFailures = 0;
            (BaseItem Item, Exception Error)? firstPeopleFailure = null;
            List<PersonInfo> People(BaseItem item)
            {
                try
                {
                    return _libraryManager.GetItemPeople(item) ?? new List<PersonInfo>();
                }
                catch (Exception ex)
                {
                    peopleFailures++;
                    firstPeopleFailure ??= (item, ex);
                    return new List<PersonInfo>();
                }
            }

            foreach (var item in Page(new[] { "Movie", "Series" }, cancellationToken))
            {
                // ROMs in a game library are stored as movies, but they aren't something to watch.
                if (item.Path != null && gameRoots.Any(root => item.Path.StartsWith(root, StringComparison.Ordinal)))
                {
                    continue;
                }

                var people = People(item);
                string? tmdbId = null;
                item.ProviderIds?.TryGetValue("Tmdb", out tmdbId);
                library.AddTitle(
                    item.Id.ToString("N"),
                    item is Series,
                    item.Name,
                    item.ProductionYear ?? 0,
                    item is Series ? item.EndDate?.Year : null,
                    tmdbId,
                    item.Genres,
                    item.Tags,
                    people.Where(p => p.Type == PersonType.Actor || p.Type == PersonType.GuestStar).Select(p => p.Name),
                    people.Where(p => p.Type == PersonType.Director).Select(p => p.Name),
                    item.Overview);
            }

            foreach (var album in Page(new[] { "MusicAlbum" }, cancellationToken).OfType<MusicAlbum>())
            {
                var artists = album.AlbumArtists?.Length > 0 ? album.AlbumArtists : album.Artists ?? Array.Empty<string>();
                library.AddAlbum(album.Id.ToString("N"), album.Name, album.ProductionYear ?? 0, artists, album.Genres, album.Overview);
            }

            foreach (var artist in Page(new[] { "MusicArtist" }, cancellationToken))
            {
                library.AddArtist(artist.Id.ToString("N"), artist.Name, artist.Genres, artist.Overview);
            }

            // Emby has no audiobook item type, its audiobooks are plain audio tracks.
            foreach (var book in Page(new[] { "Book" }, cancellationToken))
            {
                library.AddBook(book.Id.ToString("N"), book.Name, book.ProductionYear ?? 0, People(book).Select(p => p.Name), book.Genres, book.Overview);
            }

            if (Plugin.Instance?.Configuration?.SmartSearchEpisodes == true)
            {
                foreach (var episode in Page(new[] { "Episode" }, cancellationToken).OfType<Episode>())
                {
                    library.AddEpisode(episode.Id.ToString("N"), episode.Name, episode.ProductionYear ?? 0, episode.SeriesName, episode.Overview);
                }
            }

            if (firstPeopleFailure is { } failure)
            {
                _logger.Warn(
                    "Smart search: couldn't read the cast of {0} titles, so they're indexed without it until the next rebuild. The first was {1} ({2}): {3}",
                    peopleFailures,
                    failure.Item.Name,
                    failure.Item.Id,
                    failure.Error.Message);
            }

            return library;
        }

        /// <summary>Reads the ids once up front, so items added or removed during the walk can't shift a page and skip a title.</summary>
        private IEnumerable<BaseItem> Page(string[] kinds, CancellationToken cancellationToken)
        {
            InternalItemsQuery Query() => new InternalItemsQuery { IncludeItemTypes = kinds, Recursive = true, IsVirtualItem = false };

            var ids = _libraryManager.GetInternalItemIds(Query());
            for (var start = 0; start < ids.Length; start += PageSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = ids[start..Math.Min(start + PageSize, ids.Length)];
                var query = Query();
                query.ItemIds = batch;
                var found = _libraryManager.GetItemsResult(query).Items.ToDictionary(i => i.InternalId);
                foreach (var id in batch)
                {
                    if (found.TryGetValue(id, out var item))
                    {
                        yield return item;
                    }
                }
            }
        }
    }
}
