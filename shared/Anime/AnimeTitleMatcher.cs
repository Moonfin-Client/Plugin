using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Moonfin.Anime;

/// <summary>
/// Folds a title down to a comparison key and builds a lookup from every key to the show that owns it.
/// </summary>
public static class AnimeTitleMatcher
{
    private static readonly Regex NonAlphanumeric = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex ParentheticalGroup = new(@"\(([^)]*)\)", RegexOptions.Compiled);
    private static readonly Regex YearOnly = new(@"^(19|20)\d{2}$", RegexOptions.Compiled);

    /// <summary>
    /// The site sometimes appends a season marker to the title, which isnt part of the name.
    /// </summary>
    private static readonly Regex SeasonSuffix = new(
        @"\s+(season\s*\d+|\d+(st|nd|rd|th)\s+season|part\s*\d+|cour\s*\d+|s\d+)$",
        RegexOptions.Compiled);

    /// <summary>
    /// Folds diacritics, lowercases, and drops punctuation, leaving a key titles compare on.
    /// A title written mostly in a script other than Latin, such as a Japanese or Korean
    /// original title, folds to an empty key, since the site only lists English and romaji
    /// titles and the Latin fragment left over would match an unrelated show.
    /// </summary>
    public static string Normalize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var folded = FoldDiacritics(title)
            // The site writes "Hunter × Hunter" with U+00D7 while libraries use a letter x.
            // Dropping it as punctuation would fold the title to "hunter hunter".
            .Replace('×', 'x')
            .Replace("&", " and ", StringComparison.Ordinal)
            .Replace("＆", " and ", StringComparison.Ordinal)
            .ToLowerInvariant();

        if (IsMostlyNonLatin(folded))
        {
            return string.Empty;
        }

        var cleaned = NonAlphanumeric.Replace(folded, " ").Trim();

        // "The Promised Neverland" and "Promised Neverland" are the same show, and the two
        // sites disagree about the article often enough to be worth handling.
        foreach (var article in new[] { "the ", "a ", "an " })
        {
            if (cleaned.StartsWith(article, StringComparison.Ordinal))
            {
                cleaned = cleaned[article.Length..];
                break;
            }
        }

        return cleaned;
    }

    /// <summary>
    /// The keys built from the title itself. A year in parentheses is kept as a
    /// disambiguator rather than treated as an alternate name.
    /// </summary>
    public static IEnumerable<string> PrimaryVariants(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            yield break;
        }

        var bare = Normalize(ParentheticalGroup.Replace(title, " "));
        if (bare.Length == 0)
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        // "Hunter x Hunter (2011)" and "Hunter x Hunter" are different shows with different
        // filler lists, so a year in the title is a distinguishing part of the key and gets
        // tried before the bare name.
        foreach (Match match in ParentheticalGroup.Matches(title))
        {
            var inner = match.Groups[1].Value.Trim();
            if (YearOnly.IsMatch(inner) && seen.Add(bare + " " + inner))
            {
                yield return bare + " " + inner;
            }
        }

        if (seen.Add(bare))
        {
            yield return bare;
        }

        var withoutSeason = SeasonSuffix.Replace(bare, string.Empty).Trim();
        if (withoutSeason.Length > 0 && seen.Add(withoutSeason))
        {
            yield return withoutSeason;
        }
    }

    public static IEnumerable<string> AlternateVariants(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in ParentheticalGroup.Matches(title))
        {
            var inner = match.Groups[1].Value.Trim();
            if (inner.Length == 0 || YearOnly.IsMatch(inner))
            {
                continue;
            }

            var normalized = Normalize(inner);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                yield return normalized;
            }

            var withoutSeason = SeasonSuffix.Replace(normalized, string.Empty).Trim();
            if (withoutSeason.Length > 0 && seen.Add(withoutSeason))
            {
                yield return withoutSeason;
            }
        }
    }

    /// <summary>
    /// Every key a title should be findable under, most specific first.
    /// </summary>
    public static IEnumerable<string> Variants(string? title) =>
        PrimaryVariants(title).Concat(AlternateVariants(title)).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Duplicate keys keep the first show seen.
    /// </summary>
    public static Dictionary<string, AnimeFillerShow> BuildIndex(IEnumerable<AnimeFillerShow> shows)
    {
        var index = new Dictionary<string, AnimeFillerShow>(StringComparer.Ordinal);
        var materialized = shows as IReadOnlyCollection<AnimeFillerShow> ?? shows.ToList();

        foreach (var show in materialized)
        {
            foreach (var key in PrimaryVariants(show.Title))
            {
                index.TryAdd(key, show);
            }
        }

        foreach (var show in materialized)
        {
            foreach (var key in AlternateVariants(show.Title))
            {
                index.TryAdd(key, show);
            }
        }

        return index;
    }

    /// <summary>
    /// The first show in the index matching any of the candidate titles, or null if none do.
    /// </summary>
    public static AnimeFillerShow? Match(
        IReadOnlyDictionary<string, AnimeFillerShow> index,
        params string?[] candidateTitles)
    {
        foreach (var title in candidateTitles)
        {
            foreach (var key in Variants(title))
            {
                if (index.TryGetValue(key, out var show))
                {
                    return show;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The same, but trying only the titles themselves and not the names inside their
    /// parentheses. Used for AniList's titles, where "Konpeki no Hitsugi (Jolly Roger)"
    /// is a subtitle rather than another name for the show.
    /// </summary>
    public static AnimeFillerShow? MatchPrimary(
        IReadOnlyDictionary<string, AnimeFillerShow> index,
        IEnumerable<string> candidateTitles)
    {
        foreach (var title in candidateTitles)
        {
            foreach (var key in PrimaryVariants(title))
            {
                if (index.TryGetValue(key, out var show))
                {
                    return show;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// True when more of the title's letters fall outside a to z than inside it. Stripping
    /// those letters would leave only a fragment: "닥터X: 하얀 마피아의 시대" becomes "x",
    /// which is the show "X". A stray symbol in a Latin title, like the Ψ in
    /// "Saiki Kusuo no Ψ-nan", is outnumbered and keeps its key.
    /// </summary>
    private static bool IsMostlyNonLatin(string folded)
    {
        var latin = 0;
        var other = 0;

        foreach (var character in folded)
        {
            if (character is >= 'a' and <= 'z')
            {
                latin++;
            }
            else if (char.IsLetter(character))
            {
                other++;
            }
        }

        return other > latin;
    }

    private static string FoldDiacritics(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
