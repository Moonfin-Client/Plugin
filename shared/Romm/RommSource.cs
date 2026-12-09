using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Romm;

/// <summary>The RomM connection an admin configured, already checked for usable values.</summary>
public sealed class RommSettings
{
    private RommSettings(string baseUrl, string token, string libraryId)
    {
        BaseUrl = baseUrl;
        Token = token;
        LibraryId = libraryId;
    }

    public string BaseUrl { get; }

    public string Token { get; }

    /// <summary>The media server library whose games come from RomM.</summary>
    public string LibraryId { get; }

    /// <summary>Null unless the address, token and library are all set and usable.</summary>
    public static RommSettings? From(string? url, string? token, string? libraryId)
    {
        var baseUrl = RommClient.NormalizeBaseUrl(url);
        var normalizedToken = RommClient.NormalizeToken(token);
        var library = libraryId?.Trim();
        return baseUrl == null || normalizedToken == null || string.IsNullOrEmpty(library)
            ? null
            : new RommSettings(baseUrl, normalizedToken, library!);
    }

    internal string Signature => BaseUrl + "\n" + Token;

    internal RommSettings WithToken(string token) => new RommSettings(BaseUrl, token, LibraryId);
}

/// <summary>
/// One RomM-backed game library: which library it is, its inventory, and the ids Moonfin
/// gives its games and firmware. A changed address or token starts a fresh inventory.
/// </summary>
public sealed class RommSource
{
    public const string GameIdPrefix = "romm-";
    public const string FirmwareIdPrefix = "romm-fw-";

    private readonly Func<RommSettings?> _settings;
    private readonly Func<HttpClient> _httpClient;
    private readonly RommFileRules _rules;
    private readonly Func<RommSettings, CancellationToken, Task<RommSnapshot>>? _loadOverride;
    private readonly Func<CancellationToken, Task<ICollection<string>>>? _streamableSlugs;
    private readonly object _gate = new object();
    private readonly ConcurrentDictionary<Guid, RommSource> _userSources = new ConcurrentDictionary<Guid, RommSource>();
    private readonly RommInventory? _sharedInventory;
    private readonly Func<RommSettings, CancellationToken, Task<HashSet<int>?>>? _visibleRomIds;
    private readonly string? _snapshotFolder;
    private string? _inventorySignature;
    private RommInventory? _inventory;
    private RommInventory? _userInventory;
    private Action? _sharedChangedHandler;
    private string? _userSourcesSignature;

    /// <param name="settings">Read on every call, so a saved change applies right away.</param>
    /// <param name="httpClient">Hands out the HttpClient each RomM call uses.</param>
    /// <param name="rules">The plugin's ROM file rules.</param>
    /// <param name="loadOverride">Replaces the RomM listing, for tests.</param>
    /// <param name="accountsFolder">Where users' own RomM links are kept. Without it everyone uses the admin's token.</param>
    /// <param name="streamableSlugs">The platforms the deployment streams, for a user source without a streaming service of its own.</param>
    /// <param name="sharedInventory">The admin snapshot a linked user's view filters; null for the admin source.</param>
    /// <param name="visibleRomIds">Fetches the ROM ids RomM lets this user see; null when there is no user view.</param>
    /// <param name="snapshotFolder">Where the admin inventory is cached; null keeps it in memory only.</param>
    public RommSource(
        Func<RommSettings?> settings,
        Func<HttpClient> httpClient,
        RommFileRules rules,
        Func<RommSettings, CancellationToken, Task<RommSnapshot>>? loadOverride = null,
        string? accountsFolder = null,
        Func<CancellationToken, Task<ICollection<string>>>? streamableSlugs = null,
        RommInventory? sharedInventory = null,
        Func<RommSettings, CancellationToken, Task<HashSet<int>?>>? visibleRomIds = null,
        string? snapshotFolder = null)
    {
        _settings = settings;
        _httpClient = httpClient;
        _rules = rules;
        _loadOverride = loadOverride;
        _streamableSlugs = streamableSlugs;
        _sharedInventory = sharedInventory;
        _visibleRomIds = visibleRomIds;
        _snapshotFolder = snapshotFolder;
        Accounts = accountsFolder == null ? null : new RommAccounts(settings, httpClient, accountsFolder);
        Streaming = Accounts == null ? null : new RommStreaming(this, httpClient);
    }

    public RommAccounts? Accounts { get; }

    /// <summary>Streaming from RomM's emulator containers. Needs users' own RomM links, so null without them.</summary>
    public RommStreaming? Streaming { get; }

    /// <summary>Raised when a RomM load changed the games clients see.</summary>
    public event Action? Changed;

    public RommSettings? Settings => _settings();

    public bool Owns(string? libraryId)
    {
        var settings = Settings;
        return settings != null && SameId(settings.LibraryId, libraryId);
    }

    /// <summary>The current snapshot, waiting briefly when none has loaded yet.</summary>
    public RommSnapshot? Snapshot() => CurrentInventory()?.Get();

    /// <summary>
    /// True once a snapshot has loaded. Never waits, so background work can skip the library
    /// until RomM has answered at least once.
    /// </summary>
    public bool IsReady()
    {
        var inventory = CurrentInventory();
        if (inventory == null)
        {
            return false;
        }

        if (inventory.Current != null)
        {
            return true;
        }

        inventory.StartRefresh();
        return false;
    }

    public string? LastError => CurrentInventory()?.LastError;

    /// <summary>What the admin debug route shows for RomM. The token is left out.</summary>
    public object? Diagnostics()
    {
        var settings = Settings;
        if (settings == null)
        {
            return null;
        }

        var snapshot = IsReady() ? Snapshot() : null;
        var cache = _snapshotFolder == null
            ? null
            : RommSnapshotStore.ForSettings(_snapshotFolder, settings.Signature);
        return new
        {
            url = settings.BaseUrl,
            libraryId = settings.LibraryId,
            loaded = snapshot != null,
            loadedUtc = snapshot?.LoadedUtc,
            platforms = snapshot?.Platforms.Count,
            games = snapshot?.Games.Count,
            cacheBytes = cache?.SizeBytes,
            lastError = LastError,
        };
    }

    /// <summary>
    /// The library as a linked user's own RomM account sees it, with that user's token for every
    /// call. Anyone not linked gets this source and the admin's token.
    /// </summary>
    public RommSource ForUser(Guid? userId)
    {
        if (userId == null || Accounts?.TokenFor(userId.Value) == null)
        {
            return this;
        }

        // A changed admin token starts a new shared inventory, so cached user views must go.
        var signature = Settings?.Signature;
        if (!string.Equals(_userSourcesSignature, signature, StringComparison.Ordinal))
        {
            _userSources.Clear();
            _userSourcesSignature = signature;
        }

        return _userSources.GetOrAdd(userId.Value, id => new RommSource(
            () =>
            {
                var settings = Settings;
                var token = Accounts.TokenFor(id);
                return settings == null || token == null ? null : settings.WithToken(token);
            },
            _httpClient,
            _rules,
            _loadOverride,
            // The platforms the deployment streams belong to the server, not to the person
            // reading the library; their own token decides what they may play, not what is listed.
            streamableSlugs: StreamableSlugsAsync,
            // The file listing is the admin's; RomM's own visibility index says which of those
            // ids this user may see, and their token is used for every action.
            sharedInventory: CurrentInventory(),
            visibleRomIds: (settings, cancellationToken) =>
                new RommClient(_httpClient(), settings.BaseUrl, settings.Token)
                    .VisibleRomIdsAsync(cancellationToken)));
    }

    public RommClient? CreateClient()
    {
        var settings = Settings;
        return settings == null ? null : new RommClient(_httpClient(), settings.BaseUrl, settings.Token);
    }

    /// <summary>A client for values that may not be saved yet, for the admin page's test.</summary>
    public RommClient ClientFor(string baseUrl, string token) => new RommClient(_httpClient(), baseUrl, token);

    public string? AssetUrl(string? path)
    {
        var settings = Settings;
        return settings == null ? null : RommClient.AssetUrl(settings.BaseUrl, path);
    }

    public RommGame? FindGame(string? gameId) => FindGameAndPlatform(gameId)?.Game;

    public (RommGame Game, RommPlatform Platform)? FindGameAndPlatform(string? gameId)
    {
        var id = ParseId(gameId, GameIdPrefix);
        var snapshot = id == null ? null : Snapshot();
        var game = snapshot?.FindGame(id!.Value);
        var platform = game == null ? null : snapshot!.FindPlatform(game.PlatformId);
        return game == null || platform == null ? ((RommGame, RommPlatform)?)null : (game, platform);
    }

    public RommFile? FindFirmware(string? firmwareId)
    {
        var id = ParseId(firmwareId, FirmwareIdPrefix);
        var snapshot = id == null ? null : Snapshot();
        if (snapshot == null)
        {
            return null;
        }

        foreach (var platform in snapshot.Platforms)
        {
            foreach (var firmware in platform.Firmware)
            {
                if (firmware.Id == id)
                {
                    return firmware;
                }
            }
        }

        return null;
    }

    public static string GameId(RommGame game) => GameIdPrefix + game.Id.ToString(CultureInfo.InvariantCulture);

    public static string FirmwareId(RommFile firmware) => FirmwareIdPrefix + firmware.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Compares library ids the way the media servers hand them out, where one API reports a
    /// dashed GUID and another the compact form.
    /// </summary>
    public static bool SameId(string? a, string? b)
    {
        var x = a?.Trim();
        var y = b?.Trim();
        if (string.IsNullOrEmpty(x) || string.IsNullOrEmpty(y))
        {
            return false;
        }

        return Guid.TryParse(x, out var gx) && Guid.TryParse(y, out var gy)
            ? gx == gy
            : string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
    }

    private static int? ParseId(string? value, string prefix)
    {
        // A firmware id also starts with the game prefix, so a game lookup must not take one.
        if (value == null || !value.StartsWith(prefix, StringComparison.Ordinal) ||
            (prefix == GameIdPrefix && value.StartsWith(FirmwareIdPrefix, StringComparison.Ordinal)))
        {
            return null;
        }

        return int.TryParse(value.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : (int?)null;
    }

    /// <summary>
    /// Lists the library, keeping RomM's streaming platforms even without a core: their games
    /// play on RomM's containers.
    /// </summary>
    private async Task<RommSnapshot> LoadAsync(RommSettings settings, CancellationToken cancellationToken)
    {
        ICollection<string>? streamable = null;
        try
        {
            if (_streamableSlugs != null)
            {
                streamable = await _streamableSlugs(cancellationToken).ConfigureAwait(false);
            }
            else if (Streaming != null)
            {
                streamable = await Streaming
                    .StreamableSlugsAsync(settings.Token, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Without the streaming config the listing is the core-supported platforms only.
        }

        return await new RommClient(_httpClient(), settings.BaseUrl, settings.Token)
            .LoadAsync(_rules, cancellationToken, streamable)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The platform slugs this deployment streams, from the admin token's config. A user's own
    /// token decides whether they may play, not which platforms their library lists, and a user
    /// source has no streaming service of its own to ask.
    /// </summary>
    private async Task<ICollection<string>> StreamableSlugsAsync(CancellationToken cancellationToken)
    {
        var settings = Settings;
        var streaming = Streaming;
        if (settings == null || streaming == null)
        {
            return Array.Empty<string>();
        }

        return await streaming.StreamableSlugsAsync(settings.Token, cancellationToken).ConfigureAwait(false);
    }

    private RommInventory? CurrentInventory()
    {
        var settings = Settings;
        if (settings == null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_sharedInventory != null)
            {
                if (_userInventory != null &&
                    string.Equals(_inventorySignature, settings.Signature, StringComparison.Ordinal))
                {
                    return _userInventory;
                }

                var shared = _sharedInventory;
                var userInventory = new RommInventory(async cancellationToken =>
                {
                    // The user may have unlinked since this view was made: their token is gone,
                    // and nothing may be asked with it again.
                    if (!string.Equals(Settings?.Signature, settings.Signature, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("The RomM link this view was made for is gone.");
                    }

                    var sharedSnapshot = await SharedSnapshotAsync(shared, cancellationToken).ConfigureAwait(false);
                    if (sharedSnapshot == null)
                    {
                        throw new InvalidOperationException("The shared RomM inventory could not be loaded.");
                    }

                    var visible = _visibleRomIds == null
                        ? null
                        : await _visibleRomIds(settings, cancellationToken).ConfigureAwait(false);
                    if (visible == null)
                    {
                        // RomM without the id index: keep the per-user listing as a compatibility path.
                        return await LoadAsync(settings, cancellationToken).ConfigureAwait(false);
                    }

                    return sharedSnapshot.Filter(visible);
                });
                userInventory.Changed += () => Changed?.Invoke();
                // A new admin snapshot changes the filtered view even when the ids did not.
                if (_sharedChangedHandler != null)
                {
                    shared.Changed -= _sharedChangedHandler;
                }

                _sharedChangedHandler = () =>
                {
                    if (string.Equals(Settings?.Signature, settings.Signature, StringComparison.Ordinal))
                    {
                        userInventory.StartRefresh();
                    }
                };
                shared.Changed += _sharedChangedHandler;
                _userInventory = userInventory;
                _inventorySignature = settings.Signature;
                return userInventory;
            }

            if (_inventory == null || !string.Equals(_inventorySignature, settings.Signature, StringComparison.Ordinal))
            {
                var store = _snapshotFolder == null
                    ? null
                    : RommSnapshotStore.ForSettings(_snapshotFolder, settings.Signature);
                var inventory = new RommInventory(
                    cancellationToken => _loadOverride != null
                        ? _loadOverride(settings, cancellationToken)
                        : LoadAsync(settings, cancellationToken),
                    store: store);
                inventory.Changed += () => Changed?.Invoke();
                _inventory = inventory;
                _inventorySignature = settings.Signature;
            }

            return _inventory;
        }
    }

    /// <summary>
    /// Waits for the shared admin snapshot, starting its first load if needed. The admin load
    /// has its own timeout; a recent failure backs off, so the user view reports no games and
    /// tries again rather than blocking.
    /// </summary>
    private static async Task<RommSnapshot?> SharedSnapshotAsync(
        RommInventory shared,
        CancellationToken cancellationToken)
    {
        if (shared.Current != null)
        {
            // Get() starts a background refresh of a stale admin snapshot without waiting on it;
            // the refresh's Changed then refreshes every linked user's view.
            return shared.Get();
        }

        var pending = shared.StartRefresh();
        if (pending != null)
        {
            await pending.ConfigureAwait(false);
            return shared.Current;
        }

        await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        return shared.Current;
    }
}
