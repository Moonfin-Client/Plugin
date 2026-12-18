using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Emby.Plugins.Moonfin.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using Moonfin.LeavingSoon;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Emby's side of <see cref="LeavingSoonTracker"/>: the settings, what the calling user can
    /// see, and the library scan. Items are kept by their number, and answered with their GUID,
    /// the id the cards of the other Moonfin rows carry.
    /// </summary>
    public class LeavingSoonRowService
    {
        private readonly ServerRatingLimitService _ratingLimits;
        private readonly ILogger _logger;

        public LeavingSoonRowService(string dataFolderPath, ServerRatingLimitService ratingLimits, ILogger logger)
        {
            _ratingLimits = ratingLimits;
            _logger = logger;

            var folder = Path.Combine(dataFolderPath, "leaving-soon");
            var files = new EmbyStateFile();
            // Passed as an argument so braces in an exception message can't be read as format items.
            Action<string> warn = reason => _logger.Warn("{0}", "Leaving Soon: " + reason);
            Queue = new LeavingSoonDeleteQueue(folder, files, warn);
            Tracker = new LeavingSoonTracker(folder, files, Scan, warn, schedule: Queue);
            var library = new EmbyLeavingSoonLibrary(() => PluginServices.LibraryManager);
            Requests = new LeavingSoonRequests(Tracker, Queue, library);
            Deleter = new LeavingSoonDeleter(
                Queue,
                library,
                line => _logger.Info("{0}", line),
                line => _logger.Warn("{0}", line));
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
                    LeavingSoonSettings.ResolvedLibraries(
                        config.LeavingSoonLibraryIds,
                        (config.LeavingSoonLibraryIds ?? new List<string>()).Select(id => ItemKey(id)).OfType<string>()));

        /// <summary>
        /// The item number for an id an app sent, a number or a GUID, or null when it names no
        /// item. An item's GUID is unrelated to its number, so it is looked up through
        /// <paramref name="numberOf"/>. Libraries are keyed the same way.
        /// </summary>
        internal static string? ItemKey(string? id, Func<Guid, long?>? numberOf = null)
        {
            if (Guid.TryParse(id, out var guid))
            {
                if (guid == Guid.Empty) return null;
                var found = (numberOf ?? (g => PluginServices.LibraryManager?.GetItemById(g)?.InternalId))(guid);
                return found is { } n && n > 0 ? n.ToString(CultureInfo.InvariantCulture) : null;
            }

            return long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? number.ToString(CultureInfo.InvariantCulture)
                : null;
        }

        /// <param name="user">The user from the auth context.</param>
        public LeavingSoonViewer ViewerFor(User user) =>
            new LeavingSoonViewer(
                user.Policy?.IsAdministrator == true,
                keys => Visible(keys, user, PluginServices.LibraryManager),
                () => OpenableLibraries(user, PluginServices.LibraryManager),
                user.Id.ToString("N"),
                user.Name ?? string.Empty);

        /// <summary>
        /// The libraries this user can open, by item number, or null when they can't be read,
        /// which leaves every title to the item query.
        /// </summary>
        internal IReadOnlyCollection<string>? OpenableLibraries(User user, ILibraryManager? libraryManager)
        {
            if (libraryManager == null) return null;

            try
            {
                var openable = new List<string>();
                foreach (var info in libraryManager.GetVirtualFolders())
                {
                    BaseItem? folder = null;
                    if (long.TryParse(info.ItemId, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) folder = libraryManager.GetItemById(number);
                    else if (Guid.TryParse(info.ItemId, out var guid)) folder = libraryManager.GetItemById(guid);

                    if (folder != null && folder.IsVisible(user)) openable.Add(KeyOf(folder.InternalId));
                }

                return openable;
            }
            catch (Exception ex)
            {
                _logger.Debug("{0}", "Leaving Soon: couldn't read which libraries a user can open: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// The items among <paramref name="keys"/> this user can see. The query applies their
        /// parental limits and blocked tags; a query by id doesn't limit libraries, so each item
        /// is checked for that on top, and for the server-wide rating limit.
        /// </summary>
        internal IReadOnlyDictionary<string, LeavingSoonVisibleItem> Visible(IReadOnlyList<string> keys, User user, ILibraryManager? libraryManager)
        {
            var visible = new Dictionary<string, LeavingSoonVisibleItem>(StringComparer.Ordinal);
            var wanted = new HashSet<long>(keys
                .Select(key => long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
                .Where(number => number > 0));

            // An empty id list would match the whole library.
            if (wanted.Count == 0 || libraryManager == null) return visible;

            var query = new InternalItemsQuery
            {
                User = user,
                ItemIds = wanted.ToArray(),
                IsVirtualItem = false,
                Recursive = true,
                EnableTotalRecordCount = false
            };

            var limit = _ratingLimits.ForUser(user);
            foreach (var item in libraryManager.GetItemsResult(query).Items)
            {
                if (!wanted.Contains(item.InternalId) || !item.IsVisibleStandalone(user) || !limit.IsAllowed(item.OfficialRating)) continue;

                visible[item.InternalId.ToString(CultureInfo.InvariantCulture)] =
                    new LeavingSoonVisibleItem(ClientIdOf(item.Id), () => SettingsService.MapItemToDto(item, user));
            }

            return visible;
        }

        /// <summary>
        /// Every movie and series with its newest add and its newest play by anyone. A series
        /// takes the newest of its own add, its episodes' adds and its episodes' plays. Plays are
        /// read only for what each user played or has in progress, not for the whole library.
        /// </summary>
        private IReadOnlyList<LeavingSoonTitle> Scan(CancellationToken cancellationToken)
        {
            var libraryManager = PluginServices.LibraryManager;
            if (libraryManager == null) throw new InvalidOperationException("the library isn't ready yet");

            var scan = new LeavingSoonScan();
            var titleQuery = new InternalItemsQuery
            {
                IncludeItemTypes = new[] { "Movie", "Series" },
                IsVirtualItem = false,
                Recursive = true
            };

            foreach (var item in libraryManager.GetItemsResult(titleQuery).Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scan.AddTitle(KeyOf(item.InternalId), item.DateCreated, LibrariesOf(libraryManager, item));
            }

            var episodeQuery = new InternalItemsQuery
            {
                IncludeItemTypes = new[] { "Episode" },
                IsVirtualItem = false,
                Recursive = true
            };

            foreach (var episode in libraryManager.GetItemsResult(episodeQuery).Items.OfType<Episode>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                scan.AddEpisode(KeyOf(episode.SeriesId), episode.DateCreated);
            }

            var userManager = PluginServices.UserManager;
            var userDataManager = PluginServices.UserDataManager;
            if (userManager == null || userDataManager == null)
            {
                // Without plays, a title someone watched yesterday would look idle. The tracker keeps the last scan.
                throw new InvalidOperationException("users or play data can't be read yet");
            }

            foreach (var user in userManager.GetUserList(new UserQuery()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadPlays(libraryManager, userDataManager, user, played: true, scan, cancellationToken);
                ReadPlays(libraryManager, userDataManager, user, played: false, scan, cancellationToken);
            }

            return scan.Titles();
        }

        // What one user played (or has in progress, for played: false), folded into the titles.
        private void ReadPlays(ILibraryManager libraryManager, IUserDataManager userDataManager, User user, bool played, LeavingSoonScan scan, CancellationToken cancellationToken)
        {
            var query = new InternalItemsQuery
            {
                User = user,
                IncludeItemTypes = new[] { "Movie", "Episode" },
                IsVirtualItem = false,
                Recursive = true
            };

            if (played) query.IsPlayed = true;
            else query.IsResumable = true;

            foreach (var item in libraryManager.GetItemsResult(query).Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var titleKey = KeyOf(item is Episode episode ? episode.SeriesId : item.InternalId);
                if (!scan.Has(titleKey)) continue;

                // A play that is missed makes a title look idle, so a read that fails fails the scan,
                // and the tracker keeps the last one.
                try
                {
                    scan.AddPlay(titleKey, userDataManager.GetUserData(user, item)?.LastPlayedDate);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    throw new InvalidOperationException("the play data of " + item.InternalId + " can't be read: " + ex.Message, ex);
                }
            }
        }

        /// <summary>
        /// The id as the card writes it: <see cref="SettingsService.MapItemToDto"/> carries the
        /// GUID, which MoonfinJson spells with dashes, so the schedule spells it the same way.
        /// </summary>
        internal static string ClientIdOf(Guid id) => id.ToString("D");

        private static string KeyOf(long internalId) => internalId.ToString(CultureInfo.InvariantCulture);

        // A title whose libraries can't be read would be saved with none, and then drop out of every
        // row and library pick, so a failure here fails the scan.
        private List<string> LibrariesOf(ILibraryManager libraryManager, BaseItem item)
        {
            try
            {
                return libraryManager.GetCollectionFolders(item)
                    .Select(f => f.InternalId.ToString(CultureInfo.InvariantCulture))
                    .ToList();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("the libraries of " + item.InternalId + " can't be read: " + ex.Message, ex);
            }
        }
    }
}
