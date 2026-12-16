using System.IO.Compression;
using System.Text;
using Moonfin.Romm;
using Xunit;

namespace Moonfin.Romm.Tests;

public class RommSnapshotStoreTests
{
    [Fact]
    public void RoundTripsASnapshot()
    {
        var folder = TempFolder();
        try
        {
            var store = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_abc");
            var platform = new RommPlatform
            {
                Id = 8,
                SystemId = "SNES",
                Name = "Super Nintendo",
                Slug = "snes",
                Core = "snes9x",
            };
            platform.Firmware.Add(new RommFile { Id = 3, FileName = "bios.bin", SizeBytes = 10 });
            var game = new RommGame
            {
                Id = 12,
                PlatformId = 8,
                Title = "Mario",
                Rom = new RommFile { Id = 15, FileName = "mario.sfc", SizeBytes = 20 },
                ServedName = "mario.sfc",
                ServedSizeBytes = 20,
                UnpackArchive = true,
                FileIds = { 15, 16 },
                CoverPath = "/assets/cover.png",
                ScreenshotPath = "/assets/shot.png",
                UpdatedAt = "2026-01-01",
                CreatedAt = "2025-01-01",
                Summary = "It's a me",
                Genre = "Platform",
                Developer = "Nintendo",
                Publisher = "Nintendo",
                Franchise = "Mario",
                Region = "USA",
                Year = 1990,
                Players = 2,
                Rating = 4.5,
            };
            var snapshot = new RommSnapshot(
                new[] { platform },
                new[] { game },
                new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));

            store.Save(snapshot);
            var loaded = store.Load();

            Assert.True(store.SizeBytes > 0);
            Assert.NotNull(loaded);
            Assert.Equal(snapshot.LoadedUtc, loaded!.LoadedUtc);
            var loadedPlatform = Assert.Single(loaded.Platforms);
            Assert.Equal("Super Nintendo", loadedPlatform.Name);
            var firmware = Assert.Single(loadedPlatform.Firmware);
            Assert.Equal("bios.bin", firmware.FileName);
            var loadedGame = Assert.Single(loaded.Games);
            Assert.Equal("Mario", loadedGame.Title);
            Assert.Equal("mario.sfc", loadedGame.Rom.FileName);
            Assert.Equal(new[] { 15, 16 }, loadedGame.FileIds);
            Assert.Equal(4.5, loadedGame.Rating);
            Assert.Equal("2026-01-01", loadedGame.UpdatedAt);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AFileThatIsNotASnapshotIsACacheMiss()
    {
        var folder = TempFolder();
        try
        {
            var store = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_abc");
            Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
            File.WriteAllText(store.Path, "not a gzip snapshot");

            Assert.Null(store.Load());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AnOlderSchemaIsACacheMiss()
    {
        var folder = TempFolder();
        try
        {
            var store = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_abc");
            Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
            using (var file = File.Create(store.Path))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            {
                var json = Encoding.UTF8.GetBytes("""{ "Version": 0, "Platforms": [], "Games": [] }""");
                gzip.Write(json, 0, json.Length);
            }

            Assert.Null(store.Load());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ASecondSaveReplacesTheFirst()
    {
        var folder = TempFolder();
        try
        {
            var store = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_abc");
            var platform = new RommPlatform { Id = 8, SystemId = "SNES", Name = "SNES", Slug = "snes", Core = "snes" };
            store.Save(new RommSnapshot(new[] { platform }, new[] { new RommGame { Id = 1, PlatformId = 8, Title = "Old" } }, DateTime.UtcNow));
            store.Save(new RommSnapshot(new[] { platform }, new[] { new RommGame { Id = 2, PlatformId = 8, Title = "New" } }, DateTime.UtcNow));

            Assert.Equal("New", Assert.Single(store.Load()!.Games).Title);
            Assert.False(File.Exists(store.Path + ".tmp"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void DifferentSettingsUseDifferentFiles()
    {
        var folder = TempFolder();
        try
        {
            var one = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_one");
            var two = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_two");

            Assert.NotEqual(one.Path, two.Path);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ASaveDeletesTheCachesOlderSettingsLeft()
    {
        var folder = TempFolder();
        try
        {
            var old = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_old");
            old.Save(Snapshot());
            var unrelated = Path.Combine(folder, "something-else.json.gz");
            File.WriteAllText(unrelated, "keep");

            var current = RommSnapshotStore.ForSettings(folder, "http://romm.test:8080\nrmm_new");
            current.Save(Snapshot());

            Assert.False(old.Exists);
            Assert.True(current.Exists);
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static RommSnapshot Snapshot() => new RommSnapshot(
        new[] { new RommPlatform { Id = 1, SystemId = "SNES", Name = "SNES", Core = "snes" } },
        new[] { new RommGame { Id = 2, PlatformId = 1, Rom = new RommFile { Id = 3 } } },
        DateTime.UtcNow);

    private static string TempFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"romm-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
