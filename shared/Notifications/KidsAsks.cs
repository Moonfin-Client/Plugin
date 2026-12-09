using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Moonfin.Notifications;

/// <summary>A grown-up a kid can ask, with what the kid calls them (Mom, Tio, Granny).</summary>
public sealed class KidsGrownUp
{
    [JsonPropertyName("userId")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;
}

/// <summary>One kid asking their grown-ups to leave Kids Mode.</summary>
public sealed class KidsAsk
{
    public string Id { get; set; } = string.Empty;
    public string KidUserId { get; set; } = string.Empty;
    public string KidName { get; set; } = string.Empty;
    public IReadOnlyList<KidsGrownUp> GrownUps { get; set; } = Array.Empty<KidsGrownUp>();
    public DateTime CreatedUtc { get; set; }

    /// <summary>pending, approved or denied.</summary>
    public string Status { get; set; } = "pending";

    /// <summary>The title of the grown-up who answered.</summary>
    public string? AnsweredBy { get; set; }

    /// <summary>The id pushes carry, so the Approve and Deny buttons know they're answering a kids ask.</summary>
    public string PushRequestId => PushPrefix + Id;

    public const string PushPrefix = "kids:";

    public bool CanSee(string userId) => Same(userId, KidUserId) || GrownUpFor(userId) != null;

    public KidsGrownUp? GrownUpFor(string userId) => GrownUps.FirstOrDefault(g => Same(g.UserId, userId));

    internal static bool Same(string a, string b) =>
        string.Equals(a.Replace("-", string.Empty), b.Replace("-", string.Empty), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The open asks, kept in memory since one only matters for the few minutes a kid waits on it.
/// </summary>
public sealed class KidsAskStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    // Pressing Ask again this soon hands back the same ask, so a kid can't flood the grown-ups' phones.
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, KidsAsk> _asks = new();

    /// <summary>
    /// Opens an ask, or returns the kid's pending one from under a minute ago. Fresh is false
    /// then, and the grown-ups were already told.
    /// </summary>
    public (KidsAsk Ask, bool Fresh) Open(string kidUserId, string kidName, IReadOnlyList<KidsGrownUp> grownUps, DateTime now)
    {
        Prune(now);
        var mine = _asks.Values.Where(a => KidsAsk.Same(a.KidUserId, kidUserId)).ToList();
        if (mine.FirstOrDefault(a => a.Status == "pending" && now - a.CreatedUtc < Cooldown) is { } recent)
        {
            return (recent, false);
        }

        foreach (var old in mine)
        {
            _asks.TryRemove(old.Id, out _);
        }

        var ask = new KidsAsk
        {
            Id = Guid.NewGuid().ToString("N"),
            KidUserId = kidUserId,
            KidName = kidName,
            GrownUps = grownUps.Where(g => !KidsAsk.Same(g.UserId, kidUserId)).ToList(),
            CreatedUtc = now,
        };
        _asks[ask.Id] = ask;
        return (ask, true);
    }

    /// <summary>The ask, when it's still open or freshly answered and this user is in it.</summary>
    public KidsAsk? Get(string id, string userId, DateTime now)
    {
        Prune(now);
        return _asks.TryGetValue(Strip(id), out var ask) && ask.CanSee(userId) ? ask : null;
    }

    /// <summary>
    /// Records a grown-up's answer. The first answer stands, so a later one just reads it back.
    /// Null when the ask is gone or the user isn't one of its grown-ups.
    /// </summary>
    public KidsAsk? Answer(string id, string userId, bool approve, DateTime now)
    {
        var ask = Get(id, userId, now);
        var grownUp = ask?.GrownUpFor(userId);
        if (ask == null || grownUp == null)
        {
            return null;
        }

        lock (ask)
        {
            if (ask.Status == "pending")
            {
                ask.Status = approve ? "approved" : "denied";
                ask.AnsweredBy = grownUp.Title;
            }
        }

        return ask;
    }

    private static string Strip(string id) => id.StartsWith(KidsAsk.PushPrefix, StringComparison.Ordinal) ? id.Substring(KidsAsk.PushPrefix.Length) : id;

    private void Prune(DateTime now)
    {
        foreach (var ask in _asks.Values.Where(a => now - a.CreatedUtc > Lifetime))
        {
            _asks.TryRemove(ask.Id, out _);
        }
    }
}
