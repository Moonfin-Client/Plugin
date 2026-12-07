using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moonfin.Reclaimerr;
using Moonfin.Server.Helpers;
using Moonfin.Server.Models;

namespace Moonfin.Server.Services;

/// <summary>
/// Builds the Reclaimerr Leaving Soon Home row for one user by resolving Reclaimerr's scheduled
/// deletions and cleanup candidates against the user's visible Jellyfin library and parental limit.
/// </summary>
public class ReclaimerrLeavingSoonService
{
    private const int MaxItems = 60;

    private readonly ReclaimerrSource _source;
    private readonly ILibraryManager _libraryManager;
    private readonly IServiceProvider _serviceProvider;
    private readonly ServerRatingLimitService _ratingLimits;
    private readonly ItemCardDtoMapper _mapper;
    private readonly ILogger<ReclaimerrLeavingSoonService> _logger;

    public ReclaimerrLeavingSoonService(
        ReclaimerrSource source,
        ILibraryManager libraryManager,
        IServiceProvider serviceProvider,
        ServerRatingLimitService ratingLimits,
        ItemCardDtoMapper mapper,
        ILogger<ReclaimerrLeavingSoonService> logger)
    {
        _source = source;
        _libraryManager = libraryManager;
        _serviceProvider = serviceProvider;
        _ratingLimits = ratingLimits;
        _mapper = mapper;
        _logger = logger;
    }

    public async Task<ReclaimerrLeavingSoonResponse> BuildAsync(Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        var response = new ReclaimerrLeavingSoonResponse();
        var settings = _source.CurrentSettings;
        if (settings == null || ReclaimerrAccess.Refusal(settings.AdminsOnly, isAdmin) != null)
        {
            return response;
        }

        var user = UserReflection.ResolveUser(_serviceProvider, userId);
        if (user == null)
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
            _logger.LogWarning(ex, "Failed to fetch Leaving Soon entries from Reclaimerr");
            return response;
        }

        if (entries.Count == 0)
        {
            return response;
        }

        var limit = _ratingLimits.ForUser(userId);
        var byGuid = ResolveByDirectIds(entries, user);
        var seenItemIds = new HashSet<Guid>();

        foreach (var entry in entries)
        {
            if (response.Items.Count >= MaxItems)
            {
                break;
            }

            var item = MatchItem(entry, byGuid, user);
            if (item == null || !limit.IsAllowed(item.OfficialRating))
            {
                continue;
            }

            if (!seenItemIds.Add(item.Id))
            {
                continue;
            }

            var card = _mapper.MapToDictionary(item, user);
            AttachReclaimerrMetadata(card, entry);
            response.Items.Add(card);
        }

        return response;
    }

    private Dictionary<Guid, BaseItem> ResolveByDirectIds(IReadOnlyList<ReclaimerrEntry> entries, object user)
    {
        var guids = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            foreach (var rawId in entry.ItemIdsForServer("jellyfin"))
            {
                if (Guid.TryParse(rawId, out var parsed) && parsed != Guid.Empty)
                {
                    guids.Add(parsed);
                }
            }
        }

        var map = new Dictionary<Guid, BaseItem>();
        if (guids.Count == 0)
        {
            return map;
        }

        var query = new InternalItemsQuery
        {
            ItemIds = guids.ToArray(),
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
            Recursive = true,
            EnableTotalRecordCount = false
        };

        if (!UserReflection.ApplyUser(query, user))
        {
            return map;
        }

        foreach (var item in _libraryManager.GetItemsResult(query).Items)
        {
            map[item.Id] = item;
        }

        return map;
    }

    private BaseItem? MatchItem(ReclaimerrEntry entry, Dictionary<Guid, BaseItem> byGuid, object user)
    {
        var wantedKind = entry.MediaType == ReclaimerrEntry.MediaTypeSeries
            ? BaseItemKind.Series
            : BaseItemKind.Movie;

        foreach (var rawId in entry.ItemIdsForServer("jellyfin"))
        {
            if (Guid.TryParse(rawId, out var parsed) &&
                byGuid.TryGetValue(parsed, out var direct) &&
                direct.GetBaseItemKind() == wantedKind)
            {
                return direct;
            }
        }

        var wantedProviders = new Dictionary<string, string>();
        if (entry.TmdbId != null) wantedProviders[MetadataProvider.Tmdb.ToString()] = entry.TmdbId;
        if (entry.TvdbId != null && wantedKind == BaseItemKind.Series) wantedProviders[MetadataProvider.Tvdb.ToString()] = entry.TvdbId;
        if (entry.ImdbId != null) wantedProviders[MetadataProvider.Imdb.ToString()] = entry.ImdbId;

        if (wantedProviders.Count == 0)
        {
            return null;
        }

        var query = new InternalItemsQuery
        {
            HasAnyProviderId = wantedProviders,
            IncludeItemTypes = [wantedKind],
            IsVirtualItem = false,
            Recursive = true,
            Limit = 1,
            EnableTotalRecordCount = false
        };

        if (!UserReflection.ApplyUser(query, user))
        {
            return null;
        }

        return _libraryManager.GetItemsResult(query).Items.FirstOrDefault();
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
