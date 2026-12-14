using System.Reflection;
using System.Text.Json.Serialization;
using MediaBrowser.Model.Plugins;
using Moonfin.Games;
using Moonfin.PosterBadges;
using Moonfin.Server.Models;

namespace Moonfin.Server;

/// <summary>
/// Admin-level plugin configuration for Moonfin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration, IGamesConfig
{
    /// <summary>
    /// Enable settings sync across Moonfin clients.
    /// </summary>
    public bool EnableSettingsSync { get; set; } = true;

    /// <summary>
    /// Enable the websocket relay for clients that can't open TLS sockets, such as Roku.
    /// Lets them receive SyncPlay messages on https servers through long polling.
    /// </summary>
    public bool EnableSocketRelay { get; set; } = true;

    /// <summary>
    /// Enable Seerr integration for all users.
    /// </summary>
    public bool SeerrEnabled { get; set; } = false;

    /// <summary>
    /// Seerr server URL for server-to-server communication from Jellyfin.
    /// Example: http://seerr:5055 or http://192.168.50.20:5055
    /// </summary>
    public string? SeerrUrl { get; set; }

    /// <summary>
    /// Optional display name override (e.g., "Requests", "Media Requests").
    /// Leave empty to auto-detect based on server version.
    /// </summary>
    public string? SeerrDisplayName { get; set; }

    /// <summary>
    /// Shared secret Seerr must present (header or query) when calling the Moonfin
    /// webhook. Auto-generated on first load if empty.
    /// </summary>
    public string? SeerrWebhookSecret { get; set; }

    /// <summary>
    /// Optional public base URL of this server (scheme + host, no trailing slash) used to
    /// build the webhook URL Seerr calls. Falls back to the request origin when empty.
    /// Example: https://jellyfin.example.com
    /// </summary>
    public string? PublicServerUrl { get; set; }

    /// <summary>
    /// Shows a Leaving Soon row to every user with the movies and series nobody added to,
    /// played or kept for a while, with a countdown and a Keep button. It only warns: Moonfin
    /// never deletes anything.
    /// </summary>
    public bool LeavingSoonEnabled { get; set; }

    /// <summary>
    /// Days a title goes without an add, a play or a Keep before its countdown starts, from 1 to 3650.
    /// </summary>
    public int LeavingSoonInactiveDays { get; set; } = 90;

    /// <summary>
    /// How many days the countdown runs, from 1 to 365.
    /// </summary>
    public int LeavingSoonGraceDays { get; set; } = 14;

    /// <summary>
    /// Keeps the Keep button to server admins. Everyone still sees the row.
    /// </summary>
    public bool LeavingSoonKeepAdminsOnly { get; set; }

    /// <summary>
    /// Jellyfin library IDs (GUID strings) the row covers. When empty, every movie and show
    /// library is covered.
    /// </summary>
    public List<string> LeavingSoonLibraryIds { get; set; } = new();

    /// <summary>
    /// Lets users ask for a movie or show to be deleted. An admin approves each request with a
    /// date, and the title then shows in the Leaving Soon row until then. Off by default.
    /// </summary>
    public bool LeavingSoonRequestsEnabled { get; set; }

    /// <summary>
    /// Lets the "Moonfin Leaving Soon Delete" task delete the titles an admin scheduled, files
    /// included. Nothing else is ever deleted. Off by default.
    /// </summary>
    public bool LeavingSoonDeleteEnabled { get; set; }

    /// <summary>
    /// With the delete on, the task only writes "would delete" to the log. An admin has to turn
    /// this off for anything to be deleted. On by default.
    /// </summary>
    public bool LeavingSoonDeleteDryRun { get; set; } = true;

    /// <summary>
    /// Keeps the Sonarr and Radarr calendar to server admins.
    /// </summary>
    public bool CalendarAdminsOnly { get; set; }

    /// <summary>
    /// How many days before today the calendar can reach.
    /// </summary>
    public int CalendarDaysBack { get; set; } = 14;

    /// <summary>
    /// How many days after today the calendar can reach.
    /// </summary>
    public int CalendarDaysAhead { get; set; } = 90;

    /// <summary>
    /// How long an arr calendar answer is reused before the arr is asked again. 0 asks every time.
    /// </summary>
    public int CalendarCacheMinutes { get; set; } = 5;

    /// <summary>
    /// Also reads the 4K Sonarr and Radarr servers set up in Seerr for the calendar. When Seerr has
    /// only 4K servers for Sonarr or for Radarr, those are read either way.
    /// </summary>
    public bool ArrInclude4kServers { get; set; } = true;

    /// <summary>
    /// Tells the requester and every admin when a Radarr or Sonarr download for a request gets stuck.
    /// </summary>
    public bool StuckDownloadNotify { get; set; }

    /// <summary>
    /// How many hours a download can sit stalled before it counts as stuck.
    /// </summary>
    public int StuckDownloadStalledHours { get; set; } = 6;

    /// <summary>
    /// Server-wide MDBList API key shared with all users.
    /// Users who set their own key will use that instead.
    /// </summary>
    public string? MdblistApiKey { get; set; }

    /// <summary>
    /// Server-wide TMDB API key shared with all users.
    /// Users who set their own key will use that instead.
    /// </summary>
    public string? TmdbApiKey { get; set; }

    /// <summary>
    /// Fetch and cache MDBList official lists (curated charts) on a schedule so clients
    /// can show them as home rows. Uses the server-wide MDBList key above.
    /// </summary>
    public bool MdblistOfficialListsEnabled { get; set; } = true;

    /// <summary>
    /// Maximum number of items cached per official list. Caps cache size and API calls
    /// (250 covers charts like IMDb Top 250).
    /// </summary>
    public int MdblistOfficialListsMaxItems { get; set; } = 250;

    /// <summary>
    /// Register Moonfin Recommends with Jellyfin 12's similar items pipeline. When this is on,
    /// Moonfin scores recommendations for every client on the server, including the stock web
    /// client, and Jellyfin's own providers only fill in whatever slots Moonfin leaves empty.
    /// Turn it off to hand recommendations back to the server. Has no effect before Jellyfin 12,
    /// where the Moonfin endpoint is the only way to reach this scoring.
    /// </summary>
    public bool RecommendationsProviderEnabled { get; set; } = true;

    /// <summary>
    /// Fetch and cache TMDB studio (production company) logos on a schedule so clients
    /// can show them on the details screen. Uses the server-wide TMDB key above.
    /// </summary>
    public bool StudioLogosEnabled { get; set; } = true;

    /// <summary>
    /// How long a cached studio-logo entry stays fresh before the sync task refetches it.
    /// </summary>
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

    /// <summary>
    /// Watches Live TV recordings and tags the ones that come out incomplete. The other Live TV
    /// recording settings only act while this is on.
    /// </summary>
    public bool LiveTvDetectIncompleteRecordings { get; set; } = true;

    /// <summary>Tracks which users own each Live TV timer, series rule and recording, for My Recordings.</summary>
    public bool LiveTvRecordingOwners { get; set; } = true;

    /// <summary>
    /// When a Live TV recording comes out incomplete, schedule the earliest later showing of the
    /// same episode.
    /// </summary>
    public bool LiveTvAutoRecordCompleteShowing { get; set; } = false;

    /// <summary>
    /// A recording written for less than this percentage of its padded schedule is incomplete.
    /// </summary>
    public int LiveTvIncompleteThresholdPercent { get; set; } = 90;

    /// <summary>
    /// When a complete copy of an episode records, delete the copies of it tagged incomplete.
    /// </summary>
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

    // ---------------------------------------------------------------------
    // Anime filler, canon and recap markers
    // ---------------------------------------------------------------------

    /// <summary>
    /// Classifies anime episodes as manga canon, anime canon, mixed or filler so Moonfin
    /// clients can badge them. Data comes from animefillerlist.com, which needs no account
    /// or key. Off by default.
    /// </summary>
    public bool AnimeMarkersEnabled { get; set; }

    /// <summary>
    /// Jellyfin library IDs (GUID strings) to look for anime. When empty, every library
    /// is considered.
    /// </summary>
    public List<string> AnimeMarkerLibraryIds { get; set; } = new();

    /// <summary>
    /// Also ask MyAnimeList which episodes are recaps, which AnimeFillerList does not
    /// categorise. Best-effort and additive: when the lookup fails nothing is recorded, so
    /// the filler data is never held up by it.
    /// </summary>
    public bool AnimeMarkerRecapLookup { get; set; } = true;

    /// <summary>
    /// How long a cached show stays fresh before the sync task refetches it. A finished
    /// show's classifications never change, so this mostly governs how quickly a currently
    /// airing show picks up its new episodes.
    /// </summary>
    public int AnimeMarkerMaxAgeDays { get; set; } = 30;

    /// <summary>
    /// Enable verbose logging of every marker request a client makes and what it was answered with.
    /// This is a debug feature to help work out why a badge is or is not appearing.
    /// </summary>
    public bool AnimeMarkerVerboseLogging { get; set; }

    /// <summary>
    /// Enable the "Audio Markers" feature, which shows a badge on episodes that have
    /// multiple audio tracks (e.g., Japanese and English) so users can find them quickly.
    /// </summary>
    public bool AnimeAudioMarkersEnabled { get; set; }

    /// <summary>
    /// Extends the Subbed/Dubbed pills to movies, which have no series to hang off and so
    /// are opted in separately. Uses the same libraries and the same audio rules.
    /// </summary>
    public bool AnimeAudioMarkersMovies { get; set; }

    /// <summary>
    /// Reports a file holding both the Japanese audio and a dub as "Subbed/Dubbed" rather
    /// than just "Dubbed", since the viewer can have it either way. Off by default, which
    /// keeps the shorter label.
    /// </summary>
    public bool AnimeAudioSeparateDualAudio { get; set; }

    /// <summary>
    /// Treats every item in the selected libraries as anime, for libraries that hold nothing else.
    /// </summary>
    public bool AnimeAudioTrustSelectedLibraries { get; set; }

    /// <summary>
    /// Where a client should draw the pills on an episode row: "below" under the runtime,
    /// "beside" on the same line as it, or "thumbnail" over the episode image. Read by the
    /// clients; the server only passes it along.
    /// </summary>
    public string AnimeMarkerPlacement { get; set; } = "below";

    /// <summary>
    /// How a client should word the audio pills: "full" for Subbed / Dubbed / Subbed/Dubbed,
    /// or "short" for Sub / Dub / Sub/Dub.
    /// </summary>
    public string AnimeAudioLabelStyle { get; set; } = "full";

    // ---------------------------------------------------------------------
    // Which pills a client is allowed to draw
    // ---------------------------------------------------------------------

    /// <summary>Show a pill on episodes AnimeFillerList classes as filler.</summary>
    public bool AnimeMarkerShowFiller { get; set; } = true;

    /// <summary>Show a pill on episodes that mix source material with filler.</summary>
    public bool AnimeMarkerShowMixed { get; set; } = true;

    /// <summary>Show a pill on episodes MyAnimeList marks as recaps.</summary>
    public bool AnimeMarkerShowRecap { get; set; } = true;

    /// <summary>
    /// Show a pill on episodes adapted from the manga. Off by default: this is the ordinary
    /// case for most anime, so it puts a pill on nearly every episode.
    /// </summary>
    public bool AnimeMarkerShowMangaCanon { get; set; }

    /// <summary>
    /// Show a pill on episodes that are not in the manga but are part of the anime's own
    /// continuity. Off by default for the same reason as manga canon.
    /// </summary>
    public bool AnimeMarkerShowAnimeCanon { get; set; }

    // ---------------------------------------------------------------------
    // Poster badges
    // ---------------------------------------------------------------------

    /// <summary>
    /// Labels Moonfin clients draw on posters, each shown when its conditions hold for the
    /// item's file. Empty by default, so no poster gets a badge until the admin adds a rule.
    /// </summary>
    public List<PosterBadgeRule> PosterBadgeRules { get; set; } = new();

    /// <summary>
    /// The look a label gets where its rule leaves a setting empty. Null until the admin saves
    /// the Labels tab, and read as the standard look, so a fresh configuration stays all
    /// defaults for the backup check.
    /// </summary>
    public PosterBadgeDefaults? PosterBadgeDefaults { get; set; }

    /// <summary>
    /// Optional default server URL shown in the Moonfin web Add Server dialog.
    /// </summary>
    public string? WebDefaultServerUrl { get; set; }

    /// <summary>
    /// Optional forced server URL for Moonfin web plugin mode auto-connect.
    /// </summary>
    public string? WebForcedServerUrl { get; set; }

    /// <summary>
    /// Enable WebRTC private subnet scan when running Moonfin web plugin mode.
    /// </summary>
    public bool WebEnableWebRtcScan { get; set; } = true;

    /// <summary>
    /// Firebase service-account JSON, pasted by the admin, used to mint FCM access tokens
    /// for push delivery. This is a secret: it is never logged. Leave empty to disable push.
    /// </summary>
    public string? FcmServiceAccountJson { get; set; }

    /// <summary>
    /// Optional path to a Firebase service-account JSON file on the server. When both this
    /// and <see cref="FcmServiceAccountJson"/> are set, the file path wins.
    /// </summary>
    public string? FcmServiceAccountPath { get; set; }

    /// <summary>
    /// The relay key this build was stamped with, or empty when it was built without one.
    /// Set by passing -p:MoonfinRelayAppKey=... at build time, which the build scripts read
    /// from a gitignored .env. A build without a key simply leaves push disabled.
    /// </summary>
    private static readonly string BuiltInRelayAppKey =
        typeof(PluginConfiguration).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "MoonfinRelayAppKey")?.Value
        ?? string.Empty;

    /// <summary>
    /// What a user's notification switches start at until they change them. Null leaves the
    /// built-in default: on for requests, request updates, issues and recordings, off for new media.
    /// </summary>
    public bool? DefaultNotifyOnNewRequests { get; set; }

    public bool? DefaultNotifyOnLibraryAdded { get; set; }

    public bool? DefaultNotifyOnIssues { get; set; }

    public bool? DefaultNotifyOnNewMedia { get; set; }

    public bool? DefaultNotifyOnRecordings { get; set; }

    /// <summary>"all" or "watching" (only shows the user is watching or has favorited). Null means all.</summary>
    public string? DefaultNewMediaScope { get; set; }

    /// <summary>
    /// URL of the hosted push relay that holds the shared service account and forwards to FCM.
    /// The plugin POSTs tokens and payload here by default so self-hosters need no service account.
    /// </summary>
    public string PushRelayUrl { get; set; } = "https://push.moonfin.io/send";

    /// <summary>
    /// Whether push may go through the hosted relay. When off, push only works with a service
    /// account configured.
    /// </summary>
    public bool PushRelayEnabled { get; set; } = true;

    /// <summary>
    /// Optional override for the relay app key, for anyone running their own relay. When empty
    /// the key stamped into the build is used. This is a secret and is never logged.
    /// </summary>
    public string? PushRelayAppKey { get; set; }

    /// <summary>Admin wording for notifications, by template key. Blank fields keep the built-in text.</summary>
    public List<NotificationTemplateOverride> NotificationTemplates { get; set; } = new();

    /// <summary>
    /// Effective relay app key: the admin override when set, otherwise whatever this build was
    /// stamped with. Returns null when neither is available, meaning the relay isn't usable.
    /// </summary>
    public string? GetRelayAppKey()
    {
        var key = !string.IsNullOrWhiteSpace(PushRelayAppKey) ? PushRelayAppKey : BuiltInRelayAppKey;
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }

    /// <summary>
    /// True when a service account is configured (inline JSON or file path) for direct FCM sends.
    /// </summary>
    public bool HasServiceAccount =>
        !string.IsNullOrWhiteSpace(FcmServiceAccountPath) ||
        !string.IsNullOrWhiteSpace(FcmServiceAccountJson);

    /// <summary>
    /// True when push can run: either a service account (direct self-hosted send) or the relay
    /// is turned on and has a usable key (hosted default send).
    /// </summary>
    public bool PushEnabled =>
        HasServiceAccount ||
        (PushRelayEnabled && GetRelayAppKey() != null);

    /// <summary>
    /// Resolves the effective service-account JSON, preferring the file path when set.
    /// Returns null when neither source yields usable content.
    /// </summary>
    public string? GetFcmServiceAccountJson()
    {
        if (!string.IsNullOrWhiteSpace(FcmServiceAccountPath))
        {
            try
            {
                if (File.Exists(FcmServiceAccountPath))
                {
                    var fromFile = File.ReadAllText(FcmServiceAccountPath);
                    if (!string.IsNullOrWhiteSpace(fromFile))
                    {
                        return fromFile;
                    }
                }
            }
            catch
            {
                // Fall through to the inline value on any read error.
            }
        }

        return string.IsNullOrWhiteSpace(FcmServiceAccountJson) ? null : FcmServiceAccountJson;
    }

    /// <summary>
    /// Admin-configured default settings for all users.
    /// Users who haven't customized a setting will inherit this value.
    /// Users can override any default in their own Moonfin settings.
    /// </summary>
    public MoonfinSettingsProfile? DefaultUserSettings { get; set; }

    /// <summary>
    /// Admin defaults for desktop, mobile and TV devices. Each set value wins over
    /// <see cref="DefaultUserSettings"/> on that kind of device.
    /// </summary>
    public MoonfinDeviceDefaults? DefaultDeviceSettings { get; set; }

    /// <summary>The admin defaults stored for one profile name, global or a device.</summary>
    public MoonfinSettingsProfile? GetDefaultsFor(string? profileName) => profileName?.ToLowerInvariant() switch
    {
        "tv" => DefaultDeviceSettings?.Tv,
        "desktop" => DefaultDeviceSettings?.Desktop,
        "mobile" => DefaultDeviceSettings?.Mobile,
        _ => DefaultUserSettings
    };

    /// <summary>
    /// Libraries added to each new user's My Media and Latest exclude lists, and to existing users'
    /// when the admin applies the defaults to them.
    /// </summary>
    public List<string> DefaultHiddenLibraryIds { get; set; } = new();

    /// <summary>
    /// Libraries added only to the Latest exclude list, so they stay in navigation but leave the
    /// recently added rows. Applied like <see cref="DefaultHiddenLibraryIds"/>, which already
    /// covers both lists.
    /// </summary>
    public List<string> DefaultHiddenFromLatestLibraryIds { get; set; } = new();

    /// <summary>
    /// Metadata index for uploaded custom themes stored in the plugin data folder.
    /// </summary>
    public List<UploadedThemeEntry> UploadedThemes { get; set; } = new();

    /// <summary>
    /// Admin messages shown to users in the app. They are only a few KB of text, so they live
    /// in the config instead of the data folder.
    /// </summary>
    public List<ServerMessage> Messages { get; set; } = new();

    // ---------------------------------------------------------------------
    // Retro games (EmulatorJS) configuration
    // ---------------------------------------------------------------------

    /// <summary>
    /// Enables the retro-games (EmulatorJS) feature for all Moonfin clients.
    /// </summary>
    public bool GamesEnabled { get; set; } = false;

    /// <summary>
    /// Jellyfin library IDs (GUID strings) that hold retro game ROMs using the
    /// "System folder → BIOS + per-game folder" convention. When empty, libraries
    /// whose name contains "game", "rom", or "emulat" are auto-detected.
    /// </summary>
    public List<string> GameLibraryIds { get; set; } = new();

    /// <summary>
    /// Address of a RomM server whose games fill <see cref="GamesRommLibraryId"/>, for example
    /// http://192.168.1.20:8080. The plugin talks to RomM itself, so apps never need to reach it.
    /// </summary>
    public string? GamesRommUrl { get; set; }

    /// <summary>
    /// A RomM client token with the roms.read, platforms.read and firmware.read scopes. It stays
    /// on the server and is never sent to apps.
    /// </summary>
    public string? GamesRommToken { get; set; }

    /// <summary>
    /// The Jellyfin library (as the library picker reports its id) whose games come from RomM
    /// instead of its folders. Any folder works, an empty one included.
    /// </summary>
    public string? GamesRommLibraryId { get; set; }

    /// <summary>
    /// Serves the Moonfin Web app with COOP/COEP so it is cross-origin isolated, which is
    /// what a thread-requiring core (PSP) needs on the web client. The player already sends
    /// those headers for such a core, but the web client embeds it in an iframe, and an
    /// iframe is only isolated when the document above it is, so PSP otherwise fails with
    /// "This core requires threads, but EJS_threads is not set". Off by default: isolation
    /// applies to the whole app, and any cross-origin resource a deployment has added to the
    /// web client must then be CORP/CORS-clean.
    /// </summary>
    public bool GamesIsolateWebApp { get; set; } = false;

    /// <summary>
    /// Optional override for where EmulatorJS loads its runtime and cores from. When empty,
    /// self-hosted cores are used if installed under the plugin data folder, otherwise the
    /// EmulatorJS CDN. Advanced users can point this at their own mirror.
    /// </summary>
    public string? GamesCoreDataUrl { get; set; }

    /// <summary>
    /// Optional URL of an EmulatorJS cores zip (containing the data/ folder) that the
    /// "Download cores to server" button fetches. When empty, the plugin looks for an
    /// "emulatorjs-data.zip" asset on its own latest GitHub release.
    /// </summary>
    public string? GamesCoreZipUrl { get; set; }

    /// <summary>
    /// Enables keyless game metadata (genre, developer, year, ...) sourced from the libretro
    /// database. Files are fetched lazily per system and cached under the plugin data folder.
    /// </summary>
    public bool GamesMetadataEnabled { get; set; } = true;

    /// <summary>
    /// Base location for libretro <c>.rdb</c> files, ending in a slash. Defaults to the
    /// jsDelivr CDN mirror of libretro-database (no per-release maintenance). An http(s) value
    /// is downloaded; a local directory path is read directly for offline/air-gapped servers.
    /// </summary>
    public string GamesMetadataDbUrlBase { get; set; } =
        "https://cdn.jsdelivr.net/gh/libretro/libretro-database@master/rdb/";

    /// <summary>
    /// Enables rich game metadata (overview, genre, developer, year, ...) from the LaunchBox
    /// Games Database. The whole database is one ~100 MB download, fetched once and reduced to a
    /// compact per-system cache under the plugin data folder.
    /// </summary>
    public bool GamesLaunchBoxEnabled { get; set; } = true;

    /// <summary>URL of the LaunchBox metadata zip (contains Metadata.xml).</summary>
    public string GamesLaunchBoxUrl { get; set; } =
        "https://gamesdb.launchbox-app.com/Metadata.zip";

    /// <summary>
    /// Gets the effective Seerr URL for server-to-server communication.
    /// </summary>
    public string? GetEffectiveSeerrUrl()
    {
        return NormalizeSeerrUrl(SeerrUrl);
    }

    /// <summary>
    /// Ensures a webhook secret exists, generating one when empty. Returns true when a
    /// value was created so the caller can persist the change.
    /// </summary>
    public bool EnsureWebhookSecret()
    {
        if (string.IsNullOrWhiteSpace(SeerrWebhookSecret))
        {
            SeerrWebhookSecret = Guid.NewGuid().ToString("N");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Normalizes a user-entered Seerr URL so downstream <see cref="Uri"/> parsing and
    /// string concatenation always receive a sane absolute http/https address.
    /// Trims whitespace and surrounding quotes, prepends <c>http://</c> when no scheme
    /// is present (otherwise <c>new Uri("seerr:5055")</c> treats "seerr" as the scheme),
    /// strips trailing slashes, and validates the result. Returns <c>null</c> when the
    /// value is empty or not a usable http/https URL.
    /// </summary>
    public static string? NormalizeSeerrUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var value = rawUrl.Trim().Trim('"', '\'').Trim();
        if (value.Length == 0)
        {
            return null;
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        value = value.TrimEnd('/');

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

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
/// Metadata for an uploaded custom theme JSON file.
/// </summary>
/// <summary>
/// The per-device admin defaults. A class rather than a dictionary, since the plugin configuration
/// is stored as XML, and its JSON matches DefaultDeviceSettings on Moonbase for Silo and Plex.
/// </summary>
public class MoonfinDeviceDefaults
{
    [JsonPropertyName("desktop")]
    public MoonfinSettingsProfile? Desktop { get; set; }

    [JsonPropertyName("mobile")]
    public MoonfinSettingsProfile? Mobile { get; set; }

    [JsonPropertyName("tv")]
    public MoonfinSettingsProfile? Tv { get; set; }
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

    /// <summary>User IDs to show this to. Only used when <see cref="Audience"/> is "users".</summary>
    public List<string> TargetUserIds { get; set; } = new();

    public DateTime CreatedUtc { get; set; }
    public string? CreatedByUserId { get; set; }

    /// <summary>
    /// True when this message should show right now, for this user.
    /// </summary>
    public bool IsVisibleTo(Guid userId, bool isAdmin, DateTime nowUtc)
    {
        if (StartUtc.HasValue && nowUtc < StartUtc.Value)
        {
            return false;
        }

        if (EndUtc.HasValue && nowUtc >= EndUtc.Value)
        {
            return false;
        }

        return Audience switch
        {
            AudienceAdmins => isAdmin,
            AudienceUsers => TargetUserIds.Any(id =>
                Guid.TryParse(id, out var target) && target == userId),
            _ => true
        };
    }

    /// <summary>
    /// Cleans admin input before it is saved. Bad values fall back to the default instead of
    /// being rejected, except the action URL which is dropped when it is not http or https.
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
        {
            ActionLabel = null;
        }
        else if (ActionLabel == null)
        {
            ActionUrl = null;
        }

        // An end date before the start date would hide the message forever.
        if (StartUtc.HasValue && EndUtc.HasValue && EndUtc.Value <= StartUtc.Value)
        {
            EndUtc = null;
        }
    }

    /// <summary>
    /// Keeps only real http and https links. Anything else is dropped, since this URL gets
    /// opened on the user's device.
    /// </summary>
    private static string? SanitizeActionUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var value = rawUrl.Trim().Trim('"', '\'').Trim();

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        // AbsoluteUri keeps the escaping the admin typed, where ToString would decode it.
        return uri.AbsoluteUri;
    }

    /// <summary>
    /// Drops expired messages, then the oldest ones if the list is still too long. Keeps the
    /// config file from growing forever without needing a scheduled task.
    /// </summary>
    public static void Prune(List<ServerMessage> messages)
    {
        var now = DateTime.UtcNow;
        messages.RemoveAll(m => m.EndUtc.HasValue && m.EndUtc.Value < now);

        if (messages.Count <= MaxStored)
        {
            return;
        }

        var extra = messages
            .OrderBy(m => m.CreatedUtc)
            .Take(messages.Count - MaxStored)
            .ToList();

        foreach (var message in extra)
        {
            messages.Remove(message);
        }
    }
}
