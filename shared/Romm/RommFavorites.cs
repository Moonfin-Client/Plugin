using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Romm;

/// <summary>
/// The current user's RomM favorites. A favorite is membership in the user's "Favorites"
/// collection, so the plugin asks RomM for the favorite rom ids as that user and keeps the answer
/// briefly; the shared library snapshot stays untouched.
/// </summary>
public sealed class RommFavorites
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly RommSource _source;
    private readonly Func<DateTime> _clock;
    private readonly ConcurrentDictionary<Guid, CachedIds> _cache = new ConcurrentDictionary<Guid, CachedIds>();

    public RommFavorites(RommSource source, Func<DateTime>? clock = null)
    {
        _source = source;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>Whether this user has a RomM link. Without one there are no favorites.</summary>
    public bool IsSupported(Guid? userId) =>
        userId.HasValue && _source.Accounts?.TokenFor(userId.Value) != null;

    /// <summary>
    /// The rom ids the user favorited. Empty without a link, and while RomM is unreachable: a
    /// favorite is an enrichment, so an outage reads as none rather than failing the page.
    /// </summary>
    public async Task<ISet<int>> IdsAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (!IsSupported(userId))
        {
            return new HashSet<int>();
        }

        // Keyed by the link's token too, so relinking to another RomM account never shows the
        // previous account's favorites.
        var link = _source.Accounts?.LinkFor(userId);
        var token = link?.Token;
        var now = _clock();
        if (_cache.TryGetValue(userId, out var cached) && cached.ExpiresUtc > now && cached.Token == token)
        {
            return new HashSet<int>(cached.Ids);
        }

        HashSet<int> ids;
        try
        {
            // The captured link's own server and token: ForUser falls back to the admin's source
            // once a link is gone, and an unlink mid-lookup must not show the admin's favorites as
            // the user's. Its own server, so a server change mid-lookup can't carry the token off.
            if (link is not var (baseUrl, linkToken) || string.IsNullOrEmpty(linkToken) || string.IsNullOrEmpty(baseUrl))
            {
                return new HashSet<int>();
            }

            var client = _source.ClientFor(baseUrl, linkToken);

            ids = (await client.FavoriteRomIdsAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        }
        catch (Exception e) when ((RommAccounts.IsRommFailure(e) || e is IOException) && !cancellationToken.IsCancellationRequested)
        {
            return new HashSet<int>();
        }

        _cache[userId] = new CachedIds(token, ids, now + Lifetime);
        return new HashSet<int>(ids);
    }

    /// <summary>Drops a user's cached favorites after a change.</summary>
    public void Forget(Guid userId) => _cache.TryRemove(userId, out _);

    private sealed record CachedIds(string? Token, HashSet<int> Ids, DateTime ExpiresUtc);
}
