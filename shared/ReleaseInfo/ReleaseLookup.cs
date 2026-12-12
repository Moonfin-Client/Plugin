using System;

namespace Moonfin.ReleaseInfo;

/// <summary>
/// Where a movie's release dates are read from: the admin's country, then the fallback
/// country, then, when switched on, the earliest date anywhere. TMDB's volunteers keep the
/// United States best, so both countries start there.
/// </summary>
public class ReleaseLookup
{
    public const string DefaultCountry = "US";

    /// <summary>ISO 3166-1 code, such as "DE".</summary>
    public string Country { get; set; } = DefaultCountry;

    /// <summary>ISO 3166-1 code, or empty for none.</summary>
    public string? FallbackCountry { get; set; } = DefaultCountry;

    public bool WorldwideFallback { get; set; } = true;

    /// <summary>The settings as the plugin configuration holds them, cleaned up.</summary>
    public static ReleaseLookup From(string? country, string? fallbackCountry, bool worldwideFallback) => new()
    {
        Country = CleanCountry(country) ?? DefaultCountry,
        FallbackCountry = CleanCountry(fallbackCountry),
        WorldwideFallback = worldwideFallback,
    };

    /// <summary>
    /// The countries a stored entry was picked for. The worldwide switch is left out: the
    /// earliest date is always stored, so turning it on or off needs no new fetch.
    /// </summary>
    public string CountryKey => (CleanCountry(Country) ?? DefaultCountry) + "|" + (CleanCountry(FallbackCountry) ?? string.Empty);

    /// <summary>Two letters, upper case, or null for anything else.</summary>
    public static string? CleanCountry(string? code)
    {
        var trimmed = code?.Trim().ToUpperInvariant();
        if (trimmed == null || trimmed.Length != 2 || trimmed[0] < 'A' || trimmed[0] > 'Z' || trimmed[1] < 'A' || trimmed[1] > 'Z')
        {
            return null;
        }

        return trimmed;
    }

    /// <summary>The date to use and where it came from: the country code, or "world".</summary>
    public (DateTime Date, string Source)? Pick(ReleaseDates? dates)
    {
        if (dates == null)
        {
            return null;
        }

        if (dates.Primary.HasValue)
        {
            return (dates.Primary.Value, CleanCountry(Country) ?? DefaultCountry);
        }

        var fallback = CleanCountry(FallbackCountry);
        if (fallback != null && dates.Fallback.HasValue)
        {
            return (dates.Fallback.Value, fallback);
        }

        if (WorldwideFallback && dates.Worldwide.HasValue)
        {
            return (dates.Worldwide.Value, WorldwideSource);
        }

        return null;
    }

    public const string WorldwideSource = "world";
}
