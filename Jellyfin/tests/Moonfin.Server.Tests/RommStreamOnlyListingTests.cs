using System.Net;
using System.Text;
using System.Text.Json;
using MediaBrowser.Model.Entities;
using Moonfin.Games;
using Moonfin.Romm;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// A platform RomM streams but Moonfin has no core for only plays as a stream. Released clients
/// and users whose link can't stream would get a game they can't start, so it is listed only for
/// a client that says it plays streams and a user whose link can.
/// </summary>
public sealed class RommStreamOnlyListingTests : IDisposable
{
    private const string LibraryId = "8f3e04c1bc361191c16f63a5c8f9c190";
    private static readonly RommSettings Settings = RommSettings.From("http://romm.test:8080", "rmm_admin", LibraryId)!;
    private static readonly Guid Linked = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid NoGrant = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Unlinked = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid NoRommGrant = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly string _accounts = Path.Combine(Path.GetTempPath(), $"moonfin-romm-accounts-{Guid.NewGuid():N}");
    private readonly GamesService _service;

    public RommStreamOnlyListingTests()
    {
        Directory.CreateDirectory(_accounts);
        WriteLink(Linked, "roms.read", "roms.user.write");
        WriteLink(NoGrant, "roms.read");
        WriteLink(NoRommGrant, "roms.read", "roms.user.write");
        _service = new GamesService(LibraryManager(), romm: new RommSource(
            () => Settings,
            () => new HttpClient(new VisibleIds()),
            GameSystemCoreResolver.RommRules,
            (_, _) => Task.FromResult(Snapshot()),
            _accounts));
    }

    public void Dispose() => Directory.Delete(_accounts, recursive: true);

    [Fact]
    public void AClientThatCanStreamSeesStreamOnlyGamesForALinkThatCanStream()
    {
        Assert.Equal(new[] { "PS3", "SNES" }, _service.GetSystems(LibraryId, Linked, canStream: true).Select(s => s.Id));
        Assert.Equal(new[] { "Demon's Souls", "Super Mario World" }, _service.GetGames(LibraryId, null, Linked, canStream: true).Select(g => g.Title));
        Assert.Equal(2, _service.GetRecentGames(LibraryId, Linked, byRelease: false, limit: 10, canStream: true).Count);
    }

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111", false)]
    [InlineData("22222222-2222-2222-2222-222222222222", true)]
    [InlineData("33333333-3333-3333-3333-333333333333", true)]
    [InlineData("44444444-4444-4444-4444-444444444444", true)]
    public void StreamOnlyGamesStayHiddenUnlessBothTheClientAndTheLinkCanStream(string user, bool canStream)
    {
        var userId = Guid.Parse(user);

        Assert.Equal(new[] { "SNES" }, _service.GetSystems(LibraryId, userId, canStream).Select(s => s.Id));
        Assert.Equal(new[] { "Super Mario World" }, _service.GetGames(LibraryId, null, userId, canStream).Select(g => g.Title));
        Assert.Empty(_service.GetGames(LibraryId, "PS3", userId, canStream));
        Assert.Equal("Super Mario World", Assert.Single(_service.GetRecentGames(LibraryId, userId, byRelease: false, limit: 10, canStream)).Title);
    }

    [Fact]
    public async Task AStreamOnlyGameIsNotFoundForAClientThatCantStream()
    {
        var demonsSouls = RommSource.GameId(Snapshot().Games.Single(g => g.Id == 40));

        Assert.Null(await _service.GetGameAsync(LibraryId, demonsSouls, Linked, CancellationToken.None));
        Assert.Null(await _service.GetGameAsync(LibraryId, demonsSouls, Unlinked, CancellationToken.None, canStream: true));
    }

    [Fact]
    public void TheServersOwnListingsKeepStreamOnlyGames()
    {
        Assert.Equal(new[] { "PS3", "SNES" }, _service.GetSystems(LibraryId).Select(s => s.Id));
        Assert.Equal(2, _service.GetGames(LibraryId, null).Count);
    }

    private void WriteLink(Guid userId, params string[] scopes) =>
        File.WriteAllText(
            Path.Combine(_accounts, userId.ToString("N") + ".json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["baseUrl"] = Settings.BaseUrl,
                ["token"] = "rmm_user_" + userId.ToString("N")[..4],
                ["username"] = "player",
                ["scopes"] = scopes,
            }));

    // The listing comes through the override. A RomM that shares one inventory across users
    // asks only which ids each user may see; this one lets every user see every game. Streaming
    // is on for every token but the one whose RomM user lacks the streaming grant.
    private sealed class VisibleIds : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path switch
            {
                "/api/heartbeat" => """{ "SYSTEM": { "VERSION": "5.4.1" } }""",
                "/api/streaming/config" => request.Headers.Authorization?.Parameter == "rmm_user_4444"
                    ? """{ "enabled": false, "emulator_labels": {}, "containers": [] }"""
                    : """
                        { "enabled": true, "emulator_labels": {},
                          "containers": [ { "platform": "ps3", "emulator": "rpcs3", "label": "RPCS3", "host": "/s1" } ] }
                        """,
                _ when request.RequestUri.Query.Contains("with_rom_id_index=true", StringComparison.Ordinal) =>
                    """{ "items": [], "rom_id_index": [12, 40] }""",
                _ => throw new InvalidOperationException("Unexpected RomM call: " + request.RequestUri),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static FakeLibraryManager LibraryManager() => new(new List<VirtualFolderInfo>
    {
        new()
        {
            Name = "Retro Games",
            ItemId = LibraryId,
            Locations = new[] { Path.Combine(Path.GetTempPath(), $"moonfin-romm-{Guid.NewGuid():N}") },
        },
    });

    private static RommSnapshot Snapshot()
    {
        var snes = new RommPlatform { Id = 10, SystemId = "SNES", Name = "Super Nintendo Entertainment System", Slug = "snes", Core = "snes" };
        var ps3 = new RommPlatform { Id = 30, SystemId = "PS3", Name = "PlayStation 3", Slug = "ps3", Core = string.Empty };
        var mario = new RommGame
        {
            Id = 12,
            PlatformId = 10,
            Title = "Super Mario World",
            Rom = new RommFile { Id = 15, FileName = "Super Mario World (USA).sfc", SizeBytes = 524288 },
            ServedName = "Super Mario World (USA).sfc",
            ServedSizeBytes = 524288,
        };
        var demonsSouls = new RommGame
        {
            Id = 40,
            PlatformId = 30,
            Title = "Demon's Souls",
            Rom = new RommFile { Id = 41, FileName = "Demon's Souls.iso", SizeBytes = 1024 },
            ServedName = "Demon's Souls.iso",
            ServedSizeBytes = 1024,
        };
        return new RommSnapshot(new[] { snes, ps3 }, new[] { mario, demonsSouls }, DateTime.UtcNow);
    }
}
