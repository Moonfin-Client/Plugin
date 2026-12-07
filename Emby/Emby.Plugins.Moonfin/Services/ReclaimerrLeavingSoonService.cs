using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Api;
using Emby.Plugins.Moonfin.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using Moonfin.Reclaimerr;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Builds the Reclaimerr Leaving Soon Home row for one Emby user, resolving scheduled deletions
    /// and cleanup candidates against visible library items and the user's parental rating limit.
    /// </summary>
    public class ReclaimerrLeavingSoonService
    {
        private const int MaxItems = 60;

        private readonly ReclaimerrSource _source;
        private readonly ServerRatingLimitService _ratingLimits;
        private readonly ILogger _logger;

        public ReclaimerrLeavingSoonService(
            ReclaimerrSource source,
            ServerRatingLimitService ratingLimits,
            ILogger logger)
        {
            _source = source;
            _ratingLimits = ratingLimits;
            _logger = logger;
        }

        public async Task<ReclaimerrLeavingSoonResponse> BuildAsync(User user, bool isAdmin, CancellationToken cancellationToken)
        {
            var response = new ReclaimerrLeavingSoonResponse();
            var settings = _source.CurrentSettings;
            if (settings == null || ReclaimerrAccess.Refusal(settings.AdminsOnly, isAdmin) != null)
            {
                return response;
            }

            var libraryManager = PluginServices.LibraryManager;
            if (libraryManager == null)
            {
                return response;
            }

            IReadOnlyList<ReclaimerrEntry> entries;
            try
            {
                entries = await _source.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn("Failed to fetch Leaving Soon entries from Reclaimerr: " + ex.Message);
                return response;
            }

            if (entries.Count == 0)
            {
                return response;
            }

            var limit = _ratingLimits.ForUser(user);
            var seenIds = new HashSet<Guid>();

            foreach (var entry in entries)
            {
                if (response.Items.Count >= MaxItems)
                {
                    break;
                }

                var item = MatchItem(libraryManager, entry, user);
                if (item == null || !item.IsVisible(user) || !limit.IsAllowed(item.OfficialRating))
                {
                    continue;
                }

                if (!seenIds.Add(item.Id))
                {
                    continue;
                }

                var card = SettingsService.MapItemToDictionary(item, user);
                AttachReclaimerrMetadata(card, entry);
                response.Items.Add(card);
            }

            return response;
        }

        private static BaseItem? MatchItem(ILibraryManager libraryManager, ReclaimerrEntry entry, User user)
        {
            var wantedTypeName = entry.MediaType == ReclaimerrEntry.MediaTypeSeries ? "Series" : "Movie";

            foreach (var rawId in entry.ItemIdsForServer("emby"))
            {
                BaseItem? direct = null;
                if (long.TryParse(rawId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var internalId) && internalId > 0)
                {
                    direct = libraryManager.GetItemById(internalId);
                }
                else if (Guid.TryParse(rawId, out var guid) && guid != Guid.Empty)
                {
                    direct = libraryManager.GetItemById(guid);
                }

                if (direct != null &&
                    !direct.IsVirtualItem &&
                    string.Equals(direct.GetType().Name, wantedTypeName, StringComparison.OrdinalIgnoreCase))
                {
                    return direct;
                }
            }

            var providers = new List<KeyValuePair<string, string>>();
            if (entry.TmdbId != null) providers.Add(new KeyValuePair<string, string>("Tmdb", entry.TmdbId));
            if (entry.TvdbId != null && wantedTypeName == "Series") providers.Add(new KeyValuePair<string, string>("Tvdb", entry.TvdbId));
            if (entry.ImdbId != null) providers.Add(new KeyValuePair<string, string>("Imdb", entry.ImdbId));

            if (providers.Count == 0)
            {
                return null;
            }

            var query = new InternalItemsQuery(user)
            {
                IncludeItemTypes = new[] { wantedTypeName },
                IsVirtualItem = false,
                Recursive = true,
                Limit = 1,
                AnyProviderIdEquals = providers
            };

            return libraryManager.GetItemsResult(query).Items.FirstOrDefault();
        }

        private static void AttachReclaimerrMetadata(Dictionary<string, object?> card, ReclaimerrEntry entry)
        {
            card["ReclaimerrStatus"] = entry.Status;
            if (entry.DeleteAt.HasValue)
            {
                card["ReclaimerrDeleteAt"] = entry.DeleteAt.Value.ToUniversalTime().ToString("O");
            }
            if (entry.DaysRemaining.HasValue)
            {
                card["ReclaimerrDaysRemaining"] = entry.DaysRemaining.Value;
            }
            if (!string.IsNullOrWhiteSpace(entry.SourceType))
            {
                card["ReclaimerrSource"] = entry.SourceType;
            }
            if (!string.IsNullOrWhiteSpace(entry.RuleName))
            {
                card["ReclaimerrRuleName"] = entry.RuleName;
            }
            if (!string.IsNullOrWhiteSpace(entry.Reason))
            {
                card["ReclaimerrReason"] = entry.Reason;
            }
            if (!string.IsNullOrWhiteSpace(entry.Scope))
            {
                card["ReclaimerrScope"] = entry.Scope;
            }
            if (entry.SizeBytes.HasValue)
            {
                card["ReclaimerrSizeBytes"] = entry.SizeBytes.Value;
            }
        }
    }
}
