using System.Net;
using System.Text;
using System.Text.Json;
using Moonfin.Romm;
using Xunit;

namespace Moonfin.Romm.Tests;

/// <summary>
/// Runs streaming against a small fake of RomM's streaming API (5.4+): config, claim, status,
/// heartbeat and save-and-exit, always with the user's own token.
/// </summary>
public sealed class RommStreamingTests : IDisposable
{
    private const string BaseUrl = "http://romm.test:8080";
    private const string LibraryId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private static readonly Guid User = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly RommPlatform Psx = new() { Id = 7, Slug = "psx", SystemId = "PlayStation", Core = "psx" };
    private static readonly RommPlatform Snes = new() { Id = 8, Slug = "snes", SystemId = "SNES", Core = "snes" };
    private static readonly RommGame Game = new() { Id = 42, PlatformId = 7, Title = "Vagrant Story" };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"romm-streaming-{Guid.NewGuid():N}");
    private readonly FakeRomm _romm = new();
    private DateTime _now = new(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Fact]
    public async Task OffersAStreamForAPlatformRommStreams()
    {
        Link();
        var streaming = Streaming();

        var offer = await streaming.OfferAsync(User, Psx, CancellationToken.None);

        Assert.Equal("DuckStation", offer!.Label);
        Assert.False(offer.NeedsRelink);
        Assert.Null(await streaming.OfferAsync(User, Snes, CancellationToken.None));
        Assert.Equal("Bearer rmm_user", _romm.ConfigAuthorization);
    }

    [Fact]
    public async Task AsksRommForTheConfigOncePerMinute()
    {
        Link();
        var streaming = Streaming();

        await streaming.OfferAsync(User, Psx, CancellationToken.None);
        await streaming.OfferAsync(User, Snes, CancellationToken.None);
        Assert.Equal(1, _romm.ConfigCalls);

        _now = _now.AddSeconds(61);
        await streaming.OfferAsync(User, Psx, CancellationToken.None);
        Assert.Equal(2, _romm.ConfigCalls);
    }

    [Fact]
    public async Task OffersTheAccountLinkToAnUnlinkedUser()
    {
        var offer = await Streaming().OfferAsync(User, Psx, CancellationToken.None);

        // The row is the way into the feature: without it an unlinked user sees no streaming
        // at all. The admin's token decides whether RomM streams here.
        Assert.True(offer!.NeedsRelink);
        Assert.Null(offer.Label);
        Assert.Equal(1, _romm.ConfigCalls);
        var refused = await Assert.ThrowsAsync<RommStreamException>(() => Streaming().StartAsync(User, Game, Psx, CancellationToken.None));
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("notLinked", refused.Body.Error);
        Assert.Equal(0, _romm.Claims);
    }

    [Fact]
    public async Task ReadsNoResumeForAUserWhoIsNotLinked()
    {
        // An unlink between the offer and the resume lookup must not fail the game's page.
        Assert.False(await Streaming().HasResumeAsync(User, Game.Id, Psx, CancellationToken.None));
    }

    [Fact]
    public async Task OffersNoLinkForAGameWhosePlatformDoesNotStream()
    {
        // Linking can't make a SNES game stream when RomM only streams PlayStation.
        Assert.Null(await Streaming().OfferAsync(User, Snes, CancellationToken.None));
    }

    [Fact]
    public async Task KeepsTheLastStreamablePlatformsWhileTheConfigFails()
    {
        var streaming = Streaming();
        Assert.Contains("psx", await streaming.StreamableSlugsAsync("rmm_admin", CancellationToken.None));

        _now = _now.AddSeconds(61);
        _romm.ConfigFails = true;

        // A refresh during the blip must not drop the streaming-only platforms from the library.
        Assert.Contains("psx", await streaming.StreamableSlugsAsync("rmm_admin", CancellationToken.None));
    }

    [Fact]
    public async Task AsksForTheVersionAgainAMinuteAfterAnOutage()
    {
        Link();
        var streaming = Streaming();
        _romm.HeartbeatFails = true;
        Assert.Null(await streaming.OfferAsync(User, Psx, CancellationToken.None));

        _romm.HeartbeatFails = false;
        _now = _now.AddSeconds(61);
        Assert.NotNull(await streaming.OfferAsync(User, Psx, CancellationToken.None));
    }

    [Fact]
    public async Task AsksALinkThatRecordedNoScopesToLinkAgain()
    {
        // A link made before streaming never asked for roms.user.write, and RomM limits a token
        // to what it was granted, so the claim would fail. Linking again asks for it.
        Link(withScopes: false);
        var streaming = Streaming();

        var offer = await streaming.OfferAsync(User, Psx, CancellationToken.None);
        Assert.True(offer!.NeedsRelink);
        var refused = await Assert.ThrowsAsync<RommStreamException>(() => streaming.StartAsync(User, Game, Psx, CancellationToken.None));
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("needsRelink", refused.Body.Error);
        Assert.Equal(0, _romm.Claims);
    }

    [Fact]
    public async Task StartsOnTheNewestStateRommWouldResume()
    {
        Link();
        _romm.NativePicks.AddRange(new[] { 7, 11 });
        _romm.PickablePicks.AddRange(new[] { 7, 11, 3 });
        _romm.States.Add((7, _now.AddMinutes(-10)));
        _romm.States.Add((11, _now.AddMinutes(-1)));
        // A newer state the broker would have to import is not what a claim
        // without a pick resumes, so it must not be named.
        _romm.States.Add((3, _now));

        await Streaming().StartAsync(User, Game, Psx, CancellationToken.None);

        using var claim = JsonDocument.Parse(_romm.ClaimBody!);
        Assert.Equal(11, claim.RootElement.GetProperty("state_id").GetInt32());
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(422)]
    public async Task StartsFreshWhenTheStateGoesBeforeTheClaim(int status)
    {
        Link();
        _romm.NativePicks.Add(11);
        _romm.States.Add((11, _now.AddMinutes(-1)));
        // Deleted on another device between the lookup and the claim.
        _romm.StateClaimFailure = status;

        var session = await Streaming().StartAsync(User, Game, Psx, CancellationToken.None);

        Assert.NotEmpty(session.SessionId);
        Assert.Equal(2, _romm.Claims);
        using var claim = JsonDocument.Parse(_romm.ClaimBody!);
        Assert.False(claim.RootElement.TryGetProperty("state_id", out _));
    }

    [Fact]
    public async Task StartsFreshWhenNoStateResumesNatively()
    {
        Link();
        _romm.PickablePicks.Add(3);
        _romm.States.Add((3, _now));

        await Streaming().StartAsync(User, Game, Psx, CancellationToken.None);

        using var claim = JsonDocument.Parse(_romm.ClaimBody!);
        Assert.False(claim.RootElement.TryGetProperty("state_id", out _));
    }

    [Fact]
    public async Task AStateLookupFailureStillStartsTheGame()
    {
        Link();
        _romm.PicksFail = true;

        var session = await Streaming().StartAsync(User, Game, Psx, CancellationToken.None);

        Assert.NotEmpty(session.SessionId);
        using var claim = JsonDocument.Parse(_romm.ClaimBody!);
        Assert.False(claim.RootElement.TryGetProperty("state_id", out _));
    }

    [Fact]
    public async Task TheGamePageFindsProgressInRomm()
    {
        Link();
        _romm.NativePicks.Add(11);
        _romm.States.Add((11, _now));

        Assert.True(await Streaming().HasResumeAsync(User, Game.Id, Psx, CancellationToken.None));
    }

    [Fact]
    public async Task TheGamePageFindsASaveArchiveTheClaimRestores()
    {
        Link();
        // No states, but the claim restores the newest save for the emulator.
        _romm.Saves.Add(5);

        Assert.True(await Streaming().HasResumeAsync(User, Game.Id, Psx, CancellationToken.None));
    }

    [Fact]
    public async Task TheGamePageOffersAFreshStartWithoutProgress()
    {
        Link();

        Assert.False(await Streaming().HasResumeAsync(User, Game.Id, Psx, CancellationToken.None));
    }

    [Fact]
    public async Task AsksARecordedLinkWithoutTheScopeToLinkAgain()
    {
        Link(scopes: new[] { "roms.read" });
        var streaming = Streaming();

        var offer = await streaming.OfferAsync(User, Psx, CancellationToken.None);
        Assert.True(offer!.NeedsRelink);
        Assert.Null(offer.Label);

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => streaming.StartAsync(User, Game, Psx, CancellationToken.None));
        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("needsRelink", refused.Body.Error);
        Assert.Equal(0, _romm.Claims);
    }

    [Theory]
    [InlineData("5.2.3")]
    [InlineData(null)]
    public async Task OffersNothingOnARommTooOldForTheStreamingApi(string? version)
    {
        Link();
        _romm.Version = version;

        Assert.Null(await Streaming().OfferAsync(User, Psx, CancellationToken.None));
        Assert.Equal(0, _romm.ConfigCalls);
    }

    [Fact]
    public async Task OffersNothingWhenRommHasStreamingOffForTheUser()
    {
        Link();
        _romm.Enabled = false;

        Assert.Null(await Streaming().OfferAsync(User, Psx, CancellationToken.None));
    }

    [Fact]
    public async Task StartsPollsAndEndsASession()
    {
        Link();
        var streaming = Streaming();

        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);
        Assert.Equal("Station 1", session.Label);
        Assert.Equal("""{"rom_id":42}""", _romm.ClaimBody);
        Assert.Equal("Bearer rmm_user", _romm.ClaimAuthorization);

        _romm.Phase = "unpacking";
        var starting = await streaming.StatusAsync(User, Psx, session.SessionId, CancellationToken.None);
        Assert.Equal("starting", starting.State);
        Assert.Equal("unpacking", starting.Phase);
        Assert.Null(starting.RoomUrl);
        Assert.Equal("?claimed_at=2026-11-19T12%3A00%3A00Z", _romm.LastQuery);

        _romm.Host = "https://play.example/s1/streaming/?token=abc";
        var ready = await streaming.StatusAsync(User, Psx, session.SessionId, CancellationToken.None);
        Assert.Equal("ready", ready.State);
        Assert.Equal("https://play.example/s1/streaming/?token=abc", ready.RoomUrl);

        var beat = await streaming.HeartbeatAsync(User, Psx, session.SessionId, CancellationToken.None);
        Assert.Equal(1, _romm.Heartbeats);
        Assert.Equal("?claimed_at=2026-11-19T12%3A00%3A00Z", _romm.LastQuery);
        Assert.Equal("Bearer rmm_user", _romm.LastAuthorization);
        Assert.Equal("starting", beat.State); // RomM's heartbeat never repeats the room.

        await streaming.ExitAsync(User, Psx, session.SessionId, CancellationToken.None);
        Assert.Equal("""{"wait":false}""", _romm.ExitBody);

        _romm.Active = false;
        Assert.Equal("ended", (await streaming.StatusAsync(User, Psx, session.SessionId, CancellationToken.None)).State);
    }

    [Fact]
    public async Task ResolvesARoomOnRommsOwnOrigin()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);

        _romm.Host = "/s1/streaming/?token=abc";
        var ready = await streaming.StatusAsync(User, Psx, session.SessionId, CancellationToken.None);

        Assert.Equal(BaseUrl + "/s1/streaming/?token=abc", ready.RoomUrl);
    }

    [Theory]
    [InlineData("""{ "detail": { "code": "memory_card_import_required" } }""", 428, 409, "needsCardImport", null)]
    [InlineData("""{ "detail": "Forbidden" }""", 403, 403, "unavailable", null)]
    [InlineData("""{ "detail": "No streaming container configured" }""", 404, 404, "unavailable", null)]
    public async Task ExplainsWhyAClaimFailed(string body, int status, int answered, string error, string? romName)
    {
        Link();
        _romm.ClaimFailure = (status, body);

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => Streaming().StartAsync(User, Game, Psx, CancellationToken.None));

        Assert.Equal(answered, refused.StatusCode);
        Assert.Equal(error, refused.Body.Error);
        Assert.Equal(romName, refused.Body.RomName);
    }

    [Theory]
    [InlineData(true, "alreadyPlaying")]
    [InlineData(false, "busy")]
    public async Task TellsAUsersOwnSessionFromABusyPlatform(bool userHoldsSession, string error)
    {
        Link();
        // RomM's 409 text is prose for both cases; the status decides without reading it.
        _romm.ClaimFailure = (409, """{ "detail": { "message": "refused", "rom_name": "Vagrant Story" } }""");
        _romm.Active = userHoldsSession;

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => Streaming().StartAsync(User, Game, Psx, CancellationToken.None));

        Assert.Equal(409, refused.StatusCode);
        Assert.Equal(error, refused.Body.Error);
        Assert.Equal("Vagrant Story", refused.Body.RomName);
    }

    [Fact]
    public async Task RefusesASessionIdFromAnotherPlatform()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => streaming.HeartbeatAsync(User, Snes, session.SessionId, CancellationToken.None));
        Assert.Equal(400, refused.StatusCode);
        await Assert.ThrowsAsync<RommStreamException>(() => streaming.StatusAsync(User, Psx, "not-a-session", CancellationToken.None));
        Assert.Equal(0, _romm.Heartbeats);
    }

    [Fact]
    public async Task RefusesAnotherUsersSessionId()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);
        var other = Guid.Parse("99999999-8888-7777-6666-555555555555");

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => streaming.StatusAsync(other, Psx, session.SessionId, CancellationToken.None));
        Assert.Equal(400, refused.StatusCode);
    }

    [Fact]
    public async Task RefusesAnOversizedSessionId()
    {
        Link();
        var refused = await Assert.ThrowsAsync<RommStreamException>(() => Streaming().StatusAsync(User, Psx, new string('A', 200), CancellationToken.None));
        Assert.Equal(400, refused.StatusCode);
    }

    [Fact]
    public async Task BindsEverySessionCallToTheClaim()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);

        await streaming.StatusAsync(User, Psx, session.SessionId, CancellationToken.None);
        await streaming.HeartbeatAsync(User, Psx, session.SessionId, CancellationToken.None);
        await streaming.ExitAsync(User, Psx, session.SessionId, CancellationToken.None);

        // RomM ignores a stamp that isn't the current claim's, so a late exit for one game
        // can't save and stop the next game the user started on the same platform.
        Assert.Equal(3, _romm.SessionQueries.Count);
        Assert.All(_romm.SessionQueries, query => Assert.Equal("?claimed_at=2026-11-19T12%3A00%3A00Z", query));
    }

    [Fact]
    public async Task RefusesASessionIdWithoutAClaimStamp()
    {
        Link();
        var streaming = Streaming();
        await streaming.StartAsync(User, Game, Psx, CancellationToken.None);
        // An id with no stamp names no claim; ending it would save and stop whatever game the
        // user is now playing on the platform.
        var unstamped = Convert.ToBase64String(Encoding.UTF8.GetBytes("psx\n" + User.ToString("N")))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => streaming.ExitAsync(User, Psx, unstamped, CancellationToken.None));

        Assert.Equal(400, refused.StatusCode);
        Assert.Equal(0, _romm.Exits);
    }

    [Fact]
    public async Task RetriesAnExitRommDidNotRelease()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);
        _romm.UnreleasedExits = 2;

        await streaming.ExitAsync(User, Psx, session.SessionId, CancellationToken.None);

        Assert.Equal(3, _romm.Exits);
    }

    [Fact]
    public async Task ReportsAnExitRommNeverReleasedAsRetryable()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);
        _romm.UnreleasedExits = 10;

        var refused = await Assert.ThrowsAsync<RommStreamException>(() => streaming.ExitAsync(User, Psx, session.SessionId, CancellationToken.None));

        Assert.Equal(503, refused.StatusCode);
        Assert.Equal("notReleased", refused.Body.Error);
        Assert.Equal(3, _romm.Exits);
    }

    [Fact]
    public async Task KeepsASlowFailureForAFullMinute()
    {
        Link();
        var streaming = Streaming();
        _romm.ConfigFails = true;
        _romm.OnConfig = () => _now = _now.AddSeconds(70);

        await streaming.OfferAsync(User, Psx, CancellationToken.None);
        await streaming.OfferAsync(User, Psx, CancellationToken.None);

        Assert.Equal(1, _romm.ConfigCallsWhileFailing);
    }

    [Fact]
    public async Task TreatsASessionRommAlreadyEndedAsEnded()
    {
        Link();
        var streaming = Streaming();
        var session = await streaming.StartAsync(User, Game, Psx, CancellationToken.None);
        _romm.SessionsGone = true;

        await streaming.ExitAsync(User, Psx, session.SessionId, CancellationToken.None);
        Assert.Equal("ended", (await streaming.HeartbeatAsync(User, Psx, session.SessionId, CancellationToken.None)).State);
    }

    [Theory]
    [InlineData("5.4.0", true)]
    [InlineData("5.4.1", true)]
    [InlineData("5.5.0-alpha.2", true)]
    [InlineData("v6.0", true)]
    [InlineData("development", true)]
    [InlineData("5.3.0", false)]
    [InlineData("5.2.9", false)]
    [InlineData("4.9.0", false)]
    [InlineData("", false)]
    public void HoldsRommToTheFirstVersionWithTheStreamingApi(string version, bool supported) =>
        Assert.Equal(supported, RommStreaming.IsSupportedVersion(version));

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://play.example/s1")]
    [InlineData("https://user:pass@play.example/s1")]
    [InlineData("")]
    public void RefusesARoomThatIsNotAWebPage(string host) =>
        Assert.Null(RommStreaming.RoomUrl(BaseUrl, host));

    [Fact]
    public void ReadsTheConfigLabelThenRommsEmulatorLabels()
    {
        using var document = JsonDocument.Parse("""
            { "enabled": true,
              "emulator_labels": { "pcsx2": "PCSX2" },
              "containers": [
                { "platform": "psx", "emulator": "duckstation", "label": "DuckStation", "host": "/s1" },
                { "platform": "ps2", "emulator": "pcsx2", "host": "/s2" },
                { "platform": "psx", "emulator": "swanstation", "label": "Second pool", "host": "/s3" },
                { "platform": "ngc", "host": "/s4" } ] }
            """);

        var config = RommParser.ParseStreamingConfig(document.RootElement);

        Assert.True(config.Enabled);
        Assert.Equal(2, config.Platforms.Count);
        Assert.Equal("DuckStation", config.Platforms["PSX"].Label);
        Assert.Equal("PCSX2", config.Platforms["ps2"].Label);
    }

    // Writes the user's stored link the way RommAccounts keeps it. No scopes means a link made
    // before scopes were recorded.
    private static readonly string[] DefaultScopes = { "roms.read", "roms.user.write" };

    private void Link(bool withScopes = true, string[]? scopes = null)
    {
        Directory.CreateDirectory(_folder);
        var account = new Dictionary<string, object?>
        {
            ["baseUrl"] = BaseUrl,
            ["token"] = "rmm_user",
            ["username"] = "test",
        };
        if (withScopes)
        {
            account["scopes"] = scopes ?? DefaultScopes;
        }

        File.WriteAllText(Path.Combine(_folder, User.ToString("N") + ".json"), JsonSerializer.Serialize(account));
    }

    private RommStreaming Streaming()
    {
        var source = new RommSource(
            () => RommSettings.From(BaseUrl, "rmm_admin", LibraryId),
            () => new HttpClient(_romm),
            RommTestRules.Rules,
            accountsFolder: _folder);
        return new RommStreaming(source, () => new HttpClient(_romm), () => _now) { ExitRetryDelay = TimeSpan.Zero };
    }

    private sealed class FakeRomm : HttpMessageHandler
    {
        public string? Version { get; set; } = "5.4.1";

        public bool Enabled { get; set; } = true;

        public bool Active { get; set; } = true;

        public bool SessionsGone { get; set; }

        public bool ConfigFails { get; set; }

        /// <summary>Runs as RomM receives a config request, as a slow answer would.</summary>
        public Action? OnConfig { get; set; }

        /// <summary>How many save-and-exits RomM answers with <c>released: false</c>.</summary>
        public int UnreleasedExits { get; set; }

        public int Exits { get; private set; }

        public int ConfigCallsWhileFailing { get; private set; }

        public List<string> SessionQueries { get; } = new();

        public bool HeartbeatFails { get; set; }

        public string? Host { get; set; }

        public string? Phase { get; set; }

        public (int Status, string Body)? ClaimFailure { get; set; }

        public int ConfigCalls { get; private set; }

        public List<int> NativePicks { get; } = new();

        public List<int> PickablePicks { get; } = new();

        public List<(int Id, DateTime UpdatedUtc)> States { get; } = new();

        public List<int> Saves { get; } = new();

        public bool PicksFail { get; set; }

        public int Claims { get; private set; }

        /// <summary>The status a claim naming a state gets, as when RomM no longer has it.</summary>
        public int? StateClaimFailure { get; set; }

        public int Heartbeats { get; private set; }

        public string? ConfigAuthorization { get; private set; }

        public string? LastAuthorization { get; private set; }

        public string? ClaimAuthorization { get; private set; }

        public string LastQuery { get; private set; } = string.Empty;

        public string? ClaimBody { get; private set; }

        public string? ExitBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            LastQuery = request.RequestUri.Query;
            LastAuthorization = request.Headers.Authorization?.ToString();

            // RomM answers 405 to a wrong verb, so the fake does too.
            var expected = path.StartsWith("/api/streaming/sessions", StringComparison.Ordinal) && !path.EndsWith("/status", StringComparison.Ordinal)
                ? HttpMethod.Post
                : HttpMethod.Get;
            if (request.Method != expected)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            switch (path)
            {
                case "/api/streaming/config" when OnConfig != null && ConfigFails:
                    ConfigCallsWhileFailing++;
                    OnConfig();
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                case "/api/heartbeat" when HeartbeatFails:
                case "/api/streaming/config" when ConfigFails:
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                case "/api/heartbeat":
                    return Json(Version == null ? "{}" : $$"""{ "SYSTEM": { "VERSION": "{{Version}}" } }""");
                case "/api/streaming/config":
                    ConfigCalls++;
                    ConfigAuthorization = LastAuthorization;
                    return Json($$"""{ "enabled": {{(Enabled ? "true" : "false")}}, "emulator_labels": {}, "containers": [ { "platform": "psx", "emulator": "duckstation", "label": "DuckStation", "host": "https://play.example/s1" } ] }""");
                case "/api/streaming/sessions":
                    Claims++;
                    ClaimAuthorization = LastAuthorization;
                    ClaimBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                    if (StateClaimFailure is { } stateFailure && ClaimBody.Contains("\"state_id\"", StringComparison.Ordinal))
                    {
                        return Json("""{ "detail": "State not found" }""", (HttpStatusCode)stateFailure);
                    }

                    return ClaimFailure is { } failure
                        ? Json(failure.Body, (HttpStatusCode)failure.Status)
                        : Json("""{ "platform": "psx", "container": "webstation-s1", "label": "Station 1", "rom_name": "Vagrant Story", "claimed_at": "2026-11-19T12:00:00Z" }""", HttpStatusCode.Accepted);
            }

            if (path.StartsWith("/api/streaming/states/", StringComparison.Ordinal))
            {
                return PicksFail
                    ? Json("""{ "detail": "boom" }""", HttpStatusCode.InternalServerError)
                    : Json(JsonSerializer.Serialize(new { native = NativePicks, pickable = PickablePicks }));
            }

            switch (path)
            {
                case "/api/states":
                    return Json(JsonSerializer.Serialize(States.Select(state => new
                    {
                        id = state.Id,
                        file_name = $"state-{state.Id}.state",
                        updated_at = state.UpdatedUtc,
                    })));
                case "/api/saves":
                    return Json(JsonSerializer.Serialize(Saves.Select(id => new
                    {
                        id,
                        file_name = $"save-{id}.srm",
                        updated_at = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc),
                    })));
            }

            if (SessionsGone && path.StartsWith("/api/streaming/sessions/", StringComparison.Ordinal))
            {
                return Json("""{ "detail": "No session" }""", HttpStatusCode.NotFound);
            }

            if (path.StartsWith("/api/streaming/sessions/", StringComparison.Ordinal))
            {
                SessionQueries.Add(request.RequestUri.Query);
            }

            switch (path)
            {
                case "/api/streaming/sessions/psx/status":
                    return Json(Status(Host));
                case "/api/streaming/sessions/psx/heartbeat":
                    Heartbeats++;
                    return Json(Status(null));
                case "/api/streaming/sessions/psx/save-and-exit":
                    ExitBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                    Exits++;
                    var released = UnreleasedExits-- <= 0 ? "true" : "false";
                    return Json($$"""{ "status": "ok", "saved": true, "platform": "psx", "released": {{released}} }""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private string Status(string? host) => Active
            ? JsonSerializer.Serialize(new { status = "active", platform = "psx", host, extraction_phase = Phase })
            : """{ "status": "ended", "platform": "psx", "termination": null }""";

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
