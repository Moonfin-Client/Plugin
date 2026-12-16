using System;
using System.Collections.Generic;

namespace Moonfin.ReleaseInfo;

/// <summary>
/// When a stored entry is fetched again. Titles whose dates are still moving are read every
/// night: a series that is running or about to start, and a movie around its releases.
/// Everything else changes so rarely that once a month is plenty.
/// </summary>
public static class ReleaseRefresh
{
    /// <summary>
    /// Under a day, so a nightly run always finds yesterday's entries stale even when it
    /// starts a little earlier than the night before.
    /// </summary>
    public static readonly TimeSpan Daily = TimeSpan.FromHours(20);

    public static readonly TimeSpan Monthly = TimeSpan.FromDays(30);

    /// <summary>How far from a movie's release its dates are still read every night.</summary>
    public const int MovieActiveDaysBefore = 120;

    public const int MovieActiveDaysAfter = 120;

    public static bool IsStale(ReleaseInfoEntry? entry, ReleaseLookup lookup, DateTime nowUtc, DateTime today)
    {
        if (entry == null || entry.Format != ReleaseInfoEntry.CurrentFormat)
        {
            return true;
        }

        if (entry.IsMovie && !string.Equals(entry.Countries, lookup.CountryKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return nowUtc - entry.FetchedAt >= MaxAge(entry, today);
    }

    public static TimeSpan MaxAge(ReleaseInfoEntry entry, DateTime today)
    {
        if (entry.NotFound)
        {
            // A title Seerr couldn't read is asked again the next night, then after a week,
            // since TMDB may only have had a bad moment.
            return entry.Misses switch
            {
                1 => Daily,
                2 => TimeSpan.FromDays(7),
                _ => Monthly,
            };
        }

        if (entry.IsSeries)
        {
            return entry.Status == ReleaseSeriesStatus.Continuing || entry.Status == ReleaseSeriesStatus.Upcoming || entry.Status == null
                ? Daily
                : Monthly;
        }

        var dates = new List<DateTime?>();
        foreach (var kind in new[] { entry.Theatrical, entry.Digital, entry.Physical })
        {
            dates.Add(kind?.Primary);
            dates.Add(kind?.Fallback);
            dates.Add(kind?.Worldwide);
        }

        var anyDate = false;
        foreach (var date in dates)
        {
            if (date == null)
            {
                continue;
            }

            anyDate = true;
            var offset = (today.Date - date.Value.Date).TotalDays;
            if (offset >= -MovieActiveDaysBefore && offset <= MovieActiveDaysAfter)
            {
                return Daily;
            }
        }

        // A movie without any date yet is likely too new for TMDB to have them.
        return anyDate ? Monthly : TimeSpan.FromDays(7);
    }
}
