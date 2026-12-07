using System;
using System.Threading;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Models;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Common;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using Moonfin.Reclaimerr;

namespace Emby.Plugins.Moonfin.Api
{
    public class ReclaimerrService : IService, IRequiresRequest, IHasResultFactory
    {
        private readonly IAuthorizationContext _authContext;

        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        private ReclaimerrLeavingSoonService LeavingSoon => Plugin.Instance?.ReclaimerrLeavingSoon
            ?? throw new InvalidOperationException("ReclaimerrLeavingSoonService not initialized");

        private ReclaimerrSource Source => Plugin.Instance?.Reclaimerr
            ?? throw new InvalidOperationException("ReclaimerrSource not initialized");

        public ReclaimerrService(IApplicationHost appHost)
        {
            _authContext = appHost.Resolve<IAuthorizationContext>();
            ResultFactory = appHost.Resolve<IHttpResultFactory>();
        }

        private object Json(object? body) => MoonfinJson.Result(Request, ResultFactory, body);
        private object Json(int statusCode, object? body) { Request.Response.StatusCode = statusCode; return Json(body); }

        public async Task<object> Get(GetReclaimerrLeavingSoonRequest request)
        {
            var user = AuthHelpers.GetCurrentUser(Request, _authContext);
            if (user == null || user.Id == Guid.Empty)
            {
                return Json(401, new { error = "User not authenticated" });
            }

            var isAdmin = AuthHelpers.IsCurrentUserAdmin(Request, _authContext);
            try
            {
                return Json(await LeavingSoon.BuildAsync(user, isAdmin, CancellationToken.None).ConfigureAwait(false));
            }
            catch (Exception)
            {
                return Json(new ReclaimerrLeavingSoonResponse());
            }
        }

        public async Task<object> Post(TestReclaimerrRequest request)
        {
            var config = Plugin.Instance?.Configuration;
            var url = !string.IsNullOrWhiteSpace(request.Url) ? request.Url : config?.ReclaimerrUrl;
            var token = !string.IsNullOrWhiteSpace(request.ApiToken) && request.ApiToken != "********"
                ? request.ApiToken
                : config?.ReclaimerrApiToken;

            Source.Invalidate();
            var result = await Source.CheckAsync(url, token, CancellationToken.None).ConfigureAwait(false);
            return Json(new
            {
                ok = result.Ok,
                version = result.Version,
                itemCount = result.ItemCount,
                error = result.Error,
            });
        }
    }
}
