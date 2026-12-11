using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Moonfin.Romm;

/// <summary>
/// Keeps the last good RomM snapshot on disk, so a restart serves the library immediately
/// instead of listing every game against RomM again. Files are keyed by the RomM settings and
/// a schema version; a corrupt, old or mismatched file is ignored and the next refresh replaces
/// it, and a save deletes the files older settings left. A cache is an optimization: a failed
/// read or write never fails a load.
/// </summary>
public sealed class RommSnapshotStore
{
    private const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;

    private RommSnapshotStore(string path) => _path = path;

    /// <summary>The store belonging to one RomM address and token under the plugin's cache folder.</summary>
    public static RommSnapshotStore ForSettings(string folder, string signature) =>
        new RommSnapshotStore(System.IO.Path.Combine(
            folder,
            $"romm-snapshot-{SchemaVersion}-{Hash(signature)}.json.gz"));

    /// <summary>The file this store reads and writes; exposed for diagnostics and tests.</summary>
    public string Path => _path;

    /// <summary>Whether a cache file is present, without reading it.</summary>
    public bool Exists => File.Exists(_path);

    /// <summary>The cache file's size in bytes, or null when it isn't there.</summary>
    public long? SizeBytes
    {
        get
        {
            try
            {
                var file = new FileInfo(_path);
                return file.Exists ? file.Length : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>The last saved snapshot, or null when there is none, it is old, or it can't be read.</summary>
    public RommSnapshot? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            using var file = File.OpenRead(_path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            var saved = JsonSerializer.Deserialize<SnapshotFile>(gzip, JsonOptions);
            if (saved == null || saved.Version != SchemaVersion ||
                saved.Platforms == null || saved.Games == null)
            {
                return null;
            }

            return saved.ToSnapshot();
        }
        catch (Exception)
        {
            // A half-written or foreign file is a cache miss, not a reason to fail startup.
            return null;
        }
    }

    /// <summary>Writes the snapshot for the next startup. Throws on I/O failure; the caller may ignore it.</summary>
    public void Save(RommSnapshot snapshot)
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = _path + ".tmp";
        using (var file = File.Create(temporary))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        {
            JsonSerializer.Serialize(gzip, SnapshotFile.From(snapshot), JsonOptions);
        }

        // Swapped in one step: an interrupted save leaves the old cache, never none.
        if (File.Exists(_path))
        {
            File.Replace(temporary, _path, null);
        }
        else
        {
            File.Move(temporary, _path);
        }

        DeleteOthers(directory);
    }

    /// <summary>
    /// Deletes the caches other settings or schema versions left in the folder: one RomM inventory
    /// is cached at a time, and a token change would otherwise leave its ~30 MB behind for good.
    /// </summary>
    private void DeleteOthers(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        foreach (var stale in Directory.EnumerateFiles(directory, "romm-snapshot-*.json.gz"))
        {
            if (string.Equals(stale, _path, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(stale);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // In use or not ours to delete: the next save tries again.
            }
        }
    }

    private static string Hash(string signature)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(signature));
        return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
    }

    private sealed class SnapshotFile
    {
        public int Version { get; set; } = SchemaVersion;

        public DateTime LoadedUtc { get; set; }

        public List<PlatformFile>? Platforms { get; set; } = new List<PlatformFile>();

        public List<GameFile>? Games { get; set; } = new List<GameFile>();

        public static SnapshotFile From(RommSnapshot snapshot) => new SnapshotFile
        {
            Version = SchemaVersion,
            LoadedUtc = snapshot.LoadedUtc,
            Platforms = snapshot.Platforms.Select(PlatformFile.From).ToList(),
            Games = snapshot.Games.Select(GameFile.From).ToList(),
        };

        public RommSnapshot ToSnapshot() => new RommSnapshot(
            Platforms!.Select(platform => platform.ToPlatform()).ToList(),
            Games!.Select(game => game.ToGame()).ToList(),
            LoadedUtc);
    }

    private sealed class PlatformFile
    {
        public int Id { get; set; }

        public string SystemId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Slug { get; set; } = string.Empty;

        public string Core { get; set; } = string.Empty;

        public List<FileFile>? Firmware { get; set; } = new List<FileFile>();

        public static PlatformFile From(RommPlatform platform) => new PlatformFile
        {
            Id = platform.Id,
            SystemId = platform.SystemId,
            Name = platform.Name,
            Slug = platform.Slug,
            Core = platform.Core,
            Firmware = platform.Firmware.Select(FileFile.From).ToList(),
        };

        public RommPlatform ToPlatform()
        {
            var platform = new RommPlatform
            {
                Id = Id,
                SystemId = SystemId,
                Name = Name,
                Slug = Slug,
                Core = Core,
            };
            if (Firmware != null)
            {
                platform.Firmware.AddRange(Firmware.Select(file => file.ToFile()));
            }

            return platform;
        }
    }

    private sealed class GameFile
    {
        public int Id { get; set; }

        public int PlatformId { get; set; }

        public string Title { get; set; } = string.Empty;

        public FileFile? Rom { get; set; }

        public string ServedName { get; set; } = string.Empty;

        public long ServedSizeBytes { get; set; }

        public bool UnpackArchive { get; set; }

        public bool RepackArchive { get; set; }

        public List<int>? FileIds { get; set; } = new List<int>();

        public string? CoverPath { get; set; }

        public string? ScreenshotPath { get; set; }

        public string UpdatedAt { get; set; } = string.Empty;

        public string? CreatedAt { get; set; }

        public string? Summary { get; set; }

        public string? Genre { get; set; }

        public string? Developer { get; set; }

        public string? Publisher { get; set; }

        public string? Franchise { get; set; }

        public string? Region { get; set; }

        public int? Year { get; set; }

        public int? Players { get; set; }

        public double? Rating { get; set; }

        public static GameFile From(RommGame game) => new GameFile
        {
            Id = game.Id,
            PlatformId = game.PlatformId,
            Title = game.Title,
            Rom = FileFile.From(game.Rom),
            ServedName = game.ServedName,
            ServedSizeBytes = game.ServedSizeBytes,
            UnpackArchive = game.UnpackArchive,
            RepackArchive = game.RepackArchive,
            FileIds = game.FileIds.ToList(),
            CoverPath = game.CoverPath,
            ScreenshotPath = game.ScreenshotPath,
            UpdatedAt = game.UpdatedAt,
            CreatedAt = game.CreatedAt,
            Summary = game.Summary,
            Genre = game.Genre,
            Developer = game.Developer,
            Publisher = game.Publisher,
            Franchise = game.Franchise,
            Region = game.Region,
            Year = game.Year,
            Players = game.Players,
            Rating = game.Rating,
        };

        public RommGame ToGame()
        {
            var game = new RommGame
            {
                Id = Id,
                PlatformId = PlatformId,
                Title = Title,
                Rom = Rom?.ToFile() ?? new RommFile(),
                ServedName = ServedName,
                ServedSizeBytes = ServedSizeBytes,
                UnpackArchive = UnpackArchive,
                RepackArchive = RepackArchive,
                CoverPath = CoverPath,
                ScreenshotPath = ScreenshotPath,
                UpdatedAt = UpdatedAt,
                CreatedAt = CreatedAt,
                Summary = Summary,
                Genre = Genre,
                Developer = Developer,
                Publisher = Publisher,
                Franchise = Franchise,
                Region = Region,
                Year = Year,
                Players = Players,
                Rating = Rating,
            };
            if (FileIds != null)
            {
                game.FileIds.AddRange(FileIds);
            }

            return game;
        }
    }

    private sealed class FileFile
    {
        public int Id { get; set; }

        public string FileName { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public static FileFile From(RommFile file) => new FileFile
        {
            Id = file.Id,
            FileName = file.FileName,
            SizeBytes = file.SizeBytes,
        };

        public RommFile ToFile() => new RommFile
        {
            Id = Id,
            FileName = FileName,
            SizeBytes = SizeBytes,
        };
    }
}
