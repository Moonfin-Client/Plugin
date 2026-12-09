using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using Moonfin.Notifications;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Turns Seerr webhook payloads into per-user Moonfin notifications and hands them to the
    /// notification center. New, auto-approved and failed requests go to request approvers,
    /// decisions and MEDIA_AVAILABLE go to the original requester, and issue events go to issue
    /// managers and reporters.
    /// </summary>
    public class SeerrWebhookService
    {
        private const int ManageRequestsBit = 16;
        private const int ManageIssuesBit = 1048576;
        private const int AdminBit = 2;
        private const int OwnerSeerrUserId = 1;

        private const string IssuesRoute = "/seerr/requests?tab=issues";

        private readonly SeerrSessionService _sessionService;
        private readonly NotificationCenter _center;
        private readonly ILogger _logger;

        public SeerrWebhookService(
            SeerrSessionService sessionService,
            NotificationCenter center,
            ILogger logger)
        {
            _sessionService = sessionService;
            _center = center;
            _logger = logger;
        }

        private ILibraryManager? LibraryManager => PluginServices.LibraryManager;

        public Task HandleWebhookAsync(JsonElement payload)
        {
            try
            {
                var notificationType = GetString(payload, "notification_type");
                if (string.IsNullOrEmpty(notificationType))
                    return Task.CompletedTask;

                // Snapshot the sessions once. Each EnumerateSessions call re-reads every session
                // file from disk, and the handlers below map users several times per webhook.
                var sessions = _sessionService.EnumerateSessions().ToList();

                switch (notificationType!.ToUpperInvariant())
                {
                    case "MEDIA_PENDING":
                        HandleForApprovers(payload, "MEDIA_PENDING", "request", withActions: true, sessions);
                        break;
                    case "MEDIA_AUTO_APPROVED":
                        HandleForApprovers(payload, "MEDIA_AUTO_APPROVED", "requestAutoApproved", withActions: false, sessions);
                        break;
                    case "MEDIA_FAILED":
                        HandleForApprovers(payload, "MEDIA_FAILED", "requestFailed", withActions: false, sessions);
                        break;
                    case "MEDIA_APPROVED":
                        HandleRequesterDecision(payload, "MEDIA_APPROVED", "requestApproved", sessions);
                        break;
                    case "MEDIA_DECLINED":
                        HandleRequesterDecision(payload, "MEDIA_DECLINED", "requestDeclined", sessions);
                        break;
                    case "MEDIA_AVAILABLE":
                        HandleAvailable(payload, sessions);
                        break;
                    case "ISSUE_CREATED":
                        HandleIssueCreated(payload, sessions);
                        break;
                    case "ISSUE_COMMENT":
                        HandleIssueComment(payload, sessions);
                        break;
                    case "ISSUE_RESOLVED":
                        HandleIssueStatus(payload, "issueResolved", sessions);
                        break;
                    case "ISSUE_REOPENED":
                        HandleIssueStatus(payload, "issueReopened", sessions);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to handle Seerr webhook", ex);
            }

            return Task.CompletedTask;
        }

        // New, auto-approved and failed requests go to everyone who can manage requests, except
        // whoever made the request. Only a pending one carries Approve and Deny.
        private void HandleForApprovers(JsonElement payload, string notificationType, string templateKey, bool withActions, IReadOnlyList<SeerrSession> sessions)
        {
            var (tmdbId, _, mediaType) = GetMedia(payload);
            if (string.IsNullOrEmpty(tmdbId))
            {
                _logger.Warn("Seerr webhook dropped: no tmdbId (type " + notificationType + ")");
                return;
            }

            var values = SeerrValues(payload, "a title");
            values["requester"] = GetRequester(payload) ?? "Someone";
            var (category, title, body) = NotificationCenter.Compose(templateKey, values);
            var route = $"/seerr/media/{tmdbId}?mediaType={NormalizeMediaType(mediaType)}";
            var requestId = withActions ? GetRequestId(payload) : null;
            var notification = new UserNotification(
                category, title, body, route, DedupeKey: tmdbId, RequestId: requestId, Image: GetImage(payload));

            var recipients = NewRequestRecipients(
                sessions,
                userId => _center.PrefsOf(userId).NotifyOnNewRequests,
                GetRequesterJellyfinId(payload, sessions));
            foreach (var userId in recipients)
                _center.Send(userId, notification);
        }

        private void HandleAvailable(JsonElement payload, IReadOnlyList<SeerrSession> sessions)
        {
            var (tmdbId, tvdbId, mediaType) = GetMedia(payload);
            if (string.IsNullOrEmpty(tmdbId) && string.IsNullOrEmpty(tvdbId))
            {
                _logger.Warn("Seerr webhook dropped: no tmdbId (type MEDIA_AVAILABLE)");
                return;
            }

            var targetUserId = GetRequesterJellyfinId(payload, sessions);
            if (targetUserId == null)
            {
                _logger.Warn("Seerr webhook dropped: could not resolve the requester");
                return;
            }

            if (!_center.PrefsOf(targetUserId.Value).NotifyOnLibraryAdded)
            {
                _logger.Info("Seerr webhook skipped: user {0} has library-added notifications off", targetUserId.Value);
                return;
            }

            var jellyfinItemId = ResolveLibraryItemId(tmdbId, tvdbId);
            var route = jellyfinItemId != null
                ? $"/item/{jellyfinItemId}"
                : $"/seerr/media/{tmdbId}?mediaType={NormalizeMediaType(mediaType)}";

            var values = SeerrValues(payload, "Your request");
            values["requester"] = GetRequester(payload);
            var seasons = GetSeasons(payload);
            values["season"] = seasons;
            values["season_label"] = NotificationTemplates.SeasonLabel(seasons);
            var (category, title, body) = NotificationCenter.Compose("requestAvailable", values);

            _center.Send(targetUserId.Value, new UserNotification(
                category, title, body, route, DedupeKey: tmdbId ?? tvdbId, Image: GetImage(payload)));
        }

        // Approved and declined both notify the original requester, gated by their request updates switch.
        private void HandleRequesterDecision(JsonElement payload, string notificationType, string templateKey, IReadOnlyList<SeerrSession> sessions)
        {
            var (tmdbId, tvdbId, mediaType) = GetMedia(payload);
            if (string.IsNullOrEmpty(tmdbId) && string.IsNullOrEmpty(tvdbId))
            {
                _logger.Warn("Seerr webhook dropped: no tmdbId (type " + notificationType + ")");
                return;
            }

            var targetUserId = GetRequesterJellyfinId(payload, sessions);
            if (targetUserId == null)
            {
                _logger.Warn("Seerr webhook dropped: could not resolve the requester");
                return;
            }

            if (!_center.PrefsOf(targetUserId.Value).NotifyOnLibraryAdded)
            {
                _logger.Info("Seerr webhook skipped: user {0} has library-added notifications off", targetUserId.Value);
                return;
            }

            var values = SeerrValues(payload, "Your request");
            values["requester"] = GetRequester(payload);
            var (category, title, body) = NotificationCenter.Compose(templateKey, values);
            var route = $"/seerr/media/{tmdbId}?mediaType={NormalizeMediaType(mediaType)}";

            _center.Send(targetUserId.Value, new UserNotification(
                category, title, body, route, DedupeKey: tmdbId ?? tvdbId, Image: GetImage(payload)));
        }

        // New issues go to everyone who can manage them, except the reporter.
        private void HandleIssueCreated(JsonElement payload, IReadOnlyList<SeerrSession> sessions)
        {
            var values = IssueValues(payload, "a title");
            values["reporter"] ??= "Someone";
            var (category, title, body) = NotificationCenter.Compose("issueCreated", values);
            NotifyIssueManagers(
                GetIssueReporterJellyfinId(payload, sessions),
                new UserNotification(category, title, body, IssuesRoute, DedupeKey: GetIssueId(payload) ?? values["subject"]),
                sessions);
        }

        // A comment notifies the other side of the thread: managers hear from the
        // reporter, the reporter hears from anyone else. The commenter never
        // notifies themselves.
        private void HandleIssueComment(JsonElement payload, IReadOnlyList<SeerrSession> sessions)
        {
            var values = IssueValues(payload, "a title");
            var reporter = values["reporter"];
            var reporterJellyfinId = GetIssueReporterJellyfinId(payload, sessions);
            var commenter = GetCommenterName(payload);
            var commenterJellyfinId = MapSeerrUsername(commenter, sessions);

            values["commenter"] = commenter ?? "Someone";
            var message = GetCommentMessage(payload);
            values["comment"] = string.IsNullOrWhiteSpace(message) ? null : Truncate(message!, 120);
            var (category, title, body) = NotificationCenter.Compose("issueComment", values);
            var notification = new UserNotification(category, title, body, IssuesRoute, DedupeKey: GetIssueId(payload) ?? values["subject"]);

            var commenterIsReporter = commenter != null &&
                string.Equals(commenter, reporter, StringComparison.OrdinalIgnoreCase);

            if (commenterIsReporter)
            {
                NotifyIssueManagers(commenterJellyfinId, notification, sessions);
                return;
            }

            if (reporterJellyfinId == null ||
                (commenterJellyfinId.HasValue && reporterJellyfinId.Value == commenterJellyfinId.Value))
                return;

            if (_center.PrefsOf(reporterJellyfinId.Value).NotifyOnIssues)
                _center.Send(reporterJellyfinId.Value, notification);
        }

        private void NotifyIssueManagers(Guid? excludeUserId, UserNotification notification, IReadOnlyList<SeerrSession> sessions)
        {
            var seen = new HashSet<Guid>();
            foreach (var session in sessions)
            {
                var userId = session.JellyfinUserId;
                if (excludeUserId.HasValue && userId == excludeUserId.Value)
                    continue;

                if (!seen.Add(userId))
                    continue;

                if (!CanManageIssues(session) || !_center.PrefsOf(userId).NotifyOnIssues)
                    continue;

                _center.Send(userId, notification);
            }
        }

        // Resolved and reopened notify the reporter.
        private void HandleIssueStatus(JsonElement payload, string templateKey, IReadOnlyList<SeerrSession> sessions)
        {
            var reporterJellyfinId = GetIssueReporterJellyfinId(payload, sessions);
            if (reporterJellyfinId == null)
                return;

            // When a comment block rides along, its author performed the action,
            // so the reporter resolving their own issue stays silent.
            var actor = GetCommenterName(payload);
            var actorJellyfinId = MapSeerrUsername(actor, sessions);
            if (actorJellyfinId.HasValue && actorJellyfinId.Value == reporterJellyfinId.Value)
                return;

            if (!_center.PrefsOf(reporterJellyfinId.Value).NotifyOnIssues)
                return;

            var values = IssueValues(payload, "your issue");
            var (category, title, body) = NotificationCenter.Compose(templateKey, values);
            _center.Send(reporterJellyfinId.Value, new UserNotification(
                category, title, body, IssuesRoute, DedupeKey: GetIssueId(payload) ?? values["subject"]));
        }

        private static Dictionary<string, string?> SeerrValues(JsonElement payload, string fallbackSubject)
        {
            var (_, _, mediaType) = GetMedia(payload);
            return new Dictionary<string, string?>
            {
                ["subject"] = GetString(payload, "subject") ?? fallbackSubject,
                ["event"] = GetString(payload, "event"),
                ["message"] = GetString(payload, "message"),
                ["media_type"] = string.IsNullOrEmpty(mediaType) ? null : NormalizeMediaType(mediaType) == "tv" ? "series" : "movie"
            };
        }

        private static Dictionary<string, string?> IssueValues(JsonElement payload, string fallbackSubject)
        {
            var values = SeerrValues(payload, fallbackSubject);
            values["reporter"] = GetIssueReporterName(payload);
            values["issue_type"] = payload.TryGetProperty("issue", out var issue) && issue.ValueKind == JsonValueKind.Object
                ? GetString(issue, "issue_type")
                : null;
            return values;
        }

        // Seerr's poster, a public TMDB image link. Anything else is left out, since the link travels
        // through the push relay and Google to the phone.
        private static string? GetImage(JsonElement payload)
        {
            var image = GetString(payload, "image");
            return image != null &&
                Uri.TryCreate(image, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps &&
                uri.Host.Equals("image.tmdb.org", StringComparison.OrdinalIgnoreCase)
                ? image
                : null;
        }

        /// <summary>
        /// Everyone who can manage requests and hasn't turned new-request notifications off,
        /// once each, leaving out whoever made the request. Read from Seerr sessions rather than
        /// saved notification settings, since the app shows this on before it has saved anything.
        /// </summary>
        internal static IEnumerable<Guid> NewRequestRecipients(
            IEnumerable<SeerrSession> sessions,
            Func<Guid, bool> wantsNewRequests,
            Guid? requesterJellyfinId) =>
            sessions
                .Where(CanManageRequests)
                .Select(s => s.JellyfinUserId)
                .Distinct()
                .Where(id => id != requesterJellyfinId && wantsNewRequests(id));

        private static bool CanManageRequests(SeerrSession session)
        {
            if (session.SeerrUserId == OwnerSeerrUserId)
                return true;

            return (session.Permissions & AdminBit) != 0 || (session.Permissions & ManageRequestsBit) != 0;
        }

        private static bool CanManageIssues(SeerrSession session)
        {
            if (session.SeerrUserId == OwnerSeerrUserId)
                return true;

            return (session.Permissions & AdminBit) != 0 || (session.Permissions & ManageIssuesBit) != 0;
        }

        private static string? GetIssueId(JsonElement payload)
        {
            if (payload.TryGetProperty("issue", out var issue) &&
                issue.ValueKind == JsonValueKind.Object)
                return GetString(issue, "issue_id");

            return null;
        }

        private static string? GetIssueReporterName(JsonElement payload)
        {
            if (payload.TryGetProperty("issue", out var issue) &&
                issue.ValueKind == JsonValueKind.Object)
            {
                var name = GetString(issue, "reportedBy_username");
                if (!string.IsNullOrEmpty(name))
                    return name;
            }

            return GetString(payload, "notifyuser_username");
        }

        // Map a Seerr internal user id to the Emby user id over an in-memory session snapshot.
        private static Guid? MapSeerrUser(int seerrUserId, IReadOnlyList<SeerrSession> sessions)
        {
            foreach (var s in sessions)
                if (s.SeerrUserId == seerrUserId) return s.JellyfinUserId;
            return null;
        }

        // Map a Seerr username to the Emby user id (case-insensitive) over the snapshot.
        private static Guid? MapSeerrUsername(string? username, IReadOnlyList<SeerrSession> sessions)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            foreach (var s in sessions)
                if (string.Equals(s.Username, username, StringComparison.OrdinalIgnoreCase))
                    return s.JellyfinUserId;
            return null;
        }

        // Seerr's webhook exposes no server user id for issue reporters, so this maps
        // the username against a stored session, with the notify-user id fallback.
        private Guid? GetIssueReporterJellyfinId(JsonElement payload, IReadOnlyList<SeerrSession> sessions)
        {
            var byUsername = MapSeerrUsername(GetIssueReporterName(payload), sessions);
            if (byUsername != null)
                return byUsername;

            if (TryGetInt(payload, "notifyuser_id", out var notifyUserId))
                return MapSeerrUser(notifyUserId, sessions);

            return null;
        }

        private static string? GetCommenterName(JsonElement payload)
        {
            if (payload.TryGetProperty("comment", out var comment) &&
                comment.ValueKind == JsonValueKind.Object)
                return GetString(comment, "commentedBy_username");

            return null;
        }

        private static string? GetCommentMessage(JsonElement payload)
        {
            if (payload.TryGetProperty("comment", out var comment) &&
                comment.ValueKind == JsonValueKind.Object)
                return GetString(comment, "comment_message");

            return null;
        }

        private static string Truncate(string value, int maxLength)
        {
            var trimmed = value.Trim();
            return trimmed.Length <= maxLength ? trimmed : trimmed.Substring(0, maxLength).TrimEnd() + "...";
        }

        private string? ResolveLibraryItemId(string? tmdbId, string? tvdbId)
        {
            var byTmdb = FindByProviderId("Tmdb", tmdbId);
            if (byTmdb != null)
                return byTmdb;

            return FindByProviderId("Tvdb", tvdbId);
        }

        // Looks up a movie or series by a single provider id.
        private string? FindByProviderId(string provider, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return null;

            var lm = LibraryManager;
            if (lm == null)
                return null;

            try
            {
                var query = new InternalItemsQuery
                {
                    AnyProviderIdEquals = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>(provider, value!)
                    },
                    IncludeItemTypes = new[] { "Movie", "Series" },
                    IsVirtualItem = false,
                    Recursive = true,
                    Limit = 1
                };

                var item = lm.GetItemList(query).FirstOrDefault();
                return item?.Id.ToString("N");
            }
            catch (Exception ex)
            {
                _logger.Debug($"Provider-id lookup failed for {provider}={value}: {ex.Message}");
                return null;
            }
        }

        private Guid? GetRequesterJellyfinId(JsonElement payload, IReadOnlyList<SeerrSession> sessions)
        {
            var hasRequest = payload.TryGetProperty("request", out var request) &&
                request.ValueKind == JsonValueKind.Object;

            // Primary: Seerr's KeyMap exposes the requester's Emby user GUID directly, so
            // no session lookup is needed. It may be in 32-char "N" or dashed "D" form.
            if (hasRequest)
            {
                var jellyfinGuid = GetString(request, "requestedBy_jellyfinUserId");
                if (!string.IsNullOrEmpty(jellyfinGuid) && Guid.TryParse(jellyfinGuid, out var parsed))
                    return parsed;
            }

            // Fallback: map the requester's username against a stored session.
            if (hasRequest)
            {
                var username = GetString(request, "requestedBy_username");
                var byUsername = MapSeerrUsername(username, sessions);
                if (byUsername != null)
                    return byUsername;
            }

            // Last resort: the numeric Seerr user id (not emitted by default).
            if (hasRequest && TryGetInt(request, "requestedBy_id", out var requestedById))
            {
                var mapped = MapSeerrUser(requestedById, sessions);
                if (mapped != null)
                    return mapped;
            }

            if (TryGetInt(payload, "notifyuser_id", out var notifyUserId))
            {
                var mapped = MapSeerrUser(notifyUserId, sessions);
                if (mapped != null)
                    return mapped;
            }

            // Availability and decision events set notifyuser rather than a full request block,
            // so map that username against a stored session as a last resort.
            var byNotifyUsername = MapSeerrUsername(
                GetString(payload, "notifyuser_username"), sessions);
            if (byNotifyUsername != null)
                return byNotifyUsername;

            return null;
        }

        private static string? GetRequester(JsonElement payload)
        {
            if (payload.TryGetProperty("request", out var request) &&
                request.ValueKind == JsonValueKind.Object)
            {
                var name = GetString(request, "requestedBy_username")
                    ?? GetString(request, "requestedBy_displayname");
                if (!string.IsNullOrEmpty(name))
                    return name;
            }

            return GetString(payload, "notifyuser_username");
        }

        // The Seerr request id lives at request.request_id and may arrive as a number or a string.
        private static string? GetRequestId(JsonElement payload)
        {
            if (payload.TryGetProperty("request", out var request) &&
                request.ValueKind == JsonValueKind.Object)
                return GetString(request, "request_id");

            return null;
        }

        private static (string? TmdbId, string? TvdbId, string? MediaType) GetMedia(JsonElement payload)
        {
            if (payload.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Object)
            {
                return (
                    GetString(media, "tmdbId"),
                    GetString(media, "tvdbId"),
                    GetString(media, "media_type"));
            }

            return (null, null, null);
        }

        // Seerr lists requested seasons as text such as "2" or "1, 2".
        private static string? GetSeasons(JsonElement payload)
        {
            if (payload.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in extra.EnumerateArray())
                {
                    var name = GetString(entry, "name");
                    if (string.Equals(name, "Requested Seasons", StringComparison.OrdinalIgnoreCase))
                    {
                        var value = GetString(entry, "value");
                        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
                    }
                }
            }

            return null;
        }

        private static string NormalizeMediaType(string? mediaType)
        {
            if (string.IsNullOrEmpty(mediaType))
                return "movie";

            switch (mediaType!.ToLowerInvariant())
            {
                case "tv":
                case "show":
                case "series":
                    return "tv";
                default:
                    return "movie";
            }
        }

        private static string? GetString(JsonElement element, string name)
        {
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(name, out var prop))
            {
                switch (prop.ValueKind)
                {
                    case JsonValueKind.String:
                        return prop.GetString();
                    case JsonValueKind.Number:
                        return prop.ToString();
                    default:
                        return null;
                }
            }

            return null;
        }

        private static bool TryGetInt(JsonElement element, string name, out int value)
        {
            value = 0;
            if (element.ValueKind != JsonValueKind.Object ||
                !element.TryGetProperty(name, out var prop))
                return false;

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
                return true;

            return prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out value);
        }
    }
}
