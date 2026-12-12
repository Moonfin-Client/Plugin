using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Reclaimerr;

/// <summary>The calling user, as each media server's plugin knows them from the auth context.</summary>
/// <param name="Visible">
/// The items among the ids given that this user can see, given their libraries, parental rating
/// and blocked tags, each with a builder for its Home card. Keyed by the id asked for.
/// </param>
public sealed record LeavingSoonViewer(
    Guid UserId,
    string UserName,
    bool IsAdmin,
    Func<IReadOnlyList<string>, IReadOnlyDictionary<string, Func<object>>> Visible);

/// <summary>
/// The Leaving Soon row and its Keep action: what Reclaimerr is about to remove, cut down to
/// what the calling user may see. Item ids are in the spelling of <see cref="ReclaimerrItemId"/>,
/// and a null one is no item.
/// </summary>
public sealed class ReclaimerrLeavingSoon
{
    private const int MaxRowItems = 40;
    private const int QueryBatch = 100;

    private readonly Action<string> _warn;
    private readonly ReclaimerrFeed _feed;

    /// <param name="httpClient">Hands out the HttpClient each call uses, built on <see cref="ReclaimerrClient.CreateHandler"/>.</param>
    /// <param name="service">Reclaimerr's name for this media server, "jellyfin" or "emby".</param>
    /// <param name="warn">Told what failed, for the log.</param>
    /// <param name="utcNow">The clock, for tests.</param>
    public ReclaimerrLeavingSoon(Func<HttpClient> httpClient, string service, Action<string> warn, Func<DateTime>? utcNow = null)
    {
        _warn = warn;
        _feed = new ReclaimerrFeed(httpClient, service, warn, utcNow);
    }

    /// <summary>Empty when the connector is off or Reclaimerr can't be read.</summary>
    public async Task<LeavingSoonRowResponse> RowAsync(ReclaimerrSettings? settings, LeavingSoonViewer? viewer, CancellationToken cancellationToken)
    {
        var response = new LeavingSoonRowResponse();
        if (settings == null || viewer == null)
        {
            return response;
        }

        var leaving = await _feed.LoadAsync(settings, cancellationToken).ConfigureAwait(false);
        if (leaving == null)
        {
            return response;
        }

        var mayKeep = MayKeep(settings, viewer);
        for (var offset = 0; offset < leaving.Count && response.Items.Count < MaxRowItems; offset += QueryBatch)
        {
            var batch = leaving.Skip(offset).Take(QueryBatch).ToList();
            var visible = viewer.Visible(batch.Select(l => l.ItemId).ToList());
            foreach (var entry in batch)
            {
                if (response.Items.Count >= MaxRowItems || !visible.TryGetValue(entry.ItemId, out var card))
                {
                    continue;
                }

                response.Items.Add(card());
                response.Schedule.Add(new LeavingSoonScheduleEntry
                {
                    ItemId = entry.ItemId,
                    LeavingAt = entry.LeavingAtUtc,
                    CanKeep = mayKeep && entry.CanKeep
                });
            }
        }

        return response;
    }

    public async Task<LeavingSoonItemResponse> ItemAsync(ReclaimerrSettings? settings, LeavingSoonViewer? viewer, string? itemId, CancellationToken cancellationToken)
    {
        var response = new LeavingSoonItemResponse();
        if (settings == null || viewer == null || !IsVisible(viewer, itemId))
        {
            return response;
        }

        var leaving = await _feed.LoadAsync(settings, cancellationToken).ConfigureAwait(false);
        var entry = leaving?.FirstOrDefault(l => l.ItemId == itemId);
        if (entry != null)
        {
            response.Leaving = true;
            response.LeavingAt = entry.LeavingAtUtc;
            response.CanKeep = entry.CanKeep && MayKeep(settings, viewer);
        }

        return response;
    }

    /// <summary>
    /// Keeps an item for the calling user, answering with the HTTP status to send. An item the
    /// user can't see answers the same as one that isn't there.
    /// </summary>
    public async Task<(int Status, LeavingSoonActionResponse Body)> KeepAsync(
        ReclaimerrSettings? settings,
        LeavingSoonViewer? viewer,
        string? itemId,
        CancellationToken cancellationToken)
    {
        if (settings == null || viewer == null || itemId == null || !IsVisible(viewer, itemId))
        {
            return Refused(404, "Item not found");
        }

        try
        {
            var (outcome, keptUntil) = await _feed.KeepAsync(
                settings,
                itemId,
                MayKeep(settings, viewer),
                "Kept in Moonfin by " + viewer.UserName,
                cancellationToken).ConfigureAwait(false);
            return outcome switch
            {
                ReclaimerrKeepOutcome.Kept => (200, new LeavingSoonActionResponse { Success = true, KeptUntil = keptUntil }),
                ReclaimerrKeepOutcome.NotLeaving => Refused(404, "This item is not leaving"),
                ReclaimerrKeepOutcome.NotAllowed => Refused(403, "You can't keep this item"),
                _ => Refused(502, "Reclaimerr could not be reached")
            };
        }
        catch (ReclaimerrException ex)
        {
            _warn("keeping " + itemId + " failed: " + ex.Message);
            return Refused(502, "Reclaimerr did not confirm that the item was kept");
        }
    }

    private static bool MayKeep(ReclaimerrSettings settings, LeavingSoonViewer viewer) =>
        !settings.KeepAdminsOnly || viewer.IsAdmin;

    private static bool IsVisible(LeavingSoonViewer viewer, string? itemId) =>
        itemId != null && viewer.Visible(new[] { itemId }).ContainsKey(itemId);

    private static (int Status, LeavingSoonActionResponse Body) Refused(int status, string error) =>
        (status, new LeavingSoonActionResponse { Error = error });
}
