using System.Collections.Concurrent;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Moonfin.Server.Services;

/// <summary>
/// Notifies opted-in users (SSE + push) when new media lands in the library, so closed apps
/// hear about additions that aren't Seerr requests. Additions are coalesced per movie /
/// series with a quiet-period flush so a season drop or import burst produces one
/// notification instead of dozens. Each user only hears about what they can see, in the
/// libraries they picked, and, if they asked, only shows they're watching. When more than a few
/// things reach one user in a flush they get a single summary instead.
/// </summary>
public class NewMediaNotifier : IHostedService, IDisposable
{
    // Flush a group once it has been quiet this long...
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(60);

    // ...or unconditionally once it has been pending this long (continuous imports).
    private static readonly TimeSpan MaxPending = TimeSpan.FromMinutes(5);

    // Ignore events for a window after startup: server boot triggers library scans whose
    // additions are not "new" to the user.
    private static readonly TimeSpan StartupSuppression = TimeSpan.FromMinutes(5);

    // More groups than this in a single flush collapses into one summary notification.
    private const int MaxGroupsPerFlush = 5;

    private static readonly TimeSpan FlushScanInterval = TimeSpan.FromSeconds(15);

    private readonly ILibraryManager _libraryManager;
    private readonly NotificationCenter _center;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<NewMediaNotifier> _logger;

    private readonly ConcurrentDictionary<Guid, PendingGroup> _pending = new();
    private Timer? _flushTimer;
    private DateTimeOffset _startedAt;

    public NewMediaNotifier(
        ILibraryManager libraryManager,
        NotificationCenter center,
        IServiceProvider serviceProvider,
        ILogger<NewMediaNotifier> logger)
    {
        _libraryManager = libraryManager;
        _center = center;
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _startedAt = DateTimeOffset.UtcNow;
        _libraryManager.ItemAdded += OnItemAdded;
        _flushTimer = new Timer(_ => FlushDueGroups(), null, FlushScanInterval, FlushScanInterval);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _flushTimer?.Dispose();
        _flushTimer = null;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _flushTimer?.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (DateTimeOffset.UtcNow - _startedAt < StartupSuppression)
            {
                return;
            }

            var item = e.Item;
            if (item == null || item.IsVirtualItem || item.Id == Guid.Empty)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            switch (item)
            {
                case Movie movie:
                    _pending.AddOrUpdate(
                        movie.Id,
                        _ => PendingGroup.ForMovie(movie, now),
                        (_, g) => g.Touch(now));
                    break;

                // A new episode's SeriesId is still empty when ItemAdded fires on 10.11, so the
                // series is found through its parent folders instead.
                case Episode episode when episode.Series is { } series:
                    _pending.AddOrUpdate(
                        series.Id,
                        _ => PendingGroup.ForSeries(episode, series, now),
                        (_, g) => g.Touch(now));
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "New-media event handling failed");
        }
    }

    private void FlushDueGroups()
    {
        if (_pending.IsEmpty)
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            var flushKey = now.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var due = new List<PendingGroup>();
            foreach (var pair in _pending)
            {
                var group = pair.Value;
                if (now - group.LastSeen >= QuietPeriod || now - group.FirstSeen >= MaxPending)
                {
                    if (_pending.TryRemove(pair.Key, out var removed))
                    {
                        due.Add(removed);
                    }
                }
            }

            if (due.Count == 0)
            {
                return;
            }

            // Logged before any of the quiet exits below, so the log always shows the notifier
            // ran and whether anyone opted in.
            var recipients = _center.CandidateUsers()
                .Select(id => (Id: id, Prefs: _center.PrefsOf(id)))
                .Where(r => r.Prefs.NotifyOnNewMedia)
                .ToList();
            _logger.LogInformation(
                "newMedia: {Groups} groups ready for {Users} opted in users",
                due.Count, recipients.Count);
            if (recipients.Count == 0)
            {
                return;
            }

            if (!Helpers.UserReflection.CanResolveUsers(_serviceProvider))
            {
                _logger.LogWarning("newMedia: no user manager, so nobody can be checked for access to new items");
                return;
            }

            foreach (var group in due)
            {
                group.LibraryIds = LibrariesOf(group.Item);
            }

            foreach (var (id, prefs) in recipients)
            {
                var user = ResolveUser(id);
                if (user == null)
                {
                    continue;
                }

                var wanted = due
                    .Where(g => prefs.WantsLibrary(g.LibraryIds) &&
                        IsVisibleToUser(g.Item, user) &&
                        (g.Kind == "movie" || !prefs.WantsOnlyWatchedShows || IsWatching(user, g.RouteId)))
                    .ToList();
                if (wanted.Count == 0)
                {
                    continue;
                }

                if (wanted.Count > MaxGroupsPerFlush)
                {
                    var total = wanted.Sum(g => g.Count);
                    var (category, title, body) = NotificationCenter.Compose(
                        "newMediaSummary",
                        new Dictionary<string, string?> { ["count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                    // Keyed by flush, so a second summary a few seconds later isn't dropped as a repeat.
                    _center.Send(id, new UserNotification(
                        category, title, body, string.Empty, DedupeKey: flushKey));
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
            _logger.LogWarning(ex, "New-media flush failed");
        }
    }

    private IReadOnlyList<Guid> LibrariesOf(BaseItem? item)
    {
        if (item == null)
        {
            return Array.Empty<Guid>();
        }

        try
        {
            return _libraryManager.GetCollectionFolders(item).Select(f => f.Id).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "newMedia: couldn't read the libraries of {ItemId}", item.Id);
            return Array.Empty<Guid>();
        }
    }

    // A show counts as watched when the user has favorited it, played any episode of it, or has
    // one in progress. When the check can't be made it fails open.
    private bool IsWatching(object user, Guid seriesId)
    {
        try
        {
            return HasAny(user, new InternalItemsQuery { ItemIds = new[] { seriesId }, IsFavorite = true }) ||
                HasAny(user, new InternalItemsQuery
                {
                    AncestorIds = new[] { seriesId },
                    IncludeItemTypes = new[] { BaseItemKind.Episode },
                    IsPlayed = true,
                    Recursive = true
                }) ||
                HasAny(user, new InternalItemsQuery
                {
                    AncestorIds = new[] { seriesId },
                    IncludeItemTypes = new[] { BaseItemKind.Episode },
                    IsResumable = true,
                    Recursive = true
                });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "newMedia: couldn't tell whether a user watches series {SeriesId}", seriesId);
            return true;
        }
    }

    private bool HasAny(object user, InternalItemsQuery query)
    {
        query.Limit = 1;
        query.EnableTotalRecordCount = false;
        if (!Helpers.UserReflection.ApplyUser(query, user))
        {
            throw new InvalidOperationException("This server version won't take a user on an item query");
        }

        return _libraryManager.GetItemsResult(query).Items.Count > 0;
    }

    private object? ResolveUser(Guid userId)
    {
        try
        {
            return Helpers.UserReflection.ResolveUser(_serviceProvider, userId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "newMedia: couldn't resolve user {UserId}", userId);
            return null;
        }
    }

    // IsVisible only checks ratings and tags, so this asks IsVisibleStandalone, which also checks
    // library access. It fails closed: a user we can't check hears nothing rather than seeing
    // titles from a library they can't open.
    private static bool IsVisibleToUser(BaseItem? item, object user) =>
        item != null && Helpers.UserReflection.IsVisibleStandaloneTo(item, user);

    private sealed class PendingGroup
    {
        public required string Kind { get; init; }
        public required string Name { get; init; }
        public int? Year { get; init; }
        public required Guid RouteId { get; init; }
        public BaseItem? Item { get; init; }
        public int Count { get; private set; } = 1;
        public IReadOnlyList<Guid> LibraryIds { get; set; } = Array.Empty<Guid>();
        public DateTimeOffset FirstSeen { get; private set; }
        public DateTimeOffset LastSeen { get; private set; }

        public static PendingGroup ForMovie(Movie movie, DateTimeOffset now) => new()
        {
            Kind = "movie",
            Name = movie.Name ?? "Unknown",
            Year = movie.ProductionYear,
            RouteId = movie.Id,
            Item = movie,
            FirstSeen = now,
            LastSeen = now
        };

        public static PendingGroup ForSeries(Episode episode, Series series, DateTimeOffset now) => new()
        {
            Kind = "series",
            Name = series.Name ?? "Unknown",
            RouteId = series.Id,
            Item = episode,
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
            var route = $"/item/{RouteId.ToString("N")}";
            var count = Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var year = Year?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var (category, title, body) = Kind == "movie"
                ? NotificationCenter.Compose("newMovie", new Dictionary<string, string?>
                {
                    ["title"] = Name,
                    // Unmatched movies keep "(2024)" in their name.
                    ["year"] = year != null && Name.EndsWith($"({year})", StringComparison.Ordinal) ? null : year
                })
                : NotificationCenter.Compose("newEpisodes", new Dictionary<string, string?>
                {
                    ["series"] = Name,
                    ["count"] = count,
                    ["episodes"] = Count == 1 ? "1 new episode" : $"{count} new episodes"
                });
            return (category, title, body, route);
        }
    }
}
