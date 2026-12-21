using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Models;
using MediaBrowser.Model.Logging;
using Moonfin.Themes;

namespace Emby.Plugins.Moonfin.Services
{
    public sealed class MoonfinThemeStore
    {
        private static readonly SemaphoreSlim ThemeWriteLock = new SemaphoreSlim(1, 1);

        private readonly string _themesPath;
        private readonly MoonfinThemeValidator _validator;
        private readonly ILogger _logger;

        public MoonfinThemeStore(MoonfinThemeValidator validator, ILogger logger, string? themesPath = null)
        {
            _validator = validator;
            _logger = logger;

            var root = Plugin.Instance?.DataFolderPath
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Emby-Server", "programdata", "plugins", "Moonfin");
            _themesPath = Path.GetFullPath(themesPath ?? Path.Combine(root, "themes"));
            EnsureDirectory();
        }

        /// <summary>Every uploaded theme, as the version 1 copies 3.1 apps read when asVersion1 is set.</summary>
        public async Task<IReadOnlyList<JsonElement>> ListThemesAsync(bool asVersion1 = false)
        {
            EnsureDirectory();
            var result = new List<JsonElement>();
            var index = GetIndexEntries();

            if (index.Count == 0)
            {
                foreach (var path in Directory.EnumerateFiles(_themesPath, "*.json", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var id = Path.GetFileNameWithoutExtension(path);
                    if (!MoonfinThemeValidator.IsValidThemeId(id) || MoonfinThemeValidator.IsReservedThemeId(id)) continue;

                    var theme = await ReadThemeFileAsync(path, id, asVersion1).ConfigureAwait(false);
                    if (theme.HasValue) result.Add(theme.Value);
                }
                return result;
            }

            foreach (var item in index.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                // An upload from before an id was reserved stays listed for admins to delete, but apps never get it.
                if (MoonfinThemeValidator.IsReservedThemeId(item.Id)) continue;

                var path = ResolveThemePath(item);
                var theme = await ReadThemeFileAsync(path, item.Id, asVersion1).ConfigureAwait(false);
                if (theme.HasValue) result.Add(theme.Value);
                else _logger.Warn("Theme file missing for indexed theme " + item.Id + ": " + path);
            }
            return result;
        }

        public async Task<JsonElement?> GetThemeAsync(string themeId, bool asVersion1 = false)
        {
            EnsureDirectory();
            var normalizedId = NormalizeThemeId(themeId);
            if (!MoonfinThemeValidator.IsValidThemeId(normalizedId) || MoonfinThemeValidator.IsReservedThemeId(normalizedId)) return null;

            return await ReadThemeFileAsync(FindThemePath(normalizedId), normalizedId, asVersion1).ConfigureAwait(false);
        }

        /// <summary>
        /// An uploaded theme's stored file unchanged, for the admin page. Unlike GetThemeAsync it also
        /// finds an upload under a since-reserved id, so an admin can save it before deleting it.
        /// </summary>
        public async Task<string?> GetStoredThemeTextAsync(string themeId)
        {
            EnsureDirectory();
            var normalizedId = NormalizeThemeId(themeId);
            if (!MoonfinThemeValidator.IsValidThemeId(normalizedId)) return null;

            var theme = await ReadStoredThemeAsync(FindThemePath(normalizedId), normalizedId).ConfigureAwait(false);
            return theme?.Text;
        }

        public IReadOnlyList<UploadedThemeEntry> GetThemeIndex()
        {
            return GetIndexEntries()
                .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .Select(CloneEntry)
                .ToList();
        }

        internal async Task<(UploadedThemeEntry? Entry, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)> SaveThemeAsync(ThemeUpload themePayload, Guid? uploadedByUserId)
        {
            var rawJson = themePayload.Text;
            var utf8Bytes = Encoding.UTF8.GetBytes(rawJson);
            if (utf8Bytes.Length > ThemeUpload.MaxBytes)
                return (null, new[] { ThemeUpload.TooLargeError }, Array.Empty<string>());

            var validation = _validator.Validate(themePayload.Root);
            if (!validation.IsValid) return (null, validation.Errors, Array.Empty<string>());

            var checksum = BitConverter.ToString(SHA256.Create().ComputeHash(utf8Bytes)).Replace("-", "").ToLowerInvariant();
            var fileName = validation.ThemeId + ".json";
            var targetPath = Path.Combine(_themesPath, fileName);
            var uploadTime = DateTimeOffset.UtcNow;

            EnsureDirectory();
            await ThemeWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(() => AtomicFile.WriteAllText(targetPath, rawJson)).ConfigureAwait(false);

                var config = Plugin.Instance?.Configuration;
                if (config == null)
                {
                    return (new UploadedThemeEntry
                    {
                        Id = validation.ThemeId, DisplayName = XmlText.Sanitize(validation.DisplayName),
                        FileName = fileName, SizeBytes = utf8Bytes.Length,
                        UploadedAtUtc = uploadTime, UploadedByUserId = uploadedByUserId?.ToString(),
                        ChecksumSha256 = checksum
                    }, Array.Empty<string>(), validation.Warnings);
                }

                if (config.UploadedThemes == null) config.UploadedThemes = new List<UploadedThemeEntry>();

                var existing = config.UploadedThemes.FirstOrDefault(e =>
                    string.Equals(e.Id, validation.ThemeId, StringComparison.OrdinalIgnoreCase));
                if (existing == null) { existing = new UploadedThemeEntry(); config.UploadedThemes.Add(existing); }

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
                _logger.ErrorException("Failed to save theme " + validation.ThemeId, ex);
                return (null, new[] { "Failed to save theme file." }, Array.Empty<string>());
            }
            finally
            {
                ThemeWriteLock.Release();
            }
        }

        public async Task<bool> DeleteThemeAsync(string themeId)
        {
            // Reserved ids stay deletable, so an admin can remove an upload from before they were reserved.
            var normalizedId = NormalizeThemeId(themeId);
            if (!MoonfinThemeValidator.IsValidThemeId(normalizedId)) return false;

            EnsureDirectory();
            await ThemeWriteLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var config = Plugin.Instance?.Configuration;
                UploadedThemeEntry? match = null;
                if (config?.UploadedThemes != null)
                    match = config.UploadedThemes.FirstOrDefault(e => string.Equals(e.Id, normalizedId, StringComparison.OrdinalIgnoreCase));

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
                _logger.ErrorException("Failed to delete theme " + normalizedId, ex);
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
            if (index.Count == 0) return ThemeFilePath(normalizedId + ".json");

            var entry = index.FirstOrDefault(e => string.Equals(e.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
            return entry != null ? ResolveThemePath(entry) : null;
        }

        private async Task<JsonElement?> ReadThemeFileAsync(string? path, string expectedId, bool asVersion1)
        {
            var theme = await ReadStoredThemeAsync(path, expectedId).ConfigureAwait(false);
            if (theme == null) return null;
            if (!asVersion1) return theme.Root;

            using var doc = JsonDocument.Parse(ToVersion1(theme.Root.GetRawText()));
            return doc.RootElement.Clone();
        }

        // A file placed by hand can hold any id, so one whose id doesn't match its name or index entry
        // is never served. Otherwise it could shadow another theme.
        private async Task<ThemeUpload?> ReadStoredThemeAsync(string? path, string expectedId)
        {
            if (path == null || !File.Exists(path)) return null;
            try
            {
                var theme = new ThemeUpload(Encoding.UTF8.GetString(await Task.Run(() => File.ReadAllBytes(path)).ConfigureAwait(false)));
                if (theme.HasId(expectedId)) return theme;

                _logger.Warn("Skipped theme file " + path + ", since its id isn't " + expectedId);
                return null;
            }
            catch (Exception ex)
            {
                _logger.Warn("Failed to parse theme JSON at " + path + ": " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// The version 1 copy SCHEMA.md describes. Every key stays, so 3.1 apps keep the colors and
        /// skip what they don't know.
        /// </summary>
        internal static string ToVersion1(string json)
        {
            if (!(JsonNode.Parse(json) is JsonObject theme)) return json;

            theme["schemaVersion"] = 1;
            var navSurface = theme["navSurface"] is JsonValue value && value.TryGetValue<string>(out var surface) ? surface : null;
            if ((navSurface == "transparent" || navSurface == "glass") && !theme.ContainsKey("transparentNavbarSurface"))
                theme["transparentNavbarSurface"] = true;

            return theme.ToJsonString();
        }

        private static UploadedThemeEntry CloneEntry(UploadedThemeEntry source) =>
            new UploadedThemeEntry
            {
                Id = source.Id, DisplayName = source.DisplayName, FileName = source.FileName,
                SizeBytes = source.SizeBytes, UploadedAtUtc = source.UploadedAtUtc,
                UploadedByUserId = source.UploadedByUserId, ChecksumSha256 = source.ChecksumSha256
            };

        private static void PersistPluginConfiguration(PluginConfiguration config)
        {
            var plugin = Plugin.Instance;
            if (plugin == null) return;

            var pluginType = plugin.GetType();
            var updateConfig = pluginType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => string.Equals(m.Name, "UpdateConfiguration", StringComparison.Ordinal) && m.GetParameters().Length == 1);
            if (updateConfig != null) { updateConfig.Invoke(plugin, new object?[] { config }); return; }

            var saveConfig = pluginType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => string.Equals(m.Name, "SaveConfiguration", StringComparison.Ordinal) && m.GetParameters().Length == 0);
            saveConfig?.Invoke(plugin, null);
        }

        private string? ResolveThemePath(UploadedThemeEntry entry)
        {
            var fileName = string.IsNullOrWhiteSpace(entry.FileName) ? entry.Id + ".json" : entry.FileName;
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
            var root = _themesPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(folder, root, StringComparison.Ordinal) ? path : null;
        }

        private List<UploadedThemeEntry> GetIndexEntries() =>
            Plugin.Instance?.Configuration?.UploadedThemes ?? new List<UploadedThemeEntry>();

        private void EnsureDirectory()
        {
            if (!Directory.Exists(_themesPath)) Directory.CreateDirectory(_themesPath);
        }

        private static string NormalizeThemeId(string raw) => (raw ?? string.Empty).Trim().ToLowerInvariant();
    }
}
