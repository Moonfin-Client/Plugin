using System.Net;
using System.Text;
using System.Text.Json;
using Moonfin.Romm;
using Xunit;

namespace Moonfin.Romm.Tests;

/// <summary>
/// Reads and edits a user's RomM favorites, which RomM keeps as membership in the user's
/// Favorites collection. The fake answers the filtered rom listing and the collection calls the
/// plugin makes.
/// </summary>
public sealed class RommFavoritesTests : IDisposable
{
    private const string BaseUrl = "http://romm.test:8080";
    private const string LibraryId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private static readonly Guid User = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"romm-favorites-{Guid.NewGuid():N}");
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
    public async Task ReadsTheUsersFavoriteIds()
    {
        Link();

        var ids = await Favorites().IdsAsync(User, CancellationToken.None);

        Assert.Equal(new[] { 1, 2, 3 }, ids.OrderBy(id => id));
        Assert.Contains("favorite=true", _romm.LastQuery);
        Assert.Contains("with_rom_id_index=true", _romm.LastQuery);
        Assert.Equal("Bearer rmm_user", _romm.LastAuthorization);
    }

    [Fact]
    public async Task KeepsTheListForThirtySeconds()
    {
        Link();
        var favorites = Favorites();

        await favorites.IdsAsync(User, CancellationToken.None);
        _now = _now.AddSeconds(20);
        await favorites.IdsAsync(User, CancellationToken.None);
        Assert.Equal(1, _romm.Calls);

        _now = _now.AddSeconds(11);
        await favorites.IdsAsync(User, CancellationToken.None);
        Assert.Equal(2, _romm.Calls);
    }

    [Fact]
    public async Task RelinkingToAnotherAccountReadsItsFavoritesAtOnce()
    {
        // Reported on #445: unlink, then link the same user to another RomM account inside the
        // 30-second window, and the games page must not keep showing the first account's list.
        Link();
        var source = Source();
        var favorites = new RommFavorites(source, () => _now);
        await favorites.IdsAsync(User, CancellationToken.None);
        Assert.Equal("Bearer rmm_user", _romm.LastAuthorization);

        source.Accounts!.Unlink(User);
        await source.Accounts.StartLinkAsync(User, CancellationToken.None);
        Assert.True((await source.Accounts.StatusAsync(User, CancellationToken.None)).Linked);
        _now = _now.AddSeconds(5);
        await favorites.IdsAsync(User, CancellationToken.None);

        Assert.Equal(2, _romm.Calls);
        Assert.Equal("Bearer rmm_other", _romm.LastAuthorization);
    }

    [Fact]
    public async Task ReadsNothingWithoutALink()
    {
        var favorites = Favorites();

        Assert.False(favorites.IsSupported(User));
        Assert.Empty(await favorites.IdsAsync(User, CancellationToken.None));
        Assert.Equal(0, _romm.Calls);
    }

    [Fact]
    public async Task ReadsNothingWhileRommIsDownAndTriesAgainLater()
    {
        Link();
        var favorites = Favorites();
        _romm.Fail = true;

        Assert.Empty(await favorites.IdsAsync(User, CancellationToken.None));
        Assert.Equal(1, _romm.Calls);

        // A failure is not cached: the next look asks RomM again.
        _romm.Fail = false;
        Assert.Equal(new[] { 1, 2, 3 }, (await favorites.IdsAsync(User, CancellationToken.None)).OrderBy(id => id));
        Assert.Equal(2, _romm.Calls);
    }

    [Fact]
    public async Task AddsAFavoriteToTheFavoritesCollection()
    {
        Link();

        await Favorites().SetAsync(User, 4, true, CancellationToken.None);

        Assert.Contains(4, _romm.FavoriteIds);
        Assert.Equal("POST", _romm.LastMethod);
        Assert.Equal("/api/collections/1/roms", _romm.LastPath);
    }

    [Fact]
    public async Task RemovesAFavorite()
    {
        Link();

        await Favorites().SetAsync(User, 3, false, CancellationToken.None);

        Assert.DoesNotContain(3, _romm.FavoriteIds);
        Assert.Equal("DELETE", _romm.LastMethod);
        Assert.Equal("/api/collections/1/roms", _romm.LastPath);
    }

    [Fact]
    public async Task CreatesTheFavoritesCollectionOnTheFirstFavorite()
    {
        Link();
        _romm.HasFavoriteCollection = false;

        await Favorites().SetAsync(User, 4, true, CancellationToken.None);

        Assert.True(_romm.Created);
        Assert.Contains(4, _romm.FavoriteIds);
    }

    [Fact]
    public async Task ForgetsTheCachedListAfterAChange()
    {
        Link();
        var favorites = Favorites();
        await favorites.IdsAsync(User, CancellationToken.None);

        await favorites.SetAsync(User, 4, true, CancellationToken.None);

        Assert.Equal(new[] { 1, 2, 3, 4 }, (await favorites.IdsAsync(User, CancellationToken.None)).OrderBy(id => id));
        Assert.Equal(4, _romm.Calls);
    }

    [Fact]
    public async Task MapsAForbiddenWriteToNeedsRelink()
    {
        Link();
        _romm.Forbidden = true;

        var refused = await Assert.ThrowsAsync<RommFavoriteException>(
            () => Favorites().SetAsync(User, 4, true, CancellationToken.None));

        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("needsRelink", refused.Error);
    }

    [Fact]
    public async Task MapsARejectedTokenToNeedsRelink()
    {
        Link();
        _romm.Unauthorized = true;

        var refused = await Assert.ThrowsAsync<RommFavoriteException>(
            () => Favorites().SetAsync(User, 4, true, CancellationToken.None));

        Assert.Equal(403, refused.StatusCode);
        Assert.Equal("needsRelink", refused.Error);
    }

    [Fact]
    public async Task MapsARefusedWriteToRejectedNotUnreachable()
    {
        Link();
        // The collection went between the list and the write: RomM is up and says so.
        _romm.WriteStatus = HttpStatusCode.NotFound;

        var refused = await Assert.ThrowsAsync<RommFavoriteException>(
            () => Favorites().SetAsync(User, 4, true, CancellationToken.None));

        Assert.Equal(409, refused.StatusCode);
        Assert.Equal("rejected", refused.Error);
    }

    [Fact]
    public async Task MapsAnOutageToUnreachable()
    {
        Link();
        _romm.FailWrites = true;

        var refused = await Assert.ThrowsAsync<RommFavoriteException>(
            () => Favorites().SetAsync(User, 4, true, CancellationToken.None));

        Assert.Equal(502, refused.StatusCode);
        Assert.Equal("unreachable", refused.Error);
    }

    [Fact]
    public async Task ForgetsTheCachedListAfterAFailedChange()
    {
        Link();
        var favorites = Favorites();
        await favorites.IdsAsync(User, CancellationToken.None);
        _romm.FailWrites = true;

        await Assert.ThrowsAsync<RommFavoriteException>(
            () => favorites.SetAsync(User, 4, true, CancellationToken.None));

        // RomM may have applied it, so the next read asks again instead of trusting the cache.
        var calls = _romm.Calls;
        await favorites.IdsAsync(User, CancellationToken.None);
        Assert.Equal(calls + 1, _romm.Calls);
    }

    [Fact]
    public async Task MapsAMissingLinkToNotLinked()
    {
        var refused = await Assert.ThrowsAsync<RommFavoriteException>(
            () => Favorites().SetAsync(User, 4, true, CancellationToken.None));

        Assert.Equal(409, refused.StatusCode);
        Assert.Equal("notLinked", refused.Error);
    }

    [Fact]
    public async Task ChangingTheReturnedSetLeavesTheCachedListAlone()
    {
        Link();
        var favorites = Favorites();

        (await favorites.IdsAsync(User, CancellationToken.None)).Clear();

        Assert.Equal(new[] { 1, 2, 3 }, (await favorites.IdsAsync(User, CancellationToken.None)).OrderBy(id => id));
        Assert.Equal(1, _romm.Calls);
    }

    [Fact]
    public async Task PagesTheIdsWhenRommHasNoIndex()
    {
        Link();
        _romm.NoIndex = true;

        var ids = await Favorites().IdsAsync(User, CancellationToken.None);

        Assert.Equal(new[] { 7, 8 }, ids.OrderBy(id => id));
    }

    [Fact]
    public async Task ABrokenPageReadsAsNoneAndIsNotCached()
    {
        Link();
        _romm.NoIndex = true;
        _romm.BrokenPage = true;
        var favorites = Favorites();

        Assert.Empty(await favorites.IdsAsync(User, CancellationToken.None));

        _romm.BrokenPage = false;
        Assert.Equal(new[] { 7, 8 }, (await favorites.IdsAsync(User, CancellationToken.None)).OrderBy(id => id));
    }

    private RommFavorites Favorites() => new RommFavorites(Source(), () => _now);

    private RommSource Source() =>
        new RommSource(
            () => RommSettings.From(BaseUrl, "rmm_admin", LibraryId),
            () => new HttpClient(_romm),
            RommTestRules.Rules,
            accountsFolder: _folder);

    private void Link()
    {
        Directory.CreateDirectory(_folder);
        var account = new Dictionary<string, object?>
        {
            ["baseUrl"] = BaseUrl,
            ["token"] = "rmm_user",
            ["username"] = "test",
        };
        File.WriteAllText(Path.Combine(_folder, User.ToString("N") + ".json"), JsonSerializer.Serialize(account));
    }

    private sealed class FakeRomm : HttpMessageHandler
    {
        public bool Fail { get; set; }

        public bool Forbidden { get; set; }

        public bool HasFavoriteCollection { get; set; } = true;

        public bool Created { get; private set; }

        public List<int> FavoriteIds { get; } = new() { 3, 1, 2 };

        public bool Unauthorized { get; set; }

        public bool FailWrites { get; set; }

        public HttpStatusCode? WriteStatus { get; set; }

        public bool NoIndex { get; set; }

        public bool BrokenPage { get; set; }

        public int Calls { get; private set; }

        public string LastQuery { get; private set; } = string.Empty;

        public string LastPath { get; private set; } = string.Empty;

        public string LastMethod { get; private set; } = string.Empty;

        public string? LastAuthorization { get; private set; }

        /// <summary>The token RomM's device flow hands out when the user approves a new link.</summary>
        public string LinkToken { get; set; } = "rmm_other";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // RomM's device flow, so a test can link again; it isn't a favorites read.
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/auth/device/init":
                    return Json("""{ "device_code": "dev", "user_code": "ABCD1234", "verification_path": "/pair/device", "verification_path_complete": "/pair/device?code=ABCD1234", "expires_in": 600, "interval": 5 }""");
                case "/api/auth/device/token":
                    return Json($$"""{ "access_token": "{{LinkToken}}", "device_id": "d1", "scopes": ["roms.read"] }""");
                case "/api/users/me":
                    return Json("""{ "username": "other" }""");
            }

            Calls++;
            LastQuery = request.RequestUri!.Query;
            LastPath = request.RequestUri.AbsolutePath;
            LastMethod = request.Method.Method;
            LastAuthorization = request.Headers.Authorization?.ToString();
            if (Fail)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            if (LastPath == "/api/roms")
            {
                if (!NoIndex)
                {
                    return Json($$"""{ "items": [], "total": {{FavoriteIds.Count}}, "rom_id_index": [{{string.Join(",", FavoriteIds)}}] }""");
                }

                return Json(LastQuery.Contains("with_rom_id_index=true")
                    ? """{ "items": [{ "id": 7 }] }"""
                    : BrokenPage
                        ? "[]"
                        : """{ "items": [{ "id": 7 }, { "id": 8 }] }""");
            }

            if (LastPath == "/api/collections")
            {
                if (request.Method == HttpMethod.Post)
                {
                    Created = true;
                    HasFavoriteCollection = true;
                    return Json(CollectionJson());
                }

                // An ordinary collection comes first, so a write that took the first collection would
                // land in the wrong one.
                const string ordinary = """{ "id": 9, "name": "Mine", "is_favorite": false, "rom_ids": [5] }""";
                return Json(HasFavoriteCollection ? "[" + ordinary + "," + CollectionJson() + "]" : "[" + ordinary + "]");
            }

            if (LastPath == "/api/collections/1/roms")
            {
                if (Forbidden)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
                }

                if (Unauthorized)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }

                if (FailWrites)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                }

                if (WriteStatus is { } status)
                {
                    return new HttpResponseMessage(status);
                }

                var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                using var document = JsonDocument.Parse(body);
                var ids = document.RootElement.GetProperty("rom_ids").EnumerateArray().Select(value => value.GetInt32()).ToList();
                if (request.Method == HttpMethod.Post)
                {
                    foreach (var id in ids.Where(id => !FavoriteIds.Contains(id)))
                    {
                        FavoriteIds.Add(id);
                    }
                }
                else
                {
                    foreach (var id in ids)
                    {
                        FavoriteIds.Remove(id);
                    }
                }

                return Json(CollectionJson());
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private string CollectionJson() =>
            $$"""{ "id": 1, "name": "Favorites", "is_favorite": true, "rom_ids": [{{string.Join(",", FavoriteIds)}}] }""";

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
