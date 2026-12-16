using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Moonfin.ReleaseInfo;

/// <summary>
/// The release values one item has on one day, read from its stored entry: days since a
/// movie came out in cinemas, digitally or on disc, and a series' status, seasons and
/// episodes. Counted on the day asked, so a label runs out on time even when the nightly
/// fetch was missed.
///
/// A value is unknown (null) when the item has no entry or the field doesnt apply to it,
/// and absent (an empty list) when the entry says there is none, such as a movie without a
/// digital release yet. Only an absent value lets "none" hold.
/// </summary>
public sealed class ReleaseFacts
{
    public const string Theatrical = "Release.Theatrical";

    public const string Digital = "Release.Digital";

    public const string Physical = "Release.Physical";

    public const string SeriesStatus = "Series.Status";

    public const string SeriesFirstAired = "Series.FirstAired";

    public const string SeasonLatest = "Season.Latest";

    public const string SeasonNext = "Season.Next";

    public const string EpisodeLast = "Episode.Last";

    public const string EpisodeNext = "Episode.Next";

    /// <summary>Every field, in the order the admin page lists them.</summary>
    public static readonly string[] Fields =
    {
        Theatrical, Digital, Physical, SeriesStatus, SeriesFirstAired, SeasonLatest, SeasonNext, EpisodeLast, EpisodeNext,
    };

    /// <summary>The item kinds, as both servers name them.</summary>
    public const string Movie = "Movie";

    public const string Series = "Series";

    public const string Season = "Season";

    public const string Episode = "Episode";

    private readonly ReleaseInfoEntry? _entry;
    private readonly string? _itemType;
    private readonly int? _seasonNumber;
    private readonly ReleaseLookup _lookup;
    private readonly DateTime _today;

    /// <param name="entry">The stored entry of the movie, or of the series for a series or season. Null when none is stored yet.</param>
    /// <param name="itemType">"Movie", "Series", "Season" or "Episode".</param>
    /// <param name="seasonNumber">For a season, its number.</param>
    /// <param name="lookup">The admin's countries.</param>
    /// <param name="today">The server's calendar day.</param>
    public ReleaseFacts(ReleaseInfoEntry? entry, string? itemType, int? seasonNumber, ReleaseLookup lookup, DateTime today)
    {
        _entry = entry;
        _itemType = itemType;
        _seasonNumber = seasonNumber;
        _lookup = lookup ?? new ReleaseLookup();
        _today = today.Date;
    }

    /// <summary>
    /// Whether the entry can answer for the admin's countries. A movie's dates are only good for
    /// the countries they were picked for; a series has no country.
    /// </summary>
    public static bool FitsLookup(ReleaseInfoEntry entry, ReleaseLookup lookup) =>
        !entry.IsMovie || string.Equals(entry.Countries, lookup.CountryKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>The entry the values are read from, so a report shows the same one.</summary>
    public ReleaseInfoEntry? Entry => _entry;

    public static bool IsField(string? field) =>
        field != null && Array.Exists(Fields, f => string.Equals(f, field.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The values a condition on the field reads: one number of days or one status, none when
    /// the entry says there is none, or null when unknown.
    /// </summary>
    public List<string?>? Values(string field)
    {
        var name = Array.Find(Fields, f => string.Equals(f, field?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name == null)
        {
            return null;
        }

        if (name == SeriesStatus)
        {
            // A status Seerr didn't send is unknown, so it can't satisfy an Unless either.
            return HasSeries && _entry!.Status != null ? new List<string?> { _entry.Status } : null;
        }

        var days = Days(name);
        if (days == null)
        {
            return null;
        }

        return days.Value.Days == null
            ? new List<string?>()
            : new List<string?> { days.Value.Days.Value.ToString(CultureInfo.InvariantCulture) };
    }

    /// <summary>
    /// The number of days for a field and where the date came from: a country code or "world"
    /// for a movie, empty for a series. The outer null is unknown, a null Days is absent.
    /// </summary>
    public (int? Days, string Source)? Days(string field)
    {
        switch (field)
        {
            case Theatrical:
                return MovieDays(_entry?.Theatrical);
            case Digital:
                return MovieDays(_entry?.Digital);
            case Physical:
                return MovieDays(_entry?.Physical);
        }

        if (!HasSeries)
        {
            return null;
        }

        var entry = _entry!;
        // A season whose number isn't known can't be matched to its own dates.
        if (Is(Season) && !_seasonNumber.HasValue && field != SeriesFirstAired)
        {
            return null;
        }

        switch (field)
        {
            case SeriesFirstAired:
                // Every aired series has a first date, so a missing one is unknown, not absent.
                return entry.FirstAired == null ? null : (Since(entry.FirstAired), string.Empty);
            case SeasonLatest:
                return Is(Season) ? OwnSeasonDays(entry, latest: true) : (Since(LatestSeasonStart(entry)), string.Empty);
            case SeasonNext:
                return Is(Season) ? OwnSeasonDays(entry, latest: false) : (Until(NextSeasonStart(entry)), string.Empty);
            case EpisodeLast:
                return (Since(InThisSeason(entry.LastEpisode)?.AirDate), string.Empty);
            case EpisodeNext:
                return (Until(InThisSeason(entry.NextEpisode)?.AirDate), string.Empty);
            default:
                return null;
        }
    }

    /// <summary>Every field the item has a value or a known absence for, for the admin page's test.</summary>
    public List<ReleaseFactRow> Describe()
    {
        var rows = new List<ReleaseFactRow>();
        foreach (var field in Fields)
        {
            if (field == SeriesStatus)
            {
                if (HasSeries && _entry!.Status != null)
                {
                    rows.Add(new ReleaseFactRow { Field = field, Value = _entry.Status });
                }

                continue;
            }

            var days = Days(field);
            if (days != null)
            {
                rows.Add(new ReleaseFactRow
                {
                    Field = field,
                    Value = days.Value.Days?.ToString(CultureInfo.InvariantCulture),
                    Source = string.IsNullOrEmpty(days.Value.Source) ? null : days.Value.Source,
                });
            }
        }

        return rows;
    }

    private bool HasSeries =>
        _entry != null && !_entry.NotFound && _entry.IsSeries
        && (Is(Series) || Is(Season));

    private bool Is(string type) => string.Equals(_itemType?.Trim(), type, StringComparison.OrdinalIgnoreCase);

    private (int? Days, string Source)? MovieDays(ReleaseDates? dates)
    {
        if (_entry == null || _entry.NotFound || !_entry.IsMovie || !Is(Movie) || !FitsLookup(_entry, _lookup))
        {
            return null;
        }

        var picked = _lookup.Pick(dates);
        return picked == null ? (null, string.Empty) : (Since(picked.Value.Date), picked.Value.Source);
    }

    /// <summary>For a season, only its own episodes count.</summary>
    private ReleaseEpisode? InThisSeason(ReleaseEpisode? episode)
    {
        if (episode == null || !Is(Season))
        {
            return episode;
        }

        return _seasonNumber.HasValue && episode.Season == _seasonNumber.Value ? episode : null;
    }

    /// <summary>
    /// One start per numbered season: its own date, or, when Seerr has none for it yet, the
    /// day of its first episode listed as last or next. Specials don't count.
    /// </summary>
    private static Dictionary<int, DateTime> SeasonStarts(ReleaseInfoEntry entry)
    {
        var starts = new Dictionary<int, DateTime>();
        foreach (var season in entry.Seasons)
        {
            if (season.Number > 0 && season.AirDate != null)
            {
                starts[season.Number] = season.AirDate.Value;
            }
        }

        foreach (var episode in new[] { entry.LastEpisode, entry.NextEpisode })
        {
            if (episode != null && episode.Season > 0 && episode.Episode == 1 && episode.AirDate != null && !starts.ContainsKey(episode.Season))
            {
                starts[episode.Season] = episode.AirDate.Value;
            }
        }

        return starts;
    }

    /// <summary>The newest season start that has come, for a series.</summary>
    private DateTime? LatestSeasonStart(ReleaseInfoEntry entry)
    {
        var started = SeasonStarts(entry).Values.Where(d => d <= _today).ToList();
        return started.Count == 0 ? null : started.Max();
    }

    /// <summary>The next season start still to come, for a series.</summary>
    private DateTime? NextSeasonStart(ReleaseInfoEntry entry)
    {
        var upcoming = SeasonStarts(entry).Values.Where(d => d > _today).ToList();
        return upcoming.Count == 0 ? null : upcoming.Min();
    }

    /// <summary>
    /// A season's days since or until its start. Unknown while its start isn't known, since it
    /// may still come at any time; absent when the start lies on the other side of today.
    /// </summary>
    private (int? Days, string Source)? OwnSeasonDays(ReleaseInfoEntry entry, bool latest)
    {
        if (!SeasonStarts(entry).TryGetValue(_seasonNumber!.Value, out var start))
        {
            return null;
        }

        if (latest)
        {
            return (start <= _today ? Since(start) : null, string.Empty);
        }

        return (start > _today ? Until(start) : null, string.Empty);
    }

    private int? Since(DateTime? date) => date == null ? null : (int)(_today - date.Value.Date).TotalDays;

    /// <summary>Negative once the day has passed, which only happens until the next fetch.</summary>
    private int? Until(DateTime? date) => date == null ? null : (int)(date.Value.Date - _today).TotalDays;
}

/// <summary>One line of <see cref="ReleaseFacts.Describe"/>.</summary>
public class ReleaseFactRow
{
    public string Field { get; set; } = string.Empty;

    /// <summary>Days or a status, or null when the entry says there is none.</summary>
    public string? Value { get; set; }

    /// <summary>For a movie's dates, the country code or "world".</summary>
    public string? Source { get; set; }
}
