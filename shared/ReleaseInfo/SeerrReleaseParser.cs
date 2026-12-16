using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Moonfin.ReleaseInfo;

/// <summary>
/// Reads Seerr's answers for a movie (GET /api/v1/movie/{id}) and a series
/// (GET /api/v1/tv/{id}) into a <see cref="ReleaseInfoEntry"/>. Seerr hands on TMDB's data,
/// so a movie carries the release dates of every country; only the admin's two and the
/// earliest one are kept.
/// </summary>
public static class SeerrReleaseParser
{
    /// <summary>TMDB's release types, as numbered in release_dates.</summary>
    public const int Theatrical = 3;

    public const int Digital = 4;

    public const int Physical = 5;

    /// <summary>Null when the answer isnt a movie Seerr could read.</summary>
    public static ReleaseInfoEntry? ParseMovie(string json, int tmdbId, ReleaseLookup lookup, DateTime nowUtc)
    {
        using var doc = Parse(json);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var root = doc.RootElement;
        var entry = new ReleaseInfoEntry
        {
            Format = ReleaseInfoEntry.CurrentFormat,
            MediaType = ReleaseMediaType.Movie,
            TmdbId = tmdbId,
            FetchedAt = nowUtc,
            Countries = lookup.CountryKey,
            Theatrical = new ReleaseDates(),
            Digital = new ReleaseDates(),
            Physical = new ReleaseDates(),
        };

        var country = ReleaseLookup.CleanCountry(lookup.Country) ?? ReleaseLookup.DefaultCountry;
        var fallback = ReleaseLookup.CleanCountry(lookup.FallbackCountry);

        if (root.TryGetProperty("releases", out var releases)
            && releases.ValueKind == JsonValueKind.Object
            && releases.TryGetProperty("results", out var results)
            && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var place in results.EnumerateArray())
            {
                if (place.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var code = ReleaseLookup.CleanCountry(Text(place, "iso_3166_1"));
                if (code == null || !place.TryGetProperty("release_dates", out var dates) || dates.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var release in dates.EnumerateArray())
                {
                    if (release.ValueKind != JsonValueKind.Object
                        || !release.TryGetProperty("type", out var typeElement)
                        || typeElement.ValueKind != JsonValueKind.Number
                        || !typeElement.TryGetInt32(out var type))
                    {
                        continue;
                    }

                    var target = type switch
                    {
                        Theatrical => entry.Theatrical,
                        Digital => entry.Digital,
                        Physical => entry.Physical,
                        _ => null,
                    };
                    var date = Date(Text(release, "release_date"));
                    if (target == null || date == null)
                    {
                        continue;
                    }

                    target.Worldwide = Earliest(target.Worldwide, date);
                    if (code == country)
                    {
                        target.Primary = Earliest(target.Primary, date);
                    }

                    if (code == fallback)
                    {
                        target.Fallback = Earliest(target.Fallback, date);
                    }
                }
            }
        }

        return entry;
    }

    /// <summary>Null when the answer isnt a series Seerr could read.</summary>
    public static ReleaseInfoEntry? ParseTv(string json, int tmdbId, DateTime nowUtc)
    {
        using var doc = Parse(json);
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var root = doc.RootElement;
        var entry = new ReleaseInfoEntry
        {
            Format = ReleaseInfoEntry.CurrentFormat,
            MediaType = ReleaseMediaType.Tv,
            TmdbId = tmdbId,
            FetchedAt = nowUtc,
            Status = ReleaseSeriesStatus.FromTmdb(Text(root, "status")),
            FirstAired = Date(Text(root, "firstAirDate")),
            LastEpisode = Episode(root, "lastEpisodeToAir"),
            NextEpisode = Episode(root, "nextEpisodeToAir"),
        };

        if (root.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Array)
        {
            foreach (var season in seasons.EnumerateArray())
            {
                if (season.ValueKind != JsonValueKind.Object
                    || !season.TryGetProperty("seasonNumber", out var numberElement)
                    || numberElement.ValueKind != JsonValueKind.Number
                    || !numberElement.TryGetInt32(out var number)
                    || number <= 0)
                {
                    continue;
                }

                entry.Seasons.Add(new ReleaseSeason { Number = number, AirDate = Date(Text(season, "airDate")) });
            }
        }

        entry.Seasons = entry.Seasons.OrderBy(s => s.Number).ToList();
        return entry;
    }

    /// <summary>The entry stored for a title Seerr doesnt know.</summary>
    public static ReleaseInfoEntry NotFound(string mediaType, int tmdbId, ReleaseLookup lookup, DateTime nowUtc) => new()
    {
        Format = ReleaseInfoEntry.CurrentFormat,
        MediaType = mediaType,
        TmdbId = tmdbId,
        FetchedAt = nowUtc,
        NotFound = true,
        Countries = mediaType == ReleaseMediaType.Movie ? lookup.CountryKey : null,
    };

    private static ReleaseEpisode? Episode(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var episode) || episode.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var air = Date(Text(episode, "airDate"));
        if (air == null)
        {
            return null;
        }

        return new ReleaseEpisode
        {
            Season = Int(episode, "seasonNumber") ?? 0,
            Episode = Int(episode, "episodeNumber") ?? 0,
            AirDate = air,
        };
    }

    private static JsonDocument? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : (int?)null;

    /// <summary>
    /// The calendar day at the start of the text, so "2024-03-01T00:00:00.000Z" and
    /// "2024-03-01" are the same day whatever the server's time zone.
    /// </summary>
    internal static DateTime? Date(string? text)
    {
        if (text == null || text.Length < 10)
        {
            return null;
        }

        return DateTime.TryParseExact(text.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? DateTime.SpecifyKind(day, DateTimeKind.Unspecified)
            : (DateTime?)null;
    }

    private static DateTime? Earliest(DateTime? current, DateTime? candidate) =>
        current == null || (candidate != null && candidate < current) ? candidate : current;
}
