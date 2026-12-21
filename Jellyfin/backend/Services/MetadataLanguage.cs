using System.Text.RegularExpressions;

namespace Moonfin.Server.Services;

/// <summary>
/// The rules behind a viewer's own metadata language: which language codes are taken and when a
/// language is the library's own.
/// </summary>
public static partial class MetadataLanguage
{

    [GeneratedRegex("^(?<lang>[A-Za-z]{2,3})(?:[-_](?<script>[A-Za-z]{4}))?(?:[-_](?<region>[A-Za-z]{2}|[0-9]{3}))?$")]
    private static partial Regex CodePattern();

    /// <summary>
    /// Splits a code like "en", "en-US" or "pt_BR" into the language Jellyfin's providers take
    /// ("en", "pt-BR": they keep the region only where it picks a different language) and a
    /// country code. A script picks the Chinese variant ("zh-Hant" is "zh-TW"). Latin American
    /// Spanish stays "es-419", a language of its own in Jellyfin; other numeric regions keep only
    /// the language. Null for anything else, so a client can't send free text to the providers.
    /// </summary>
    public static (string Language, string? Country)? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var match = CodePattern().Match(code.Trim());
        if (!match.Success)
        {
            return null;
        }

        var lang = match.Groups["lang"].Value.ToLowerInvariant();
        var region = match.Groups["region"].Success ? match.Groups["region"].Value.ToUpperInvariant() : null;
        if (region != null && char.IsDigit(region[0]))
        {
            if (lang == "es" && region == "419")
            {
                return (LatinAmericanSpanish, null);
            }

            region = null;
        }

        if (region == null && lang == "zh" && match.Groups["script"].Success)
        {
            region = match.Groups["script"].Value.Equals("Hant", StringComparison.OrdinalIgnoreCase) ? "TW" : "CN";
        }

        // Jellyfin's own language list keeps these regional codes as separate languages.
        var keepsRegion = region != null && (lang is "pt" or "zh" or "es" or "fr");
        return (keepsRegion ? $"{lang}-{region}" : lang, region);
    }

    /// <summary>The language part of a code, so "pt-BR" and "pt" compare as the same language.</summary>
    public static string Primary(string code)
    {
        var dash = code.IndexOf('-');
        return (dash < 0 ? code : code[..dash]).ToLowerInvariant();
    }

    private const string LatinAmericanSpanish = "es-419";

    /// <summary>
    /// The code Jellyfin 10.11 sends TheMovieDb for Latin American Spanish: Argentine for an
    /// Argentine library, Mexican otherwise.
    /// </summary>
    private static string TmdbLatinAmericanSpanish(string? country) =>
        string.Equals(country, "AR", StringComparison.OrdinalIgnoreCase) ? "es-AR" : "es-MX";

    /// <summary>
    /// The language to give <paramref name="providerName"/>. Latin American Spanish goes to
    /// TheMovieDb as a regional code, as Jellyfin 10.11 does, and to the others as "es", which
    /// TheTVDB matches. Mexican and Argentine Spanish go to the others as "es" too.
    /// </summary>
    public static string ProviderLanguage(string language, string providerName, string? country)
    {
        if (providerName == "TheMovieDb")
        {
            return language == LatinAmericanSpanish ? TmdbLatinAmericanSpanish(country) : language;
        }

        return language == LatinAmericanSpanish ? "es" : ProviderFallback(language) ?? language;
    }

    /// <summary>
    /// The plain language to ask again when a regional code given by
    /// <see cref="ProviderLanguage"/> has no text, or null when there is none.
    /// </summary>
    public static string? ProviderFallback(string providerLanguage) =>
        providerLanguage is "es-MX" or "es-AR" ? "es" : null;

    /// <summary>
    /// True for the title TheMovieDb gives an episode it has no Spanish title for ("Episodio 5").
    /// </summary>
    public static bool IsEpisodePlaceholder(string name) => EpisodePlaceholder().IsMatch(name);

    [GeneratedRegex(@"^Episodio \d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodePlaceholder();

    /// <summary>
    /// True when <paramref name="wanted"/> is the language the library already shows, so there is
    /// nothing to fetch. The library's code goes through <see cref="Parse"/> too, so "en" matches
    /// an "en-US" library; a regional variant ("pt-BR" on a "pt" library) still gets fetched. A
    /// Latin American Spanish library also shows the regional code its country gives
    /// (<paramref name="libraryCountry"/>), and the other way round: a library in that code
    /// already shows what Latin American Spanish would fetch.
    /// </summary>
    public static bool IsLibraryLanguage(string wanted, string? libraryLanguage, string? libraryCountry)
    {
        if (Parse(libraryLanguage) is not { } library)
        {
            return false;
        }

        var regional = TmdbLatinAmericanSpanish(libraryCountry);
        return string.Equals(wanted, library.Language, StringComparison.OrdinalIgnoreCase)
            || (library.Language == LatinAmericanSpanish && string.Equals(wanted, regional, StringComparison.OrdinalIgnoreCase))
            || (wanted == LatinAmericanSpanish && string.Equals(library.Language, regional, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <paramref name="name"/> without a trailing " (year)" that only repeats the item's
    /// <paramref name="year"/>, as TheTVDB adds to tell remakes apart ("The Empress (2022)"),
    /// unless the library's own <paramref name="libraryName"/> carries one too.
    /// </summary>
    public static string StripYearSuffix(string name, int? year, string? libraryName)
    {
        if (year is not int y)
        {
            return name;
        }

        var suffix = $" ({y})";
        if (!name.EndsWith(suffix, StringComparison.Ordinal) || name.Length == suffix.Length
            || (libraryName?.TrimEnd().EndsWith($"({y})", StringComparison.Ordinal) ?? false))
        {
            return name;
        }

        return name[..^suffix.Length].TrimEnd();
    }
}
