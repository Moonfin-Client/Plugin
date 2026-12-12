using System.Net;
using System.Text;
using System.Text.Json;
using Moonfin.Reclaimerr;
using Xunit;

namespace Moonfin.Reclaimerr.Tests;

/// <summary>
/// What goes out to Reclaimerr and what comes back, against a fake handler: which titles count
/// as leaving, how a failure is answered and what Keep and a delete request send.
/// </summary>
public class ReclaimerrTests
{
    internal const string BaseUrl = "http://reclaimerr.test:8000";
    internal const string Key = "rcl_test_secret";

    internal static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheConnectorNeedsToBeOnWithAnAddressAndKeyAndDeleteRequestsAreOptIn()
    {
        Assert.Null(ReclaimerrSettings.From(false, BaseUrl, Key, 30, false));
        Assert.Null(ReclaimerrSettings.From(true, null, Key, 30, false));
        Assert.Null(ReclaimerrSettings.From(true, "reclaimerr:8000", Key, 30, false));
        Assert.Null(ReclaimerrSettings.From(true, BaseUrl, "  ", 30, false));
        Assert.Equal(BaseUrl, ReclaimerrSettings.From(true, BaseUrl + "/", Key, 30, false)!.BaseUrl);
        Assert.False(Settings().AllowDeleteRequests);
        Assert.True(Settings(allowDeleteRequests: true).AllowDeleteRequests);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(30, 30)]
    [InlineData(100000, 3650)]
    public void KeepDaysAreClamped(int configured, int used)
    {
        Assert.Equal(used, ReclaimerrSettings.From(true, BaseUrl, Key, configured, false)!.KeepDays);
    }

    [Fact]
    public async Task ProtectedTitlesAreLeftOut()
    {
        var handler = Server(
            new[]
            {
                Entry(1, "movie", 1),
                Entry(2, "movie", 2, versionId: 20),
                Entry(3, "series", 3, seasonId: 30),
                Entry(4, "series", 4, seasonId: 40, episodeId: 400),
                Entry(5, "movie", 5),
            },
            new[]
            {
                Protection("movie", 1),
                Protection("movie", 2, versionId: 20),
                Protection("series", 3),
                Protection("series", 4, seasonId: 40),
            });

        var leaving = await Load(handler);

        Assert.Equal(Key32(5), Assert.Single(leaving!).ItemId);
        Assert.Contains("active_only=true", handler.Requests[1].Url);
        Assert.All(handler.Requests, request => Assert.Equal("Bearer " + Key, request.Authorization));
    }

    [Fact]
    public async Task ANarrowerOrUnrelatedProtectionHidesNothing()
    {
        var handler = Server(
            new[]
            {
                Entry(1, "movie", 1),
                Entry(2, "series", 2, seasonId: 20),
                Entry(3, "movie", 3),
                Entry(4, "movie", 4),
                Entry(5, "movie", 5, versionId: 50),
            },
            new[]
            {
                Protection("movie", 1, versionId: 10),
                Protection("series", 2, seasonId: 20, episodeId: 200),
                Protection("series", 3),
                Protection("movie", 4, active: false),
                Protection("movie", 5, versionId: 51),
            });

        var leaving = await Load(handler);

        Assert.Equal(new[] { Key32(1), Key32(2), Key32(3), Key32(4), Key32(5) }, leaving!.Select(l => l.ItemId).OrderBy(id => id));
    }

    [Fact]
    public async Task ItemsAreSoonestFirstAndOnlyThisServers()
    {
        var handler = Server(new[]
        {
            Entry(1, "movie", 1, deleteAt: "2027-01-05T00:00:00Z"),
            Entry(2, "movie", 2, deleteAt: "2026-12-20T00:00:00Z"),
            Entry(3, "movie", 3, service: "emby"),
            Entry(4, "movie", 4, itemId: "not-an-id"),
            Entry(5, "movie", 5, candidateId: null, deleteAt: "2027-02-01T00:00:00Z"),
        });

        var leaving = await Load(handler);

        Assert.Equal(new[] { Key32(2), Key32(1), Key32(5) }, leaving!.Select(l => l.ItemId));
        Assert.Equal(new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), leaving![0].LeavingAtUtc);
        Assert.Equal(DateTimeKind.Utc, leaving[0].LeavingAtUtc.Kind);
        Assert.True(leaving[0].CanKeep);
        Assert.False(leaving[2].CanKeep);
    }

    [Fact]
    public async Task JellyfinIdsAreReadInEitherSpellingAndEmbyItemsByTheServersOwnNumber()
    {
        var jellyfin = await Load(Server(new[] { Entry(1, "movie", 1, itemId: Id(1).ToString("D").ToUpperInvariant()) }));
        Assert.Equal(Key32(1), Assert.Single(jellyfin!).ItemId);

        var handler = Server(new[]
        {
            Entry(1, "movie", 1, service: "emby", itemId: "4711"),
            Entry(2, "movie", 2, service: "emby", itemId: "7f3a000000000000000000000000000a"),
            Entry(3, "movie", 3, service: "emby", itemId: "0"),
            Entry(4, "movie", 4, service: "emby", itemId: "-4"),
            Entry(5, "movie", 5, itemId: "99"),
        });

        var leaving = await Feed(handler, "emby").LoadAsync(Settings(), CancellationToken.None);

        Assert.Equal("4711", Assert.Single(leaving!).ItemId);
    }

    [Fact]
    public async Task AnItemWithOneScheduleThatCannotBeKeptCannotBeKept()
    {
        var handler = Server(new[]
        {
            Entry(1, "movie", 1, versionId: 10, deleteAt: "2027-01-05T00:00:00Z"),
            Entry(1, "movie", 1, versionId: 11, candidateId: null, deleteAt: "2026-12-20T00:00:00Z"),
        });

        var item = Assert.Single((await Load(handler))!);

        Assert.False(item.CanKeep);
        Assert.Equal(2, item.Targets.Count);
        Assert.Equal(new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), item.LeavingAtUtc);
    }

    [Fact]
    public async Task AnUnreachableServerAnswersWithNothingAndIsNotAskedAgainAtOnce()
    {
        var now = Now;
        var failures = new List<string>();
        var handler = new FakeReclaimerr(_ => throw new HttpRequestException("connection refused"));
        var feed = new ReclaimerrFeed(() => new HttpClient(handler), "jellyfin", failures.Add, () => now);

        Assert.Null(await feed.LoadAsync(Settings(), CancellationToken.None));
        Assert.Null(await feed.LoadAsync(Settings(), CancellationToken.None));
        Assert.Single(handler.Requests);
        Assert.DoesNotContain(Key, Assert.Single(failures));

        now += ReclaimerrFeed.CacheTime;
        Assert.Null(await feed.LoadAsync(Settings(), CancellationToken.None));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ProtectionsThatCannotBeReadEmptyTheFeed()
    {
        var handler = new FakeReclaimerr(request => request.RequestUri!.AbsolutePath == "/api/v1/protections"
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : Page(new[] { Entry(1, "movie", 1) }));

        Assert.Null(await Load(handler));
    }

    [Fact]
    public async Task ARedirectIsAFailureAndTheHandlerFollowsNone()
    {
        var handler = new FakeReclaimerr(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://elsewhere.test/");
            return response;
        });

        Assert.Null(await Load(handler));
        Assert.Single(handler.Requests);
        using var real = ReclaimerrClient.CreateHandler();
        Assert.False(real.AllowAutoRedirect);
    }

    [Fact]
    public async Task AnOversizedAnswerIsDropped()
    {
        var handler = new FakeReclaimerr(_ => Json("{\"items\":[],\"padding\":\"" + new string('x', ReclaimerrClient.MaxResponseBytes) + "\"}"));

        Assert.Null(await Load(handler));
    }

    [Fact]
    public async Task PaginationStopsAtTheBound()
    {
        var handler = new FakeReclaimerr(_ => Json("{\"items\":[{}],\"total_pages\":1000000}"));

        Assert.Empty((await Load(handler))!);
        Assert.Equal(ReclaimerrClient.MaxPages, handler.Requests.Count);
        Assert.Equal(BaseUrl + "/api/v1/leaving-soon?page=1&per_page=200", handler.Requests[0].Url);
        Assert.Contains("page=2&", handler.Requests[1].Url);
    }

    [Fact]
    public async Task KeepProtectsForTheConfiguredDaysAndDropsTheCache()
    {
        var protections = new List<object>();
        var handler = Server(new[] { Entry(1, "series", 7, seasonId: 70) }, protections, onPost: _ =>
        {
            protections.Add(Protection("series", 7, seasonId: 70));
            return Json("{\"protection\":{},\"created\":true}");
        });
        var feed = Feed(handler);
        var item = Assert.Single((await feed.LoadAsync(Settings(), CancellationToken.None))!);

        var (outcome, until) = await feed.KeepAsync(Settings(), item.ItemId, true, "Kept in Moonfin by sam", CancellationToken.None);

        Assert.Equal(ReclaimerrKeepOutcome.Kept, outcome);
        Assert.Equal(Now.AddDays(30), until);
        var post = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal(BaseUrl + "/api/v1/protections", post.Url);
        Assert.Equal("Bearer " + Key, post.Authorization);
        using var body = JsonDocument.Parse(post.Body!);
        var root = body.RootElement;
        Assert.Equal(new[] { "expires_at", "media_id", "media_type", "reason", "season_id" }, Names(root));
        Assert.Equal("series", root.GetProperty("media_type").GetString());
        Assert.Equal(7, root.GetProperty("media_id").GetInt32());
        Assert.Equal(70, root.GetProperty("season_id").GetInt32());
        Assert.Equal("Kept in Moonfin by sam", root.GetProperty("reason").GetString());
        Assert.Equal("2027-01-10T12:00:00Z", root.GetProperty("expires_at").GetString());
        Assert.Empty((await feed.LoadAsync(Settings(), CancellationToken.None))!);
    }

    [Fact]
    public async Task AMovieVersionIsSentOnlyForAMovie()
    {
        var handler = new FakeReclaimerr(_ => new HttpResponseMessage(HttpStatusCode.Created));
        var client = Client(handler);

        await client.ProtectAsync(new ReclaimerrTarget("movie", 1, 10, 20, 30), Now, "x", CancellationToken.None);
        await client.ProtectAsync(new ReclaimerrTarget("series", 2, 10, 20, 30), Now, "x", CancellationToken.None);

        using var movie = JsonDocument.Parse(handler.Requests[0].Body!);
        using var series = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal(new[] { "expires_at", "media_id", "media_type", "movie_version_id", "reason" }, Names(movie.RootElement));
        Assert.Equal(new[] { "episode_id", "expires_at", "media_id", "media_type", "reason", "season_id" }, Names(series.RootElement));
    }

    [Fact]
    public async Task AFailedKeepIsSentOnceAndStillDropsTheCache()
    {
        var handler = Server(new[] { Entry(1, "movie", 1) }, onPost: _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var feed = Feed(handler);
        var item = Assert.Single((await feed.LoadAsync(Settings(), CancellationToken.None))!);

        var error = await Assert.ThrowsAsync<ReclaimerrException>(() => feed.KeepAsync(Settings(), item.ItemId, true, "x", CancellationToken.None));

        Assert.Equal(500, error.StatusCode);
        Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        var afterKeep = handler.Requests.Count;
        await feed.LoadAsync(Settings(), CancellationToken.None);
        Assert.True(handler.Requests.Count > afterKeep);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("delete_request")]
    [InlineData("Candidate")]
    [InlineData("something_new")]
    [InlineData((string?)null)]
    public async Task OnlyACleanupCandidateCanBeKept(string? source)
    {
        var handler = Server(new[] { Entry(1, "movie", 1, candidateId: 1, source: source) });
        var feed = Feed(handler);
        var item = Assert.Single((await feed.LoadAsync(Settings(), CancellationToken.None))!);

        var (outcome, until) = await feed.KeepAsync(Settings(), item.ItemId, true, "x", CancellationToken.None);

        Assert.False(item.CanKeep);
        Assert.Equal(ReclaimerrKeepOutcome.NotAllowed, outcome);
        Assert.Null(until);
        Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task KeepReadsTheFeedAgainBeforeDeciding()
    {
        var entries = new List<object> { Entry(1, "movie", 1) };
        var handler = Server(entries);
        var feed = Feed(handler);
        var item = Assert.Single((await feed.LoadAsync(Settings(), CancellationToken.None))!);
        Assert.True(item.CanKeep);

        // An admin schedules the title while the cached feed still calls it a candidate.
        entries[0] = Entry(1, "movie", 1, source: "manual");
        var (outcome, _) = await feed.KeepAsync(Settings(), item.ItemId, true, "x", CancellationToken.None);

        Assert.Equal(ReclaimerrKeepOutcome.NotAllowed, outcome);
        Assert.DoesNotContain(handler.Requests, request => request.Method == HttpMethod.Post);
    }

    [Theory]
    [InlineData("movie")]
    [InlineData("series")]
    public async Task ADeleteRequestNamesTheServersItemAndTheUsersMediaAccount(string mediaType)
    {
        var handler = new FakeReclaimerr(_ => new HttpResponseMessage(HttpStatusCode.Created));

        await Client(handler).RequestDeleteAsync(mediaType, Key32(3), "jellyfin", Id(9), "  Seen it  ", CancellationToken.None);

        var post = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(BaseUrl + "/api/v1/delete-requests", post.Url);
        Assert.Equal("Bearer " + Key, post.Authorization);
        using var body = JsonDocument.Parse(post.Body!);
        var root = body.RootElement;

        // No tmdb_id, imdb_id or tvdb_id: two titles can share one, and the wrong one would go.
        Assert.Equal(new[] { "media_type", "reason", "requester", "source_item_id" }, Names(root));
        Assert.Equal(mediaType, root.GetProperty("media_type").GetString());
        Assert.Equal(Key32(3), root.GetProperty("source_item_id").GetString());
        Assert.Equal("Seen it", root.GetProperty("reason").GetString());
        var requester = root.GetProperty("requester");
        Assert.Equal(new[] { "source_service", "source_user_id" }, Names(requester));
        Assert.Equal("jellyfin", requester.GetProperty("source_service").GetString());
        Assert.Equal(Id(9).ToString("N"), requester.GetProperty("source_user_id").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task ADeleteRequestWithoutAReasonSendsNone(string? reason)
    {
        var handler = new FakeReclaimerr(_ => new HttpResponseMessage(HttpStatusCode.Created));

        await Client(handler).RequestDeleteAsync("movie", Key32(3), "jellyfin", Id(9), reason, CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.False(body.RootElement.TryGetProperty("reason", out _));
    }

    [Fact]
    public async Task TheWaitingRequestsAreReadByTitleAndUserInEitherSpellingOfAnId()
    {
        var handler = Server(Array.Empty<object>(), pending: new[]
        {
            PendingRequest(Id(3).ToString("N"), Id(9).ToString("D")),
            PendingRequest(Id(4).ToString("D"), Id(9).ToString("N")),
            PendingRequest(Id(5).ToString("N"), Id(8).ToString("N")),
            PendingRequest(Id(6).ToString("N"), Id(9).ToString("N"), service: "emby"),
            PendingRequest("4711", Id(9).ToString("N"), service: "emby"),
        });

        var jellyfin = await Client(handler).GetPendingDeleteRequestsAsync("jellyfin", CancellationToken.None);
        var emby = await Client(handler).GetPendingDeleteRequestsAsync("emby", CancellationToken.None);

        Assert.Equal(new[] { Key32(3) + "/" + Key32(9), Key32(4) + "/" + Key32(9), Key32(5) + "/" + Key32(8) }, Pairs(jellyfin));
        Assert.Equal(new[] { "4711/" + Key32(9) }, Pairs(emby));
        Assert.All(handler.Requests, request => Assert.StartsWith(BaseUrl + "/api/v1/delete-requests?status=pending&", request.Url));
    }

    [Fact]
    public async Task ATokenThatMayNotReadRequestsMakesTheReadFailInsteadOfAnswerNone()
    {
        var handler = new FakeReclaimerr(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var failure = await Assert.ThrowsAsync<ReclaimerrException>(
            () => Client(handler).GetPendingDeleteRequestsAsync("jellyfin", CancellationToken.None));

        Assert.Equal(403, failure.StatusCode);
    }

    private static IEnumerable<string> Pairs(IEnumerable<(string ItemId, Guid UserId)> pending) =>
        pending.Select(p => p.ItemId + "/" + p.UserId.ToString("N")).OrderBy(p => p, StringComparer.Ordinal);

    internal static object PendingRequest(string itemId, string userId, string service = "jellyfin") => new
    {
        status = "pending",
        media_server_items = new[] { new { source_service = service, source_item_id = itemId } },
        requested_by_media_identities = new[] { new { source_service = service, source_user_id = userId } },
    };

    internal static ReclaimerrSettings Settings(bool keepAdminsOnly = false, bool allowDeleteRequests = false) =>
        ReclaimerrSettings.From(true, BaseUrl, Key, 30, keepAdminsOnly, allowDeleteRequests)!;

    /// <summary>
    /// Reclaimerr with these entries, protections and pending requests, answering every write
    /// with <paramref name="onPost"/> or 201. The lists are read on every request.
    /// </summary>
    internal static FakeReclaimerr Server(
        IEnumerable<object> entries,
        IEnumerable<object>? protections = null,
        IEnumerable<object>? pending = null,
        Func<HttpRequestMessage, HttpResponseMessage>? onPost = null) =>
        new(request => request.Method == HttpMethod.Post
            ? onPost?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.Created)
            : Page(request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/protections" => protections ?? Array.Empty<object>(),
                "/api/v1/delete-requests" => pending ?? Array.Empty<object>(),
                _ => entries,
            }));

    internal static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    internal static string Key32(int n) => Id(n).ToString("N");

    internal static object Entry(
        int item,
        string mediaType,
        int mediaId,
        int? versionId = null,
        int? seasonId = null,
        int? episodeId = null,
        int? candidateId = 1,
        string deleteAt = "2027-01-01T00:00:00Z",
        string service = "jellyfin",
        string? itemId = null,
        string? source = "candidate") => new
        {
            source,
            candidate_id = candidateId,
            media_type = mediaType,
            media_id = mediaId,
            movie_version_id = versionId,
            season_id = seasonId,
            episode_id = episodeId,
            delete_at = deleteAt,
            media_server_items = new[] { new { source_service = service, source_item_id = itemId ?? Key32(item) } },
        };

    internal static object Protection(string mediaType, int mediaId, int? versionId = null, int? seasonId = null, int? episodeId = null, bool active = true) => new
    {
        media_type = mediaType,
        media_id = mediaId,
        movie_version_id = versionId,
        season_id = seasonId,
        episode_id = episodeId,
        active,
    };

    /// <summary>The property names of a JSON object, sorted.</summary>
    internal static string[] Names(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    internal static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static ReclaimerrClient Client(FakeReclaimerr handler) => new(new HttpClient(handler), Settings());

    private static ReclaimerrFeed Feed(FakeReclaimerr handler, string service = "jellyfin") =>
        new(() => new HttpClient(handler), service, utcNow: () => Now);

    private static Task<IReadOnlyList<ReclaimerrLeaving>?> Load(FakeReclaimerr handler) =>
        Feed(handler).LoadAsync(Settings(), CancellationToken.None);

    private static HttpResponseMessage Page(IEnumerable<object> items) =>
        Json(JsonSerializer.Serialize(new { items = items.ToArray(), total_pages = 1 }));

    internal sealed record Sent(HttpMethod Method, string Url, string? Authorization, string? Body);

    internal sealed class FakeReclaimerr : HttpMessageHandler
    {
        public FakeReclaimerr(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            Respond = respond;
        }

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; }

        public List<Sent> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Sent(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), body));
            return Respond(request);
        }
    }
}
