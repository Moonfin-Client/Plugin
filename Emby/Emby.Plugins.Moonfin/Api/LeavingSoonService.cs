using System;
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
    /// one title is leaving, and Keep. It only warns; nothing here deletes anything.
    /// </summary>
    public class LeavingSoonService : IService, IRequiresRequest, IHasResultFactory
    {
        private readonly IAuthorizationContext _authContext;
        private readonly ILogger _logger;

        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        private static LeavingSoonSettings? Settings => LeavingSoonRowService.Settings(Plugin.Instance?.Configuration);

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

            var settings = Settings;
            var leaving = Plugin.Instance?.LeavingSoon;
            if (settings == null || leaving == null) return Json(new LeavingSoonItemResponse());

            try
            {
                var key = LeavingSoonRowService.ItemKey(request.ItemId);
                return Json(key == null ? new LeavingSoonItemResponse() : leaving.Tracker.Item(settings, leaving.ViewerFor(user), key));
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
    }
}
