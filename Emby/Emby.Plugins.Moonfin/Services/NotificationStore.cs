using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;
using Moonfin.Notifications;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Persists per-user notification preferences and registered push devices.
    /// State lives next to the Seerr sessions under the plugin data folder.
    /// </summary>
    public class NotificationStore
    {
        private readonly string _prefsPath;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly ILogger _logger;
        private static readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
        private static readonly SemaphoreSlim _historyLock = new SemaphoreSlim(1, 1);

        public NotificationStore(ILogger logger)
        {
            _logger = logger;

            var dataPath = Plugin.Instance?.DataFolderPath
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Emby-Server", "programdata", "plugins", "Moonfin");

            _prefsPath = Path.Combine(dataPath, "notifications");

            _jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            };

            EnsureDirectory();
        }

        private void EnsureDirectory()
        {
            if (!Directory.Exists(_prefsPath))
                Directory.CreateDirectory(_prefsPath);
        }

        private string GetPrefsPath(Guid userId) => Path.Combine(_prefsPath, $"{userId}.json");

        /// <summary>Gets the stored preferences for a user, or defaults when none are stored.</summary>
        public NotificationPrefs GetPrefs(Guid userId)
        {
            var path = GetPrefsPath(userId);

            _lock.Wait();
            try
            {
                var prefs = AtomicFile.ReadWithRecovery(
                    path,
                    json => JsonSerializer.Deserialize<NotificationPrefs>(json, _jsonOptions));
                if (prefs != null)
                {
                    prefs.JellyfinUserId = userId;
                    prefs.ForgetDefaultsFromOldFiles();
                    return prefs;
                }
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to read notification prefs for user " + userId, ex);
            }
            finally
            {
                _lock.Release();
            }

            return new NotificationPrefs { JellyfinUserId = userId };
        }

        /// <summary>Saves only the fields the request carries, so untouched ones keep following the admin defaults.</summary>
        public void SavePrefs(Guid userId, NotificationPrefsUpdate update)
        {
            var prefs = GetPrefs(userId);
            update.ApplyTo(prefs);
            Write(userId, prefs);
        }

        /// <summary>The user's choices with the admin defaults and then the built-in defaults filled in.</summary>
        public EffectiveNotificationPrefs GetEffectivePrefs(Guid userId) =>
            EffectiveNotificationPrefs.Resolve(GetPrefs(userId), Plugin.Instance?.Configuration);

        public void RegisterDevice(Guid userId, string token, string? platform, string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(token)) return;

            var prefs = GetPrefs(userId);
            prefs.Devices.RemoveAll(d =>
                d.Token == token || (!string.IsNullOrEmpty(deviceId) && d.DeviceId == deviceId));
            prefs.Devices.Add(new DeviceRegistration
            {
                Token = token,
                Platform = platform,
                DeviceId = deviceId
            });
            Write(userId, prefs);
        }

        public void UnregisterDevice(Guid userId, string? token, string? deviceId)
        {
            var prefs = GetPrefs(userId);
            var removed = prefs.Devices.RemoveAll(d =>
                (!string.IsNullOrEmpty(token) && d.Token == token) ||
                (!string.IsNullOrEmpty(deviceId) && d.DeviceId == deviceId));
            if (removed > 0) Write(userId, prefs);
        }

        /// <summary>Returns the registered push devices for a user.</summary>
        public List<DeviceRegistration> GetUserDevices(Guid userId) => GetPrefs(userId).Devices;

        /// <summary>Removes a single device by its push token (used to prune dead tokens).</summary>
        public void RemoveDeviceByToken(Guid userId, string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;

            var prefs = GetPrefs(userId);
            var removed = prefs.Devices.RemoveAll(d => d.Token == token);
            if (removed > 0) Write(userId, prefs);
        }

        /// <summary>Every user with a notifications file, whatever it holds.</summary>
        public IEnumerable<Guid> GetKnownUsers() => EnumerateUsers(null);

        /// <summary>Enumerates users with at least one registered push device.</summary>
        public IEnumerable<Guid> GetUsersWithDevices() => EnumerateUsers(p => p.Devices.Count > 0);

        private IEnumerable<Guid> EnumerateUsers(Func<NotificationPrefs, bool>? predicate)
        {
            if (!Directory.Exists(_prefsPath)) yield break;

            foreach (var path in Directory.EnumerateFiles(_prefsPath, "*.json", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileNameWithoutExtension(path);
                if (!Guid.TryParse(fileName, out var userId)) continue;

                if (predicate == null || predicate(GetPrefs(userId))) yield return userId;
            }
        }

        private void Write(Guid userId, NotificationPrefs prefs)
        {
            _lock.Wait();
            try
            {
                EnsureDirectory();
                var json = JsonSerializer.Serialize(prefs, _jsonOptions);
                AtomicFile.WriteAllText(GetPrefsPath(userId), json);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to write notification prefs for user " + userId, ex);
            }
            finally
            {
                _lock.Release();
            }
        }

        private string GetHistoryPath(Guid userId) => Path.Combine(_prefsPath, "history", $"{userId}.json");

        /// <summary>The user's recent notifications, newest first.</summary>
        public NotificationHistory GetHistory(Guid userId)
        {
            _historyLock.Wait();
            try
            {
                return ReadHistory(userId);
            }
            finally
            {
                _historyLock.Release();
            }
        }

        /// <summary>Adds a notification to the top of the user's history, keeping the newest ones.</summary>
        public void AppendHistory(Guid userId, NotificationHistoryEntry entry)
        {
            UpdateHistory(userId, history =>
            {
                history.Items.Insert(0, entry);
                if (history.Items.Count > NotificationHistory.MaxItems)
                    history.Items.RemoveRange(NotificationHistory.MaxItems, history.Items.Count - NotificationHistory.MaxItems);
            });
        }

        public void MarkHistoryRead(Guid userId, DateTime utcNow) => UpdateHistory(userId, h => h.LastReadUtc = utcNow);

        public void ClearHistory(Guid userId) => UpdateHistory(userId, h =>
        {
            h.Items.Clear();
            h.LastReadUtc = null;
        });

        private void UpdateHistory(Guid userId, Action<NotificationHistory> change)
        {
            _historyLock.Wait();
            try
            {
                var history = ReadHistory(userId);
                change(history);
                var path = GetHistoryPath(userId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(history, _jsonOptions));
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to write notification history for user " + userId, ex);
            }
            finally
            {
                _historyLock.Release();
            }
        }

        private NotificationHistory ReadHistory(Guid userId)
        {
            try
            {
                return AtomicFile.ReadWithRecovery(
                    GetHistoryPath(userId),
                    json => JsonSerializer.Deserialize<NotificationHistory>(json, _jsonOptions)) ?? new NotificationHistory();
            }
            catch (Exception ex)
            {
                _logger.Warn("Failed to read notification history for user " + userId + ": " + ex.Message);
                return new NotificationHistory();
            }
        }

        /// <summary>
        /// One-time healing sweep over stored notification prefs. Prefs are small and
        /// re-creatable, so unparseable files are quarantined rather than repaired.
        /// </summary>
        public Task<HealSummary> HealDataFilesAsync(CancellationToken cancellationToken)
        {
            var dataPath = Path.GetDirectoryName(_prefsPath) ?? _prefsPath;
            return FileHealer.HealDirectoryAsync(
                _prefsPath,
                Path.Combine(dataPath, "quarantine", "notifications"),
                _lock,
                text =>
                {
                    try
                    {
                        return JsonSerializer.Deserialize<NotificationPrefs>(text, _jsonOptions) != null;
                    }
                    catch
                    {
                        return false;
                    }
                },
                salvage: null,
                cancellationToken);
        }
    }

    /// <summary>
    /// Per-user notification preferences and registered push devices. A null choice means the user
    /// never made one, so the admin default applies, then the built-in default.
    /// </summary>
    public class NotificationPrefs
    {
        // Files without this were written when every choice was saved, picked or not.
        public const int CurrentSchema = 2;

        [JsonPropertyName("jellyfinUserId")] public Guid JellyfinUserId { get; set; }
        [JsonPropertyName("schema")] public int Schema { get; set; }
        [JsonPropertyName("notifyOnNewRequests")] public bool? NotifyOnNewRequests { get; set; }
        [JsonPropertyName("notifyOnLibraryAdded")] public bool? NotifyOnLibraryAdded { get; set; }
        [JsonPropertyName("notifyOnIssues")] public bool? NotifyOnIssues { get; set; }
        [JsonPropertyName("notifyOnNewMedia")] public bool? NotifyOnNewMedia { get; set; }
        [JsonPropertyName("notifyOnRecordings")] public bool? NotifyOnRecordings { get; set; }
        [JsonPropertyName("newMediaScope")] public string? NewMediaScope { get; set; }
        [JsonPropertyName("newMediaLibraryIds")] public List<string>? NewMediaLibraryIds { get; set; }
        [JsonPropertyName("quietHoursEnabled")] public bool? QuietHoursEnabled { get; set; }
        [JsonPropertyName("quietHoursStart")] public string? QuietHoursStart { get; set; }
        [JsonPropertyName("quietHoursEnd")] public string? QuietHoursEnd { get; set; }
        [JsonPropertyName("utcOffsetMinutes")] public int? UtcOffsetMinutes { get; set; }
        [JsonPropertyName("devices")] public List<DeviceRegistration> Devices { get; set; } = new List<DeviceRegistration>();

        /// <summary>
        /// Old files stored every choice, so one that matches the old built-in default can't be told
        /// apart from one nobody picked. Those are treated as not picked, which lets an admin default
        /// reach users who never touched them. Choices that differ from the old default were picked.
        /// </summary>
        public void ForgetDefaultsFromOldFiles()
        {
            if (Schema >= CurrentSchema) return;

            if (NotifyOnNewRequests == true) NotifyOnNewRequests = null;
            if (NotifyOnLibraryAdded == true) NotifyOnLibraryAdded = null;
            if (NotifyOnIssues == true) NotifyOnIssues = null;
            if (NotifyOnNewMedia == false) NotifyOnNewMedia = null;
            Schema = CurrentSchema;
        }
    }

    /// <summary>A save from the app. Only the fields it carries change.</summary>
    public class NotificationPrefsUpdate
    {
        public const string ScopeAll = "all";
        public const string ScopeWatching = "watching";

        public bool? NotifyOnNewRequests { get; set; }
        public bool? NotifyOnLibraryAdded { get; set; }
        public bool? NotifyOnIssues { get; set; }
        public bool? NotifyOnNewMedia { get; set; }
        public bool? NotifyOnRecordings { get; set; }
        public string? NewMediaScope { get; set; }
        public List<string>? NewMediaLibraryIds { get; set; }
        public bool? QuietHoursEnabled { get; set; }
        public string? QuietHoursStart { get; set; }
        public string? QuietHoursEnd { get; set; }
        public int? UtcOffsetMinutes { get; set; }

        /// <summary>Null when the update is fine, otherwise what's wrong with it.</summary>
        public string? Validate()
        {
            if (NewMediaScope != null && NewMediaScope != ScopeAll && NewMediaScope != ScopeWatching)
                return "newMediaScope must be all or watching";

            if (NewMediaLibraryIds != null &&
                (NewMediaLibraryIds.Count > 500 || NewMediaLibraryIds.Any(id => NormalizeLibraryId(id) == null)))
                return "newMediaLibraryIds must be library ids";

            if (QuietHoursStart != null && QuietHours.Parse(QuietHoursStart) == null)
                return "quietHoursStart must be HH:mm";

            if (QuietHoursEnd != null && QuietHours.Parse(QuietHoursEnd) == null)
                return "quietHoursEnd must be HH:mm";

            if (UtcOffsetMinutes is < -14 * 60 or > 14 * 60)
                return "utcOffsetMinutes is out of range";

            return null;
        }

        // Emby clients see a library by its numeric id, older code by its Guid, so both are taken.
        private static string? NormalizeLibraryId(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var internalId))
                return internalId.ToString(CultureInfo.InvariantCulture);
            return Guid.TryParse(id, out var guid) ? guid.ToString("N") : null;
        }

        public void ApplyTo(NotificationPrefs prefs)
        {
            prefs.Schema = NotificationPrefs.CurrentSchema;
            if (NotifyOnNewRequests.HasValue) prefs.NotifyOnNewRequests = NotifyOnNewRequests;
            if (NotifyOnLibraryAdded.HasValue) prefs.NotifyOnLibraryAdded = NotifyOnLibraryAdded;
            if (NotifyOnIssues.HasValue) prefs.NotifyOnIssues = NotifyOnIssues;
            if (NotifyOnNewMedia.HasValue) prefs.NotifyOnNewMedia = NotifyOnNewMedia;
            if (NotifyOnRecordings.HasValue) prefs.NotifyOnRecordings = NotifyOnRecordings;
            if (NewMediaScope != null) prefs.NewMediaScope = NewMediaScope;
            if (NewMediaLibraryIds != null) prefs.NewMediaLibraryIds = NewMediaLibraryIds.Select(id => NormalizeLibraryId(id)!).Distinct().ToList();
            if (QuietHoursEnabled.HasValue) prefs.QuietHoursEnabled = QuietHoursEnabled;
            if (QuietHoursStart != null) prefs.QuietHoursStart = QuietHoursStart.Trim();
            if (QuietHoursEnd != null) prefs.QuietHoursEnd = QuietHoursEnd.Trim();
            if (UtcOffsetMinutes.HasValue) prefs.UtcOffsetMinutes = UtcOffsetMinutes;
        }
    }

    /// <summary>What a user's notification choices come to once every default is filled in.</summary>
    public sealed record EffectiveNotificationPrefs(
        bool NotifyOnNewRequests,
        bool NotifyOnLibraryAdded,
        bool NotifyOnIssues,
        bool NotifyOnNewMedia,
        bool NotifyOnRecordings,
        string NewMediaScope,
        IReadOnlyList<string> NewMediaLibraryIds,
        bool QuietHoursEnabled,
        string QuietHoursStart,
        string QuietHoursEnd,
        int UtcOffsetMinutes)
    {
        public const string DefaultQuietStart = "22:00";
        public const string DefaultQuietEnd = "07:00";

        public static EffectiveNotificationPrefs Resolve(NotificationPrefs prefs, PluginConfiguration? config) => new EffectiveNotificationPrefs(
            prefs.NotifyOnNewRequests ?? config?.DefaultNotifyOnNewRequests ?? true,
            prefs.NotifyOnLibraryAdded ?? config?.DefaultNotifyOnLibraryAdded ?? true,
            prefs.NotifyOnIssues ?? config?.DefaultNotifyOnIssues ?? true,
            prefs.NotifyOnNewMedia ?? config?.DefaultNotifyOnNewMedia ?? false,
            prefs.NotifyOnRecordings ?? config?.DefaultNotifyOnRecordings ?? true,
            prefs.NewMediaScope ?? config?.DefaultNewMediaScope ?? NotificationPrefsUpdate.ScopeAll,
            prefs.NewMediaLibraryIds ?? new List<string>(),
            prefs.QuietHoursEnabled ?? false,
            prefs.QuietHoursStart ?? DefaultQuietStart,
            prefs.QuietHoursEnd ?? DefaultQuietEnd,
            prefs.UtcOffsetMinutes ?? 0);

        public bool WantsOnlyWatchedShows => NewMediaScope == NotificationPrefsUpdate.ScopeWatching;

        /// <summary>Whether the library filter lets an item from these libraries through. Pass each library's numeric and Guid ids.</summary>
        public bool WantsLibrary(IEnumerable<string> libraryIds) =>
            NewMediaLibraryIds.Count == 0 ||
            libraryIds.Any(id => NewMediaLibraryIds.Contains(id, StringComparer.OrdinalIgnoreCase));

        public bool IsQuietAt(DateTime utcNow) =>
            QuietHoursEnabled &&
            QuietHours.Parse(QuietHoursStart) is { } start &&
            QuietHours.Parse(QuietHoursEnd) is { } end &&
            QuietHours.IsQuiet(start, end, utcNow, UtcOffsetMinutes);
    }

    /// <summary>A user's recent notifications and when they last looked.</summary>
    public class NotificationHistory
    {
        public const int MaxItems = 50;

        [JsonPropertyName("lastReadUtc")] public DateTime? LastReadUtc { get; set; }
        [JsonPropertyName("items")] public List<NotificationHistoryEntry> Items { get; set; } = new List<NotificationHistoryEntry>();

        [JsonIgnore] public int UnreadCount => Items.Count(i => LastReadUtc == null || i.CreatedUtc > LastReadUtc);
    }

    public class NotificationHistoryEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("category")] public string Category { get; set; } = string.Empty;
        [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
        [JsonPropertyName("body")] public string Body { get; set; } = string.Empty;
        [JsonPropertyName("route")] public string Route { get; set; } = string.Empty;
        [JsonPropertyName("image")] public string? Image { get; set; }
        [JsonPropertyName("createdUtc")] public DateTime CreatedUtc { get; set; }
    }

    /// <summary>A push token registered by a Moonfin client.</summary>
    public class DeviceRegistration
    {
        [JsonPropertyName("token")] public string Token { get; set; } = string.Empty;
        [JsonPropertyName("platform")] public string? Platform { get; set; }
        [JsonPropertyName("deviceId")] public string? DeviceId { get; set; }
    }
}
