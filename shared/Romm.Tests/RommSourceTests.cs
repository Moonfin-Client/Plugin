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
    public void ALinkedUsersLibraryReusesTheAdminSnapshotAndItsVisibility()
    {
        var user = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var folder = LinkUser(user);
        try
        {
            var romm = new FakeRomm();
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_admin", LibraryId),
                () => new HttpClient(romm),
                RommTestRules.Rules,
                accountsFolder: folder);

            var snapshot = source.ForUser(user).Snapshot();

            Assert.NotNull(snapshot);
            // The user's visibility index keeps only rom 13, so the SNES platform and rom 12 go.
            var platform = Assert.Single(snapshot!.Platforms);
            Assert.Equal("ps3", platform.Slug);
            // The platform has no core, so only the deployment's streaming config keeps it.
            Assert.Equal(string.Empty, platform.Core);
            var game = Assert.Single(snapshot.Games);
            Assert.Equal(13, game.Id);

            // The full listing is the admin's; the user's token only fetched the id index.
            Assert.Contains(romm.Calls, call =>
                call.Path == "/api/roms" && call.Token == "rmm_admin" && call.Query.Contains("with_files=true"));
            Assert.Contains(romm.Calls, call =>
                call.Path == "/api/roms" && call.Token == "rmm_user" && call.Query.Contains("with_rom_id_index=true"));
            Assert.DoesNotContain(romm.Calls, call =>
                call.Path == "/api/roms" && call.Token == "rmm_user" && call.Query.Contains("with_files=true"));
            Assert.Contains(romm.Calls, call =>
                call.Path == "/api/streaming/config" && call.Token == "rmm_admin");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void TwoLinkedUsersShareOneAdminListing()
    {
        var user = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var other = Guid.Parse("66666666-7777-8888-9999-000000000000");
        var folder = LinkUser(user);
        File.WriteAllText(
            Path.Combine(folder, other.ToString("N") + ".json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["baseUrl"] = "http://romm.test:8080",
                ["token"] = "rmm_other",
                ["username"] = "other",
            }));
        try
        {
            var romm = new FakeRomm();
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_admin", LibraryId),
                () => new HttpClient(romm),
                RommTestRules.Rules,
                accountsFolder: folder);

            Assert.NotNull(source.ForUser(user).Snapshot());
            Assert.NotNull(source.ForUser(other).Snapshot());

            // A full listing per linked user would be minutes of RomM traffic each on a big library.
            Assert.Single(romm.Calls, call => call.Path == "/api/roms" && call.Query.Contains("with_files=true"));
            Assert.Contains(romm.Calls, call =>
                call.Path == "/api/roms" && call.Token == "rmm_other" && call.Query.Contains("with_rom_id_index=true"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AnEmptyVisibilityIndexLeavesTheUsersLibraryEmpty()
    {
        var user = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var folder = LinkUser(user);
        try
        {
            var romm = new FakeRomm(index: Array.Empty<int>());
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_admin", LibraryId),
                () => new HttpClient(romm),
                RommTestRules.Rules,
                accountsFolder: folder);

            var snapshot = source.ForUser(user).Snapshot();

            Assert.NotNull(snapshot);
            Assert.Empty(snapshot!.Platforms);
            Assert.Empty(snapshot.Games);
            Assert.DoesNotContain(romm.Calls, call =>
                call.Path == "/api/roms" && call.Token == "rmm_user" && call.Query.Contains("with_files=true"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AnOlderRommWithoutTheIndexFallsBackToTheUsersOwnListing()
    {
        var user = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var folder = LinkUser(user);
        try
        {
            var romm = new FakeRomm(sendIndex: false);
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_admin", LibraryId),
                () => new HttpClient(romm),
                RommTestRules.Rules,
                accountsFolder: folder);

            var snapshot = source.ForUser(user).Snapshot();

            Assert.NotNull(snapshot);
            Assert.Equal(2, snapshot!.Games.Count);
            Assert.Contains(romm.Calls, call =>
                call.Path == "/api/roms" && call.Token == "rmm_user" && call.Query.Contains("with_files=true"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string LinkUser(Guid user)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"romm-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, user.ToString("N") + ".json"),
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["baseUrl"] = "http://romm.test:8080",
                ["token"] = "rmm_user",
                ["username"] = "test",
            }));
        return folder;
    }

    private sealed class FakeRomm : HttpMessageHandler
    {
        private readonly int[] _index;
        private readonly bool _sendIndex;

        public FakeRomm(int[]? index = null, bool sendIndex = true)
        {
            _index = index ?? new[] { 13 };
            _sendIndex = sendIndex;
        }

        public List<(string Path, string Query, string? Token)> Calls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            Calls.Add((path, query, request.Headers.Authorization?.Parameter));
            var indexJson = string.Join(",", _index);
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
                "/api/roms" => query.Contains("with_rom_id_index=true")
                    ? (_sendIndex
                        ? "{ \"items\": [], \"total\": " + _index.Length + ", \"rom_id_index\": [" + indexJson + "] }"
                        : """{ "items": [], "total": 0 }""")
                    : """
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

    [Fact]
    public void ACachedSnapshotServesBeforeTheListing()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"romm-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            RommSnapshotStore
                .ForSettings(folder, "http://romm.test:8080\nrmm_abc")
                .Save(Snapshot());
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_abc", LibraryId),
                () => throw new InvalidOperationException("The test serves from the cache."),
                RommTestRules.Rules,
                loadOverride: (_, _) => throw new InvalidOperationException("The cache should answer first."),
                snapshotFolder: folder);

            var snapshot = source.Snapshot();

            Assert.NotNull(snapshot);
            Assert.Equal(12, snapshot!.Games.Single().Id);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ALinkedUserGetsTheCachedLibraryRightAfterARestart()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"romm-cache-{Guid.NewGuid():N}");
        var accounts = Path.Combine(Path.GetTempPath(), $"romm-accounts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(accounts);
        try
        {
            var user = Guid.NewGuid();
            File.WriteAllText(
                Path.Combine(accounts, user.ToString("N") + ".json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["baseUrl"] = "http://romm.test:8080",
                    ["token"] = "rmm_user",
                    ["username"] = "player",
                }));
            // Large enough that reading it back takes a moment, as a real library's cache does.
            RommSnapshotStore
                .ForSettings(folder, "http://romm.test:8080\nrmm_abc")
                .Save(LargeSnapshot(60000));
            var listing = new TaskCompletionSource<RommSnapshot>();
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_abc", LibraryId),
                () => new HttpClient(new VisibleIndex(1, 2, 3)),
                RommTestRules.Rules,
                (_, _) => listing.Task,
                accountsFolder: accounts,
                snapshotFolder: folder);

            // The admin listing never finishes: only the cache can answer.
            var snapshot = source.ForUser(user).Snapshot();

            Assert.NotNull(snapshot);
            Assert.Equal(new[] { 1, 2, 3 }, snapshot!.Games.Select(game => game.Id).OrderBy(id => id));
        }
        finally
        {
            Directory.Delete(folder, true);
            Directory.Delete(accounts, true);
        }
    }

    [Fact]
    public async Task TheFirstListingAfterARestoreIsAnnouncedEvenWhenNothingChanged()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"romm-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            RommSnapshotStore
                .ForSettings(folder, "http://romm.test:8080\nrmm_abc")
                .Save(Aged(Snapshot()));
            var listing = new TaskCompletionSource<RommSnapshot>();
            var source = new RommSource(
                () => RommSettings.From("http://romm.test:8080", "rmm_abc", LibraryId),
                () => throw new InvalidOperationException("The test loads through the override."),
                RommTestRules.Rules,
                (_, _) => listing.Task,
                snapshotFolder: folder);
            var changed = new TaskCompletionSource();
            source.Changed += () => changed.TrySetResult();

            // Served from disk, which announces nothing.
            Assert.NotNull(source.Snapshot());
            listing.SetResult(Snapshot());

            // The listing matches the cache, yet listeners such as artwork reconciliation, which
            // skipped RomM while the cache was still being read, have to hear it is there.
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // A cache from before a restart: older than the refresh age, so serving it starts a listing.
    private static RommSnapshot Aged(RommSnapshot snapshot) =>
        new(snapshot.Platforms, snapshot.Games, DateTime.UtcNow.AddHours(-1));

    private static RommSnapshot LargeSnapshot(int count)
    {
        var platform = new RommPlatform { Id = 8, SystemId = "PlayStation", Name = "PlayStation", Core = "psx" };
        var games = Enumerable.Range(1, count)
            .Select(id => new RommGame { Id = id, PlatformId = 8, Title = "Game " + id, UpdatedAt = "2026-12-01", Rom = new RommFile { Id = id + 1000000, FileName = "game.chd" } })
            .ToList();
        return new RommSnapshot(new[] { platform }, games, DateTime.UtcNow.AddHours(-1));
    }

    // Answers a linked user's visible-id lookup.
    private sealed class VisibleIndex : HttpMessageHandler
    {
        private readonly int[] _ids;

        public VisibleIndex(params int[] ids) => _ids = ids;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    request.RequestUri!.AbsolutePath == "/api/roms"
                        ? JsonSerializer.Serialize(new { items = Array.Empty<object>(), rom_id_index = _ids, total = 0 })
                        : "{}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            });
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
