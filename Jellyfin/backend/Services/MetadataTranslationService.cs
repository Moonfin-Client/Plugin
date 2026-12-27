using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Moonfin.Server.Services;

/// <summary>
/// A title, overview and tagline in a viewer's language. Any can be null when no provider has it.
/// </summary>
public sealed record MetadataTranslation(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("overview")] string? Overview,
    [property: JsonPropertyName("tagline")] string? Tagline = null);

/// <summary>
/// Titles, overviews and taglines in a viewer's own language, asked from the metadata providers
/// the item's library has enabled, in the library's order (Library > Metadata downloaders). So a library that reads TheTVDB first gets TheTVDB's text,
/// with that plugin's own fallback languages, and Moonbase needs no TMDB or TVDB key of its own.
/// Nothing is saved on the item: the server keeps showing its own language to everyone else.
/// </summary>
public sealed class MetadataTranslationService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromDays(7);

    // A provider that failed (rate limit, timeout, outage) is asked again after this.
    private static readonly TimeSpan FailedTtl = TimeSpan.FromMinutes(10);
    private const int MaxCacheEntries = 50_000;

    // Lookups waiting for a provider slot. Past this, new items are left untranslated (and not
    // remembered) until the queue drains, so many requests can't pile up work without end.
    private const int MaxPendingLookups = 1_000;

    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ILogger<MetadataTranslationService> _logger;

    // Providers call TMDB and TheTVDB, so a screen full of new items queues here instead of
    // sending fifty requests at once.
    private readonly SemaphoreSlim _providerSlots = new(8);
    private readonly ConcurrentDictionary<string, (MetadataTranslation? Value, DateTimeOffset Expires)> _texts = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<MetadataTranslation?>>> _pendingTexts = new();

    public MetadataTranslationService(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ILogger<MetadataTranslationService> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _logger = logger;
    }

    /// <summary>True for the item types the providers can translate.</summary>
    public static bool Supports(BaseItem item) => item is Movie or Series or Season or Episode;

    /// <summary>
    /// The item's title and overview in <paramref name="language"/>, or null when it is already
    /// the library's language, the type isn't supported or no provider has anything.
    /// </summary>
    public async Task<MetadataTranslation?> GetTextAsync(BaseItem item, string language, string? country, CancellationToken cancellationToken)
    {
        if (!Supports(item) || MetadataLanguage.IsLibraryLanguage(language, item.GetPreferredMetadataLanguage(), item.GetPreferredMetadataCountryCode()))
        {
            return null;
        }

        // The country reaches the providers (the library's when none is given), so it is part of
        // the key. A metadata refresh changes DateLastRefreshed, which starts a new cache entry.
        var effectiveCountry = string.IsNullOrEmpty(country) ? item.GetPreferredMetadataCountryCode() : country;
        var key = $"{item.Id:N}:{language}:{effectiveCountry}:{item.DateLastRefreshed.Ticks}";
        if (_texts.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow < cached.Expires)
        {
            return cached.Value;
        }

        if (!_pendingTexts.ContainsKey(key) && _pendingTexts.Count >= MaxPendingLookups)
        {
            return null;
        }

        // The lookup runs once per key whoever asks, and keeps going if every caller gives up, so
        // its answer is still remembered for the next screen. It removes its own entry when done.
        Lazy<Task<MetadataTranslation?>>? lookup = null;
        lookup = new Lazy<Task<MetadataTranslation?>>(() => LookUpAsync(key, lookup!, item, language, country));
        var pending = _pendingTexts.GetOrAdd(key, lookup);
        return await pending.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MetadataTranslation?> LookUpAsync(
        string key, Lazy<Task<MetadataTranslation?>> self, BaseItem item, string language, string? country)
    {
        try
        {
            var (value, failed) = await FetchTextAsync(item, language, country).ConfigureAwait(false);
            Remember(_texts, key, (value, DateTimeOffset.UtcNow + (failed ? FailedTtl : CacheTtl)));
            return value;
        }
        finally
        {
            _pendingTexts.TryRemove(KeyValuePair.Create(key, self));
        }
    }

    private Task<(MetadataTranslation? Value, bool Failed)> FetchTextAsync(BaseItem item, string language, string? country) =>
        item switch
        {
            Movie movie => FetchTextAsync<Movie, MovieInfo>(movie, language, country),
            Series series => FetchTextAsync<Series, SeriesInfo>(series, language, country),
            Season season => FetchTextAsync<Season, SeasonInfo>(season, language, country),
            Episode episode => FetchTextAsync<Episode, EpisodeInfo>(episode, language, country),
            _ => Task.FromResult<(MetadataTranslation?, bool)>((null, false)),
        };

    private async Task<(MetadataTranslation? Value, bool Failed)> FetchTextAsync<TItem, TInfo>(TItem item, string language, string? country)
        where TItem : BaseItem, IHasLookupInfo<TInfo>, new()
        where TInfo : ItemLookupInfo, new()
    {
        var libraryOptions = _libraryManager.GetLibraryOptions(item);
        // A locked item only refuses metadata writes. Reading its text in another language writes
        // nothing, so the providers are the library's, picked for an unlocked stand-in.
        var providerItem = item.IsLocked && item.SourceType == SourceType.Library ? new TItem() : item;
        var providers = _providerManager.GetMetadataProviders<TItem>(providerItem, libraryOptions)
            .OfType<IRemoteMetadataProvider<TItem, TInfo>>()
            .ToList();
        var info = LookupInfoCopy<TItem, TInfo>(item);
        // Without ids the providers search by name and take the first hit, which can be
        // another movie or show. Only items the library has matched are translated.
        if (providers.Count == 0 || !HasProviderIds(info))
        {
            return (null, false);
        }

        info.MetadataLanguage = language;
        if (!string.IsNullOrEmpty(country))
        {
            info.MetadataCountryCode = country;
        }

        string? name = null;
        string? overview = null;
        string? tagline = null;
        var failed = false;
        // A tagline is taken from any provider already asked, but only one the item shows keeps
        // the lookup going: most episodes have none, and asking every provider for one would
        // double their calls.
        var wantsTagline = !string.IsNullOrWhiteSpace(item.Tagline);
        var libraryLanguage = item.GetPreferredMetadataLanguage();
        var libraryCountry = item.GetPreferredMetadataCountryCode();

        await _providerSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            // Like a metadata refresh: the first provider in the library's order that has a
            // field wins it, and later ones only fill what is still missing.
            foreach (var provider in providers)
            {
                try
                {
                    var providerLanguage = MetadataLanguage.ProviderLanguage(language, provider.Name, info.MetadataCountryCode);
                    // A provider asked in the library's own language ("es-DO" sent as "es" to an
                    // "es" library) would only replace the library's text, edits included.
                    if (MetadataLanguage.IsLibraryLanguage(providerLanguage, libraryLanguage, libraryCountry))
                    {
                        continue;
                    }

                    info.MetadataLanguage = providerLanguage;
                    var found = Fields(await provider.GetMetadata(info, CancellationToken.None).ConfigureAwait(false), provider.Name);
                    // TheMovieDb's regional Spanish can hold only a placeholder title ("Episodio 5")
                    // where plain Spanish has the real text (jellyfin/jellyfin#12666).
                    if (found.Overview == null && MetadataLanguage.ProviderFallback(providerLanguage) is { } fallback)
                    {
                        if (MetadataLanguage.IsLibraryLanguage(fallback, libraryLanguage, libraryCountry))
                        {
                            // The library already shows plain Spanish: keep its title over an
                            // untranslated one.
                            found = found with { Name = KeepsRegionalTitle(found.Name, item) ? found.Name : null };
                        }
                        else
                        {
                            found = await WithFallbackAsync(provider, info, fallback, found, item).ConfigureAwait(false);
                            failed |= found.Failed;
                        }
                    }

                    name ??= found.Name;
                    overview ??= found.Overview;
                    tagline ??= found.Tagline;

                    if (name != null && overview != null && (tagline != null || !wantsTagline))
                    {
                        break;
                    }
                }
                catch (Exception ex)
                {
                    // Timeouts too (TaskCanceledException): the next provider still gets asked.
                    failed = true;
                    _logger.LogDebug(ex, "Metadata language: {Provider} failed for {Item} in {Language}", provider.Name, item.Id, language);
                }
            }
        }
        finally
        {
            _providerSlots.Release();
        }

        if (name != null)
        {
            name = MetadataLanguage.StripYearSuffix(name, item.ProductionYear, item.Name);
        }

        var value = name == null && overview == null && tagline == null
            ? null
            : new MetadataTranslation(name, overview, tagline);
        return (value, failed);
    }

    private static (string? Name, string? Overview, string? Tagline, bool Failed) Fields<TItem>(MetadataResult<TItem>? result, string providerName)
        where TItem : BaseItem
        => result?.HasMetadata == true && result.Item != null
            ? (TitleOrNull(result.Item.Name, providerName), Clean(result.Item.Overview), Clean(result.Item.Tagline), false)
            : default;

    /// <summary>
    /// TheMovieDb's placeholder ("Episodio 5") is no title: it would block a later provider's
    /// real one. Other providers' titles are kept: some episodes really are called that.
    /// </summary>
    private static string? TitleOrNull(string? name, string providerName) =>
        Clean(name) is { } title && !(providerName == "TheMovieDb" && MetadataLanguage.IsEpisodePlaceholder(title)) ? title : null;

    private static bool KeepsRegionalTitle(string? name, BaseItem item) =>
        name != null
        && !string.Equals(name, item.Name, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(name, item.OriginalTitle, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Asks <paramref name="provider"/> again in <paramref name="fallback"/> when the regional answer
    /// has no overview, and fills each field the regional answer lacks. The regional title stays
    /// unless it is missing (placeholders count as missing) or untranslated (the item's own title).
    /// When the second call fails, the regional answer is kept and marked failed.
    /// </summary>
    private async Task<(string? Name, string? Overview, string? Tagline, bool Failed)> WithFallbackAsync<TItem, TInfo>(
        IRemoteMetadataProvider<TItem, TInfo> provider,
        TInfo info,
        string fallback,
        (string? Name, string? Overview, string? Tagline, bool Failed) regional,
        BaseItem item)
        where TItem : BaseItem, IHasLookupInfo<TInfo>, new()
        where TInfo : ItemLookupInfo, new()
    {
        info.MetadataLanguage = fallback;
        try
        {
            var plain = Fields(await provider.GetMetadata(info, CancellationToken.None).ConfigureAwait(false), provider.Name);
            var name = KeepsRegionalTitle(regional.Name, item) ? regional.Name : plain.Name ?? regional.Name;
            return (name, regional.Overview ?? plain.Overview, regional.Tagline ?? plain.Tagline, false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Metadata language: {Provider} failed in {Language}", provider.Name, fallback);
            return regional with { Failed = true };
        }
    }

    /// <summary>
    /// The item's lookup info with its own id dictionaries: some providers add the ids they
    /// find to the lookup, and those must not end up on the library item.
    /// </summary>
    private static TInfo LookupInfoCopy<TItem, TInfo>(TItem item)
        where TItem : IHasLookupInfo<TInfo>
        where TInfo : ItemLookupInfo, new()
    {
        var info = item.GetLookupInfo();
        info.ProviderIds = Copy(info.ProviderIds);
        switch (info)
        {
            case EpisodeInfo episode:
                episode.SeriesProviderIds = Copy(episode.SeriesProviderIds);
                episode.SeasonProviderIds = Copy(episode.SeasonProviderIds);
                break;
            case SeasonInfo season:
                season.SeriesProviderIds = Copy(season.SeriesProviderIds);
                break;
        }

        return info;
    }

    private static Dictionary<string, string> Copy(Dictionary<string, string>? ids) =>
        ids == null ? new(StringComparer.OrdinalIgnoreCase) : new(ids, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the item, or for a season or episode its series, has a provider id.</summary>
    internal static bool HasProviderIds(ItemLookupInfo info)
    {
        static bool Any(Dictionary<string, string>? ids) => ids?.Values.Any(v => !string.IsNullOrWhiteSpace(v)) == true;
        return Any(info.ProviderIds) || info switch
        {
            EpisodeInfo episode => Any(episode.SeriesProviderIds),
            SeasonInfo season => Any(season.SeriesProviderIds),
            _ => false,
        };
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void Remember<T>(ConcurrentDictionary<string, T> cache, string key, T value)
    {
        // A rough bound: past it the cache starts over instead of growing without end.
        if (cache.Count >= MaxCacheEntries)
        {
            cache.Clear();
        }

        cache[key] = value;
    }
}
