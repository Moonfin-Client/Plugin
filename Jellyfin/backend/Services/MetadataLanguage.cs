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
    /// country code. A script picks the Chinese variant ("zh-Hant" is "zh-TW"), and a numeric
    /// region ("es-419") keeps only the language. Null for anything else, so a client can't send
    /// free text to the providers.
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

    /// <summary>
    /// True when <paramref name="wanted"/> is the language the library already shows, so there is
    /// nothing to fetch. The library's code goes through <see cref="Parse"/> too, so "en" matches
    /// an "en-US" library; a regional variant ("pt-BR" on a "pt" library) still gets fetched.
    /// </summary>
    public static bool IsLibraryLanguage(string wanted, string? libraryLanguage) =>
        Parse(libraryLanguage) is { } library
        && string.Equals(wanted, library.Language, StringComparison.OrdinalIgnoreCase);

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
