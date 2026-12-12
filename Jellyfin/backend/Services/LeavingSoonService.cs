using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using Moonfin.Reclaimerr;
using Moonfin.Server.Api;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Jellyfin's side of <see cref="ReclaimerrLeavingSoon"/>: the configured connection, and what the
/// calling user can see.
/// </summary>
public class LeavingSoonService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IServiceProvider _serviceProvider;
    private readonly ServerRatingLimitService _ratingLimits;
    private readonly ItemCardDtoMapper _mapper;

    public LeavingSoonService(
        ILibraryManager libraryManager,
        IServiceProvider serviceProvider,
        IHttpClientFactory httpClientFactory,
        ServerRatingLimitService ratingLimits,
        ItemCardDtoMapper mapper,
        ILogger<LeavingSoonService> logger)
    {
        _libraryManager = libraryManager;
        _serviceProvider = serviceProvider;
        _ratingLimits = ratingLimits;
        _mapper = mapper;
        Rows = new ReclaimerrLeavingSoon(
            () => httpClientFactory.CreateClient(ReclaimerrClient.HttpClientName),
            "jellyfin",
            reason => logger.LogWarning("Leaving Soon: {Reason}", reason));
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

    /// <summary>The calling user, or null when Jellyfin doesn't know them.</summary>
    public LeavingSoonViewer? ViewerFor(Guid userId, string? userName, bool isAdmin)
    {
        var user = UserReflection.ResolveUser(_serviceProvider, userId);
        return user == null
            ? null
            : new LeavingSoonViewer(userId, string.IsNullOrEmpty(userName) ? userId.ToString("N") : userName, isAdmin, ids => Visible(ids, user, userId));
    }

    /// <summary>
    /// The items among <paramref name="ids"/> this user can see. The query applies their parental
    /// limits and blocked tags; a query by id doesn't limit libraries, so each item is checked
    /// for that on top.
    /// </summary>
    private IReadOnlyDictionary<string, (string? MediaType, Func<object> Card)> Visible(IReadOnlyList<string> ids, object user, Guid userId)
    {
        var visible = new Dictionary<string, (string? MediaType, Func<object> Card)>();
        var wanted = ids.Select(Guid.Parse).ToHashSet();
        var query = new InternalItemsQuery
        {
            ItemIds = wanted.ToArray(),
            IsVirtualItem = false,
            Recursive = true,
            EnableTotalRecordCount = false
        };

        // An empty id list would match the whole library.
        if (wanted.Count == 0 || !UserReflection.ApplyUser(query, user))
        {
            return visible;
        }

        var limit = _ratingLimits.ForUser(userId);
        foreach (var item in _libraryManager.GetItemsResult(query).Items)
        {
            if (wanted.Contains(item.Id) && UserReflection.IsVisibleStandaloneTo(item, user) && limit.IsAllowed(PosterBadgesController.RatingOf(item)))
            {
                visible[item.Id.ToString("N")] = (MediaTypeOf(item), () => _mapper.Map(item, user));
            }
        }

        return visible;
    }

    /// <summary>Null for what can't be requested: only movies and whole series can.</summary>
    private static string? MediaTypeOf(BaseItem item) => item is Movie ? "movie" : item is Series ? "series" : null;
}
