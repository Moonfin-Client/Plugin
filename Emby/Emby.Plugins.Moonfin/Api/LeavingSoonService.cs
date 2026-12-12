using System;
using System.IO;
using System.Text.Json;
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

        public async Task<object> Post(RequestLeavingSoonDeletionRequest request)
        {
            var user = CurrentUser();
            if (user == null) return NoUser();

            var bytes = await ReadCappedAsync(request.RequestStream).ConfigureAwait(false);
            if (bytes == null)
                return Json(413, new LeavingSoonActionResponse { Error = "The request body is too large" });
            if (!TryReadReason(bytes, out var reason))
                return Json(400, new LeavingSoonActionResponse { Error = "The request body is not valid" });

            var (status, body) = await Leaving.Rows.RequestDeleteAsync(Settings, Leaving.ViewerFor(user), LeavingSoonRowService.ItemKey(request.ItemId), reason, CancellationToken.None).ConfigureAwait(false);
            return Json(status, body);
        }

        /// <summary>
        /// Reads a body asynchronously, since Emby's request stream forbids synchronous reads, and
        /// stops at <see cref="LeavingSoonRequestDeleteBody.MaxBodyBytes"/>. Null when it is larger.
        /// </summary>
        internal static async Task<byte[]?> ReadCappedAsync(Stream? stream)
        {
            if (stream == null) return Array.Empty<byte>();

            using var buffered = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = await stream.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false)) > 0)
            {
                if (buffered.Length + read > LeavingSoonRequestDeleteBody.MaxBodyBytes) return null;
                buffered.Write(chunk, 0, read);
            }

            return buffered.ToArray();
        }

        /// <summary>
        /// The reason in a delete request's body, which may be empty. False for a body that isn't
        /// the JSON expected, which the shared body reader can't tell apart from an empty one.
        /// </summary>
        internal static bool TryReadReason(byte[] body, out string? reason)
        {
            reason = null;
            if (body.Length == 0) return true;

            try
            {
                reason = JsonSerializer.Deserialize<LeavingSoonRequestDeleteBody>(body, MoonfinJson.Options)?.Reason;
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
