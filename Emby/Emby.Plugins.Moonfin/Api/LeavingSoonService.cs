using System;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Common;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;
using Moonfin.Reclaimerr;

namespace Emby.Plugins.Moonfin.Api
{
    public class LeavingSoonService : IService, IRequiresRequest, IHasResultFactory
    {
        private readonly IAuthorizationContext _authContext;
        private readonly ILogger _logger;

        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        private LeavingSoonRowService Leaving => Plugin.Instance?.LeavingSoon
            ?? throw new InvalidOperationException("LeavingSoonRowService not initialized");

        private static ReclaimerrSettings? Settings => LeavingSoonRowService.Settings(Plugin.Instance?.Configuration);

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

        private object NoUser() => Json(401, new { error = "User not authenticated" });

        public async Task<object> Get(GetLeavingSoonRowRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            try
            {
                return Json(await Leaving.Rows.RowAsync(Settings, Leaving.ViewerFor(user), CancellationToken.None).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to build the leaving soon row", ex);
                return Json(new LeavingSoonRowResponse());
            }
        }

        public async Task<object> Get(GetLeavingSoonItemRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            try
            {
                return Json(await Leaving.Rows.ItemAsync(Settings, Leaving.ViewerFor(user), LeavingSoonRowService.ItemKey(request.ItemId), CancellationToken.None).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                _logger.ErrorException("Failed to check whether an item is leaving", ex);
                return Json(new LeavingSoonItemResponse());
            }
        }

        public async Task<object> Post(KeepLeavingSoonItemRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            var (status, body) = await Leaving.Rows.KeepAsync(Settings, Leaving.ViewerFor(user), LeavingSoonRowService.ItemKey(request.ItemId), CancellationToken.None).ConfigureAwait(false);
            return Json(status, body);
        }
    }
}
