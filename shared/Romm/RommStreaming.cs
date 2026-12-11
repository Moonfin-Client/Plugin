using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Romm;

/// <summary>On a RomM game's detail: the game can stream from one of RomM's emulator containers.</summary>
public sealed class RommStreamOffer
{
    /// <summary>RomM's play button text for the platform, like DuckStation or RA PPSSPP.</summary>
    [JsonPropertyName("label")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; set; }

    /// <summary>The user's RomM link predates streaming, so they link again once to stream.</summary>
    [JsonPropertyName("needsRelink")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeedsRelink { get; set; }

    /// <summary>
    /// A stream of this game starts on old progress: a state RomM resumes as it is, or the save
    /// archive the claim restores when it names none. The page offers Continue on it.
    /// </summary>
    [JsonPropertyName("hasSave")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasSave { get; set; }

    /// <summary>The game streams for this user now: a relink offer carries no label.</summary>
    [JsonIgnore]
    public bool Available => Label != null;
}

/// <summary>A started stream. The app hands <see cref="SessionId"/> back on every later call.</summary>
public sealed class RommStreamSession
{
    [JsonPropertyName("sessionId")]
    public string SessionId { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;
}

public sealed class RommStreamState
{
    /// <summary>starting, ready or ended.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = "starting";

    /// <summary>What RomM is doing before launch, such as unpacking a large game.</summary>
    [JsonPropertyName("phase")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Phase { get; set; }

    /// <summary>The room to open once ready. It carries a token that only works for this session.</summary>
    [JsonPropertyName("roomUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RoomUrl { get; set; }
}

/// <summary>Why a stream can't start or continue, as the apps see it.</summary>
public sealed class RommStreamError
{
    /// <summary>
    /// busy (every container in use), alreadyPlaying (the user streams this platform elsewhere),
    /// needsRelink, notLinked, unavailable (no container, or no streaming grant), needsCardImport
    /// (start the game once from RomM's own player), unreachable.
    /// </summary>
    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;

    /// <summary>The game holding the container, when RomM lets the user see it.</summary>
    [JsonPropertyName("romName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RomName { get; set; }
}

public sealed class RommStreamException : Exception
{
    public RommStreamException(int statusCode, string error, string? romName = null)
        : base(error)
    {
        StatusCode = statusCode;
        Body = new RommStreamError { Error = error, RomName = romName };
    }

    public int StatusCode { get; }

    public RommStreamError Body { get; }
}

/// <summary>
/// Streams RomM games from RomM's own emulator containers, always with the user's own RomM token:
/// RomM's streaming grant, saves and play time all belong to that user. The plugin only starts,
/// keeps and ends sessions. The video goes straight from RomM's container to the app.
/// </summary>
public sealed class RommStreaming
{
    /// <summary>
    /// The first RomM release whose session status carries the room's <c>host</c>. 5.3.0 has the
    /// claim, status and heartbeat API, but sends the room URL only over its socket, so a session
    /// polled here would never leave "starting".
    /// </summary>
    public static readonly Version MinimumVersion = new Version(5, 4, 0);

    private static readonly TimeSpan ConfigLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan VersionLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ListingWait = TimeSpan.FromSeconds(3);
    private const int ExitAttempts = 3;

    private readonly RommSource _source;
    private readonly Func<HttpClient> _http;
    private readonly Func<DateTime> _clock;
    private readonly ConcurrentDictionary<string, CachedConfig> _configs = new ConcurrentDictionary<string, CachedConfig>();
    private CachedVersion? _versionOk;
    private readonly ConcurrentDictionary<string, string[]> _lastGoodSlugs = new ConcurrentDictionary<string, string[]>();

    public RommStreaming(RommSource source, Func<HttpClient> http, Func<DateTime>? clock = null)
    {
        _source = source;
        _http = http;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>The wait between save-and-exit attempts RomM didn't release. Tests shorten it.</summary>
    internal TimeSpan ExitRetryDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// What a game's detail says about streaming for this user, or null when it can't stream:
    /// the user isn't linked, RomM is too old or off, the user lacks RomM's streaming grant, or
    /// no container serves the platform.
    /// </summary>
    public async Task<RommStreamOffer?> OfferAsync(Guid? userId, RommPlatform platform, CancellationToken cancellationToken)
    {
        var token = userId == null ? null : _source.Accounts?.TokenFor(userId.Value);
        if (token == null)
        {
            // Before the account is linked the game can't stream, but hiding the row hides the
            // whole feature. Offer the link instead, as long as RomM streams something here.
            // Only for a game whose platform streams: linking can't make any other game playable.
            var admin = _source.Settings?.Token;
            if (admin == null ||
                !(await StreamableSlugsAsync(admin, cancellationToken).ConfigureAwait(false)).Contains(platform.Slug))
            {
                return null;
            }

            return new RommStreamOffer { NeedsRelink = true };
        }

        var row = await PlatformRowAsync(token, platform, cancellationToken).ConfigureAwait(false);
        if (row == null)
        {
            return null;
        }

        return _source.Accounts!.CanStream(userId!.Value)
            ? new RommStreamOffer { Label = row.Label }
            : new RommStreamOffer { NeedsRelink = true };
    }

    /// <summary>
    /// Whether RomM lets this user stream at all: the link holds the streaming scope and the
    /// user's own token sees streaming on for some platform. A user without RomM's streaming
    /// grant gets a config with streaming off, whatever the link recorded.
    /// </summary>
    /// <remarks>
    /// Listings are synchronous, so this waits briefly on a lookup the minute cache doesn't
    /// hold. When RomM is slower than that, the last answer for the token stands.
    /// </remarks>
    public bool UserCanStream(Guid userId)
    {
        var accounts = _source.Accounts;
        var token = accounts?.TokenFor(userId);
        if (token == null || !accounts!.CanStream(userId))
        {
            return false;
        }

        try
        {
            var lookup = StreamableSlugsAsync(token, CancellationToken.None);
            if (lookup.Wait(ListingWait))
            {
                return lookup.Result.Count > 0;
            }
        }
        catch (AggregateException)
        {
        }

        return _lastGoodSlugs.TryGetValue(CacheKey(_source.Settings?.BaseUrl ?? string.Empty, token), out var last) &&
            last.Length > 0;
    }

    public async Task<RommStreamSession> StartAsync(Guid userId, RommGame game, RommPlatform platform, CancellationToken cancellationToken)
    {
        var client = ClientFor(userId);
        // RomM boots the newest state when the claim names one; a claim that names none still
        // restores the newest save archive for the platform's emulator.
        var stateId = await ResumableStateIdAsync(client, game.Id, cancellationToken).ConfigureAwait(false);
        RommStreamClaim claim;
        try
        {
            try
            {
                claim = await client.ClaimStreamAsync(game.Id, stateId, cancellationToken).ConfigureAwait(false);
            }
            catch (RommRequestException e) when (stateId != null && IsStaleStateRefusal(e.StatusCode))
            {
                // The state went between the lookup and the claim (deleted on another device, or
                // replaced by a newer one): start fresh rather than refuse a game that streams.
                claim = await client.ClaimStreamAsync(game.Id, null, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (RommRequestException e)
        {
            throw await MapClaimFailureAsync(e, client, platform, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e))
        {
            throw new RommStreamException(502, "unreachable");
        }

        // RomM claimed for the ROM's platform, which is the one the game was listed under.
        if (!string.Equals(claim.Platform, platform.Slug, StringComparison.OrdinalIgnoreCase))
        {
            // The claim still holds a container: let it go before refusing, best effort.
            try
            {
                await client.ExitStreamAsync(claim.Platform, claim.ClaimedAt, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (RommAccounts.IsRommFailure(e))
            {
            }

            // RomM answered, so this isn't an outage: the game doesn't stream as it is listed.
            throw new RommStreamException(502, "unavailable");
        }

        return new RommStreamSession
        {
            SessionId = EncodeSessionId(userId, claim.Platform, claim.ClaimedAt),
            Label = claim.Label,
        };
    }

    /// <summary>
    /// Whether a stream of this game starts on old progress: a state the claim resumes as it is,
    /// or the save archive RomM restores when the claim names none. RomM being unable to answer
    /// reads as no save, so the page offers a fresh start rather than a Continue that would not
    /// resume.
    /// </summary>
    public async Task<bool> HasResumeAsync(Guid userId, int romId, RommPlatform platform, CancellationToken cancellationToken)
    {
        var settings = _source.Settings;
        var accounts = _source.Accounts;
        var token = accounts?.TokenFor(userId);
        if (settings == null || token == null || !accounts!.CanStream(userId))
        {
            // Unlinked since the offer was read: no progress to show, and the page still loads.
            return false;
        }

        var client = new RommClient(_http(), settings.BaseUrl, token);
        if (await ResumableStateIdAsync(client, romId, cancellationToken).ConfigureAwait(false) != null)
        {
            return true;
        }

        var row = await PlatformRowAsync(token, platform, cancellationToken).ConfigureAwait(false);
        try
        {
            return row != null &&
                await client.HasSavesAsync(romId, row.Emulator, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e) && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// The newest state a claim resumes as it is, or null when none is native to the platform's
    /// emulator. Best effort: a RomM that cannot answer starts the game fresh rather than
    /// refusing to start it.
    /// </summary>
    private async Task<int?> ResumableStateIdAsync(RommClient client, int romId, CancellationToken cancellationToken)
    {
        try
        {
            var picks = await client.GetStreamStatePicksAsync(romId, cancellationToken).ConfigureAwait(false);
            if (picks.Native.Count == 0)
            {
                return null;
            }

            var native = picks.Native.ToHashSet();
            return (await client.ListStatesAsync(romId, cancellationToken).ConfigureAwait(false))
                .Where(state => native.Contains(state.Id))
                .OrderByDescending(state => state.UpdatedUtc)
                .Select(state => (int?)state.Id)
                .FirstOrDefault();
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e) && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public Task<RommStreamState> StatusAsync(Guid userId, RommPlatform platform, string sessionId, CancellationToken cancellationToken) =>
        SessionCallAsync(userId, platform, sessionId, (client, session) => client.GetStreamStatusAsync(session.Platform, session.ClaimedAt, cancellationToken));

    public Task<RommStreamState> HeartbeatAsync(Guid userId, RommPlatform platform, string sessionId, CancellationToken cancellationToken) =>
        SessionCallAsync(userId, platform, sessionId, (client, session) => client.HeartbeatStreamAsync(session.Platform, session.ClaimedAt, cancellationToken));

    /// <summary>
    /// Saves and ends the session. One that already ended counts as ended. When RomM keeps the
    /// container on the claim it asks to be asked again, so the exit is retried a few times
    /// here (the player doesn't retry), then reported as a retryable 503.
    /// </summary>
    public async Task ExitAsync(Guid userId, RommPlatform platform, string sessionId, CancellationToken cancellationToken)
    {
        var session = DecodeSessionId(sessionId, platform, userId);
        try
        {
            var client = ClientFor(userId);
            for (var attempt = 1; ; attempt++)
            {
                if (await client.ExitStreamAsync(session.Platform, session.ClaimedAt, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }

                if (attempt >= ExitAttempts)
                {
                    throw new RommStreamException(503, "notReleased");
                }

                await Task.Delay(ExitRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (RommRequestException e) when (e.StatusCode == 404)
        {
        }
        catch (RommRequestException e) when (e.StatusCode == 401 || e.StatusCode == 403)
        {
            throw AccessFailure(e);
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e))
        {
            throw new RommStreamException(502, "unreachable");
        }
    }

    /// <summary>
    /// The streaming line for the admin page's test: the platforms RomM streams, as the admin
    /// token sees them. Null when RomM is too old for Moonfin's streaming or has it off.
    /// </summary>
    public static async Task<string[]?> PlatformsForTestAsync(RommClient client, string? version, CancellationToken cancellationToken)
    {
        if (!IsSupportedVersion(version))
        {
            return null;
        }

        try
        {
            var config = await client.GetStreamingConfigAsync(cancellationToken).ConfigureAwait(false);
            return config.Enabled && config.Platforms.Count > 0 ? config.Platforms.Keys.ToArray() : null;
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e))
        {
            return null;
        }
    }

    /// <summary>
    /// A version RomM reported, held to <see cref="MinimumVersion"/>. One that doesn't parse, such
    /// as a development build, is let through: the calls themselves then decide.
    /// </summary>
    public static bool IsSupportedVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var core = version!.Trim().TrimStart('v', 'V');
        var end = 0;
        while (end < core.Length && (char.IsDigit(core[end]) || core[end] == '.'))
        {
            end++;
        }

        return !Version.TryParse(core.Substring(0, end).TrimEnd('.'), out var parsed) || parsed >= MinimumVersion;
    }

    /// <summary>
    /// The room's address for the app. RomM gives an absolute URL, or a path when the container
    /// is reverse proxied onto RomM's own origin. Anything else is refused.
    /// </summary>
    public static string? RoomUrl(string baseUrl, string? host)
    {
        if (string.IsNullOrWhiteSpace(host) ||
            !Uri.TryCreate(new Uri(baseUrl.TrimEnd('/') + "/"), host, out var room) ||
            (room.Scheme != Uri.UriSchemeHttp && room.Scheme != Uri.UriSchemeHttps) ||
            room.UserInfo.Length > 0)
        {
            return null;
        }

        return room.AbsoluteUri;
    }

    /// <summary>The most a session id may be, before it is decoded: the id is client input.</summary>
    private const int MaxSessionIdLength = 256;

    /// <summary>RomM's own bound on a claim stamp.</summary>
    private const int MaxClaimedAtLength = 64;

    internal static string EncodeSessionId(Guid userId, string platform, string claimedAt) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(
                platform + "\n" + userId.ToString("N") + "\n" + claimedAt))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// A session id names its platform and the user it was issued to, so a caller can't poll or
    /// end a game on another platform, or another user's session. It also carries the claim's
    /// stamp, so RomM ignores a late call for a game the user has since replaced with another.
    /// </summary>
    internal static StreamSessionId DecodeSessionId(string? sessionId, RommPlatform platform, Guid userId)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionId.Length > MaxSessionIdLength)
        {
            throw new RommStreamException(400, "unavailable");
        }

        string[]? parts = null;
        try
        {
            var text = sessionId.Replace('-', '+').Replace('_', '/');
            text = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
            parts = Encoding.UTF8.GetString(Convert.FromBase64String(text)).Split('\n');
        }
        catch (FormatException)
        {
        }

        // The claim stamp is required: without it, a late call would act on whatever game
        // the user started next on the same platform.
        if (parts == null || parts.Length != 3 ||
            !string.Equals(parts[0], platform.Slug, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(parts[1], userId.ToString("N"), StringComparison.OrdinalIgnoreCase) ||
            parts[2].Length == 0 || parts[2].Length > MaxClaimedAtLength)
        {
            throw new RommStreamException(400, "unavailable");
        }

        return new StreamSessionId(parts[0], parts[2]);
    }

    internal readonly struct StreamSessionId
    {
        public StreamSessionId(string platform, string claimedAt)
        {
            Platform = platform;
            ClaimedAt = claimedAt;
        }

        public string Platform { get; }

        public string ClaimedAt { get; }
    }

    private async Task<RommStreamState> SessionCallAsync(
        Guid userId,
        RommPlatform platform,
        string sessionId,
        Func<RommClient, StreamSessionId, Task<RommStreamStatus>> call)
    {
        var session = DecodeSessionId(sessionId, platform, userId);
        RommStreamStatus status;
        try
        {
            status = await call(ClientFor(userId), session).ConfigureAwait(false);
        }
        catch (RommRequestException e) when (e.StatusCode == 404)
        {
            return new RommStreamState { State = "ended" };
        }
        catch (RommRequestException e) when (e.StatusCode == 401 || e.StatusCode == 403)
        {
            throw AccessFailure(e);
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e))
        {
            throw new RommStreamException(502, "unreachable");
        }

        if (!status.Active)
        {
            return new RommStreamState { State = "ended" };
        }

        var room = RoomUrl(_source.Settings?.BaseUrl ?? string.Empty, status.Host);
        return room == null
            ? new RommStreamState { State = "starting", Phase = status.Phase }
            : new RommStreamState { State = "ready", RoomUrl = room };
    }

    private RommClient ClientFor(Guid userId)
    {
        var settings = _source.Settings;
        var accounts = _source.Accounts;
        var token = accounts?.TokenFor(userId);
        if (settings == null || token == null)
        {
            throw new RommStreamException(403, "notLinked");
        }

        if (!accounts!.CanStream(userId))
        {
            throw new RommStreamException(403, "needsRelink");
        }

        return new RommClient(_http(), settings.BaseUrl, token);
    }

    private static async Task<RommStreamException> MapClaimFailureAsync(
        RommRequestException e,
        RommClient client,
        RommPlatform platform,
        CancellationToken cancellationToken)
    {
        switch (e.StatusCode)
        {
            case 401:
            case 403:
                return AccessFailure(e);
            case 404:
                return new RommStreamException(404, "unavailable");
            case 409:
                // RomM answers 409 with prose for both "you already hold one" and "everyone is
                // busy"; its side-effect-free status says which it is, without reading the text.
                var mine = await HoldsSessionAsync(client, platform, cancellationToken).ConfigureAwait(false);
                return new RommStreamException(409, mine ? "alreadyPlaying" : "busy", RomNameIn(e.Body));
            case 428:
                return new RommStreamException(409, "needsCardImport");
            default:
                return new RommStreamException(502, "unreachable");
        }
    }

    /// <summary>Whether this user holds the platform's session: the structured busy/playing split.</summary>
    private static async Task<bool> HoldsSessionAsync(
        RommClient client,
        RommPlatform platform,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await client.GetStreamStatusAsync(platform.Slug, null, cancellationToken).ConfigureAwait(false)).Active;
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e))
        {
            // Unknown: report the container busy rather than claim it is the user's own.
            return false;
        }
    }

    // A rejected token means linking again. A 403 can't be a missing scope, which CanStream rules
    // out first, so it is RomM's streaming grant the user doesn't have.
    private static RommStreamException AccessFailure(RommRequestException e) =>
        e.StatusCode == 401 ? new RommStreamException(403, "needsRelink") : new RommStreamException(403, "unavailable");

    /// <summary>The game RomM named in a refusal, when it names one.</summary>
    private static string? RomNameIn(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body!);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("detail", out var detail) &&
                detail.ValueKind == JsonValueKind.Object)
            {
                return RommParser.Text(detail, "rom_name");
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    // How RomM refuses a claim naming a state it no longer has.
    private static bool IsStaleStateRefusal(int status) => status is 400 or 404 or 422;

    /// <summary>
    /// The streaming config a token sees, cached for a minute (null when RomM is too old for
    /// streaming or has it off), and whether asking for it failed, as opposed to RomM answering
    /// that it doesn't stream. A failure is kept for the same minute, so RomM isn't asked on
    /// every detail.
    /// </summary>
    private async Task<(RommStreamingConfig? Config, bool Failed)> LookupConfigAsync(string token, CancellationToken cancellationToken)
    {
        var settings = _source.Settings;
        if (settings == null)
        {
            return (null, false);
        }

        var version = await VersionOkAsync(settings, cancellationToken).ConfigureAwait(false);
        if (version != true)
        {
            return (null, version == null);
        }

        var now = _clock();
        var key = CacheKey(settings.BaseUrl, token);
        if (!_configs.TryGetValue(key, out var cached) || cached.ExpiresUtc <= now)
        {
            RommStreamingConfig? config = null;
            var failed = false;
            try
            {
                config = await new RommClient(_http(), settings.BaseUrl, token).GetStreamingConfigAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (RommAccounts.IsRommFailure(e) && !cancellationToken.IsCancellationRequested)
            {
                failed = true;
            }

            // From when the answer came: a slow failure still gets its full minute.
            cached = new CachedConfig(config, failed, _clock() + ConfigLifetime);
            _configs[key] = cached;
        }

        return (cached.Config, cached.Failed);
    }

    private async Task<RommStreamingPlatform?> PlatformRowAsync(string token, RommPlatform platform, CancellationToken cancellationToken) =>
        (await LookupConfigAsync(token, cancellationToken).ConfigureAwait(false)).Config is { Enabled: true } config &&
        config.Platforms.TryGetValue(platform.Slug, out var row)
            ? row
            : null;

    /// <summary>
    /// The platform slugs RomM streams for this token. The library keeps them even where Moonfin
    /// has no core, since their games run on RomM's containers instead.
    /// </summary>
    /// <remarks>
    /// When asking fails, the last answer RomM gave stands: a refresh during a blip must not drop
    /// the streaming-only platforms from the library until the next good one.
    /// </remarks>
    public async Task<ICollection<string>> StreamableSlugsAsync(string token, CancellationToken cancellationToken)
    {
        var key = CacheKey(_source.Settings?.BaseUrl ?? string.Empty, token);
        var (config, failed) = await LookupConfigAsync(token, cancellationToken).ConfigureAwait(false);
        if (failed)
        {
            return _lastGoodSlugs.TryGetValue(key, out var lastGood)
                ? new HashSet<string>(lastGood, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var slugs = config is { Enabled: true }
            ? config.Platforms.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _lastGoodSlugs[key] = slugs.ToArray();
        return slugs;
    }

    /// <summary>Null when RomM couldn't be asked: unknown, and kept only briefly.</summary>
    private async Task<bool?> VersionOkAsync(RommSettings settings, CancellationToken cancellationToken)
    {
        var now = _clock();
        var cached = _versionOk;
        if (cached != null && cached.ExpiresUtc > now && cached.BaseUrl == settings.BaseUrl)
        {
            return cached.Ok;
        }

        string? version;
        try
        {
            version = await new RommClient(_http(), settings.BaseUrl, string.Empty).GetVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (RommAccounts.IsRommFailure(e) && !cancellationToken.IsCancellationRequested)
        {
            // An outage isn't an old RomM: ask again after a minute, not the version's ten.
            _versionOk = new CachedVersion(null, settings.BaseUrl, _clock() + ConfigLifetime);
            return null;
        }

        bool? ok = IsSupportedVersion(version);
        _versionOk = new CachedVersion(ok, settings.BaseUrl, now + VersionLifetime);
        return ok;
    }

    private static string CacheKey(string baseUrl, string token) => baseUrl + "\n" + token;

    private sealed record CachedConfig(RommStreamingConfig? Config, bool Failed, DateTime ExpiresUtc);

    private sealed record CachedVersion(bool? Ok, string BaseUrl, DateTime ExpiresUtc);
}
