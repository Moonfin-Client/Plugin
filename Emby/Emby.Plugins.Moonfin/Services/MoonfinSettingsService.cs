using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Moonfin.LiveTv;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Models;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Logging;

namespace Emby.Plugins.Moonfin.Services
{
    public class MoonfinSettingsService
    {
        // Websocket frame name shared with the client. The frame's Data carries the event object.
        private const string EventMessageName = "MoonfinEvent";

        private readonly string _dataPath;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly ILogger _logger;
        private static readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

        // Counts each user's saves, so a HidePlayedInLatest write from an older save never lands
        // after a newer one.
        private readonly ConcurrentDictionary<Guid, long> _userSaveGenerations = new ConcurrentDictionary<Guid, long>();
        private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _nativeSyncLocks = new ConcurrentDictionary<Guid, SemaphoreSlim>();

        internal Func<string, MoonfinSettingsProfile?>? AdminDefaultsOverrideForTesting { get; set; }

        internal Action<Guid>? BeforeNativeSyncWaitForTesting { get; set; }

        // Cached once. GetProperties() is called on the warm settings-resolve path.
        private static readonly System.Reflection.PropertyInfo[] ProfileProps = typeof(MoonfinSettingsProfile).GetProperties()
            .Where(prop => prop.Name != nameof(MoonfinSettingsProfile.LiveTvSavedFiltersXml)).ToArray();
        private static readonly System.Reflection.PropertyInfo[] UserSettingsProps = typeof(MoonfinUserSettings).GetProperties();

        // The admin page names settings by their JSON keys, which every profile property pins.
        private static readonly Dictionary<string, string> ProfileJsonNames = ProfileProps.ToDictionary(
            prop => prop.Name,
            prop => prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name));

        // A user's own keys and hidden items rather than preferences, so a copy never hands them to someone else.
        private static readonly HashSet<string> PersonalProps = new HashSet<string>
        {
            nameof(MoonfinSettingsProfile.SeerrApiKey),
            nameof(MoonfinSettingsProfile.MdblistApiKey),
            nameof(MoonfinSettingsProfile.TmdbApiKey),
            nameof(MoonfinSettingsProfile.HiddenContinueWatchingItems),
            nameof(MoonfinSettingsProfile.HiddenNextUpSeries),
        };

        // XmlSerializer loads an unset list default as an empty list, and the admin page never saves
        // an empty sources list, so an empty one in the admin defaults means the admin left it unset.
        private static readonly HashSet<string> RatingSourceLists = new HashSet<string>
        {
            nameof(MoonfinSettingsProfile.MdblistRatingSources),
            nameof(MoonfinSettingsProfile.HomeRowsMdblistRatingSources),
            nameof(MoonfinSettingsProfile.MediaBarMdblistRatingSources),
        };

        public MoonfinSettingsService(ILogger logger, string? dataPath = null)
        {
            _logger = logger;
            _dataPath = dataPath
                ?? Plugin.Instance?.DataFolderPath
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Emby-Server", "programdata", "plugins", "Moonfin");

            _jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };

            EnsureDataDirectory();
        }

        private void EnsureDataDirectory()
        {
            if (!Directory.Exists(_dataPath))
                Directory.CreateDirectory(_dataPath);
        }

        private string GetUserSettingsPath(Guid userId) =>
            Path.Combine(_dataPath, $"{userId}.json");

        /// <summary>
        /// Returns null for missing settings. Guide-pin sync and settings writes also need to
        /// distinguish an unreadable file from a missing one so they can preserve saved data.
        /// </summary>
        private MoonfinUserSettings? ReadSettingsWithRecovery(string filePath, bool throwIfUnreadable)
        {
            try
            {
                return AtomicFile.ReadWithRecovery(
                    filePath,
                    json => JsonSerializer.Deserialize<MoonfinUserSettings>(json, _jsonOptions), throwIfUnreadable);
            }
            catch (IOException ex)
            {
                _logger.ErrorException("Could not read Moonfin settings at " + filePath, ex);
                throw new ServiceUnavailableException("Moonfin could not read the saved settings or their backup. Restore a readable copy or retry when the files are accessible.");
            }
        }

        public async Task<MoonfinUserSettings?> GetUserSettingsAsync(Guid userId, bool throwIfUnreadable = false)
        {
            var filePath = GetUserSettingsPath(userId);

            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                var settings = await Task.Run(() => ReadSettingsWithRecovery(filePath, throwIfUnreadable)).ConfigureAwait(false);
                if (settings == null) return null;

                if (settings.NeedsMigration)
                {
                    _logger.Info("Migrating v1 settings to v2 for user " + userId, 0);
                    settings = MigrateV1ToV2(settings);
                    var migratedJson = JsonSerializer.Serialize(settings, _jsonOptions);
                    await Task.Run(() => AtomicFile.WriteAllText(filePath, migratedJson)).ConfigureAwait(false);
                }
                return settings;
            }
            catch (Exception ex) when (!throwIfUnreadable)
            {
                _logger.ErrorException("Error reading settings for user " + userId, ex);
                return null;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Notes what a profile was just handed for the hidden content maps, which is what the
        /// next push from it gets merged against.
        /// </summary>
        public async Task RecordHiddenContentBaselineAsync(Guid userId, string profileName, MoonfinSettingsProfile resolved)
        {
            if (string.IsNullOrEmpty(profileName)) return;

            var name = profileName.ToLowerInvariant();
            var filePath = GetUserSettingsPath(userId);

            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                var settings = await Task.Run(() => ReadSettingsWithRecovery(filePath, throwIfUnreadable: true)).ConfigureAwait(false);
                if (settings == null) return;

                if (settings.HiddenContentBaselines != null &&
                    settings.HiddenContentBaselines.TryGetValue(name, out var known) &&
                    known.ContinueWatching == resolved.HiddenContinueWatchingItems &&
                    known.NextUpSeries == resolved.HiddenNextUpSeries)
                {
                    return;
                }

                var baseline = BaselineFor(settings, name);
                baseline.ContinueWatching = resolved.HiddenContinueWatchingItems;
                baseline.NextUpSeries = resolved.HiddenNextUpSeries;

                var serialized = JsonSerializer.Serialize(settings, _jsonOptions);
                await Task.Run(() => AtomicFile.WriteAllText(filePath, serialized)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Could not record the hidden content baseline for user " + userId, ex);
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>A client pull acknowledges hidden items only for an existing user profile.</summary>
        public async Task<MoonfinSettingsProfile?> GetProfileForPullAsync(Guid userId, string profileName, bool includeLiveTvSavedFilters)
        {
            var resolved = await GetResolvedProfileAsync(userId, profileName, throwIfUnreadable: includeLiveTvSavedFilters).ConfigureAwait(false);
            if (resolved == null)
                resolved = AdminDefaultsFor(profileName);
            else
                await RecordHiddenContentBaselineAsync(userId, profileName, resolved).ConfigureAwait(false);

            if (includeLiveTvSavedFilters && resolved != null)
                resolved.LiveTvSavedFilters ??= new List<string>();
            return resolved;
        }

        public Task<MoonfinSettingsProfile?> GetResolvedProfileAsync(Guid userId, string profileName)
            => GetResolvedProfileAsync(userId, profileName, throwIfUnreadable: false);

        internal async Task<MoonfinSettingsProfile?> GetResolvedProfileAsync(Guid userId, string profileName, bool throwIfUnreadable)
        {
            var settings = await GetUserSettingsAsync(userId, throwIfUnreadable).ConfigureAwait(false);
            if (settings == null) return null;
            return ResolveProfile(settings, profileName);
        }

        /// <summary>Resolves a flat profile: device override, global, admin device defaults, admin defaults.</summary>
        public MoonfinSettingsProfile ResolveProfile(MoonfinUserSettings settings, string profileName)
            => ResolveProfile(settings, profileName, Plugin.Instance?.Configuration);

        internal MoonfinSettingsProfile ResolveProfile(MoonfinUserSettings settings, string profileName, PluginConfiguration? config)
        {
            var global = settings.Global;
            var isDevice = IsDeviceProfile(profileName);
            var deviceProfile = isDevice ? settings.GetProfile(profileName) : null;
            var adminDefaults = config?.DefaultUserSettings;
            var adminDevice = isDevice ? config?.GetDefaultsFor(profileName) : null;

            var resolved = new MoonfinSettingsProfile();
            var properties = ProfileProps;
            foreach (var prop in properties)
            {
                var value = deviceProfile != null ? prop.GetValue(deviceProfile) : null;
                if (value == null) value = global != null ? prop.GetValue(global) : null;
                if (value == null) value = AdminDeviceValue(prop, adminDevice);
                if (value == null && adminDefaults != null)
                {
                    value = prop.GetValue(adminDefaults);
                    if (value is List<string> { Count: 0 } && RatingSourceLists.Contains(prop.Name)) value = null;
                }
                if (value != null) prop.SetValue(resolved, value);
            }

            // Normalize the legacy web rating-source id to the client's expected key.
            foreach (var sources in new[] { resolved.MdblistRatingSources, resolved.HomeRowsMdblistRatingSources, resolved.MediaBarMdblistRatingSources })
            {
                if (sources == null) continue;
                for (var i = 0; i < sources.Count; i++)
                {
                    if (string.Equals(sources[i], "rtAudience", StringComparison.OrdinalIgnoreCase))
                    {
                        sources[i] = "tomatoes_audience";
                    }
                }
            }

            // Home layout (sections + row order) resolves as a unit from a single profile layer
            // rather than field-by-field, so a client's sections and order never come from
            // different profiles.
            resolved.LiveTvSavedFilters = GuidePinSettings.Resolve(settings, config);

            var homeLayout = ResolveHomeLayout(deviceProfile, global, HasHomeLayout(adminDevice) ? adminDevice : null, adminDefaults);
            resolved.HomeSections = homeLayout.HomeSections;
            resolved.HomeRowOrder = homeLayout.HomeRowOrder;

            if (string.IsNullOrWhiteSpace(resolved.TmdbApiKey))
            {
                resolved.TmdbApiKey = config?.TmdbApiKey;
            }

            if (string.IsNullOrWhiteSpace(resolved.MdblistApiKey))
            {
                resolved.MdblistApiKey = config?.MdblistApiKey;
            }

            return resolved;
        }

        /// <summary>
        /// What a profile resolves to for a user with no settings of their own: the device's admin
        /// defaults over the global ones. Global, or no device, is the global defaults as stored.
        /// </summary>
        public MoonfinSettingsProfile? AdminDefaultsFor(string? profileName)
            => AdminDefaultsFor(profileName, Plugin.Instance?.Configuration);

        internal static MoonfinSettingsProfile? AdminDefaultsFor(string? profileName, PluginConfiguration? config)
        {
            var global = config?.DefaultUserSettings;
            var device = IsDeviceProfile(profileName) ? config?.GetDefaultsFor(profileName) : null;
            if (device == null && global == null) return null;

            var merged = new MoonfinSettingsProfile();
            foreach (var prop in ProfileProps)
            {
                var value = AdminDeviceValue(prop, device) ?? (global != null ? prop.GetValue(global) : null);
                if (value != null) prop.SetValue(merged, value);
            }

            // The home layout moves as one unit, the same as in ResolveProfile.
            var layout = HasHomeLayout(device) ? device : global;
            merged.HomeSections = layout?.HomeSections;
            merged.HomeRowOrder = layout?.HomeRowOrder;
            merged.LiveTvSavedFilters = global?.LiveTvSavedFilters == null ? null : GuidePinSettings.AdminPins(config);
            return merged;
        }

        private static bool IsDeviceProfile(string? profileName) =>
            !string.IsNullOrEmpty(profileName) && !string.Equals(profileName, "global", StringComparison.OrdinalIgnoreCase);

        // XmlSerializer loads every list a device's defaults never set as an empty one, and an empty
        // list there would hide the global default, so it counts as not set.
        private static object? AdminDeviceValue(PropertyInfo prop, MoonfinSettingsProfile? deviceDefaults)
        {
            var value = deviceDefaults != null ? prop.GetValue(deviceDefaults) : null;
            return value is System.Collections.ICollection { Count: 0 } ? null : value;
        }

        private static bool HasHomeLayout(MoonfinSettingsProfile? profile) =>
            profile != null && (profile.HomeSections is { Count: > 0 } || profile.HomeRowOrder is { Count: > 0 });

        private static (List<MoonfinHomeSectionConfig>? HomeSections, List<string>? HomeRowOrder) ResolveHomeLayout(
            MoonfinSettingsProfile? deviceProfile,
            MoonfinSettingsProfile? global,
            MoonfinSettingsProfile? adminDevice,
            MoonfinSettingsProfile? adminDefaults)
        {
            foreach (var profile in new[] { deviceProfile, global, adminDevice, adminDefaults })
            {
                if (profile == null) continue;
                if (profile.HomeSections == null && profile.HomeRowOrder == null) continue;
                return (profile.HomeSections, ResolveHomeRowOrder(profile));
            }

            return (null, null);
        }

        private static List<string>? ResolveHomeRowOrder(MoonfinSettingsProfile profile)
        {
            if (profile.HomeRowOrder != null) return profile.HomeRowOrder;
            if (profile.HomeSections == null) return null;

            var homeRowOrder = profile.HomeSections
                .Where(section => !string.Equals(section.Kind, "pluginDynamic", StringComparison.OrdinalIgnoreCase))
                .Where(section => section.Enabled != false)
                .Where(section => !string.IsNullOrWhiteSpace(section.Type) &&
                    !string.Equals(section.Type, "none", StringComparison.OrdinalIgnoreCase))
                .OrderBy(section => section.Order ?? int.MaxValue)
                .Select(section => section.Type!)
                .ToList();

            return homeRowOrder.Count > 0 ? homeRowOrder : null;
        }

        private void StripServerWideKeys(MoonfinSettingsProfile? profile)
        {
            if (profile == null) return;
            var config = Plugin.Instance?.Configuration;
            if (config == null) return;

            if (profile.TmdbApiKey == config.TmdbApiKey)
            {
                profile.TmdbApiKey = null;
            }
            if (profile.MdblistApiKey == config.MdblistApiKey)
            {
                profile.MdblistApiKey = null;
            }
        }

        private void StripServerWideKeys(MoonfinUserSettings? settings)
        {
            if (settings == null) return;
            var config = Plugin.Instance?.Configuration;
            if (config == null) return;

            if (settings.TmdbApiKey == config.TmdbApiKey)
            {
                settings.TmdbApiKey = null;
            }
            if (settings.MdblistApiKey == config.MdblistApiKey)
            {
                settings.MdblistApiKey = null;
            }

            StripServerWideKeys(settings.Global);
            StripServerWideKeys(settings.Desktop);
            StripServerWideKeys(settings.Mobile);
            StripServerWideKeys(settings.Tv);
        }

        public async Task SaveUserSettingsAsync(Guid userId, MoonfinUserSettings settings, string? clientId = null, string mergeMode = "merge")
        {
            var filePath = GetUserSettingsPath(userId);
            bool settingsChanged;
            MoonfinUserSettings saved;
            long saveGeneration;
            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                MoonfinUserSettings finalSettings;
                string? beforeComparisonJson = null;
                string? storedHiddenContinueWatching = null;
                string? storedHiddenNextUp = null;
                var existingSettings = await Task.Run(() => ReadSettingsWithRecovery(filePath, throwIfUnreadable: true)).ConfigureAwait(false);
                var storedSavedFilters = existingSettings?.Global?.LiveTvSavedFilters?.ToList();
                var storedSavedFilterExclusions = existingSettings?.LiveTvSavedFilterExclusions?.ToList();
                // Only the admin tailors settings, and an app saving its whole file mustn't drop them.
                settings.TailoredSettings = null;
                var tailored = existingSettings?.TailoredSettings;
                if (mergeMode == "merge")
                {
                    if (existingSettings != null && existingSettings.NeedsMigration)
                        existingSettings = MigrateV1ToV2(existingSettings);
                    beforeComparisonJson = SerializeForComparison(existingSettings ?? new MoonfinUserSettings());
                    storedHiddenContinueWatching = existingSettings?.Global?.HiddenContinueWatchingItems;
                    storedHiddenNextUp = existingSettings?.Global?.HiddenNextUpSeries;
                    finalSettings = MergeSettings(existingSettings, settings);
                }
                else
                {
                    finalSettings = settings;
                }

                finalSettings.TailoredSettings = tailored;
                PruneTailored(finalSettings);
                StripServerWideKeys(finalSettings);
                finalSettings.LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                finalSettings.LastUpdatedBy = clientId ?? "unknown";
                finalSettings.SchemaVersion = 2;

                GuidePinSettings.Restore(finalSettings, storedSavedFilters);
                finalSettings.LiveTvSavedFilterExclusions = storedSavedFilterExclusions;
                MoveContentHidingToGlobal(finalSettings, storedHiddenContinueWatching, storedHiddenNextUp);

                settingsChanged = SettingsDiffer(beforeComparisonJson, finalSettings);

                var json = JsonSerializer.Serialize(finalSettings, _jsonOptions);
                await Task.Run(() => AtomicFile.WriteAllText(filePath, json)).ConfigureAwait(false);
                saved = finalSettings;
                saveGeneration = NextSaveGeneration(userId);
            }
            finally
            {
                _lock.Release();
            }

            await SyncHideWatchedAsync(userId, saved, null, saveGeneration).ConfigureAwait(false);

            // A merge that changed nothing is the client echoing state it already
            // holds. Broadcasting it anyway sends the echo straight back and keeps
            // a push-apply loop alive on the other end.
            if (settingsChanged) NotifySettingsChanged(userId);
        }

        public async Task<List<string>?> SaveProfileAsync(
            Guid userId, string profileName, MoonfinSettingsProfile profile, string? clientId = null,
            bool notifySettingsChanged = true, bool replace = false, bool fromAdmin = false, bool untailor = false,
            LiveTvSavedFilterChange? savedFilterChange = null, bool mergeAdminGuidePins = false, MoonfinUserSettings? guidePinSource = null)
        {
            var filePath = GetUserSettingsPath(userId);
            bool settingsChanged;
            MoonfinUserSettings saved;
            long? saveGeneration;
            List<string>? savedPins;
            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                var settings = await Task.Run(() => ReadSettingsWithRecovery(filePath, throwIfUnreadable: true)).ConfigureAwait(false)
                    ?? new MoonfinUserSettings();
                var storedSavedFilters = settings.Global?.LiveTvSavedFilters?.ToList();
                var restoringManagedPins = GuidePinSettings.PrepareProfileSave(settings, profile, mergeAdminGuidePins);
                var pinsOnly = !replace && (restoringManagedPins || savedFilterChange != null || guidePinSource != null)
                    && !HasAnyProfileValues(profile);
                if (settings.NeedsMigration) settings = MigrateV1ToV2(settings);

                var beforeComparisonJson = SerializeForComparison(settings);
                var storedHiddenContinueWatching = settings.Global?.HiddenContinueWatchingItems;
                var storedHiddenNextUp = settings.Global?.HiddenNextUpSeries;

                var existingProfile = string.Equals(profileName, "global", StringComparison.OrdinalIgnoreCase)
                    ? settings.Global
                    : settings.GetProfile(profileName);

                // A tailored setting the user changes in the app is theirs again.
                var name = profileName.ToLowerInvariant();
                var changed = fromAdmin ? new List<string>() : UserChanged(settings, name, existingProfile, profile);
                // Only a Global change compares the device copies with Global's old values.
                var globalBefore = name == "global" && changed.Count > 0 && settings.Global != null ? CloneProfile(settings.Global) : null;

                if (existingProfile != null && replace)
                {
                    // A replace swaps the preferences only, the user's own keys and hidden items stay.
                    foreach (var prop in ProfileProps)
                    {
                        if (PersonalProps.Contains(prop.Name)) prop.SetValue(profile, prop.GetValue(existingProfile));
                    }
                    settings.SetProfile(profileName, profile);
                }
                else if (!pinsOnly && existingProfile != null)
                    MergeProfile(existingProfile, profile);
                else if (!pinsOnly)
                    settings.SetProfile(profileName, profile);
                TakeOver(settings, name, changed, globalBefore);
                // A copied value is the other user's, so it isn't tailored for this one on that profile.
                if (untailor)
                {
                    foreach (var key in SentKeys(profile))
                    {
                        MarkTailored(settings, name, key, false);
                    }
                }

                GuidePinSettings.Restore(settings, storedSavedFilters, guidePinSource);
                savedPins = GuidePinSettings.ApplyChange(settings, savedFilterChange, GuidePinSettings.AdminPins(Plugin.Instance?.Configuration));
                if (!pinsOnly) StripServerWideKeys(settings);
                settings.LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                settings.LastUpdatedBy = clientId ?? "unknown";
                settings.SchemaVersion = 2;

                if (!pinsOnly)
                {
                    MoveContentHidingToGlobal(settings, storedHiddenContinueWatching, storedHiddenNextUp);
                    PruneTailored(settings);
                }

                settingsChanged = SettingsDiffer(beforeComparisonJson, settings);

                var serialized = JsonSerializer.Serialize(settings, _jsonOptions);
                await Task.Run(() => AtomicFile.WriteAllText(filePath, serialized)).ConfigureAwait(false);
                saved = settings;
                saveGeneration = pinsOnly ? null : NextSaveGeneration(userId);
            }
            finally
            {
                _lock.Release();
            }

            if (saveGeneration.HasValue)
                await SyncHideWatchedAsync(userId, saved, profileName, saveGeneration.Value).ConfigureAwait(false);

            // Same echo guard as SaveUserSettingsAsync.
            if (notifySettingsChanged && settingsChanged) NotifySettingsChanged(userId);
            return savedPins;
        }

        /// <summary>
        /// Whether the save altered anything a client would act on. A snapshot that
        /// could not be taken counts as changed, so an unknown answer still reaches
        /// the clients rather than silently holding the broadcast back.
        /// </summary>
        private bool SettingsDiffer(string? before, MoonfinUserSettings after)
        {
            var afterJson = SerializeForComparison(after);
            return before == null || afterJson == null || before != afterJson;
        }

        /// <summary>
        /// Serializes settings for change detection, leaving out the metadata
        /// stamped on every save since it would mask a merge that changed nothing
        /// else. Null when the settings cannot be read back as an object.
        /// </summary>
        private string? SerializeForComparison(MoonfinUserSettings settings)
        {
            if (JsonSerializer.SerializeToNode(settings, _jsonOptions) is not JsonObject node)
                return null;

            node.Remove("schemaVersion");
            node.Remove("lastUpdated");
            node.Remove("lastUpdatedBy");
            node.Remove("hiddenContentBaselines");
            return node.ToJsonString();
        }

        public void NotifySettingsChanged(Guid userId)
        {
            SendToUser(userId, new Dictionary<string, object> { ["type"] = "settingsUpdated" });
        }

        /// <summary>
        /// Sends a raw JSON event to every session a single user has open, over Emby's session
        /// websocket. Returns the number of sessions targeted (0 when the user has no live
        /// client). Used to push Seerr notifications to a foreground client. Backgrounded
        /// clients still get the push path independently.
        /// </summary>
        public int NotifyUser(Guid userId, string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;

            var payload = ParseEventPayload(json);
            if (payload == null) return 0;

            return SendToUser(userId, payload);
        }

        public int BroadcastMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return 0;
            return SendToAllUsers(new Dictionary<string, object> { ["type"] = "adminMessage", ["text"] = message });
        }

        public int BroadcastSystemEvent(string eventType)
        {
            if (string.IsNullOrWhiteSpace(eventType)) return 0;
            return SendToAllUsers(new Dictionary<string, object> { ["type"] = eventType.Trim() });
        }

        // Sends a MoonfinEvent frame to every session of one user. Returns the session count
        // targeted, or 0 when the session manager is unavailable, the user is unknown, or offline.
        private int SendToUser(Guid userId, Dictionary<string, object> payload)
        {
            try
            {
                var sessionManager = PluginServices.SessionManager;
                if (sessionManager == null) return 0;

                var user = PluginServices.UserManager?.GetUserById(userId);
                if (user == null) return 0;

                var internalId = user.InternalId;
                var sessions = sessionManager.Sessions.Count(s => s.ContainsUser(internalId));
                if (sessions == 0) return 0;

                Dispatch(sessionManager, new[] { internalId }, payload);
                return sessions;
            }
            catch (Exception ex)
            {
                _logger.Debug("MoonfinEvent send failed for user " + userId + ": " + ex.Message);
                return 0;
            }
        }

        // Sends a MoonfinEvent frame to every user with an active session. Returns the number
        // of user-bearing sessions targeted.
        private int SendToAllUsers(Dictionary<string, object> payload)
        {
            try
            {
                var sessionManager = PluginServices.SessionManager;
                if (sessionManager == null) return 0;

                var userIds = new HashSet<long>();
                var sessions = 0;
                foreach (var session in sessionManager.Sessions)
                {
                    if (session == null || !session.HasUser || session.UserInternalId <= 0) continue;
                    sessions++;
                    userIds.Add(session.UserInternalId);
                }

                if (userIds.Count == 0) return 0;

                Dispatch(sessionManager, userIds.ToArray(), payload);
                return sessions;
            }
            catch (Exception ex)
            {
                _logger.Debug("MoonfinEvent broadcast failed: " + ex.Message);
                return 0;
            }
        }

        // Fire-and-forget so callers stay synchronous. Faults are observed and debug-logged.
        private void Dispatch(ISessionManager sessionManager, long[] userIds, Dictionary<string, object> payload)
        {
            var task = sessionManager.SendMessageToUserSessions(userIds, EventMessageName, payload, CancellationToken.None);
            task.ContinueWith(
                t => _logger.Debug("MoonfinEvent delivery faulted: " + (t.Exception?.GetBaseException().Message ?? "unknown")),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        // The Seerr path hands us a pre-serialized JSON object, but Emby's serializer needs a real
        // object graph to write the frame's Data, so rebuild it as plain dictionaries and lists.
        private Dictionary<string, object>? ParseEventPayload(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return ToPlainObject(doc.RootElement) as Dictionary<string, object>;
            }
            catch (JsonException ex)
            {
                _logger.Debug("Dropping malformed event payload: " + ex.Message);
                return null;
            }
        }

        private static object? ToPlainObject(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var map = new Dictionary<string, object>();
                    foreach (var prop in element.EnumerateObject())
                    {
                        var value = ToPlainObject(prop.Value);
                        if (value != null) map[prop.Name] = value;
                    }
                    return map;
                case JsonValueKind.Array:
                    var list = new List<object>();
                    foreach (var entry in element.EnumerateArray())
                    {
                        var value = ToPlainObject(entry);
                        if (value != null) list.Add(value);
                    }
                    return list;
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.Number:
                    return element.TryGetInt64(out var l) ? l : (object)element.GetDouble();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Merges admin defaults into users' existing settings. Only the values set in the pushed
        /// profiles are written, narrowed to <paramref name="keys"/> when given, and each user keeps
        /// their own values for the rest. Null <paramref name="userIds"/> means every user with a
        /// settings file, since the others already resolve to the admin defaults.
        /// </summary>
        public async Task<int> MergeDefaultsAsync(
            PluginConfiguration config,
            IReadOnlyCollection<string> profiles,
            IReadOnlyCollection<string>? keys,
            IReadOnlyCollection<Guid>? userIds,
            TailoredKeptCounter? tailoredKept = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            var push = DefaultsToPush(config, profiles, keys);
            if (push.Count == 0) return 0;

            // Every device's own defaults, pushed or not, so Global's never lands where a device differs.
            var deviceDefaults = new Dictionary<string, MoonfinSettingsProfile?>();
            foreach (var name in MoonfinUserSettings.ValidProfiles.Where(IsDeviceProfile))
            {
                var own = config.GetDefaultsFor(name);
                deviceDefaults[name] = own != null ? SetDefaultsOnly(own) : null;
            }

            EnsureDataDirectory();
            var usersUpdated = 0;
            foreach (var userId in userIds ?? StoredUserIds())
            {
                try
                {
                    await MergeDefaultsIntoProfilesAsync(userId, push, deviceDefaults, tailoredKept).ConfigureAwait(false);
                    usersUpdated++;
                }
                catch (Exception ex)
                {
                    _logger.ErrorException("Failed to push admin defaults for user " + userId, ex);
                }
            }
            return usersUpdated;
        }

        // A device profile wins over global, so Global's defaults also go into each device profile
        // the user already has, except where that device has defaults of its own. A device's own
        // defaults create its profile when the user has none, or they would never reach that device.
        private async Task MergeDefaultsIntoProfilesAsync(
            Guid userId,
            IReadOnlyDictionary<string, MoonfinSettingsProfile> push,
            IReadOnlyDictionary<string, MoonfinSettingsProfile?> deviceDefaults,
            TailoredKeptCounter? tailoredKept)
        {
            var existing = await GetUserSettingsAsync(userId).ConfigureAwait(false);
            push.TryGetValue("global", out var global);
            foreach (var profileName in MoonfinUserSettings.ValidProfiles)
            {
                MoonfinSettingsProfile? layer;
                if (!IsDeviceProfile(profileName))
                {
                    layer = global;
                }
                else
                {
                    layer = global != null && existing?.GetProfile(profileName) != null
                        ? Without(global, deviceDefaults[profileName])
                        : null;
                    if (push.TryGetValue(profileName, out var own)) layer = Overlay(layer, own);
                    if (layer != null) layer.LiveTvSavedFilters = null;
                }

                var tailored = TailoredFor(existing, profileName);
                var kept = 0;
                if (layer != null && tailored.Count > 0)
                {
                    layer = CloneProfile(layer);
                    foreach (var prop in ProfileProps)
                    {
                        if (!tailored.Contains(ProfileJsonNames[prop.Name]) || prop.GetValue(layer) == null) continue;
                        prop.SetValue(layer, null);
                        kept++;
                    }
                }

                // Counted once nothing is left to write or the write landed.
                if (layer != null && HasAnyProfileValues(layer))
                {
                    // SaveProfileAsync changes what it's handed, so each profile gets its own copy.
                    await SaveProfileAsync(userId, profileName, CloneProfile(layer), "admin-default-push",
                        notifySettingsChanged: false, fromAdmin: true, mergeAdminGuidePins: !IsDeviceProfile(profileName)).ConfigureAwait(false);
                }

                if (tailoredKept != null) tailoredKept.Count += kept;
            }
        }

        /// <summary>
        /// Changes some settings of one user, on one profile or, for global, on every profile they
        /// have, since a device's own value beats Global's and the apps save every setting to their
        /// device. A value that differs from what the admin defaults give that profile becomes
        /// tailored, and one that matches them, or is cleared, stops being tailored. Null when the
        /// user has no settings yet.
        /// </summary>
        public async Task<(MoonfinUserSettings? Settings, List<string> Profiles)> SetUserSettingsAsync(
            Guid userId, string profileName, MoonfinSettingsProfile set, IReadOnlyCollection<string> unset, PluginConfiguration? config)
        {
            var name = profileName.ToLowerInvariant();
            unset = unset.Select(k => ProfileJsonNames.Values.FirstOrDefault(n => string.Equals(n, k, StringComparison.OrdinalIgnoreCase)) ?? k).ToList();
            var filePath = GetUserSettingsPath(userId);
            var written = new List<string>();
            MoonfinUserSettings settings;
            long saveGeneration;

            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                var stored = ReadSettingsWithRecovery(filePath, throwIfUnreadable: true);
                if (stored == null) return (null, written);
                settings = stored.NeedsMigration ? MigrateV1ToV2(stored) : stored;

                foreach (var profile in MoonfinUserSettings.ValidProfiles)
                {
                    var existing = profile == "global" ? settings.Global : settings.GetProfile(profile);
                    if (profile != name && (name != "global" || existing == null)) continue;

                    var target = existing ?? new MoonfinSettingsProfile();
                    var defaults = AdminDefaultsFor(profile, config);
                    foreach (var prop in ProfileProps)
                    {
                        var key = ProfileJsonNames[prop.Name];
                        if (unset.Contains(key, StringComparer.OrdinalIgnoreCase))
                        {
                            prop.SetValue(target, null);
                            MarkTailored(settings, profile, key, false);
                        }

                        var value = prop.GetValue(set);
                        if (value == null) continue;
                        MarkTailored(settings, profile, key, !SameValue(value, defaults == null ? null : prop.GetValue(defaults)));
                    }

                    // The same merge an app's save goes through, home layout rules included.
                    MergeProfile(target, CloneProfile(set));
                    settings.SetProfile(profile, target);
                    written.Add(profile);
                }

                PruneTailored(settings);

                // Every device is cleared, including one whose profile the app dropped.
                if (name == "global")
                {
                    foreach (var profile in MoonfinUserSettings.ValidProfiles)
                        foreach (var key in unset) MarkTailored(settings, profile, key, false);
                }

                settings.LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                settings.LastUpdatedBy = "admin-user-settings";
                settings.SchemaVersion = 2;
                var json = JsonSerializer.Serialize(settings, _jsonOptions);
                await Task.Run(() => AtomicFile.WriteAllText(filePath, json)).ConfigureAwait(false);
                saveGeneration = NextSaveGeneration(userId);
            }
            finally
            {
                _lock.Release();
            }

            await SyncHideWatchedAsync(userId, settings, name, saveGeneration).ConfigureAwait(false);
            NotifySettingsChanged(userId);
            return (settings, written);
        }

        /// <summary>The settings a push carries a value for, the user's own keys left out.</summary>
        private static List<string> SentKeys(MoonfinSettingsProfile profile) =>
            ProfileProps.Where(p => !PersonalProps.Contains(p.Name) && p.GetValue(profile) != null).Select(p => ProfileJsonNames[p.Name]).ToList();

        /// <summary>The tailored settings an app is changing on one profile: those it sends with another value than the one that profile had.</summary>
        private List<string> UserChanged(MoonfinUserSettings settings, string profileName, MoonfinSettingsProfile? stored, MoonfinSettingsProfile incoming)
        {
            var tailored = TailoredFor(settings, profileName);
            var changed = new List<string>();
            foreach (var prop in ProfileProps)
            {
                var key = ProfileJsonNames[prop.Name];
                var value = prop.GetValue(incoming);
                // What the profile had: its own value, or else Global's.
                var had = (stored == null ? null : prop.GetValue(stored)) ?? (settings.Global == null ? null : prop.GetValue(settings.Global));
                if (value != null && tailored.Contains(key) && !SameValue(value, had))
                    changed.Add(key);
            }
            return changed;
        }

        /// <summary>
        /// Ends the tailoring of settings the user changed in an app: their newer choice wins. On a
        /// device that includes a setting tailored for all devices; the other devices keep their own
        /// marks. A change to Global also drops the copies an All devices edit left in the device
        /// profiles (those still equal Global's old value), which would otherwise keep beating it there.
        /// A value tailored for one device alone stays.
        /// </summary>
        private void TakeOver(MoonfinUserSettings settings, string profileName, List<string> keys, MoonfinSettingsProfile? globalBefore)
        {
            if (keys.Contains("homeSections") || keys.Contains("homeRowOrder"))
                keys = keys.Union(new[] { "homeSections", "homeRowOrder" }).ToList();
            foreach (var key in keys)
            {
                MarkTailored(settings, profileName, key, false);
                if (profileName != "global")
                {
                    MarkTailored(settings, "global", key, false);
                    continue;
                }
                var prop = ProfileProps.FirstOrDefault(p => ProfileJsonNames[p.Name] == key);
                foreach (var device in MoonfinUserSettings.ValidProfiles.Where(IsDeviceProfile))
                {
                    if (settings.TailoredSettings == null || !settings.TailoredSettings.TryGetValue(device, out var marks) || !marks.Contains(key)) continue;
                    var layer = settings.GetProfile(device);
                    if (layer == null || prop == null || !SameValue(prop.GetValue(layer), globalBefore == null ? null : prop.GetValue(globalBefore))) continue;
                    prop.SetValue(layer, null);
                    MarkTailored(settings, device, key, false);
                }
            }
        }

        private static void MarkTailored(MoonfinUserSettings settings, string profileName, string key, bool on)
        {
            var all = settings.TailoredSettings ?? new Dictionary<string, List<string>>();
            if (!all.TryGetValue(profileName, out var keys)) keys = new List<string>();
            keys.Remove(key);
            if (on) keys.Add(key);
            if (keys.Count > 0) all[profileName] = keys;
            else all.Remove(profileName);
            settings.TailoredSettings = all.Count > 0 ? all : null;
        }

        /// <summary>
        /// The settings Apply Defaults leaves alone in one profile: its own tailored ones and those
        /// tailored for all devices. The home layout only moves as a whole.
        /// </summary>
        private static HashSet<string> TailoredFor(MoonfinUserSettings? settings, string profileName)
        {
            var keys = new HashSet<string>();
            if (settings?.TailoredSettings != null)
            {
                if (settings.TailoredSettings.TryGetValue(profileName, out var own)) keys.UnionWith(own);
                if (profileName != "global" && settings.TailoredSettings.TryGetValue("global", out var all)) keys.UnionWith(all);
            }
            if (keys.Contains("homeSections") || keys.Contains("homeRowOrder"))
            {
                keys.Add("homeSections");
                keys.Add("homeRowOrder");
            }
            return keys;
        }

        /// <summary>Drops the marks whose profile no longer holds that setting, as after an app saved its whole file without it.</summary>
        private static void PruneTailored(MoonfinUserSettings settings)
        {
            if (settings.TailoredSettings == null) return;
            foreach (var entry in settings.TailoredSettings.ToList())
            {
                var profile = entry.Key == "global" ? settings.Global : settings.GetProfile(entry.Key);
                foreach (var key in entry.Value.ToList())
                {
                    var prop = ProfileProps.FirstOrDefault(p => ProfileJsonNames[p.Name] == key);
                    if (profile == null || prop == null || prop.GetValue(profile) == null)
                        MarkTailored(settings, entry.Key, key, false);
                }
            }
        }

        private bool SameValue(object? a, object? b) =>
            JsonSerializer.Serialize(a, _jsonOptions) == JsonSerializer.Serialize(b, _jsonOptions);


        /// <summary>
        /// Copies one user's saved profiles onto other users. Merge keeps each target's values for the
        /// settings the copy leaves out, replace makes every copied profile an exact copy. Personal data
        /// such as API keys and hidden items always stays with its owner.
        /// </summary>
        public async Task<int> CopySettingsAsync(
            Guid fromUserId,
            IReadOnlyCollection<Guid> toUserIds,
            IReadOnlyCollection<string> profiles,
            IReadOnlyCollection<string>? keys,
            bool replace)
        {
            var source = await GetUserSettingsAsync(fromUserId).ConfigureAwait(false);
            if (source == null) return 0;

            var copies = new Dictionary<string, MoonfinSettingsProfile>();
            foreach (var profileName in profiles)
            {
                var profile = IsDeviceProfile(profileName) ? source.GetProfile(profileName) : source.Global;
                if (profile == null) continue;

                var copy = KeepOnly(CloneProfile(profile), keys);
                foreach (var prop in ProfileProps)
                {
                    if (PersonalProps.Contains(prop.Name)) prop.SetValue(copy, null);
                }

                if (replace || HasAnyProfileValues(copy)) copies[profileName.ToLowerInvariant()] = copy;
            }
            if (copies.Count == 0) return 0;

            var usersUpdated = 0;
            foreach (var userId in toUserIds)
            {
                if (userId == fromUserId) continue;
                try
                {
                    foreach (var entry in copies)
                    {
                        await SaveProfileAsync(userId, entry.Key, CloneProfile(entry.Value), "admin-copy",
                            notifySettingsChanged: false, replace: replace, fromAdmin: true, untailor: true,
                            guidePinSource: entry.Key == "global" && (entry.Value.LiveTvSavedFilters != null || replace) ? source : null).ConfigureAwait(false);
                    }

                    NotifySettingsChanged(userId);
                    usersUpdated++;
                }
                catch (Exception ex)
                {
                    _logger.ErrorException("Failed to copy settings to user " + userId, ex);
                }
            }
            return usersUpdated;
        }

        // The admin defaults to push into each profile, without the values they leave unset and
        // narrowed to the keys. A profile left with nothing is skipped.
        private static Dictionary<string, MoonfinSettingsProfile> DefaultsToPush(
            PluginConfiguration config, IEnumerable<string> profiles, IReadOnlyCollection<string>? keys)
        {
            var push = new Dictionary<string, MoonfinSettingsProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var profileName in profiles)
            {
                var defaults = config.GetDefaultsFor(profileName);
                if (defaults == null) continue;
                var copy = KeepOnly(SetDefaultsOnly(defaults), keys);
                if (IsDeviceProfile(profileName)) copy.LiveTvSavedFilters = null;
                if (HasAnyProfileValues(copy)) push[profileName.ToLowerInvariant()] = copy;
            }
            return push;
        }

        private List<Guid> StoredUserIds()
        {
            var ids = new List<Guid>();
            foreach (var filePath in Directory.EnumerateFiles(_dataPath, "*.json", SearchOption.TopDirectoryOnly))
            {
                if (Guid.TryParse(Path.GetFileNameWithoutExtension(filePath), out var userId)) ids.Add(userId);
            }
            return ids;
        }

        // A copy of source without the settings mask sets.
        private static MoonfinSettingsProfile Without(MoonfinSettingsProfile source, MoonfinSettingsProfile? mask)
        {
            var copy = CloneProfile(source);
            if (mask == null) return copy;
            foreach (var prop in ProfileProps)
            {
                if (prop.GetValue(mask) != null) prop.SetValue(copy, null);
            }
            if (HasHomeLayout(mask))
            {
                copy.HomeSections = null;
                copy.HomeRowOrder = null;
            }
            return copy;
        }

        // Writes every value over sets onto under, or onto a new profile when there's none.
        private static MoonfinSettingsProfile Overlay(MoonfinSettingsProfile? under, MoonfinSettingsProfile over)
        {
            var result = under ?? new MoonfinSettingsProfile();
            foreach (var prop in ProfileProps)
            {
                var value = prop.GetValue(over);
                if (value != null) prop.SetValue(result, value);
            }
            if (HasHomeLayout(over))
            {
                result.HomeSections = over.HomeSections;
                result.HomeRowOrder = over.HomeRowOrder;
            }
            return result;
        }

        // Clears every setting outside keys, matched by their JSON names.
        private static MoonfinSettingsProfile KeepOnly(MoonfinSettingsProfile profile, IReadOnlyCollection<string>? keys)
        {
            if (keys == null) return profile;
            var keep = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            foreach (var prop in ProfileProps)
            {
                if (!keep.Contains(ProfileJsonNames[prop.Name])) prop.SetValue(profile, null);
            }
            return profile;
        }

        // XmlSerializer loads every list the admin never set as an empty one, so an empty list
        // counts as not set rather than wiping a user's own.
        private static MoonfinSettingsProfile SetDefaultsOnly(MoonfinSettingsProfile defaults)
        {
            var copy = CloneProfile(defaults);
            foreach (var prop in ProfileProps)
            {
                if (prop.GetValue(copy) is System.Collections.ICollection { Count: 0 }) prop.SetValue(copy, null);
            }
            return copy;
        }

        /// <summary>
        /// Resets users to clean settings files holding only the admin defaults of the given profiles,
        /// and when deleteOrphans is set also deletes the files of users that no longer exist.
        /// </summary>
        public async Task<(int UsersAffected, int OrphansDeleted)> ResetUsersToDefaultsAsync(
            PluginConfiguration config, IReadOnlyCollection<string> profiles, IReadOnlyCollection<Guid> userIds, bool deleteOrphans,
            bool resetTailored = false, TailoredKeptCounter? tailoredKept = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            EnsureDataDirectory();

            var push = DefaultsToPush(config, profiles, null);
            var userSet = new HashSet<Guid>(userIds);
            var usersAffected = 0;

            foreach (var userId in userSet)
            {
                try
                {
                    var (written, saveGeneration) = await WriteDefaultsOnlyAsync(userId, push, !resetTailored, tailoredKept).ConfigureAwait(false);
                    usersAffected++;
                    await SyncHideWatchedAsync(userId, written, null, saveGeneration).ConfigureAwait(false);
                }
                catch (Exception ex) { _logger.ErrorException("Failed to reset user " + userId, ex); }
            }

            var orphansDeleted = 0;
            if (deleteOrphans)
            {
                foreach (var filePath in Directory.EnumerateFiles(_dataPath, "*.json", SearchOption.TopDirectoryOnly))
                {
                    var fileName = Path.GetFileNameWithoutExtension(filePath);
                    if (!Guid.TryParse(fileName, out var userId) || userSet.Contains(userId)) continue;
                    try { AtomicFile.DeleteWithSidecars(filePath); orphansDeleted++; }
                    catch (Exception ex) { _logger.ErrorException("Failed to delete orphan settings " + userId, ex); }
                }
            }

            return (usersAffected, orphansDeleted);
        }

        private async Task<(MoonfinUserSettings Settings, long SaveGeneration)> WriteDefaultsOnlyAsync(
            Guid userId, IReadOnlyDictionary<string, MoonfinSettingsProfile> push, bool keepTailored = false, TailoredKeptCounter? tailoredKept = null)
        {
            var clean = new MoonfinUserSettings
            {
                SchemaVersion = 2,
                SyncEnabled = true,
                LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                LastUpdatedBy = "admin-default-reset",
                Global = push.TryGetValue("global", out var global) ? CloneProfile(global) : new MoonfinSettingsProfile()
            };
            foreach (var entry in push)
            {
                if (IsDeviceProfile(entry.Key)) clean.SetProfile(entry.Key, CloneProfile(entry.Value));
            }

            // Reset personal pin choices; subsequent administrator edits remain inherited.
            clean.Global!.LiveTvSavedFilters = new List<string>();
            clean.LiveTvSavedFilterExclusions = new List<string>();

            long saveGeneration;
            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                var filePath = GetUserSettingsPath(userId);
                // A reset starts over from the defaults but keeps what the admin tailored for this user.
                var old = keepTailored ? ReadSettingsWithRecovery(filePath, throwIfUnreadable: false) : null;
                var kept = 0;
                if (old?.TailoredSettings != null && old.TailoredSettings.Count > 0)
                {
                    clean.TailoredSettings = old.TailoredSettings;
                    // The same rule as a merge: TailoredFor.
                    foreach (var profileName in MoonfinUserSettings.ValidProfiles)
                    {
                        var keys = TailoredFor(old, profileName);
                        var from = profileName == "global" ? old.Global : old.GetProfile(profileName);
                        var to = profileName == "global" ? clean.Global : clean.GetProfile(profileName);
                        if (keys.Count == 0 || (from == null && to == null)) continue;
                        to ??= new MoonfinSettingsProfile();
                        foreach (var prop in ProfileProps)
                        {
                            if (!keys.Contains(ProfileJsonNames[prop.Name])) continue;
                            // A device default mustn't cover what's tailored for all devices.
                            var value = from == null ? null : prop.GetValue(from);
                            prop.SetValue(to, value);
                            if (value != null) kept++;
                        }
                        clean.SetProfile(profileName, to);
                    }
                    PruneTailored(clean);
                }

                var json = JsonSerializer.Serialize(clean, _jsonOptions);
                await Task.Run(() => AtomicFile.WriteAllText(filePath, json)).ConfigureAwait(false);
                saveGeneration = NextSaveGeneration(userId);
                // Counted only once the reset is written.
                if (tailoredKept != null) tailoredKept.Count += kept;
            }
            finally
            {
                _lock.Release();
            }

            return (clean, saveGeneration);
        }

        private static MoonfinSettingsProfile CloneProfile(MoonfinSettingsProfile source)
        {
            var clone = new MoonfinSettingsProfile();
            foreach (var prop in ProfileProps)
            {
                var value = prop.GetValue(source);
                if (value != null) prop.SetValue(clone, value);
            }
            return clone;
        }

        public async Task DeleteUserSettingsAsync(Guid userId)
        {
            var filePath = GetUserSettingsPath(userId);
            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Takes the backup with it, otherwise a deleted user's settings could come back
                // through recovery.
                AtomicFile.DeleteWithSidecars(filePath);
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task DeleteProfileAsync(Guid userId, string profileName)
        {
            if (string.Equals(profileName, "global", StringComparison.OrdinalIgnoreCase)) return;
            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                var filePath = GetUserSettingsPath(userId);
                var settings = await Task.Run(() => ReadSettingsWithRecovery(filePath, throwIfUnreadable: true)).ConfigureAwait(false);
                if (settings == null) return;
                if (settings.NeedsMigration) settings = MigrateV1ToV2(settings);
                settings.SetProfile(profileName, null);
                PruneTailored(settings);
                settings.LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var json = JsonSerializer.Serialize(settings, _jsonOptions);
                await Task.Run(() => AtomicFile.WriteAllText(filePath, json)).ConfigureAwait(false);
            }
            finally
            {
                _lock.Release();
            }
        }

        // Settings that only survive as a backup still count as existing.
        public bool UserSettingsExist(Guid userId)
        {
            var path = GetUserSettingsPath(userId);
            return File.Exists(path) || File.Exists(AtomicFile.BackupPath(path));
        }

        /// <summary>
        /// One-time healing sweep over every stored settings file. Files corrupted by the
        /// in-place writes that shipped before AtomicFile are repaired through JsonSalvage when
        /// a usable prefix survives, and quarantined otherwise. Healthy files are left untouched.
        /// </summary>
        public async Task<HealSummary> HealDataFilesAsync(CancellationToken cancellationToken)
        {
            (bool Ok, string Healed) Salvage(string raw) =>
                (JsonSalvage.TrySalvage(raw, ValidateSalvagedEnvelope, out var healed), healed);

            var summary = await FileHealer.HealDirectoryAsync(
                _dataPath,
                Path.Combine(_dataPath, "quarantine", "settings"),
                _lock,
                ValidateSalvagedEnvelope,
                Salvage,
                cancellationToken).ConfigureAwait(false);

            foreach (var note in summary.Notes)
            {
                _logger.Warn("Settings heal: {0}", note);
            }

            return summary;
        }

        // The floor a salvaged envelope must clear before it replaces the corrupt file: it has
        // to deserialize, carry a known schema version, and hold either a device profile or the
        // v1 flat fields the lazy migration understands. Anything reduced to bare metadata is
        // the same as data loss, so it goes to quarantine where the bytes stay recoverable by
        // hand.
        private bool ValidateSalvagedEnvelope(string text)
        {
            try
            {
                var envelope = JsonSerializer.Deserialize<MoonfinUserSettings>(text, _jsonOptions);
                if (envelope == null || envelope.SchemaVersion < 1 || envelope.SchemaVersion > 2)
                {
                    return false;
                }

                return envelope.Global != null ||
                    envelope.Desktop != null ||
                    envelope.Mobile != null ||
                    envelope.Tv != null ||
                    envelope.NeedsMigration;
            }
            catch
            {
                return false;
            }
        }

        private MoonfinUserSettings MigrateV1ToV2(MoonfinUserSettings v1)
        {
            var global = new MoonfinSettingsProfile();
            var profileProps = ProfileProps;
            var v1Props = UserSettingsProps;

            foreach (var profileProp in profileProps)
            {
                var v1Prop = System.Array.Find(v1Props, p => p.Name == profileProp.Name && p.DeclaringType == typeof(MoonfinUserSettings));
                if (v1Prop != null)
                {
                    var value = v1Prop.GetValue(v1);
                    if (value != null) profileProp.SetValue(global, value);
                }
            }

            return new MoonfinUserSettings
            {
                SchemaVersion = 2,
                LastUpdated = v1.LastUpdated,
                LastUpdatedBy = v1.LastUpdatedBy,
                SyncEnabled = true,
                Global = global
            };
        }

        private static readonly (string Name, Func<MoonfinUserSettings, MoonfinSettingsProfile?> Get)[] HidingProfiles =
        {
            ("global", s => s.Global),
            ("desktop", s => s.Desktop),
            ("mobile", s => s.Mobile),
            ("tv", s => s.Tv),
        };

        /// <summary>
        /// Content hiding is a global preference, so each profile's hidden lists get lifted into
        /// the global one. Everything a profile pushed is merged in, anything its baseline still
        /// lists that the push leaves out counts as unhidden and is dropped, and hides it hasn't
        /// pulled yet are left alone. The stored global maps are passed in because a push to the
        /// global profile overwrites them in place before this runs.
        /// </summary>
        private static void MoveContentHidingToGlobal(
            MoonfinUserSettings settings,
            string? storedContinueWatching,
            string? storedNextUp)
        {
            if (settings.Global == null)
            {
                settings.Global = new MoonfinSettingsProfile();
            }

            var hiddenContinueWatching = MergeHiddenEntries(
                settings,
                storedContinueWatching,
                p => p.HiddenContinueWatchingItems,
                b => b.ContinueWatching,
                (b, v) => b.ContinueWatching = v);

            if (hiddenContinueWatching != null)
            {
                settings.Global.HiddenContinueWatchingItems = hiddenContinueWatching;
            }

            var hiddenNextUp = MergeHiddenEntries(
                settings,
                storedNextUp,
                p => p.HiddenNextUpSeries,
                b => b.NextUpSeries,
                (b, v) => b.NextUpSeries = v);

            if (hiddenNextUp != null)
            {
                settings.Global.HiddenNextUpSeries = hiddenNextUp;
            }

            var devices = new[] { settings.Desktop, settings.Mobile, settings.Tv };
            foreach (var device in devices)
            {
                if (device == null) continue;
                device.HiddenContinueWatchingItems = null;
                device.HiddenNextUpSeries = null;
            }
        }

        /// <summary>
        /// Folds every profile's push of one hidden map into the stored global value. Null when no
        /// profile pushed the field, so a partial save leaves what is on file alone.
        /// </summary>
        private static string? MergeHiddenEntries(
            MoonfinUserSettings settings,
            string? stored,
            Func<MoonfinSettingsProfile, string?> selector,
            Func<HiddenContentBaseline, string?> readBaseline,
            Action<HiddenContentBaseline, string?> writeBaseline)
        {
            var merged = ParseHiddenEntries(stored);
            var pushed = false;

            foreach (var (name, get) in HidingProfiles)
            {
                var profile = get(settings);
                if (profile == null) continue;

                var value = selector(profile);
                if (value == null) continue;

                // The global profile is where the stored map lives, so it only counts as a push
                // when a client sent something other than what was already on file.
                if (name == "global" && value == stored) continue;

                pushed = true;
                var entries = ParseHiddenEntries(value);

                string? baseline = null;
                if (settings.HiddenContentBaselines != null &&
                    settings.HiddenContentBaselines.TryGetValue(name, out var known))
                {
                    baseline = readBaseline(known);
                }

                foreach (var key in ParseHiddenEntries(baseline).Keys)
                {
                    if (!entries.ContainsKey(key))
                    {
                        merged.Remove(key);
                    }
                }

                foreach (var pair in entries)
                {
                    if (!merged.TryGetValue(pair.Key, out var existingDate) ||
                        IsLaterHide(pair.Value, existingDate))
                    {
                        merged[pair.Key] = pair.Value;
                    }
                }

                writeBaseline(BaselineFor(settings, name), value);
            }

            return pushed ? JsonSerializer.Serialize(merged) : null;
        }

        private static HiddenContentBaseline BaselineFor(MoonfinUserSettings settings, string profileName)
        {
            if (settings.HiddenContentBaselines == null)
            {
                settings.HiddenContentBaselines = new Dictionary<string, HiddenContentBaseline>();
            }

            if (!settings.HiddenContentBaselines.TryGetValue(profileName, out var baseline))
            {
                baseline = new HiddenContentBaseline();
                settings.HiddenContentBaselines[profileName] = baseline;
            }

            return baseline;
        }

        /// <summary>
        /// Whether one hide timestamp is later than another. Clients write ISO-8601, but the field
        /// is free-form, so anything that won't parse falls back to comparing the text.
        /// </summary>
        private static bool IsLaterHide(string candidate, string existing)
        {
            if (DateTimeOffset.TryParse(candidate, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var candidateAt) &&
                DateTimeOffset.TryParse(existing, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var existingAt))
            {
                return candidateAt > existingAt;
            }

            return string.Compare(candidate, existing, StringComparison.Ordinal) > 0;
        }

        private static Dictionary<string, string> ParseHiddenEntries(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return new Dictionary<string, string>();
            }

            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(value)
                    ?? new Dictionary<string, string>();
            }
            catch (JsonException)
            {
                return new Dictionary<string, string>();
            }
        }

        private static void MergeProfile(MoonfinSettingsProfile existing, MoonfinSettingsProfile incoming)
        {
            // An older client that syncs homeRowOrder but not homeSections should clear the stale
            // sections so the two layout fields can't drift apart.
            if (incoming.HomeSections == null && incoming.HomeRowOrder != null)
            {
                existing.HomeSections = null;
            }

            foreach (var prop in ProfileProps)
            {
                var incomingValue = prop.GetValue(incoming);
                if (incomingValue == null) continue;

                // Older clients push empty API keys, which should not wipe a stored key.
                if (incomingValue is string text
                    && prop.Name.Contains("ApiKey", StringComparison.Ordinal)
                    && (string.IsNullOrWhiteSpace(text) || text == "null")) continue;

                prop.SetValue(existing, incomingValue);
            }
        }

        private MoonfinUserSettings MergeSettings(MoonfinUserSettings? existing, MoonfinUserSettings incoming)
        {
            if (existing == null) return incoming;

            if (incoming.SyncEnabled != existing.SyncEnabled) existing.SyncEnabled = incoming.SyncEnabled;

            if (incoming.Global != null)
            {
                if (existing.Global == null) existing.Global = incoming.Global;
                else MergeProfile(existing.Global, incoming.Global);
            }
            if (incoming.Desktop != null)
            {
                if (existing.Desktop == null) existing.Desktop = incoming.Desktop;
                else MergeProfile(existing.Desktop, incoming.Desktop);
            }
            if (incoming.Mobile != null)
            {
                if (existing.Mobile == null) existing.Mobile = incoming.Mobile;
                else MergeProfile(existing.Mobile, incoming.Mobile);
            }
            if (incoming.Tv != null)
            {
                if (existing.Tv == null) existing.Tv = incoming.Tv;
                else MergeProfile(existing.Tv, incoming.Tv);
            }

            var props = UserSettingsProps;
            foreach (var prop in props)
            {
                if (prop.Name is "LastUpdated" or "LastUpdatedBy" or "SchemaVersion" or "SyncEnabled"
                    or "Global" or "Desktop" or "Mobile" or "Tv" or "NeedsMigration" or "TailoredSettings") continue;

                var incomingValue = prop.GetValue(incoming);
                if (incomingValue != null) prop.SetValue(existing, incomingValue);
            }

            return existing;
        }

        private static bool HasAnyProfileValues(MoonfinSettingsProfile profile)
        {
            foreach (var prop in ProfileProps)
                if (prop.GetValue(profile) != null) return true;
            return false;
        }

        private long NextSaveGeneration(Guid userId) =>
            _userSaveGenerations.AddOrUpdate(userId, 1, (_, previous) => previous + 1);

        /// <summary>
        /// Moves HidePlayedInLatest to match every user who inherits a Hide Watched admin default,
        /// after an admin changes one. A user who saves while this runs keeps their own value.
        /// </summary>
        internal async Task SyncHideWatchedForAffectedUsersAsync(CancellationToken cancellationToken = default)
        {
            var userManager = PluginServices.UserManager;
            if (userManager == null) return;

            MediaBrowser.Controller.Entities.User[]? users;
            try { users = userManager.GetUserList(new UserQuery()); }
            catch (Exception ex)
            {
                _logger.Warn("Could not list users to apply the Hide Watched default: " + ex.Message);
                return;
            }

            if (users == null) return;

            foreach (var user in users)
            {
                if (cancellationToken.IsCancellationRequested) return;
                if (user == null || user.Id == Guid.Empty) continue;

                try
                {
                    var expectedGeneration = _userSaveGenerations.GetOrAdd(user.Id, 0L);
                    var settings = ReadSettingsWithRecovery(GetUserSettingsPath(user.Id), throwIfUnreadable: false) ?? new MoonfinUserSettings();
                    var hideWatched = ResolveHideWatchedWithDefaults(settings, "global");
                    if (hideWatched.HasValue)
                    {
                        await SyncNativeHideWatchedAsync(user.Id, hideWatched.Value, expectedGeneration).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Debug("Skipping the Hide Watched default for user " + user.Id + ": " + ex.Message);
                }
            }
        }

        private MoonfinSettingsProfile? GetAdminDefaultsForProfile(string profileName) =>
            AdminDefaultsOverrideForTesting != null
                ? AdminDefaultsOverrideForTesting(profileName)
                : AdminDefaultsFor(profileName);

        /// <summary>
        /// The Hide Watched value for a user's single HidePlayedInLatest. When neither the active
        /// or global profile nor the admin global default sets one, any device that hides watched
        /// items wins over one that shows them.
        /// </summary>
        internal bool? ResolveHideWatchedWithDefaults(MoonfinUserSettings settings, string? activeProfileName)
        {
            var profileName = string.IsNullOrEmpty(activeProfileName) ? "global" : activeProfileName!;
            var resolved = ResolveProfile(settings, profileName);
            if (resolved.HideWatchedInRecentRows.HasValue) return resolved.HideWatchedInRecentRows;
            if (settings.Global?.HideWatchedInRecentRows.HasValue == true) return settings.Global.HideWatchedInRecentRows;

            var deviceValue = AnyDeviceHides(
                settings.Tv?.HideWatchedInRecentRows,
                settings.Desktop?.HideWatchedInRecentRows,
                settings.Mobile?.HideWatchedInRecentRows);
            if (deviceValue.HasValue) return deviceValue;

            var adminDefault = GetAdminDefaultsForProfile(profileName)?.HideWatchedInRecentRows
                ?? GetAdminDefaultsForProfile("global")?.HideWatchedInRecentRows;
            if (adminDefault.HasValue) return adminDefault;

            return AnyDeviceHides(
                GetAdminDefaultsForProfile("tv")?.HideWatchedInRecentRows,
                GetAdminDefaultsForProfile("desktop")?.HideWatchedInRecentRows,
                GetAdminDefaultsForProfile("mobile")?.HideWatchedInRecentRows);
        }

        private static bool? AnyDeviceHides(params bool?[] values) =>
            values.Any(v => v == true) ? true : values.Any(v => v == false) ? false : (bool?)null;

        private async Task SyncHideWatchedAsync(Guid userId, MoonfinUserSettings settings, string? activeProfileName, long saveGeneration)
        {
            var hideWatched = ResolveHideWatchedWithDefaults(settings, activeProfileName);
            if (hideWatched.HasValue)
            {
                await SyncNativeHideWatchedAsync(userId, hideWatched.Value, saveGeneration).ConfigureAwait(false);
            }
        }

        private async Task SyncNativeHideWatchedAsync(Guid userId, bool hideWatched, long expectedSaveGeneration)
        {
            var syncGate = _nativeSyncLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
            BeforeNativeSyncWaitForTesting?.Invoke(userId);
            await syncGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_userSaveGenerations.TryGetValue(userId, out var currentGeneration) &&
                    currentGeneration != expectedSaveGeneration)
                {
                    return;
                }

                var userManager = PluginServices.UserManager;
                var user = userManager?.GetUserById(userId);
                if (userManager == null || user == null) return;

                var userConfig = userManager.GetUserConfiguration(user);
                if (userConfig != null && userConfig.HidePlayedInLatest != hideWatched)
                {
                    userConfig.HidePlayedInLatest = hideWatched;
                    userManager.UpdateConfiguration(user, userConfig);
                }
            }
            catch (Exception ex)
            {
                _logger.Debug("Could not sync HidePlayedInLatest for user " + userId + ": " + ex.Message);
            }
            finally
            {
                syncGate.Release();
            }
        }
    }

    /// <summary>Counts the tailored settings an apply left alone, for the admin page's result.</summary>
    public sealed class TailoredKeptCounter
    {
        public int Count { get; set; }
    }
}
