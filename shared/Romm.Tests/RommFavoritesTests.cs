using System.Net;
using System.Text;
using System.Text.Json;
using Moonfin.Romm;
using Xunit;

namespace Moonfin.Romm.Tests;

/// <summary>
/// Reads a user's RomM favorites, which RomM keeps as membership in the user's Favorites
/// collection. The fake answers the one filtered rom listing the plugin asks for.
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

        public bool NoIndex { get; set; }

        public bool BrokenPage { get; set; }

        public int Calls { get; private set; }

        public string LastQuery { get; private set; } = string.Empty;

        public string? LastAuthorization { get; private set; }

        /// <summary>The token RomM's device flow hands out when the user approves a new link.</summary>
        public string LinkToken { get; set; } = "rmm_other";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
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
            LastAuthorization = request.Headers.Authorization?.ToString();
            if (Fail)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            var body = !NoIndex
                ? """{ "items": [], "total": 3, "rom_id_index": [3, 1, 2] }"""
                : LastQuery.Contains("with_rom_id_index=true")
                    ? """{ "items": [{ "id": 7 }] }"""
                    : BrokenPage
                        ? """[]"""
                        : """{ "items": [{ "id": 7 }, { "id": 8 }] }""";
            return Json(body);
        }

        private static Task<HttpResponseMessage> Json(string body) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }
}
