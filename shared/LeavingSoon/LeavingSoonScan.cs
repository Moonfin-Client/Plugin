namespace Moonfin.LeavingSoon;

/// <summary>
/// Folds what a server's library scan reads into one title per movie and per series. Titles go
/// in first; an episode's add and any play of it count for its series, and a series' episodes
/// never become titles of their own. Dates are passed as the server types them.
/// </summary>
public sealed class LeavingSoonScan
{
    private readonly Dictionary<string, LeavingSoonTitle> _titles = new Dictionary<string, LeavingSoonTitle>(StringComparer.Ordinal);

    /// <summary>A movie or series. One without a usable add date is left out, so it never shows as leaving.</summary>
    public void AddTitle(string key, object? dateCreated, IEnumerable<string>? libraries)
    {
        if (string.IsNullOrEmpty(key) || LeavingSoonClock.Utc(dateCreated) is not { } added)
        {
            return;
        }

        _titles[key] = new LeavingSoonTitle
        {
            Id = key,
            Added = added,
            Libraries = (libraries ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    /// <summary>An episode was added: its series counts as added then, if that is newer.</summary>
    public void AddEpisode(string seriesKey, object? dateCreated)
    {
        if (_titles.TryGetValue(seriesKey, out var series) && LeavingSoonClock.Utc(dateCreated) is { } added && added > series.Added)
        {
            series.Added = added;
        }
    }

    /// <summary>Someone last played the movie, or an episode of the series, at <paramref name="lastPlayed"/>.</summary>
    public void AddPlay(string titleKey, object? lastPlayed)
    {
        if (_titles.TryGetValue(titleKey, out var title) && LeavingSoonClock.Utc(lastPlayed) is { } played && (title.LastPlayed == null || played > title.LastPlayed))
        {
            title.LastPlayed = played;
        }
    }

    /// <summary>Whether <paramref name="key"/> is one of the titles, so plays of anything else can be skipped before they are read.</summary>
    public bool Has(string key) => _titles.ContainsKey(key);

    public IReadOnlyList<LeavingSoonTitle> Titles() => _titles.Values.ToList();
}
