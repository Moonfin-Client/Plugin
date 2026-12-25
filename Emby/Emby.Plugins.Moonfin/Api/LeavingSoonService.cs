using System;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;
using Moonfin.LeavingSoon;

namespace Emby.Plugins.Moonfin.Api
{
    /// <summary>
    /// Leaving Soon: the Home row of titles nobody added to, played or kept for a while, whether
    /// one title is leaving, and Keep. The idle countdown only warns. The only titles that are
    /// ever deleted are the ones an admin approved from a user's deletion request, by a scheduled
    /// task that is off until an admin turns it on.
    /// </summary>
    public class LeavingSoonService : IService, IRequiresRequest, IHasResultFactory
    {
        private readonly IAuthorizationContext _authContext;
        private readonly ILogger _logger;

        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        private static LeavingSoonSettings? Settings => LeavingSoonRowService.Settings(Plugin.Instance?.Configuration);

        private static LeavingSoonDeleteSettings DeleteSettings => LeavingSoonRowService.DeleteSettings(Plugin.Instance?.Configuration);

        public LeavingSoonService(IApplicationHost appHost)
        {
            _authContext = appHost.Resolve<IAuthorizationContext>();
            _logger = appHost.Resolve<ILogManager>().GetLogger("MoonfinLeavingSoon");
            ResultFactory = appHost.Resolve<IHttpResultFactory>();
        }

        private object Json(object? body) => MoonfinJson.Result(Request, ResultFactory, body);
        private object Json(int statusCode, object? body) { Request.Response.StatusCode = statusCode; return Json(body); }

        private User? CurrentUser()
        {
            var user = AuthHelpers.GetCurrentUser(Request, _authContext);
            return user == null || user.Id == Guid.Empty ? null : user;
        }

        private object NoUser() => Json(401, new LeavingSoonKeepResponse { Error = "User not authenticated" });

        public object Get(GetLeavingSoonRowRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            var settings = Settings;
            var leaving = Plugin.Instance?.LeavingSoon;
            if (settings == null || leaving == null) return Json(new LeavingSoonRowResponse());

            try
            {
                return Json(leaving.Tracker.Row(settings, leaving.ViewerFor(user)));
            }
            catch (Exception ex)
            {
                // Not an empty row, which would take the titles an app already shows off its Home.
                _logger.ErrorException("Failed to build the leaving soon row", ex);
                return Json(500, new LeavingSoonRowResponse { Success = false });
            }
        }

        public object Get(GetLeavingSoonItemRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            var leaving = Plugin.Instance?.LeavingSoon;
            if (leaving == null) return Json(new LeavingSoonItemResponse());

            try
            {
                var key = LeavingSoonRowService.ItemKey(request.ItemId);
                return Json(key == null ? new LeavingSoonItemResponse() : leaving.Requests.Item(Settings, DeleteSettings, leaving.ViewerFor(user), key));
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to check whether an item is leaving", ex);
                return Json(new LeavingSoonItemResponse());
            }
        }

        public object Post(KeepLeavingSoonItemRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            var settings = Settings;
            var leaving = Plugin.Instance?.LeavingSoon;
            if (settings == null || leaving == null) return Json(404, new LeavingSoonKeepResponse { Error = "Leaving Soon is turned off" });

            // Before the item is looked up, so a refused caller costs nothing. Keep checks it
            // again for callers that skip this.
            if (settings.KeepAdminsOnly && user.Policy?.IsAdministrator != true)
                return Json(403, new LeavingSoonKeepResponse { Error = LeavingSoonTracker.AdminsOnlyError });

            try
            {
                var (status, body) = leaving.Tracker.Keep(settings, leaving.ViewerFor(user), LeavingSoonRowService.ItemKey(request.ItemId));
                return Json(status, body);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to keep an item", ex);
                return Json(500, new LeavingSoonKeepResponse { Error = "The item could not be kept" });
            }
        }

        public async Task<object> Post(RequestLeavingSoonDeletionRequest request)
        {
            var user = CurrentUser();
            if (user == null) return Json(401, new LeavingSoonRequestResponse { Error = "User not authenticated" });

            // Before the body is read, so a refused caller costs nothing.
            var deleteSettings = DeleteSettings;
            var leaving = Plugin.Instance?.LeavingSoon;
            if (!deleteSettings.RequestsEnabled) return Json(403, new LeavingSoonRequestResponse { Error = "Deletion requests are turned off" });
            if (leaving == null) return Json(503, new LeavingSoonRequestResponse { Error = "The plugin isn't ready" });

            var bytes = await LeavingSoonBody.ReadCappedAsync(request.RequestStream).ConfigureAwait(false);
            if (bytes == null) return Json(413, new LeavingSoonRequestResponse { Error = "The request body is too large" });
            if (!LeavingSoonBody.TryParse<LeavingSoonRequestBody>(bytes, out var body))
                return Json(400, new LeavingSoonRequestResponse { Error = "The request body is not valid" });

            try
            {
                var (status, answer) = leaving.Requests.RequestDelete(deleteSettings, leaving.ViewerFor(user), LeavingSoonRowService.ItemKey(request.ItemId), body.Reason);
                return Json(status, answer);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to save a deletion request", ex);
                return Json(500, new LeavingSoonRequestResponse { Error = "The request could not be saved" });
            }
        }

        public object Get(GetLeavingSoonRequestsRequest request)
        {
            var user = CurrentUser();
            if (user == null) return Json(401, new LeavingSoonRequestList { Success = false, Error = "User not authenticated" });
            if (user.Policy?.IsAdministrator != true) return Json(403, new LeavingSoonRequestList { Success = false, Error = LeavingSoonRequests.AdminOnly });

            var leaving = Plugin.Instance?.LeavingSoon;
            if (leaving == null) return Json(503, new LeavingSoonRequestList { Success = false, Error = "The plugin isn't ready" });

            try
            {
                var (status, body) = leaving.Requests.List(leaving.ViewerFor(user), request.Status);
                return Json(status, body);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to list the deletion requests", ex);
                return Json(500, new LeavingSoonRequestList { Success = false, Error = "The requests could not be read" });
            }
        }

        public Task<object> Post(ApproveLeavingSoonRequestRequest request) =>
            AdminAction<LeavingSoonApproveBody>(request.RequestStream, (leaving, viewer, body) => leaving.Requests.Approve(DeleteSettings, viewer, request.Id, body.DeleteAt));

        public Task<object> Post(RejectLeavingSoonRequestRequest request) =>
            AdminAction<LeavingSoonRejectBody>(request.RequestStream, (leaving, viewer, body) => leaving.Requests.Reject(viewer, request.Id, body.Note));

        public Task<object> Post(CancelLeavingSoonRequestRequest request) =>
            AdminAction<LeavingSoonRejectBody>(request.RequestStream, (leaving, viewer, _) => leaving.Requests.Cancel(viewer, request.Id));

        // Admins only, checked before the body is read. Reads the capped body and answers with what the action says.
        private async Task<object> AdminAction<TBody>(
            System.IO.Stream? stream,
            Func<LeavingSoonRowService, LeavingSoonViewer?, TBody, (int Status, LeavingSoonAdminActionResponse Body)> action)
            where TBody : class, new()
        {
            var user = CurrentUser();
            if (user == null) return Json(401, new LeavingSoonAdminActionResponse { Error = "User not authenticated" });
            if (user.Policy?.IsAdministrator != true) return Json(403, new LeavingSoonAdminActionResponse { Error = LeavingSoonRequests.AdminOnly });

            var leaving = Plugin.Instance?.LeavingSoon;
            if (leaving == null) return Json(503, new LeavingSoonAdminActionResponse { Error = "The plugin isn't ready" });

            var bytes = await LeavingSoonBody.ReadCappedAsync(stream).ConfigureAwait(false);
            if (bytes == null) return Json(413, new LeavingSoonAdminActionResponse { Error = "The request body is too large" });
            if (!LeavingSoonBody.TryParse<TBody>(bytes, out var body))
                return Json(400, new LeavingSoonAdminActionResponse { Error = "The request body is not valid" });

            try
            {
                var (status, answer) = action(leaving, leaving.ViewerFor(user), body);
                return Json(status, answer);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to change a deletion request", ex);
                return Json(500, new LeavingSoonAdminActionResponse { Error = "The request could not be changed" });
            }
        }
    }
}
