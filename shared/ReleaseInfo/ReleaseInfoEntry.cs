using System;
using System.Collections.Generic;

namespace Moonfin.ReleaseInfo;

/// <summary>
/// What Seerr knows about when a movie or a series comes out, as the server stores it: raw
/// dates only. Whether something is "new" depends on the day it is asked, so every reader
/// works that out itself, see <see cref="ReleaseFacts"/>.
/// </summary>
public class ReleaseInfoEntry
{
    /// <summary>Bumped when the stored shape changes, so old entries are fetched again.</summary>
    public const int CurrentFormat = 1;

    public int Format { get; set; }

    /// <summary>"movie" or "tv".</summary>
    public string MediaType { get; set; } = string.Empty;

    public int TmdbId { get; set; }

    public DateTime FetchedAt { get; set; }

    /// <summary>Seerr knows no such title. Kept so it isnt asked again every night.</summary>
    public bool NotFound { get; set; }

    /// <summary>
    /// How many times in a row Seerr couldn't read a not found title. Zero for one Seerr
    /// answered 404 for, which stays not found for a month.
    /// </summary>
    public int Misses { get; set; }

    /// <summary>
    /// The countries the movie's dates were picked for, as <see cref="ReleaseLookup.CountryKey"/>.
    /// The other countries are not stored, so a change of country needs a new fetch.
    /// </summary>
    public string? Countries { get; set; }

    // Movie

    public ReleaseDates? Theatrical { get; set; }

    public ReleaseDates? Digital { get; set; }

    public ReleaseDates? Physical { get; set; }

    // Series

    /// <summary>One of <see cref="ReleaseSeriesStatus"/>, or null when Seerr didnt say.</summary>
    public string? Status { get; set; }

    public DateTime? FirstAired { get; set; }

    /// <summary>The numbered seasons, without specials.</summary>
    public List<ReleaseSeason> Seasons { get; set; } = new();

    public ReleaseEpisode? LastEpisode { get; set; }

    public ReleaseEpisode? NextEpisode { get; set; }

    public bool IsMovie => string.Equals(MediaType, ReleaseMediaType.Movie, StringComparison.OrdinalIgnoreCase);

    public bool IsSeries => string.Equals(MediaType, ReleaseMediaType.Tv, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One kind of release of a movie, in the three places a date may come from.</summary>
public class ReleaseDates
{
    /// <summary>In the admin's country.</summary>
    public DateTime? Primary { get; set; }

    /// <summary>In the admin's fallback country.</summary>
    public DateTime? Fallback { get; set; }

    /// <summary>The earliest anywhere.</summary>
    public DateTime? Worldwide { get; set; }
}

public class ReleaseSeason
{
    public int Number { get; set; }

    public DateTime? AirDate { get; set; }
}

public class ReleaseEpisode
{
    public int Season { get; set; }

    public int Episode { get; set; }

    public DateTime? AirDate { get; set; }
}

public static class ReleaseMediaType
{
    public const string Movie = "movie";

    public const string Tv = "tv";

    /// <summary>The cache key for a title, such as "movie:603".</summary>
    public static string Key(string mediaType, int tmdbId) => mediaType + ":" + tmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A series' state, in Jellyfin's words rather than TMDB's.</summary>
public static class ReleaseSeriesStatus
{
    public const string Continuing = "Continuing";

    public const string Ended = "Ended";

    public const string Canceled = "Canceled";

    /// <summary>Planned or in production, nothing aired yet.</summary>
    public const string Upcoming = "Upcoming";

    public static readonly string[] All = { Continuing, Ended, Canceled, Upcoming };

    /// <summary>TMDB's status as one of <see cref="All"/>, or null for one it doesnt know.</summary>
    public static string? FromTmdb(string? status)
    {
        switch (status?.Trim().ToLowerInvariant())
        {
            case "returning series":
                return Continuing;
            case "ended":
                return Ended;
            case "canceled":
            case "cancelled":
                return Canceled;
            case "planned":
            case "in production":
            case "pilot":
                return Upcoming;
            default:
                return null;
        }
    }
}
