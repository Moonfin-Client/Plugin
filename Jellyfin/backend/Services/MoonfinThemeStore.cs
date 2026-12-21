using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Moonfin.Server.Models;
using Moonfin.Themes;

namespace Moonfin.Server.Services;

/// <summary>
/// Stores uploaded custom theme JSON files and maintains plugin metadata index entries.
/// </summary>
public sealed class MoonfinThemeStore
{
    private static readonly SemaphoreSlim ThemeWriteLock = new(1, 1);

    private readonly string _themesPath;
    private readonly MoonfinThemeValidator _validator;
    private readonly ILogger<MoonfinThemeStore> _logger;

    public MoonfinThemeStore(MoonfinThemeValidator validator, ILogger<MoonfinThemeStore> logger)
        : this(validator, logger, Path.Combine(MoonfinPlugin.ResolveDataFolderPath(), "themes"))
    {
    }

    internal MoonfinThemeStore(MoonfinThemeValidator validator, ILogger<MoonfinThemeStore> logger, string themesPath)
    {
        _validator = validator;
        _logger = logger;
        _themesPath = Path.GetFullPath(themesPath);

        EnsureDirectory();
    }

    /// <summary>
    /// List all uploaded theme payloads for client sync consumption. With asVersion1 each theme
    /// comes as the version 1 copy that 3.1 apps read.
    /// </summary>
    public async Task<IReadOnlyList<JsonElement>> ListThemesAsync(bool asVersion1 = false)
    {
        EnsureDirectory();

        var result = new List<JsonElement>();
        var index = GetIndexEntries();

        if (index.Count == 0)
        {
            foreach (var path in Directory.EnumerateFiles(_themesPath, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!MoonfinThemeValidator.IsValidThemeId(id) || MoonfinThemeValidator.IsReservedThemeId(id))
                {
                    continue;
                }

                var theme = await ReadThemeFileAsync(path, id, asVersion1).ConfigureAwait(false);
                if (theme.HasValue)
                {
                    result.Add(theme.Value);
                }
            }

            return result;
        }

        foreach (var item in index.OrderBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            // An upload from before an id was reserved stays listed for admins to delete, but apps never get it.
            if (MoonfinThemeValidator.IsReservedThemeId(item.Id))
            {
                continue;
            }

            var path = ResolveThemePath(item);
            var theme = await ReadThemeFileAsync(path, item.Id, asVersion1).ConfigureAwait(false);
            if (theme.HasValue)
            {
                result.Add(theme.Value);
                continue;
            }

            _logger.LogWarning("Theme file missing for indexed theme {ThemeId}: {ThemePath}", item.Id, path);
        }

        return result;
    }

    /// <summary>
    /// Get one uploaded theme payload by ID, as its version 1 copy when asVersion1 is set.
    /// </summary>
    public async Task<JsonElement?> GetThemeAsync(string themeId, bool asVersion1 = false)
    {
        EnsureDirectory();

        var normalizedId = NormalizeThemeId(themeId);
        if (!MoonfinThemeValidator.IsValidThemeId(normalizedId) || MoonfinThemeValidator.IsReservedThemeId(normalizedId))
        {
            return null;
        }

        return await ReadThemeFileAsync(FindThemePath(normalizedId), normalizedId, asVersion1).ConfigureAwait(false);
    }

    /// <summary>
    /// Get an uploaded theme's stored file unchanged, for the admin page. Unlike GetThemeAsync it
    /// also finds an upload under a since-reserved id, so an admin can save it before deleting it.
    /// </summary>
    public async Task<string?> GetStoredThemeTextAsync(string themeId)
    {
        EnsureDirectory();

        var normalizedId = NormalizeThemeId(themeId);
        if (!MoonfinThemeValidator.IsValidThemeId(normalizedId))
        {
            return null;
        }

        var theme = await ReadStoredThemeAsync(FindThemePath(normalizedId), normalizedId).ConfigureAwait(false);
        return theme?.Text;
    }

    /// <summary>
    /// Get uploaded themes metadata index for admin UI.
    /// </summary>
    public IReadOnlyList<UploadedThemeEntry> GetThemeIndex()
    {
        var entries = GetIndexEntries();
        return entries
            .OrderBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .Select(CloneEntry)
            .ToList();
    }

    /// <summary>
    /// Save or replace an uploaded theme.
    /// </summary>
    internal async Task<(UploadedThemeEntry? Entry, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)> SaveThemeAsync(ThemeUpload themePayload, Guid? uploadedByUserId)
    {
        var rawJson = themePayload.Text;
        var utf8Bytes = Encoding.UTF8.GetBytes(rawJson);
        if (utf8Bytes.Length > ThemeUpload.MaxBytes)
        {
            return (null, [ThemeUpload.TooLargeError], []);
        }

        var validation = _validator.Validate(themePayload.Root);
        if (!validation.IsValid)
        {
            return (null, validation.Errors, []);
        }

        var checksum = Convert.ToHexString(SHA256.HashData(utf8Bytes)).ToLowerInvariant();
        var fileName = validation.ThemeId + ".json";
        var targetPath = Path.Combine(_themesPath, fileName);
        var uploadTime = DateTimeOffset.UtcNow;

        EnsureDirectory();

        await ThemeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await AtomicFile.WriteAllTextAsync(targetPath, rawJson).ConfigureAwait(false);

            var config = MoonfinPlugin.Instance?.Configuration;
            if (config == null)
            {
                return (new UploadedThemeEntry
                {
                    Id = validation.ThemeId,
                    DisplayName = XmlText.Sanitize(validation.DisplayName),
                    FileName = fileName,
                    SizeBytes = utf8Bytes.Length,
                    UploadedAtUtc = uploadTime,
                    UploadedByUserId = uploadedByUserId?.ToString(),
                    ChecksumSha256 = checksum
                }, Array.Empty<string>(), validation.Warnings);
            }

            config.UploadedThemes ??= new List<UploadedThemeEntry>();

            var existing = config.UploadedThemes.FirstOrDefault(entry =>
                string.Equals(entry.Id, validation.ThemeId, StringComparison.OrdinalIgnoreCase));

            if (existing == null)
            {
                existing = new UploadedThemeEntry();
                config.UploadedThemes.Add(existing);
            }

            existing.Id = validation.ThemeId;
            existing.DisplayName = XmlText.Sanitize(validation.DisplayName);
            existing.FileName = fileName;
            existing.SizeBytes = utf8Bytes.Length;
            existing.UploadedAtUtc = uploadTime;
            existing.UploadedByUserId = uploadedByUserId?.ToString();
            existing.ChecksumSha256 = checksum;

            PersistPluginConfiguration(config);

            return (CloneEntry(existing), Array.Empty<string>(), validation.Warnings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save theme {ThemeId}", validation.ThemeId);
            return (null, ["Failed to save theme file."], []);
        }
        finally
        {
            ThemeWriteLock.Release();
        }
    }

    /// <summary>
    /// Delete an uploaded theme by ID.
    /// </summary>
    public async Task<bool> DeleteThemeAsync(string themeId)
    {
        // Reserved ids stay deletable, so an admin can remove an upload from before they were reserved.
        var normalizedId = NormalizeThemeId(themeId);
        if (!MoonfinThemeValidator.IsValidThemeId(normalizedId))
        {
            return false;
        }

        EnsureDirectory();

        await ThemeWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var config = MoonfinPlugin.Instance?.Configuration;
            UploadedThemeEntry? match = null;

            if (config?.UploadedThemes != null)
            {
                match = config.UploadedThemes.FirstOrDefault(entry =>
                    string.Equals(entry.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
            }

            var path = match != null ? ResolveThemePath(match) : ThemeFilePath(normalizedId + ".json");
            var removedAny = false;

            if (path != null && File.Exists(path))
            {
                File.Delete(path);
                AtomicFile.DeleteWithSidecars(path);
                removedAny = true;
            }

            if (match != null && config?.UploadedThemes != null)
            {
                removedAny = config.UploadedThemes.Remove(match) || removedAny;
                PersistPluginConfiguration(config);
            }

            return removedAny;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete theme {ThemeId}", normalizedId);
            return false;
        }
        finally
        {
            ThemeWriteLock.Release();
        }
    }

    // With an index, only indexed themes exist. Without one, a theme is the file named after its id.
    private string? FindThemePath(string normalizedId)
    {
        var index = GetIndexEntries();
        if (index.Count == 0)
        {
            return ThemeFilePath(normalizedId + ".json");
        }

        var entry = index.FirstOrDefault(item => string.Equals(item.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
        return entry != null ? ResolveThemePath(entry) : null;
    }

    private async Task<JsonElement?> ReadThemeFileAsync(string? path, string expectedId, bool asVersion1)
    {
        var theme = await ReadStoredThemeAsync(path, expectedId).ConfigureAwait(false);
        if (theme == null)
        {
            return null;
        }

        if (!asVersion1)
        {
            return theme.Root;
        }

        using var doc = JsonDocument.Parse(ToVersion1(theme.Root.GetRawText()));
        return doc.RootElement.Clone();
    }

    // A file placed by hand can hold any id, so one whose id doesn't match its name or index entry
    // is never served. Otherwise it could shadow another theme.
    private async Task<ThemeUpload?> ReadStoredThemeAsync(string? path, string expectedId)
    {
        if (path == null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var theme = new ThemeUpload(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path).ConfigureAwait(false)));
            if (theme.HasId(expectedId))
            {
                return theme;
            }

            _logger.LogWarning("Skipped theme file {ThemePath}, since its id isn't {ThemeId}", path, expectedId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse theme JSON at {ThemePath}", path);
            return null;
        }
    }

    /// <summary>
    /// The version 1 copy SCHEMA.md describes. Every key stays, so 3.1 apps keep the colors and
    /// skip what they don't know.
    /// </summary>
    internal static string ToVersion1(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject theme)
        {
            return json;
        }

        theme["schemaVersion"] = 1;
        var navSurface = theme["navSurface"] is JsonValue value && value.TryGetValue<string>(out var surface) ? surface : null;
        if (navSurface is "transparent" or "glass" && !theme.ContainsKey("transparentNavbarSurface"))
        {
            theme["transparentNavbarSurface"] = true;
        }

        return theme.ToJsonString();
    }

    private static UploadedThemeEntry CloneEntry(UploadedThemeEntry source)
    {
        return new UploadedThemeEntry
        {
            Id = source.Id,
            DisplayName = source.DisplayName,
            FileName = source.FileName,
            SizeBytes = source.SizeBytes,
            UploadedAtUtc = source.UploadedAtUtc,
            UploadedByUserId = source.UploadedByUserId,
            ChecksumSha256 = source.ChecksumSha256
        };
    }

    private static void PersistPluginConfiguration(PluginConfiguration config)
    {
        var plugin = MoonfinPlugin.Instance;
        if (plugin == null)
        {
            return;
        }

        // Jellyfin plugin APIs differ by version; try known methods via reflection.
        var pluginType = plugin.GetType();

        var updateConfig = pluginType
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(method =>
                string.Equals(method.Name, "UpdateConfiguration", StringComparison.Ordinal)
                && method.GetParameters().Length == 1);
        if (updateConfig != null)
        {
            updateConfig.Invoke(plugin, new object?[] { config });
            return;
        }

        var saveConfig = pluginType
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(method =>
                string.Equals(method.Name, "SaveConfiguration", StringComparison.Ordinal)
                && method.GetParameters().Length == 0);
        if (saveConfig != null)
        {
            saveConfig.Invoke(plugin, null);
        }
    }

    private string? ResolveThemePath(UploadedThemeEntry entry)
    {
        var fileName = string.IsNullOrWhiteSpace(entry.FileName)
            ? entry.Id + ".json"
            : entry.FileName;
        return ThemeFilePath(fileName);
    }

    /// <summary>
    /// The full path of a file directly inside the themes folder, or null when the name would
    /// resolve anywhere else.
    /// </summary>
    private string? ThemeFilePath(string fileName)
    {
        var path = Path.GetFullPath(Path.Combine(_themesPath, fileName));
        var folder = Path.GetDirectoryName(path);
        return string.Equals(folder, Path.TrimEndingDirectorySeparator(_themesPath), StringComparison.Ordinal) ? path : null;
    }

    private List<UploadedThemeEntry> GetIndexEntries()
    {
        var entries = MoonfinPlugin.Instance?.Configuration?.UploadedThemes;
        if (entries == null)
        {
            return new List<UploadedThemeEntry>();
        }

        return entries;
    }

    private void EnsureDirectory()
    {
        if (!Directory.Exists(_themesPath))
        {
            Directory.CreateDirectory(_themesPath);
        }
    }

    private static string NormalizeThemeId(string raw)
    {
        return (raw ?? string.Empty).Trim().ToLowerInvariant();
    }
}
