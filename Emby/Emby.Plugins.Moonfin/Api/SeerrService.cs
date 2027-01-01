using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using Moonfin.Calendar;
using Moonfin.Seasonal;
using Moonfin.Seerr;

namespace Emby.Plugins.Moonfin.Api
{
    public class SeerrService : IService, IRequiresRequest, IHasResultFactory
    {
        private readonly IAuthorizationContext _authContext;

        // How long a status check trusts Seerr's last answer about a session before asking again.
        private static readonly TimeSpan SessionFreshness = TimeSpan.FromMinutes(5);

        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        private SeerrSessionService Session => Plugin.Instance?.SeerrService
            ?? throw new InvalidOperationException("SeerrSessionService not initialized");

        public SeerrService(IApplicationHost appHost)
        {
            _authContext = appHost.Resolve<IAuthorizationContext>();
            ResultFactory = appHost.Resolve<IHttpResultFactory>();
        }

        public async Task<object?> Post(SeerrLoginRequest request)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.SeerrEnabled != true || string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()))
            { Request.Response.StatusCode = 503; return new { error = "Seerr integration is not enabled" }; }

            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) { Request.Response.StatusCode = 401; return new { error = "User not authenticated" }; }
            if (string.IsNullOrEmpty(request.Username)) { Request.Response.StatusCode = 400; return new { error = "Username is required" }; }

            var result = await Session.AuthenticateAsync(userId.Value, request.Username, request.Password, request.AuthType).ConfigureAwait(false);

            if (result == null || !result.Success)
            {
                Request.Response.StatusCode = 401;
                return new { error = result?.Error ?? "Authentication failed", success = false };
            }

            // Only an admin or the owner session can provision the webhook, so trigger it for
            // those logins instead of every successful login. Best-effort, throttled internally.
            const int adminBit = 2;
            const int ownerSeerrUserId = 1;
            var provisioning = Plugin.Instance?.SeerrProvisioning;
            if (provisioning != null
                && (result.SeerrUserId == ownerSeerrUserId || (result.Permissions & adminBit) != 0))
            {
                _ = Task.Run(async () =>
                {
                    try { await provisioning.EnsureWebhookAsync(System.Threading.CancellationToken.None).ConfigureAwait(false); }
                    catch { }
                });
            }

            return new { success = true, seerrUserId = result.SeerrUserId, displayName = result.DisplayName, avatar = result.Avatar, permissions = result.Permissions };
        }

        public async Task<object?> Post(TestSeerrRequest request)
        {
            var (version, error) = await SeerrConnectionTest.RunAsync(
                PluginConfiguration.NormalizeSeerrUrl(request.Url), Request.CancellationToken).ConfigureAwait(false);
            return new { ok = error == null, version, error };
        }

        public async Task<object?> Get(GetSeerrStatusRequest request)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.SeerrEnabled != true || string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()))
                return new { enabled = false, authenticated = false, url = (string?)null };

            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) return new { enabled = true, authenticated = false, url = config.SeerrUrl };

            // Confirm the session against Seerr rather than trusting that a file exists. A
            // reinstalled or reconfigured Seerr keeps none of its old sessions, and reporting
            // authenticated on one of those left the client connected to a Seerr that refused
            // every call, with no prompt to sign in again.
            var sess = await Session.GetSessionAsync(
                userId.Value, validate: true, maxAge: SessionFreshness).ConfigureAwait(false);
            return new
            {
                enabled = true,
                authenticated = sess != null,
                url = config.SeerrUrl,
                seerrUserId = sess?.SeerrUserId,
                displayName = sess?.DisplayName,
                avatar = sess?.Avatar,
                permissions = sess?.Permissions ?? 0,
                sessionCreated = sess?.CreatedAt,
                lastValidated = sess?.LastValidated
            };
        }

        public async Task<object?> Get(ValidateSeerrSessionRequest request)
        {
            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) return new { valid = false, error = "Not authenticated" };
            var sess = await Session.GetSessionAsync(userId.Value, validate: true).ConfigureAwait(false);
            return new { valid = sess != null, lastValidated = sess?.LastValidated };
        }

        public async Task<object?> Delete(SeerrLogoutRequest request)
        {
            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) { Request.Response.StatusCode = 401; return new { error = "User not authenticated" }; }

            await Session.ProxyRequestAsync(userId.Value, HttpMethod.Post, "auth/logout").ConfigureAwait(false);
            await Session.ClearSessionAsync(userId.Value).ConfigureAwait(false);
            return new { success = true, message = "Logged out from Seerr" };
        }

        public async Task<object?> Get(SeerrProxyGetRequest request) => await ProxyApiRequest(HttpMethod.Get, request.Path, null).ConfigureAwait(false);
        public async Task<object?> Post(SeerrProxyPostRequest request) => await ProxyApiRequest(HttpMethod.Post, request.Path, request.RequestStream).ConfigureAwait(false);
        public async Task<object?> Put(SeerrProxyPutRequest request) => await ProxyApiRequest(HttpMethod.Put, request.Path, request.RequestStream).ConfigureAwait(false);
        public async Task<object?> Delete(SeerrProxyDeleteRequest request) => await ProxyApiRequest(HttpMethod.Delete, request.Path, null).ConfigureAwait(false);

        public Task<object?> Get(GetRadarrCalendarRequest request) => GetArrCalendar("radarr", request.Start, request.End, request.Unmonitored);
        public Task<object?> Get(GetSonarrCalendarRequest request) => GetArrCalendar("sonarr", request.Start, request.End, request.Unmonitored);

        public Task<object?> Get(GetRadarrQueueRequest request) => GetArrQueue("radarr", request.TmdbId);
        public Task<object?> Get(GetSonarrQueueRequest request) => GetArrQueue("sonarr", request.TvdbId);
        public Task<object?> Delete(RemoveRadarrQueueItemRequest request) => RemoveArrQueueItem("radarr", request.Id, request.Server);
        public Task<object?> Delete(RemoveSonarrQueueItemRequest request) => RemoveArrQueueItem("sonarr", request.Id, request.Server);

        private async Task<object?> GetArrQueue(string service, string? titleId)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.SeerrEnabled != true || string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()))
            { Request.Response.StatusCode = 503; return MoonfinJson.Result(Request, ResultFactory, new { error = "Seerr integration is not enabled" }); }

            var result = await Session.GetArrQueueAsync(service, titleId, AuthHelpers.IsCurrentUserAdmin(Request, _authContext)).ConfigureAwait(false);
            return ArrResult(result);
        }

        private async Task<object?> RemoveArrQueueItem(string service, int id, string? server)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.SeerrEnabled != true || string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()))
            { Request.Response.StatusCode = 503; return MoonfinJson.Result(Request, ResultFactory, new { error = "Seerr integration is not enabled" }); }

            var result = await Session.RemoveArrQueueItemAsync(service, id, server).ConfigureAwait(false);
            return ArrResult(result);
        }

        private object? ArrResult(SeerrProxyResponse result)
        {
            Request.Response.StatusCode = result.StatusCode;
            if (result.Body == null) return null;

            var contentType = string.IsNullOrWhiteSpace(result.ContentType) ? "application/json" : result.ContentType;
            return ResultFactory.GetResult(Request, new MemoryStream(result.Body), contentType, null);
        }

        private async Task<object?> GetArrCalendar(string service, string? start, string? end, string? unmonitored)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.SeerrEnabled != true || string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()))
            { Request.Response.StatusCode = 503; return new { error = "Seerr integration is not enabled" }; }

            var user = AuthHelpers.GetCurrentUser(Request, _authContext);
            if (user == null || user.Id == Guid.Empty)
            { Request.Response.StatusCode = 401; return new { error = "User not authenticated" }; }

            if (ArrCalendarWindow.Refusal(config.CalendarAdminsOnly, user.Policy?.IsAdministrator == true) is { } refusal)
            { Request.Response.StatusCode = 403; return MoonfinJson.Result(Request, ResultFactory, new { error = refusal }); }

            var window = ArrCalendarWindow.Clamp(start, end, DateTime.UtcNow, config.CalendarDaysBack, config.CalendarDaysAhead);
            if (window == null) return ResultFactory.GetResult(Request, new MemoryStream(Encoding.UTF8.GetBytes("[]")), "application/json", null);

            var all = bool.TryParse(unmonitored, out var parsed) && parsed;
            var result = await Session.GetArrCalendarAsync(service, window.Value.Start, window.Value.End, all, config.CalendarCacheMinutes).ConfigureAwait(false);

            Request.Response.StatusCode = result.StatusCode;
            if (result.Body == null) return null;

            var body = result.Body;
            if (result.StatusCode == 200 && PluginServices.LibraryManager is { } libraryManager)
            {
                body = ArrCalendarAnnotator.Annotate(body, service == "sonarr", new EmbyCalendarLibrary(libraryManager, user));
            }

            // Folded only after the annotation dropped the copies this user can't see.
            if (result.StatusCode == 200) body = ArrCalendarMerge.Dedupe(body, service == "sonarr");

            var responseContentType = string.IsNullOrWhiteSpace(result.ContentType) ? "application/octet-stream" : result.ContentType;
            return ResultFactory.GetResult(Request, new MemoryStream(body), responseContentType, null);
        }

        private async Task<object?> ProxyApiRequest(HttpMethod method, string? path, System.IO.Stream? bodyStream)
        {
            var config = Plugin.Instance?.Configuration;
            if (config?.SeerrEnabled != true || string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()))
            { Request.Response.StatusCode = 503; return new { error = "Seerr integration is not enabled" }; }

            var user = AuthHelpers.GetCurrentUser(Request, _authContext);
            var userId = (user != null && user.Id != Guid.Empty) ? user.Id : (Guid?)null;
            if (userId == null) { Request.Response.StatusCode = 401; return new { error = "User not authenticated" }; }

            if (!SeerrParentalFilter.IsPlainPath(path))
            { Request.Response.StatusCode = 400; return new { error = "Invalid Seerr path" }; }

            byte[]? body = null;
            string? contentType = null;
            if (bodyStream != null && (method == HttpMethod.Post || method == HttpMethod.Put))
            {
                using var ms = new MemoryStream();
                await bodyStream.CopyToAsync(ms).ConfigureAwait(false);
                body = ms.ToArray();
                contentType = Request.ContentType;
            }

            // A user with a parental limit gets Seerr held to it: lists lose the titles above it,
            // a details page above it is refused, and so is a request for one. Everyone else, and
            // every other call, is passed through as it was.
            var verdict = SeerrParentalFilter.IsJudged(method.Method, path) ? await VerdictFor(user!).ConfigureAwait(false) : null;
            if (verdict != null && method == HttpMethod.Post && SeerrParentalFilter.IsRequestPath(path))
            {
                var target = SeerrParentalFilter.RequestTarget(body);
                if (target == null || !await verdict(target.Value.MediaType, target.Value.TmdbId).ConfigureAwait(false))
                { Request.Response.StatusCode = 403; return new { message = AboveLimit }; }
            }

            if (verdict != null && method == HttpMethod.Get && SeerrParentalFilter.IsSeasonPath(path))
            {
                var showId = SeerrParentalFilter.SeasonShowId(path);
                if (showId == null || !await verdict("tv", showId.Value).ConfigureAwait(false))
                { Request.Response.StatusCode = 403; return new { message = AboveLimit }; }
            }

            var result = await Session.ProxyRequestAsync(userId.Value, method, path ?? string.Empty, Http.QueryString(Request), body, contentType).ConfigureAwait(false);

            if (verdict != null && method == HttpMethod.Get && result.StatusCode == 200 && result.Body != null && IsJson(result.ContentType))
            {
                var mediaType = SeerrParentalFilter.DetailsMediaType(path);
                if (mediaType != null)
                {
                    var tmdbId = SeerrParentalFilter.DetailsTmdbId(result.Body);
                    if (tmdbId == null || !await verdict(mediaType, tmdbId.Value).ConfigureAwait(false))
                    { Request.Response.StatusCode = 403; return new { message = AboveLimit }; }
                }

                var filtered = await SeerrParentalFilter.FilterListAsync(path, result.Body, verdict, CancellationToken.None).ConfigureAwait(false);
                if (filtered != null)
                {
                    result.Body = filtered;
                    var ratings = Plugin.Instance?.TmdbRatings;
                    if (ratings != null) await ratings.FlushAsync().ConfigureAwait(false);
                }
            }

            Request.Response.StatusCode = result.StatusCode;
            if (result.Body == null) return null;

            var responseContentType = string.IsNullOrWhiteSpace(result.ContentType) ? "application/octet-stream" : result.ContentType;
            return ResultFactory.GetResult(Request, new MemoryStream(result.Body), responseContentType, null);
        }

        private const string AboveLimit = "This title is above the parental rating of this account";

        /// <summary>
        /// The verdict a limited user's titles are held to, or null for a user without a limit.
        /// Without a TMDB key nothing can be judged, so nothing passes: the same rule the custom
        /// rows follow. A lookup that fails is a title that cannot be placed, and goes the same way.
        /// </summary>
        internal static async Task<SeerrParentalFilter.Verdict?> VerdictFor(User user)
        {
            var limit = Plugin.Instance?.RatingLimits?.ForUser(user) ?? RatingLimit.None;
            if (!limit.HasLimit) return null;

            var ratings = Plugin.Instance?.TmdbRatings;
            var settings = Plugin.Instance?.SettingsService;
            var profile = settings == null ? null : await settings.GetResolvedProfileAsync(user.Id, "global").ConfigureAwait(false);
            var apiKey = string.IsNullOrWhiteSpace(profile?.TmdbApiKey) ? Plugin.Instance?.Configuration?.TmdbApiKey : profile!.TmdbApiKey;

            return async (mediaType, tmdbId) =>
            {
                if (ratings == null || string.IsNullOrWhiteSpace(apiKey)) return false;
                try
                {
                    var certification = await ratings.GetCertificationAsync(mediaType, tmdbId, apiKey!, CancellationToken.None).ConfigureAwait(false);
                    return limit.IsAllowed(certification);
                }
                catch (Exception)
                {
                    return false;
                }
            };
        }

        private static bool IsJson(string? contentType) =>
            contentType != null && contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
