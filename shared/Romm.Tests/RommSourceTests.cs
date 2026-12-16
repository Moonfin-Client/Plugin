using System.Net;
using System.Text;
using System.Text.Json;
using Moonfin.Romm;
using Xunit;

namespace Moonfin.Romm.Tests;

public class RommSourceTests
{
    private const string LibraryId = "8f3e04c1bc361191c16f63a5c8f9c190";

    [Fact]
    public void OwnsItsLibraryWhicheverWayTheIdIsWritten()
    {
        var source = Source();

        Assert.True(source.Owns(LibraryId));
        Assert.True(source.Owns("8F3E04C1-BC36-1191-C16F-63A5C8F9C190"));
        Assert.False(source.Owns("9bdd941d4d8f6619d69450f8e6a90bbf"));
        Assert.False(source.Owns(null));
    }

    [Theory]
    [InlineData("http://romm.test:8080", "rmm_abc", "", false)]
    [InlineData("http://romm.test:8080", "", LibraryId, false)]
    [InlineData("http://romm.test:8080", "rmm abc", LibraryId, false)]
    [InlineData("not a url", "rmm_abc", LibraryId, false)]
    [InlineData("http://romm.test:8080", " rmm_abc ", LibraryId, true)]
    public void ASettingThatIsMissingOrUnusableLeavesRommOff(string url, string token, string libraryId, bool on) =>
        Assert.Equal(on, RommSettings.From(url, token, libraryId) != null);

    [Fact]
    public void FindsGamesAndFirmwareByTheirOwnPrefixes()
    {
        var source = Source();

        Assert.Equal(12, source.FindGame("romm-12")?.Id);
        Assert.Equal(3, source.FindFirmware("romm-fw-3")?.Id);
        Assert.Null(source.FindGame("romm-fw-3"));
        Assert.Null(source.FindFirmware("romm-12"));
        Assert.Null(source.FindGame("romm-+12"));
        Assert.Null(source.FindGame("romm-99"));
    }

    [Fact]
    public void ANewTokenStartsAFreshInventory()
    {
        var token = "rmm_one";
        var loadedWith = new List<string>();
        var source = new RommSource(
            () => RommSettings.From("http://romm.test:8080", token, LibraryId),
            () => throw new InvalidOperationException("The test loads through the override."),
            RommTestRules.Rules,
            (settings, _) =>
            {
                loadedWith.Add(settings.Token);
                return Task.FromResult(Snapshot());
            });

        source.Snapshot();
        token = "rmm_two";
        source.Snapshot();

        Assert.Equal(new[] { "rmm_one", "rmm_two" }, loadedWith);
    }

    [Fact]
    public async Task ALinkedUsersLibraryKeepsStreamingPlatforms()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"romm-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var user = Guid.Parse("11111111-2222-3333-4444-555555555555");
        try
        {
            File.WriteAllText(
                Path.Combine(folder, user.ToString("N") + ".json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["baseUrl"] = "http://romm.test:8080",
                    ["token"] = "rmm_user",
                    ["username"] = "test",
                }));
            var romm = new FakeRomm();
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_admin", LibraryId),
                () => new HttpClient(romm),
                RommTestRules.Rules,
                accountsFolder: folder);

            var snapshot = source.ForUser(user).Snapshot();

            Assert.NotNull(snapshot);
            // The platform has no core, so only the deployment's streaming config keeps it.
            Assert.Contains(snapshot!.Platforms, platform => platform.Slug == "ps3" && platform.Core.Length == 0);
            Assert.Contains(snapshot.Games, game => game.Id == 13);
            // The config is the admin's; the games are the user's own view.
            Assert.Contains(romm.Calls, call => call.Path == "/api/streaming/config" && call.Token == "rmm_admin");
            Assert.Contains(romm.Calls, call => call.Path == "/api/roms" && call.Token == "rmm_user");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private sealed class FakeRomm : HttpMessageHandler
    {
        public List<(string Path, string? Token)> Calls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add((path, request.Headers.Authorization?.Parameter));
            var body = path switch
            {
                "/api/heartbeat" => """{ "SYSTEM": { "VERSION": "5.4.1" } }""",
                "/api/streaming/config" => """
                    { "enabled": true, "emulator_labels": {},
                      "containers": [ { "platform": "ps3", "emulator": "rpcs3", "label": "RPCS3", "host": "/s1" } ] }
                    """,
                "/api/platforms" => """
                    [ { "id": 8, "slug": "snes", "fs_slug": "snes", "display_name": "SNES", "firmware": [] },
                      { "id": 9, "slug": "ps3", "fs_slug": "ps3", "display_name": "PlayStation 3", "firmware": [] } ]
                    """,
                "/api/roms" => """
                    { "items": [
                        { "id": 12, "platform_id": 8, "name": "Mario", "files": [ { "id": 1, "file_name": "mario.sfc", "file_size_bytes": 10, "category": "game" } ] },
                        { "id": 13, "platform_id": 9, "name": "MGS4", "files": [ { "id": 2, "file_name": "mgs4.iso", "file_size_bytes": 10, "category": "game" } ] } ],
                      "total": 2 }
                    """,
                _ => "{}",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static RommSource Source() => new(
        () => RommSettings.From("http://romm.test:8080", "rmm_abc", LibraryId),
        () => throw new InvalidOperationException("The test loads through the override."),
        RommTestRules.Rules,
        (_, _) => Task.FromResult(Snapshot()));

    private static RommSnapshot Snapshot()
    {
        var platform = new RommPlatform { Id = 8, SystemId = "PlayStation", Name = "PlayStation", Core = "psx" };
        platform.Firmware.Add(new RommFile { Id = 3, FileName = "scph5501.bin", SizeBytes = 524288 });
        var game = new RommGame { Id = 12, PlatformId = 8, Title = "Game", Rom = new RommFile { Id = 15, FileName = "game.chd" } };
        return new RommSnapshot(new[] { platform }, new[] { game }, DateTime.UtcNow);
    }
}
