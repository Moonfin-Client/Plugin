using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Reclaimerr;

public enum ReclaimerrKeepOutcome
{
    Kept,
    Unavailable,
    NotLeaving,
    NotAllowed,
}

/// <summary>
/// What is leaving one media server soon: Reclaimerr's feed without the protected titles, kept
/// for a minute so every Home screen doesn't ask again. The pending delete requests are kept the
/// same way for every details page.
/// </summary>
public sealed class ReclaimerrFeed
{
    public static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(20);

    private readonly Func<HttpClient> _httpClient;
    private readonly string _service;
    private readonly Action<string>? _onFailure;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _loading = new SemaphoreSlim(1, 1);
    private readonly object _cacheLock = new object();
    private Cached<IReadOnlyList<ReclaimerrLeaving>?>? _leaving;
    private Cached<HashSet<(string ItemId, Guid UserId)>>? _pending;
    private int _generation;

    /// <param name="httpClient">Hands out the HttpClient each call uses, built on <see cref="ReclaimerrClient.CreateHandler"/>.</param>
    /// <param name="service">Reclaimerr's name for this media server, "jellyfin" or "emby".</param>
    /// <param name="onFailure">Told why a load failed, for the log.</param>
    /// <param name="utcNow">The clock, for tests.</param>
    public ReclaimerrFeed(Func<HttpClient> httpClient, string service, Action<string>? onFailure = null, Func<DateTime>? utcNow = null)
    {
        _httpClient = httpClient;
        _service = service;
        _onFailure = onFailure;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// The items leaving, soonest first, or null when Reclaimerr couldn't be read. A failure is
    /// cached too, so an unreachable server isn't waited on by every request.
    /// </summary>
    public Task<IReadOnlyList<ReclaimerrLeaving>?> LoadAsync(ReclaimerrSettings settings, CancellationToken cancellationToken) =>
        CachedAsync<IReadOnlyList<ReclaimerrLeaving>?>(() => _leaving, cached => _leaving = cached, settings, FetchAsync, null, cancellationToken);

    /// <summary>
    /// Whether this user's delete request for the item is still waiting, so the button isn't
    /// offered twice. A token without the delete_requests:read scope can't tell, which counts as
    /// "no" and is logged once per cache window.
    /// </summary>
    public async Task<bool> IsDeletePendingAsync(ReclaimerrSettings settings, string itemId, Guid userId, CancellationToken cancellationToken)
    {
        var pending = await CachedAsync(
            () => _pending,
            cached => _pending = cached,
            settings,
            (s, token) => new ReclaimerrClient(_httpClient(), s).GetPendingDeleteRequestsAsync(_service, token),
            new HashSet<(string ItemId, Guid UserId)>(),
            cancellationToken).ConfigureAwait(false);
        return pending.Contains((itemId, userId));
    }

    /// <summary>
    /// Reads the feed afresh, so a schedule made in the last minute counts, then protects
    /// everything that is taking the item away for the configured number of days. Throws
    /// <see cref="ReclaimerrException"/> on the first protection that fails.
    /// </summary>
    /// <param name="mayKeep">Whether this user is allowed to keep anything.</param>
    public async Task<(ReclaimerrKeepOutcome Outcome, DateTime? KeptUntil)> KeepAsync(
        ReclaimerrSettings settings,
        string itemId,
        bool mayKeep,
        string reason,
        CancellationToken cancellationToken)
    {
        Invalidate();
        var items = await LoadAsync(settings, cancellationToken).ConfigureAwait(false);
        if (items == null)
        {
            return (ReclaimerrKeepOutcome.Unavailable, null);
        }

        var item = items.FirstOrDefault(l => l.ItemId == itemId);
        if (item == null)
        {
            return (ReclaimerrKeepOutcome.NotLeaving, null);
        }

        if (!mayKeep || !item.CanKeep)
        {
            return (ReclaimerrKeepOutcome.NotAllowed, null);
        }

        var client = new ReclaimerrClient(_httpClient(), settings);
        var expiresAt = _utcNow().AddDays(settings.KeepDays);
        try
        {
            foreach (var target in item.Targets)
            {
                // Not tied to the request: a client that goes away mustn't leave the keep half
                // done. The client's own timeout still bounds each call.
                await client.ProtectAsync(target, expiresAt, reason, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            // Also after a failure, which may have reached Reclaimerr all the same.
            Invalidate();
        }

        return (ReclaimerrKeepOutcome.Kept, expiresAt);
    }

    /// <summary>Forgets what was read, so the next call asks Reclaimerr again.</summary>
    internal void Invalidate()
    {
        lock (_cacheLock)
        {
            _generation++;
            _leaving = null;
            _pending = null;
        }
    }

    /// <summary>
    /// The cached answer while it is fresh, else a new one from <paramref name="fetch"/>, or
    /// <paramref name="failed"/> when that fails. One load runs at a time.
    /// </summary>
    private async Task<T> CachedAsync<T>(
        Func<Cached<T>?> read,
        Action<Cached<T>> write,
        ReclaimerrSettings settings,
        Func<ReclaimerrSettings, CancellationToken, Task<T>> fetch,
        T failed,
        CancellationToken cancellationToken)
    {
        await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int generation;
            lock (_cacheLock)
            {
                var cached = read();
                if (cached != null && cached.Signature == settings.Signature && _utcNow() - cached.At < CacheTime)
                {
                    return cached.Value;
                }

                generation = _generation;
            }

            var value = failed;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(LoadTimeout);
                try
                {
                    value = await fetch(settings, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _onFailure?.Invoke(ex is ReclaimerrException ? ex.Message : "Reclaimerr could not be read: " + ex.GetType().Name);
                }
            }

            lock (_cacheLock)
            {
                // A change that landed during the load makes this answer stale.
                if (generation == _generation)
                {
                    write(new Cached<T>(settings.Signature, _utcNow(), value));
                }
            }

            return value;
        }
        finally
        {
            _loading.Release();
        }
    }

    private async Task<IReadOnlyList<ReclaimerrLeaving>?> FetchAsync(ReclaimerrSettings settings, CancellationToken cancellationToken)
    {
        var client = new ReclaimerrClient(_httpClient(), settings);
        var entries = await client.GetLeavingSoonAsync(_service, cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            return new List<ReclaimerrLeaving>();
        }

        // A protected title stays in the feed until Reclaimerr's next scan, so it is dropped here.
        var protections = (await client.GetProtectionsAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(p => (p.MediaType, p.MediaId));

        var byItem = new Dictionary<string, ReclaimerrLeaving>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (protections[(entry.Target.MediaType, entry.Target.MediaId)].Any(entry.Target.IsCoveredBy))
            {
                continue;
            }

            foreach (var id in entry.ItemIds)
            {
                if (!byItem.TryGetValue(id, out var leaving))
                {
                    byItem[id] = leaving = new ReclaimerrLeaving(id, entry.LeavingAtUtc);
                }

                leaving.Add(entry);
            }
        }

        return byItem.Values.OrderBy(l => l.LeavingAtUtc).ThenBy(l => l.ItemId, StringComparer.Ordinal).ToList();
    }

    private sealed record Cached<T>(string Signature, DateTime At, T Value);
}
