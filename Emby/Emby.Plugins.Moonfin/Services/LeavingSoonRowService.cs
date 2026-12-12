using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using Emby.Plugins.Moonfin.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Logging;
using Moonfin.Reclaimerr;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Emby's side of <see cref="ReclaimerrLeavingSoon"/>: the configured connection, and what the
    /// calling user can see. Items go by their number, which is the id Emby's own API gives apps
    /// and the one Reclaimerr stores, not by the GUID the item also has.
    /// </summary>
    public class LeavingSoonRowService
    {
        // No redirects, so the Reclaimerr token never leaves the configured server.
        private readonly HttpClient _client = new HttpClient(ReclaimerrClient.CreateHandler());
        private readonly ServerRatingLimitService _ratingLimits;

        public LeavingSoonRowService(ServerRatingLimitService ratingLimits, ILogger logger)
        {
            _ratingLimits = ratingLimits;
            Rows = new ReclaimerrLeavingSoon(() => _client, "emby", reason => logger.Warn("Leaving Soon: " + reason));
        }

        public ReclaimerrLeavingSoon Rows { get; }

        /// <summary>The connection as configured now, or null when the connector is off or unfinished.</summary>
        internal static ReclaimerrSettings? Settings(PluginConfiguration? config) =>
            config == null
                ? null
                : ReclaimerrSettings.From(
                    config.ReclaimerrEnabled,
                    config.ReclaimerrUrl,
                    config.ReclaimerrApiKey,
                    config.ReclaimerrKeepDays,
                    config.ReclaimerrKeepAdminsOnly,
                    config.ReclaimerrAllowDeleteRequests);

        /// <summary>
        /// The item number for the id an app sent, or null when it names no item. An item's GUID
        /// is unrelated to its number, so it is looked up through <paramref name="numberOf"/>.
        /// </summary>
        internal static string? ItemKey(string? id, Func<Guid, long?>? numberOf = null)
        {
            if (!Guid.TryParse(id, out var guid)) return ReclaimerrItemId.Normalize("emby", id);
            if (guid == Guid.Empty) return null;

            var number = (numberOf ?? (g => PluginServices.LibraryManager?.GetItemById(g)?.InternalId))(guid);
            return ReclaimerrItemId.Normalize("emby", number?.ToString(CultureInfo.InvariantCulture));
        }

        /// <param name="user">The user from the auth context.</param>
        public LeavingSoonViewer ViewerFor(User user) =>
            new LeavingSoonViewer(user.Id, user.Name, user.Policy?.IsAdministrator == true, ids => Visible(ids, user));

        /// <summary>
        /// The items among <paramref name="itemIds"/> this user can see. The query applies their
        /// parental limits and blocked tags; a query by id doesn't limit libraries, so each item
        /// is checked for that on top.
        /// </summary>
        private IReadOnlyDictionary<string, (string? MediaType, Func<object> Card)> Visible(IReadOnlyList<string> itemIds, User user)
        {
            var visible = new Dictionary<string, (string? MediaType, Func<object> Card)>(StringComparer.Ordinal);
            var wanted = itemIds.Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToArray();
            var libraryManager = PluginServices.LibraryManager;

            // An empty id list would match the whole library.
            if (wanted.Length == 0 || libraryManager == null) return visible;

            var query = new InternalItemsQuery(user)
            {
                ItemIds = wanted,
                IsVirtualItem = false,
                Recursive = true,
                EnableTotalRecordCount = false
            };

            var limit = _ratingLimits.ForUser(user);
            var asked = new HashSet<long>(wanted);
            foreach (var item in libraryManager.GetItemsResult(query).Items)
            {
                if (!asked.Contains(item.InternalId) || !item.IsVisibleStandalone(user) || !limit.IsAllowed(PosterBadgesService.RatingOf(item))) continue;

                var key = item.InternalId.ToString(CultureInfo.InvariantCulture);
                visible[key] = (MediaTypeOf(item), () => SettingsService.MapItemToDto(item, user, key));
            }

            return visible;
        }

        /// <summary>Null for what can't be requested: only movies and whole series can.</summary>
        private static string? MediaTypeOf(BaseItem item) => item is Movie ? "movie" : item is Series ? "series" : null;
    }
}
