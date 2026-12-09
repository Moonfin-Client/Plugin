using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Moonfin.Notifications;

/// <summary>Quiet hours: pushes wait while the user's local clock is inside the window.</summary>
public static class QuietHours
{
    private static readonly string[] Formats = { @"h\:mm", @"hh\:mm" };

    /// <summary>Parses "HH:mm", or returns null.</summary>
    public static TimeSpan? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !TimeSpan.TryParseExact(value!.Trim(), Formats, CultureInfo.InvariantCulture, out var time))
        {
            return null;
        }

        return time;
    }

    /// <summary>
    /// Whether <paramref name="utcNow"/> falls inside the window on the user's clock. A window that
    /// ends before it starts runs past midnight. A window that starts and ends at the same minute is off.
    /// </summary>
    public static bool IsQuiet(TimeSpan start, TimeSpan end, DateTime utcNow, int utcOffsetMinutes)
    {
        if (start == end)
        {
            return false;
        }

        var local = utcNow.AddMinutes(utcOffsetMinutes).TimeOfDay;
        return start < end
            ? local >= start && local < end
            : local >= start || local < end;
    }
}

/// <summary>
/// Drops repeats. The same notification for the same thing within a minute is dropped. On top of
/// that, different sources announcing the same library item (Seerr's "now available", new media
/// and a calendar reminder) count once within a longer window. A second batch from the same
/// source, like more episodes of one show, still goes out.
/// </summary>
public sealed class NotificationDedupe
{
    public static readonly TimeSpan SameKeyWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan CrossSourceWindow = TimeSpan.FromMinutes(15);

    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _sameKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Category, DateTime At)> _items = new(StringComparer.Ordinal);

    public bool ShouldSend(Guid userId, string category, string? key, string? route, DateTime utcNow)
    {
        lock (_gate)
        {
            Prune(utcNow);

            var sameKey = $"{userId:N}:{category}:{key ?? route ?? string.Empty}";
            if (_sameKey.TryGetValue(sameKey, out var last) && utcNow - last < SameKeyWindow)
            {
                return false;
            }

            string? itemKey = null;
            if (route != null && route.StartsWith("/item/", StringComparison.Ordinal))
            {
                itemKey = $"{userId:N}:{route}";
                if (_items.TryGetValue(itemKey, out var seen) &&
                    !string.Equals(seen.Category, category, StringComparison.Ordinal) &&
                    utcNow - seen.At < CrossSourceWindow)
                {
                    return false;
                }
            }

            _sameKey[sameKey] = utcNow;
            if (itemKey != null)
            {
                _items[itemKey] = (category, utcNow);
            }

            return true;
        }
    }

    private void Prune(DateTime utcNow)
    {
        foreach (var key in _sameKey.Where(p => utcNow - p.Value >= SameKeyWindow).Select(p => p.Key).ToList())
        {
            _sameKey.Remove(key);
        }

        foreach (var key in _items.Where(p => utcNow - p.Value.At >= CrossSourceWindow).Select(p => p.Key).ToList())
        {
            _items.Remove(key);
        }
    }
}

public static class NotificationTags
{
    /// <summary>
    /// A short tag for the push, so a newer push about the same thing replaces the older one on the
    /// phone instead of stacking. Null when there's nothing to tie it to.
    /// </summary>
    public static string? For(string category, string? key, string? route)
    {
        var subject = !string.IsNullOrEmpty(key) ? key : route;
        if (string.IsNullOrEmpty(subject))
        {
            return null;
        }

        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(category + ":" + subject));
        var hex = new StringBuilder(32);
        for (var i = 0; i < 16; i++)
        {
            hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
        }

        return hex.ToString();
    }
}
