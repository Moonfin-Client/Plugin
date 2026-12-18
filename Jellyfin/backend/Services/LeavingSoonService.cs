using System.Reflection;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using Moonfin.LeavingSoon;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Jellyfin's side of <see cref="LeavingSoonTracker"/>: the settings, what the calling user can
/// see, and the library scan. Items go by their GUID without dashes.
/// </summary>
public class LeavingSoonService
{
    // GetUserData takes the User the services only hold as an object, since its type moved
    // between 10.10 and 10.11, so it is bound the same reflective way the ratings endpoint does.
    private static readonly MethodInfo? _getUserData = typeof(IUserDataManager)
        .GetMethods()
        .FirstOrDefault(m =>
        {
            if (m.Name != "GetUserData")
            {
                return false;
            }

            var parameters = m.GetParameters();
            return parameters.Length == 2 &&
                parameters[1].ParameterType == typeof(BaseItem) &&
                typeof(UserItemData).IsAssignableFrom(m.ReturnType);
        });

    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IServiceProvider _serviceProvider;
    private readonly ServerRatingLimitService _ratingLimits;
    private readonly ItemCardDtoMapper _mapper;
    private readonly ILogger<LeavingSoonService> _logger;

    public LeavingSoonService(
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        IServiceProvider serviceProvider,
        ServerRatingLimitService ratingLimits,
        ItemCardDtoMapper mapper,
        ILogger<LeavingSoonService> logger)
    {
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _serviceProvider = serviceProvider;
        _ratingLimits = ratingLimits;
        _mapper = mapper;
        _logger = logger;

        var folder = Path.Combine(MoonfinPlugin.ResolveDataFolderPath(), "leaving-soon");
        var files = new JellyfinStateFile();
        void Warn(string reason) => _logger.LogWarning("Leaving Soon: {Reason}", reason);
        Queue = new LeavingSoonDeleteQueue(folder, files, Warn);
        Tracker = new LeavingSoonTracker(folder, files, Scan, Warn, schedule: Queue);
        var library = new JellyfinLeavingSoonLibrary(libraryManager);
        Requests = new LeavingSoonRequests(Tracker, Queue, library);
        Deleter = new LeavingSoonDeleter(
            Queue,
            library,
            line => _logger.LogInformation("{Line}", line),
            line => _logger.LogWarning("{Line}", line));
    }

    public LeavingSoonTracker Tracker { get; }

    /// <summary>The admin's queue of deletion requests.</summary>
    public LeavingSoonDeleteQueue Queue { get; }

    public LeavingSoonRequests Requests { get; }

    /// <summary>What the scheduled delete task runs. It deletes only what an admin scheduled.</summary>
    public LeavingSoonDeleter Deleter { get; }

    /// <summary>The admin's switches for deletion requests and the scheduled delete. Dry run is on unless the admin turned it off.</summary>
    internal static LeavingSoonDeleteSettings DeleteSettings(PluginConfiguration? config) =>
        LeavingSoonDeleteSettings.From(
            // Without the row, nobody would see a scheduled title's date before it goes.
            config != null && config.LeavingSoonEnabled && config.LeavingSoonRequestsEnabled,
            config != null && config.LeavingSoonEnabled && config.LeavingSoonDeleteEnabled,
            config?.LeavingSoonDeleteDryRun ?? true,
            config?.LeavingSoonGraceDays ?? LeavingSoonSettings.DefaultGraceDays);

    /// <summary>The admin's settings as they are now, or null when Leaving Soon is off.</summary>
    internal static LeavingSoonSettings? Settings(PluginConfiguration? config) =>
        config == null
            ? null
            : LeavingSoonSettings.From(
                config.LeavingSoonEnabled,
                config.LeavingSoonInactiveDays,
                config.LeavingSoonGraceDays,
                config.LeavingSoonKeepAdminsOnly,
                LeavingSoonSettings.ResolvedLibraries(config.LeavingSoonLibraryIds, LibraryKeys(config.LeavingSoonLibraryIds)));

    /// <summary>The picked libraries in the spelling the scan writes, GUIDs without dashes. Anything else is dropped.</summary>
    internal static IEnumerable<string> LibraryKeys(IEnumerable<string>? ids) =>
        (ids ?? Enumerable.Empty<string>())
            .Select(id => Guid.TryParse(id, out var guid) && guid != Guid.Empty ? guid.ToString("N") : null)
            .OfType<string>();

    /// <summary>The item key for an id from the route, or null when it names no item.</summary>
    internal static string? ItemKey(string? id) =>
        Guid.TryParse(id, out var guid) && guid != Guid.Empty ? guid.ToString("N") : null;

    /// <summary>
    /// The id as the card writes it: the card carries the GUID, which Jellyfin's API spells
    /// without dashes, so the schedule spells it the same way.
    /// </summary>
    internal static string ClientIdOf(Guid id) => id.ToString("N");

    /// <summary>The calling user, or null when Jellyfin doesn't know them.</summary>
    public LeavingSoonViewer? ViewerFor(Guid userId, bool isAdmin, string? userName = null)
    {
        var user = UserReflection.ResolveUser(_serviceProvider, userId);
        return user == null
            ? null
            : new LeavingSoonViewer(isAdmin, keys => Visible(keys, user, userId), () => OpenableLibraries(user), userId.ToString("N"), userName ?? string.Empty);
    }

    /// <summary>
    /// The libraries this user can open, GUIDs without dashes, or null when they can't be read,
    /// which leaves every title to the item query.
    /// </summary>
    internal IReadOnlyCollection<string>? OpenableLibraries(object user)
    {
        try
        {
            var openable = new List<string>();
            foreach (var info in _libraryManager.GetVirtualFolders())
            {
                if (!Guid.TryParse(info.ItemId, out var id))
                {
                    continue;
                }

                var folder = _libraryManager.GetItemById(id);
                if (folder != null && UserReflection.IsVisibleTo(folder, user))
                {
                    openable.Add(id.ToString("N"));
                }
            }

            return openable;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Leaving Soon: couldn't read which libraries a user can open");
            return null;
        }
    }

    /// <summary>
    /// The items among <paramref name="keys"/> this user can see. The query applies their parental
    /// limits and blocked tags; a query by id doesn't limit libraries, so each item is checked
    /// for that on top, and for the server-wide rating limit.
    /// </summary>
    internal IReadOnlyDictionary<string, LeavingSoonVisibleItem> Visible(IReadOnlyList<string> keys, object user, Guid userId)
    {
        var visible = new Dictionary<string, LeavingSoonVisibleItem>(StringComparer.Ordinal);
        var wanted = new HashSet<Guid>(keys.Select(key => Guid.TryParse(key, out var guid) ? guid : Guid.Empty).Where(guid => guid != Guid.Empty));

        // An empty id list would match the whole library.
        if (wanted.Count == 0)
        {
            return visible;
        }

        var query = new InternalItemsQuery
        {
            ItemIds = wanted.ToArray(),
            IsVirtualItem = false,
            Recursive = true,
            EnableTotalRecordCount = false
        };

        // Fails closed: a user the query can't take sees nothing.
        if (!UserReflection.ApplyUser(query, user))
        {
            return visible;
        }

        var limit = _ratingLimits.ForUser(userId);
        foreach (var item in _libraryManager.GetItemsResult(query).Items)
        {
            if (wanted.Contains(item.Id) && UserReflection.IsVisibleStandaloneTo(item, user) && limit.IsAllowed(item.OfficialRating))
            {
                visible[item.Id.ToString("N")] = new LeavingSoonVisibleItem(ClientIdOf(item.Id), () => _mapper.Map(item, user));
            }
        }

        return visible;
    }

    /// <summary>
    /// Every movie and series with its newest add and its newest play by anyone. A series takes
    /// the newest of its own add, its episodes' adds and its episodes' plays. Plays are read only
    /// for what each user played or has in progress, not for the whole library.
    /// </summary>
    private IReadOnlyList<LeavingSoonTitle> Scan(CancellationToken cancellationToken)
    {
        var scan = new LeavingSoonScan();
        var titleQuery = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
            Recursive = true,
            EnableTotalRecordCount = false
        };

        foreach (var item in _libraryManager.GetItemsResult(titleQuery).Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            scan.AddTitle(item.Id.ToString("N"), item.DateCreated, LibrariesOf(item));
        }

        var episodeQuery = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Episode],
            IsVirtualItem = false,
            Recursive = true,
            EnableTotalRecordCount = false
        };

        foreach (var episode in _libraryManager.GetItemsResult(episodeQuery).Items.OfType<Episode>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            scan.AddEpisode(episode.SeriesId.ToString("N"), episode.DateCreated);
        }

        var users = UserReflection.AllUsers(_serviceProvider);
        if (users == null || _getUserData == null)
        {
            // Without plays, a title someone watched yesterday would look idle. The tracker keeps the last scan.
            throw new InvalidOperationException("this server's users or play data can't be read");
        }

        foreach (var user in users.Cast<object>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadPlays(user, played: true, scan, cancellationToken);
            ReadPlays(user, played: false, scan, cancellationToken);
        }

        return scan.Titles();
    }

    // What one user played (or has in progress, for played: false), folded into the titles.
    private void ReadPlays(object user, bool played, LeavingSoonScan scan, CancellationToken cancellationToken)
    {
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
            IsVirtualItem = false,
            Recursive = true,
            EnableTotalRecordCount = false
        };

        if (played)
        {
            query.IsPlayed = true;
        }
        else
        {
            query.IsResumable = true;
        }

        // A play that is missed makes a title look idle, so a read that fails fails the scan,
        // and the tracker keeps the last one.
        if (!UserReflection.ApplyUser(query, user))
        {
            throw new InvalidOperationException("a user's plays can't be queried");
        }

        foreach (var item in _libraryManager.GetItemsResult(query).Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var titleKey = (item is Episode episode ? episode.SeriesId : item.Id).ToString("N");
            if (!scan.Has(titleKey))
            {
                continue;
            }

            try
            {
                var data = _getUserData!.Invoke(_userDataManager, [user, item]) as UserItemData;
                scan.AddPlay(titleKey, data?.LastPlayedDate);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException("the play data of " + item.Id.ToString("N") + " can't be read: " + (ex.InnerException ?? ex).Message, ex);
            }
        }
    }

    // A title whose libraries can't be read would be saved with none, and then drop out of every
    // row and library pick, so a failure here fails the scan.
    private List<string> LibrariesOf(BaseItem item)
    {
        try
        {
            return _libraryManager.GetCollectionFolders(item).Select(f => f.Id.ToString("N")).ToList();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("the libraries of " + item.Id.ToString("N") + " can't be read: " + ex.Message, ex);
        }
    }
}
