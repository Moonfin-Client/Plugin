using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using Emby.Plugins.Moonfin.Models;
using MediaBrowser.Model.Plugins;
using Moonfin.Games;
using Moonfin.PosterBadges;

namespace Emby.Plugins.Moonfin
{
    public class PluginConfiguration : BasePluginConfiguration, IGamesConfig
    {
        public bool EnableSettingsSync { get; set; } = true;

        public bool SeerrEnabled { get; set; } = false;

        /// <summary>Seerr server URL for server-to-server calls. Example: http://seerr:5055</summary>
        public string? SeerrUrl { get; set; }

        /// <summary>Optional display name override. Leave empty to auto-detect.</summary>
        public string? SeerrDisplayName { get; set; }

        /// <summary>Shared secret Seerr must present (header or query) when calling the Moonfin webhook. Auto-generated on first load if empty.</summary>
        public string? SeerrWebhookSecret { get; set; }

        /// <summary>Optional public base URL of this server (scheme + host, no trailing slash) used to build the webhook URL Seerr calls. Falls back to the server's own address when empty. Example: https://emby.example.com</summary>
        public string? PublicServerUrl { get; set; }

        /// <summary>Shows a Leaving Soon row to every user with the movies and series nobody added to, played or kept for a while, with a countdown and a Keep button. It only warns: Moonfin never deletes anything.</summary>
        public bool LeavingSoonEnabled { get; set; }

        /// <summary>Days a title goes without an add, a play or a Keep before its countdown starts, from 1 to 3650.</summary>
        public int LeavingSoonInactiveDays { get; set; } = 90;

        /// <summary>How many days the countdown runs, from 1 to 365.</summary>
        public int LeavingSoonGraceDays { get; set; } = 14;

        /// <summary>Keeps the Keep button to server admins. Everyone still sees the row.</summary>
        public bool LeavingSoonKeepAdminsOnly { get; set; }

        /// <summary>Emby library ids the row covers. Empty means every movie and show library.</summary>
        public List<string> LeavingSoonLibraryIds { get; set; } = new List<string>();

        /// <summary>Lets users ask for a movie or show to be deleted. An admin approves each request with a date, and the title then shows in the Leaving Soon row until then. Off by default.</summary>
        public bool LeavingSoonRequestsEnabled { get; set; }

        /// <summary>Lets the "Moonfin Leaving Soon Delete" task delete the titles an admin scheduled, files included. Nothing else is ever deleted. Off by default.</summary>
        public bool LeavingSoonDeleteEnabled { get; set; }

        /// <summary>With the delete on, the task only writes "would delete" to the log. An admin has to turn this off for anything to be deleted. On by default.</summary>
        public bool LeavingSoonDeleteDryRun { get; set; } = true;

        /// <summary>Keeps the Sonarr and Radarr calendar to server admins.</summary>
        public bool CalendarAdminsOnly { get; set; }

        /// <summary>How many days before today the calendar can reach.</summary>
        public int CalendarDaysBack { get; set; } = 14;

        /// <summary>How many days after today the calendar can reach.</summary>
        public int CalendarDaysAhead { get; set; } = 90;

        /// <summary>How long an arr calendar answer is reused before the arr is asked again. 0 asks every time.</summary>
        public int CalendarCacheMinutes { get; set; } = 5;

        /// <summary>Also reads the 4K Sonarr and Radarr servers set up in Seerr for the calendar. When Seerr has only 4K servers for Sonarr or for Radarr, those are read either way.</summary>
        public bool ArrInclude4kServers { get; set; } = true;

        /// <summary>Tells the requester and every admin when a Radarr or Sonarr download for a request gets stuck.</summary>
        public bool StuckDownloadNotify { get; set; }

        /// <summary>How many hours a download can sit stalled before it counts as stuck.</summary>
        public int StuckDownloadStalledHours { get; set; } = 6;

        /// <summary>Firebase service-account JSON, pasted by the admin, used to mint FCM access tokens for direct push delivery. Secret: never logged. Leave empty to use the hosted relay instead.</summary>
        public string? FcmServiceAccountJson { get; set; }

        /// <summary>Optional path to a Firebase service-account JSON file on the server. When both this and FcmServiceAccountJson are set, the file path wins.</summary>
        public string? FcmServiceAccountPath { get; set; }

        /// <summary>The relay key this build was stamped with, or empty when it was built without one. Set by passing -p:MoonfinRelayAppKey=... at build time, which the build scripts read from a gitignored .env. A build without a key simply leaves push disabled.</summary>
        private static readonly string BuiltInRelayAppKey =
            typeof(PluginConfiguration).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "MoonfinRelayAppKey")?.Value
            ?? string.Empty;

        /// <summary>What a user's notification switches start at until they change them. Null leaves the built-in default: on for requests, request updates, issues and recordings, off for new media.</summary>
        public bool? DefaultNotifyOnNewRequests { get; set; }
        public bool? DefaultNotifyOnLibraryAdded { get; set; }
        public bool? DefaultNotifyOnIssues { get; set; }
        public bool? DefaultNotifyOnNewMedia { get; set; }
        public bool? DefaultNotifyOnRecordings { get; set; }

        /// <summary>"all" or "watching" (only shows the user is watching or has favorited). Null means all.</summary>
        public string? DefaultNewMediaScope { get; set; }

        /// <summary>URL of the hosted push relay that holds the shared service account and forwards to FCM. The plugin posts tokens plus payload here by default so self-hosters need no service account.</summary>
        public string PushRelayUrl { get; set; } = "https://push.moonfin.io/send";

        /// <summary>Whether push may go through the hosted relay. When off, push only works with a service account configured.</summary>
        public bool PushRelayEnabled { get; set; } = true;

        /// <summary>Optional override for the relay app key, for anyone running their own relay. When empty the key stamped into the build is used. Secret: never logged.</summary>
        public string? PushRelayAppKey { get; set; }

        /// <summary>Admin wording for notifications, by template key. Blank fields keep the built-in text.</summary>
        public List<NotificationTemplateOverride> NotificationTemplates { get; set; } = new List<NotificationTemplateOverride>();

        /// <summary>Effective relay app key: the admin override when set, otherwise whatever this build was stamped with. Returns null when neither is available, meaning the relay isn't usable.</summary>
        public string? GetRelayAppKey()
        {
            var key = !string.IsNullOrWhiteSpace(PushRelayAppKey) ? PushRelayAppKey : BuiltInRelayAppKey;
            if (string.IsNullOrWhiteSpace(key))
                return null;
            return key;
        }

        /// <summary>True when a service account is configured (inline JSON or file path) for direct FCM sends.</summary>
        public bool HasServiceAccount =>
            !string.IsNullOrWhiteSpace(FcmServiceAccountPath) ||
            !string.IsNullOrWhiteSpace(FcmServiceAccountJson);

        /// <summary>True when push can run: either a service account (direct self-hosted send) or the relay is turned on and has a usable key (hosted default send).</summary>
        public bool PushEnabled => HasServiceAccount || (PushRelayEnabled && GetRelayAppKey() != null);

        /// <summary>Resolves the effective service-account JSON, preferring the file path when set. Returns null when neither source yields usable content.</summary>
        public string? GetFcmServiceAccountJson()
        {
            if (!string.IsNullOrWhiteSpace(FcmServiceAccountPath))
            {
                try
                {
                    if (System.IO.File.Exists(FcmServiceAccountPath))
                    {
                        var fromFile = System.IO.File.ReadAllText(FcmServiceAccountPath);
                        if (!string.IsNullOrWhiteSpace(fromFile)) return fromFile;
                    }
                }
                catch
                {
                    // Fall through to the inline value on any read error.
                }
            }

            return string.IsNullOrWhiteSpace(FcmServiceAccountJson) ? null : FcmServiceAccountJson;
        }

        /// <summary>Ensures a webhook secret exists, generating one when empty. Returns true when a value was created so the caller can persist the change.</summary>
        public bool EnsureWebhookSecret()
        {
            if (string.IsNullOrWhiteSpace(SeerrWebhookSecret))
            {
                SeerrWebhookSecret = Guid.NewGuid().ToString("N");
                return true;
            }

            return false;
        }

        /// <summary>Server-wide MDBList API key shared with all users.</summary>
        public string? MdblistApiKey { get; set; }

        /// <summary>Server-wide TMDB API key shared with all users.</summary>
        public string? TmdbApiKey { get; set; }

        /// <summary>Fetch and cache MDBList official lists on a schedule so clients can show them as home rows. Uses the server-wide MDBList key above.</summary>
        public bool MdblistOfficialListsEnabled { get; set; } = true;

        /// <summary>Maximum number of items cached per official list (250 covers charts like IMDb Top 250).</summary>
        public int MdblistOfficialListsMaxItems { get; set; } = 250;

        /// <summary>Rank the similar items Moonfin apps show with Moonfin Recommends. Off hands them back to Emby's own similar items.</summary>
        public bool RecommendationsProviderEnabled { get; set; } = true;

        /// <summary>Pre-warm the studio-logo cache from TMDB on a schedule so detail screens can show production-company logos. Uses the server-wide TMDB key above.</summary>
        public bool StudioLogosEnabled { get; set; } = true;

        /// <summary>How long a cached studio logo stays fresh before the sync refetches it.</summary>
        public int StudioLogosMaxAgeDays { get; set; } = 30;

        /// <summary>
        /// Plain sentence search for clients ("90s movie about a kid pulled into a board game"). Off
        /// by default: turning it on downloads a small model and indexes the library and, with the
        /// TMDB key above, the most popular TMDB titles for Seerr.
        /// </summary>
        public bool SmartSearchEnabled { get; set; }

        /// <summary>
        /// "english" for the small model, or "multilingual" for one that understands searches in about
        /// 100 languages at the cost of a bigger download and a slower first build.
        /// </summary>
        public string SmartSearchModel { get; set; } = "english";

        /// <summary>
        /// Adds TV episodes to the smart search index, so a plot like "the episode where Homer becomes a
        /// bodyguard" finds the episode. Off by default, since big TV libraries make the build much longer.
        /// </summary>
        public bool SmartSearchEpisodes { get; set; }

        /// <summary>Classifies anime episodes as canon, mixed or filler from animefillerlist.com, which needs no account or key.</summary>
        public bool AnimeMarkersEnabled { get; set; }

        /// <summary>Emby library ids to look for anime in. Empty means every library.</summary>
        public List<string> AnimeMarkerLibraryIds { get; set; } = new List<string>();

        /// <summary>Also asks MyAnimeList which episodes are recaps, since AnimeFillerList has no recap category.</summary>
        public bool AnimeMarkerRecapLookup { get; set; } = true;

        /// <summary>How long a cached show stays fresh, which mostly governs how quickly an airing show picks up new episodes.</summary>
        public int AnimeMarkerMaxAgeDays { get; set; } = 30;

        /// <summary>Writes every marker request and its answer to a dedicated log.</summary>
        public bool AnimeMarkerVerboseLogging { get; set; }

        /// <summary>Marks episodes Subbed or Dubbed from the languages of their audio tracks.</summary>
        public bool AnimeAudioMarkersEnabled { get; set; }

        public bool AnimeAudioMarkersMovies { get; set; }

        /// <summary>Reports a file holding both Japanese audio and a dub as Subbed/Dubbed rather than just Dubbed.</summary>
        public bool AnimeAudioSeparateDualAudio { get; set; }

        /// <summary>Treats every item in the selected libraries as anime, for libraries that hold nothing else.</summary>
        public bool AnimeAudioTrustSelectedLibraries { get; set; }

        /// <summary>"below", "beside" or "thumbnail". The server only passes it along to clients.</summary>
        public string AnimeMarkerPlacement { get; set; } = "below";

        /// <summary>"full" or "short" wording for the Anime markers pills.</summary>
        public string AnimeAudioLabelStyle { get; set; } = "full";

        public bool AnimeMarkerShowFiller { get; set; } = true;

        public bool AnimeMarkerShowMixed { get; set; } = true;

        public bool AnimeMarkerShowRecap { get; set; } = true;

        /// <summary>Off by default, since nearly every episode of most anime is manga canon.</summary>
        public bool AnimeMarkerShowMangaCanon { get; set; }

        /// <summary>Off by default for the same reason as manga canon.</summary>
        public bool AnimeMarkerShowAnimeCanon { get; set; }

        /// <summary>
        /// Labels Moonfin clients draw on posters, each shown when its conditions hold for the
        /// item's file. Empty by default, so no poster gets a badge until the admin adds a rule.
        /// </summary>
        public List<PosterBadgeRule> PosterBadgeRules { get; set; } = new List<PosterBadgeRule>();

        /// <summary>
        /// The look a label gets where its rule leaves a setting empty. Null until the admin
        /// saves the Labels tab, and read as the standard look.
        /// </summary>
        public PosterBadgeDefaults? PosterBadgeDefaults { get; set; }

        /// <summary>Optional default server URL shown in the Moonfin web Add Server dialog.</summary>
        public string? WebDefaultServerUrl { get; set; }

        /// <summary>Optional forced server URL for Moonfin web plugin mode auto-connect.</summary>
        public string? WebForcedServerUrl { get; set; }

        public bool WebEnableWebRtcScan { get; set; } = true;

        /// <summary>Lets Moonfin clients upload diagnostic and crash reports into the server's log folder, where they appear in Dashboard > Logs.</summary>
        public bool EnableClientLogUpload { get; set; } = true;

        /// <summary>
        /// Watches Live TV recordings and tags the ones that come out incomplete. The other Live TV
        /// recording settings only act while this is on.
        /// </summary>
        public bool LiveTvDetectIncompleteRecordings { get; set; } = true;

        /// <summary>Tracks which users own each Live TV timer, series rule and recording, for My Recordings.</summary>
        public bool LiveTvRecordingOwners { get; set; } = true;

        /// <summary>When a Live TV recording comes out incomplete, schedule the earliest later showing of the same episode.</summary>
        public bool LiveTvAutoRecordCompleteShowing { get; set; }

        /// <summary>A recording written for less than this percentage of its padded schedule is incomplete.</summary>
        public int LiveTvIncompleteThresholdPercent { get; set; } = 90;

        /// <summary>When a complete copy of an episode records, delete the copies of it tagged incomplete.</summary>
        public bool LiveTvDeleteIncompleteCopies { get; set; }

        /// <summary>Watch parties that Moonbase hosts. Rooms live in memory and chat is never written down.</summary>
        public bool WatchPartiesEnabled { get; set; } = true;

        public bool WatchPartyChat { get; set; } = true;

        public bool WatchPartyReactions { get; set; } = true;

        /// <summary>Lets users who opted in get a push when someone starts a party they can watch.</summary>
        public bool WatchPartyAlerts { get; set; } = true;

        /// <summary>Whether hosts may turn on "Everyone can control playback".</summary>
        public bool WatchPartyEveryoneControl { get; set; } = true;

        public int WatchPartyMaxMembers { get; set; } = 20;

        /// <summary>Admin-configured default settings. Users who haven't customized a setting inherit this value.</summary>
        public MoonfinSettingsProfile? DefaultUserSettings { get; set; }

        /// <summary>Admin defaults for desktop, mobile and TV devices. Each set value wins over DefaultUserSettings there.</summary>
        public MoonfinDeviceDefaults? DefaultDeviceSettings { get; set; }

        /// <summary>The admin defaults stored for one profile name, global or a device.</summary>
        public MoonfinSettingsProfile? GetDefaultsFor(string? profileName)
        {
            switch (profileName?.ToLowerInvariant())
            {
                case "tv": return DefaultDeviceSettings?.Tv;
                case "desktop": return DefaultDeviceSettings?.Desktop;
                case "mobile": return DefaultDeviceSettings?.Mobile;
                default: return DefaultUserSettings;
            }
        }

        /// <summary>
        /// Libraries added to each new user's My Media and Latest exclude lists, and to existing users'
        /// when the admin applies the defaults to them. Kept as Emby's numeric ids, which Moonfin
        /// clients match on and Emby's own apps ignore.
        /// </summary>
        public List<string> DefaultHiddenLibraryIds { get; set; } = new List<string>();

        /// <summary>
        /// Libraries added only to the Latest exclude list, so they stay in navigation but leave the
        /// recently added rows. Applied like <see cref="DefaultHiddenLibraryIds"/>, which already
        /// covers both lists.
        /// </summary>
        public List<string> DefaultHiddenFromLatestLibraryIds { get; set; } = new List<string>();

        /// <summary>Metadata index for uploaded custom themes stored in the plugin data folder.</summary>
        public List<UploadedThemeEntry> UploadedThemes { get; set; } = new List<UploadedThemeEntry>();

        /// <summary>
        /// Admin messages shown to users in the app. They are only a few KB of text, so they
        /// live in the config instead of the data folder.
        /// </summary>
        public List<ServerMessage> Messages { get; set; } = new List<ServerMessage>();

        // Retro games (EmulatorJS) configuration.
        public bool GamesEnabled { get; set; } = false;
        public List<string> GameLibraryIds { get; set; } = new List<string>();

        /// <summary>
        /// Serves Moonfin Web cross-origin isolated so PSP games can start in it. The player sends
        /// the isolation headers itself, but the web app embeds it in an iframe, and an iframe is
        /// only isolated when the page above it is. Off by default, since anything cross-origin
        /// added to the web client then has to allow isolation too.
        /// </summary>
        public bool GamesIsolateWebApp { get; set; } = false;

        /// <summary>
        /// Address of a RomM server whose games fill <see cref="GamesRommLibraryId"/>. The plugin
        /// talks to RomM itself, so apps never need to reach it.
        /// </summary>
        public string? GamesRommUrl { get; set; }

        /// <summary>A RomM client token with roms.read, platforms.read and firmware.read. It never leaves the server.</summary>
        public string? GamesRommToken { get; set; }

        /// <summary>The library (as the library picker reports its id) whose games come from RomM instead of its folders.</summary>
        public string? GamesRommLibraryId { get; set; }
        public string? GamesCoreDataUrl { get; set; }
        public string? GamesCoreZipUrl { get; set; }
        public bool GamesMetadataEnabled { get; set; } = true;
        public string GamesMetadataDbUrlBase { get; set; } =
            "https://cdn.jsdelivr.net/gh/libretro/libretro-database@master/rdb/";
        public bool GamesLaunchBoxEnabled { get; set; } = true;
        public string GamesLaunchBoxUrl { get; set; } =
            "https://gamesdb.launchbox-app.com/Metadata.zip";

        public string? GetEffectiveSeerrUrl() => NormalizeSeerrUrl(SeerrUrl);

        /// <summary>
        /// Normalizes a user-entered Seerr URL so downstream Uri parsing and string
        /// concatenation always receive a sane absolute http/https address. Trims
        /// whitespace and surrounding quotes, prepends http:// when no scheme is present
        /// (otherwise new Uri("seerr:5055") treats "seerr" as the scheme), strips trailing
        /// slashes, and validates the result. Returns null when empty or not http/https.
        /// </summary>
        public static string? NormalizeSeerrUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return null;

            var value = rawUrl.Trim().Trim('"', '\'').Trim();
            if (value.Length == 0) return null;

            if (value.IndexOf("://", StringComparison.Ordinal) < 0)
                value = "http://" + value;

            value = value.TrimEnd('/');

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return null;

            return value;
        }
    }

    /// <summary>An admin's own title and body for one kind of notification.</summary>
    public class NotificationTemplateOverride
    {
        public string Key { get; set; } = string.Empty;
        public string? Title { get; set; }
        public string? Body { get; set; }
    }

    /// <summary>
    /// The per-device admin defaults. A class rather than a dictionary, since the plugin configuration
    /// is stored as XML, and its JSON matches DefaultDeviceSettings on Moonbase for Silo and Plex.
    /// </summary>
    public class MoonfinDeviceDefaults
    {
        [JsonPropertyName("desktop")] public MoonfinSettingsProfile? Desktop { get; set; }
        [JsonPropertyName("mobile")] public MoonfinSettingsProfile? Mobile { get; set; }
        [JsonPropertyName("tv")] public MoonfinSettingsProfile? Tv { get; set; }
    }

    public class UploadedThemeEntry
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTimeOffset UploadedAtUtc { get; set; }
        public string? UploadedByUserId { get; set; }
        public string ChecksumSha256 { get; set; } = string.Empty;
    }

    /// <summary>
    /// One message the admin wrote for users to read in the app.
    /// </summary>
    public class ServerMessage
    {
        /// <summary>Highest number of messages kept. Older ones are dropped on save.</summary>
        public const int MaxStored = 50;

        /// <summary>Body length cap, so a huge paste cannot break the app layout.</summary>
        public const int MaxBodyLength = 2000;

        /// <summary>Title length cap, the same limit the config page puts on its field.</summary>
        public const int MaxTitleLength = 120;

        public const string ColorGreen = "green";
        public const string ColorRed = "red";
        public const string ColorYellow = "yellow";
        public const string ColorBlue = "blue";
        public const string ColorWhite = "white";

        /// <summary>Only marks the menu button as unread.</summary>
        public const string DeliveryInbox = "inbox";

        /// <summary>Opens the message window once, until the user reads it.</summary>
        public const string DeliveryPopup = "popup";

        public const string AudienceAll = "all";
        public const string AudienceUsers = "users";
        public const string AudienceAdmins = "admins";

        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string Color { get; set; } = ColorWhite;
        public string Delivery { get; set; } = DeliveryInbox;
        public string? ActionLabel { get; set; }
        public string? ActionUrl { get; set; }

        /// <summary>When the message starts showing. Null means right away.</summary>
        public DateTime? StartUtc { get; set; }

        /// <summary>When the message stops showing. Null means never.</summary>
        public DateTime? EndUtc { get; set; }

        public string Audience { get; set; } = AudienceAll;

        /// <summary>User IDs to show this to. Only used when Audience is "users".</summary>
        public List<string> TargetUserIds { get; set; } = new List<string>();

        public DateTime CreatedUtc { get; set; }
        public string? CreatedByUserId { get; set; }

        /// <summary>
        /// True when this message should show right now, for this user.
        /// </summary>
        public bool IsVisibleTo(Guid userId, bool isAdmin, DateTime nowUtc)
        {
            if (StartUtc.HasValue && nowUtc < StartUtc.Value)
                return false;

            if (EndUtc.HasValue && nowUtc >= EndUtc.Value)
                return false;

            return Audience switch
            {
                AudienceAdmins => isAdmin,
                AudienceUsers => TargetUserIds.Any(id =>
                    Guid.TryParse(id, out var target) && target == userId),
                _ => true
            };
        }

        /// <summary>
        /// Cleans admin input before it is saved. Bad values fall back to the default instead
        /// of being rejected, except the action URL which is dropped when it is not http or
        /// https.
        /// </summary>
        public void Sanitize()
        {
            // Strip before cutting, so trimming an emoji in half can't put a lone surrogate back.
            Title = XmlText.Truncate(XmlText.Sanitize(Title).Trim(), MaxTitleLength);
            Body = XmlText.Truncate(XmlText.Sanitize(Body).Trim(), MaxBodyLength);

            Color = Color switch
            {
                ColorGreen => ColorGreen,
                ColorRed => ColorRed,
                ColorYellow => ColorYellow,
                ColorBlue => ColorBlue,
                _ => ColorWhite
            };

            Delivery = Delivery == DeliveryPopup ? DeliveryPopup : DeliveryInbox;

            Audience = Audience switch
            {
                AudienceUsers => AudienceUsers,
                AudienceAdmins => AudienceAdmins,
                _ => AudienceAll
            };

            if (Audience != AudienceUsers)
            {
                TargetUserIds = new List<string>();
            }
            else
            {
                TargetUserIds = TargetUserIds
                    .Where(id => Guid.TryParse(id, out _))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            ActionLabel = XmlText.SanitizeOrNull(ActionLabel)?.Trim();
            ActionUrl = SanitizeActionUrl(ActionUrl);

            // A link with no label is useless to the user, and a label with no link does nothing.
            if (ActionUrl == null)
                ActionLabel = null;
            else if (ActionLabel == null)
                ActionUrl = null;

            // An end date before the start date would hide the message forever.
            if (StartUtc.HasValue && EndUtc.HasValue && EndUtc.Value <= StartUtc.Value)
                EndUtc = null;
        }

        /// <summary>
        /// Keeps only real http and https links. Anything else is dropped, since this URL gets
        /// opened on the user's device.
        /// </summary>
        private static string? SanitizeActionUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
                return null;

            var value = rawUrl.Trim().Trim('"', '\'').Trim();

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return null;

            // AbsoluteUri keeps the escaping the admin typed, where ToString would decode it.
            return uri.AbsoluteUri;
        }

        /// <summary>
        /// Drops expired messages, then the oldest ones if the list is still too long. Keeps
        /// the config file from growing forever without needing a scheduled task.
        /// </summary>
        public static void Prune(List<ServerMessage> messages)
        {
            var now = DateTime.UtcNow;
            messages.RemoveAll(m => m.EndUtc.HasValue && m.EndUtc.Value < now);

            if (messages.Count <= MaxStored)
                return;

            var extra = messages
                .OrderBy(m => m.CreatedUtc)
                .Take(messages.Count - MaxStored)
                .ToList();

            foreach (var message in extra)
                messages.Remove(message);
        }
    }
}
