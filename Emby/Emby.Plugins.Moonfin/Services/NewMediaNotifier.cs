using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using Moonfin.Notifications;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Notifies opted-in users (websocket + push) when new media lands in the library, so closed
    /// apps hear about additions that aren't Seerr requests. Additions are coalesced per movie /
    /// series with a quiet-period flush. Each user only hears about what they can see, in the
    /// libraries they picked, and, if they asked, only shows they're watching. When more than a few
    /// things reach one user in a flush they get a single summary instead. Owned by
    /// ServerEntryPoint: Start() subscribes, Dispose() unsubscribes.
    /// </summary>
    public class NewMediaNotifier : IDisposable
    {
        private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan MaxPending = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan StartupSuppression = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan FlushScanInterval = TimeSpan.FromSeconds(15);
        private const int MaxGroupsPerFlush = 5;

        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly NotificationCenter _center;
        private readonly ILogger _logger;

        private readonly ConcurrentDictionary<Guid, PendingGroup> _pending =
            new ConcurrentDictionary<Guid, PendingGroup>();
        private Timer? _flushTimer;
        private DateTimeOffset _startedAt;
        private bool _started;

        public NewMediaNotifier(
            ILibraryManager libraryManager,
            IUserManager userManager,
            NotificationCenter center,
            ILogger logger)
        {
            _libraryManager = libraryManager;
            _userManager = userManager;
            _center = center;
            _logger = logger;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;
            _startedAt = DateTimeOffset.UtcNow;
            _libraryManager.ItemAdded += OnItemAdded;
            _flushTimer = new Timer(_ => FlushDueGroups(), null, FlushScanInterval, FlushScanInterval);
        }

        public void Dispose()
        {
            if (!_started) return;
            _started = false;
            _libraryManager.ItemAdded -= OnItemAdded;
            _flushTimer?.Dispose();
            _flushTimer = null;
        }

        private void OnItemAdded(object? sender, ItemChangeEventArgs e)
        {
            try
            {
                // Server boot triggers library scans whose additions are not "new" to the user.
                if (DateTimeOffset.UtcNow - _startedAt < StartupSuppression)
                    return;

                var item = e.Item;
                if (item == null || item.IsVirtualItem || item.Id == Guid.Empty)
                    return;

                var now = DateTimeOffset.UtcNow;
                if (item is Movie movie)
                {
                    _pending.AddOrUpdate(
                        movie.Id,
                        _ => PendingGroup.ForMovie(movie, now),
                        (_, g) => g.Touch(now));
                }
                else if (item is Episode episode && episode.Series is { } series && series.Id != Guid.Empty)
                {
                    _pending.AddOrUpdate(
                        series.Id,
                        _ => PendingGroup.ForSeries(episode, series, now),
                        (_, g) => g.Touch(now));
                }
            }
            catch (Exception ex)
            {
                _logger.Debug("New-media event handling failed: " + ex.Message);
            }
        }

        private void FlushDueGroups()
        {
            if (_pending.IsEmpty)
                return;

            try
            {
                var now = DateTimeOffset.UtcNow;
                var due = new List<PendingGroup>();
                foreach (var pair in _pending)
                {
                    var group = pair.Value;
                    if (now - group.LastSeen >= QuietPeriod || now - group.FirstSeen >= MaxPending)
                    {
                        if (_pending.TryRemove(pair.Key, out var removed))
                            due.Add(removed);
                    }
                }

                if (due.Count == 0)
                    return;

                // Logged before any of the quiet exits below, so the log always shows the notifier
                // ran and whether anyone opted in.
                var recipients = _center.CandidateUsers()
                    .Select(id => (Id: id, Prefs: _center.PrefsOf(id)))
                    .Where(r => r.Prefs.NotifyOnNewMedia)
                    .ToList();
                _logger.Info("newMedia: " + due.Count + " groups ready for " + recipients.Count + " opted in users");
                if (recipients.Count == 0)
                    return;

                foreach (var group in due)
                    group.LibraryIds = LibrariesOf(group.Item);

                foreach (var (id, prefs) in recipients)
                {
                    var user = _userManager.GetUserById(id);
                    var wanted = due
                        .Where(g => prefs.WantsLibrary(g.LibraryIds) &&
                            IsVisibleToUser(g.Item, user) &&
                            (g.Kind == "movie" || !prefs.WantsOnlyWatchedShows || IsWatching(user, g.Series)))
                        .ToList();
                    if (wanted.Count == 0)
                        continue;

                    if (wanted.Count > MaxGroupsPerFlush)
                    {
                        var total = wanted.Sum(g => g.Count);
                        var (category, title, body) = NotificationCenter.Compose(
                            "newMediaSummary",
                            new Dictionary<string, string?> { ["count"] = total.ToString(CultureInfo.InvariantCulture) });
                        // Keyed by flush, so a second summary a few seconds later isn't dropped as a repeat.
                        _center.Send(id, new UserNotification(
                            category, title, body, string.Empty, DedupeKey: now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
                        continue;
                    }

                    foreach (var group in wanted)
                    {
                        var (category, title, body, route) = group.Compose();
                        _center.Send(id, new UserNotification(category, title, body, route));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Debug("New-media flush failed: " + ex.Message);
            }
        }

        // Each library by its numeric id and its Guid, so the filter matches whichever the app saved.
        private IReadOnlyList<string> LibrariesOf(BaseItem? item)
        {
            if (item == null)
                return Array.Empty<string>();

            try
            {
                return _libraryManager.GetCollectionFolders(item)
                    .SelectMany(f => new[] { f.InternalId.ToString(CultureInfo.InvariantCulture), f.Id.ToString("N") })
                    .ToList();
            }
            catch (Exception ex)
            {
                _logger.Debug("newMedia: couldn't read the libraries of " + item.InternalId + ": " + ex.Message);
                return Array.Empty<string>();
            }
        }

        // A show counts as watched when the user has favorited it, played any episode of it, or has
        // one in progress. When the check can't be made it fails open.
        private bool IsWatching(User? user, Series? series)
        {
            if (user == null || series == null)
                return true;

            try
            {
                return HasAny(new InternalItemsQuery { User = user, ItemIds = new[] { series.InternalId }, IsFavorite = true }) ||
                    HasAny(new InternalItemsQuery
                    {
                        User = user,
                        AncestorIds = new[] { series.InternalId },
                        IncludeItemTypes = new[] { "Episode" },
                        IsPlayed = true,
                        Recursive = true
                    }) ||
                    HasAny(new InternalItemsQuery
                    {
                        User = user,
                        AncestorIds = new[] { series.InternalId },
                        IncludeItemTypes = new[] { "Episode" },
                        IsResumable = true,
                        Recursive = true
                    });
            }
            catch (Exception ex)
            {
                _logger.Debug("newMedia: couldn't tell whether a user watches series " + series.InternalId + ": " + ex.Message);
                return true;
            }
        }

        private bool HasAny(InternalItemsQuery query)
        {
            query.Limit = 1;
            query.EnableTotalRecordCount = false;
            return _libraryManager.GetItemsResult(query).Items.Length > 0;
        }

        // IsVisible alone skips the library access check. This fails closed, so a user we can't check
        // hears nothing rather than seeing titles from a library they can't open.
        private static bool IsVisibleToUser(BaseItem? item, User? user)
        {
            if (item == null || user == null)
                return false;

            try
            {
                return item.IsVisibleStandalone(user);
            }
            catch
            {
                return false;
            }
        }

        private sealed class PendingGroup
        {
            public string Kind { get; private set; } = string.Empty;
            public string Name { get; private set; } = string.Empty;
            public int? Year { get; private set; }
            public Guid RouteId { get; private set; }
            public BaseItem? Item { get; private set; }
            public Series? Series { get; private set; }
            public IReadOnlyList<string> LibraryIds { get; set; } = Array.Empty<string>();
            public int Count { get; private set; } = 1;
            public DateTimeOffset FirstSeen { get; private set; }
            public DateTimeOffset LastSeen { get; private set; }

            public static PendingGroup ForMovie(Movie movie, DateTimeOffset now) => new PendingGroup
            {
                Kind = "movie",
                Name = movie.Name ?? "Unknown",
                Year = movie.ProductionYear,
                RouteId = movie.Id,
                Item = movie,
                FirstSeen = now,
                LastSeen = now
            };

            public static PendingGroup ForSeries(Episode episode, Series series, DateTimeOffset now) => new PendingGroup
            {
                Kind = "series",
                Name = series.Name ?? episode.SeriesName ?? "Unknown",
                RouteId = series.Id,
                Item = episode,
                Series = series,
                FirstSeen = now,
                LastSeen = now
            };

            public PendingGroup Touch(DateTimeOffset now)
            {
                Count++;
                LastSeen = now;
                return this;
            }

            public (string Category, string Title, string Body, string Route) Compose()
            {
                // "N" format matches the routes SeerrWebhookService emits.
                var route = "/item/" + RouteId.ToString("N");
                var count = Count.ToString(CultureInfo.InvariantCulture);
                var year = Year?.ToString(CultureInfo.InvariantCulture);
                var (category, title, body) = Kind == "movie"
                    ? NotificationCenter.Compose("newMovie", new Dictionary<string, string?>
                    {
                        ["title"] = Name,
                        // Unmatched movies keep "(2024)" in their name.
                        ["year"] = year != null && Name.EndsWith("(" + year + ")", StringComparison.Ordinal) ? null : year
                    })
                    : NotificationCenter.Compose("newEpisodes", new Dictionary<string, string?>
                    {
                        ["series"] = Name,
                        ["count"] = count,
                        ["episodes"] = Count == 1 ? "1 new episode" : count + " new episodes"
                    });
                return (category, title, body, route);
            }
        }
    }
}
