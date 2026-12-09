using System;
using System.Linq;
using System.Threading.Tasks;
using Emby.Plugins.Moonfin.Models;
using MediaBrowser.Common;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using Moonfin.Notifications;
using UserNotification = Emby.Plugins.Moonfin.Services.UserNotification;

namespace Emby.Plugins.Moonfin.Api
{
    /// <summary>
    /// A child in Kids Mode asking their grown-ups to leave it. The grown-ups come from the child's
    /// settings, which only an admin sets, and the child's app waits on the answer here.
    /// </summary>
    public class KidsAskService : IService, IRequiresRequest, IHasResultFactory
    {
        private readonly IAuthorizationContext _authContext;
        private readonly IUserManager _userManager;

        public IRequest Request { get; set; } = null!;
        public IHttpResultFactory ResultFactory { get; set; } = null!;

        public KidsAskService(IApplicationHost appHost)
        {
            _authContext = appHost.Resolve<IAuthorizationContext>();
            _userManager = appHost.Resolve<IUserManager>();
            ResultFactory = appHost.Resolve<IHttpResultFactory>();
        }

        private object Json(object? body) => MoonfinJson.Result(Request, ResultFactory, body);
        private object Json(int statusCode, object? body) { Request.Response.StatusCode = statusCode; return Json(body); }

        public async Task<object> Post(OpenKidsAskRequest request)
        {
            var plugin = Plugin.Instance;
            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) return Json(401, new { error = "User not authenticated" });
            if (plugin?.SettingsService == null || plugin.Notifications == null) return Json(503, new { error = "Notifications aren't ready" });

            var body = await MoonfinJson.ReadBodyAsync<KidsAskBody>(request.RequestStream).ConfigureAwait(false);
            var profile = (body?.Profile ?? "global").ToLowerInvariant();
            if (!MoonfinUserSettings.ValidProfiles.Contains(profile)) return Json(400, new { error = "Invalid profile: " + body?.Profile });

            var resolved = await plugin.SettingsService.GetResolvedProfileAsync(userId.Value, profile).ConfigureAwait(false)
                ?? plugin.SettingsService.AdminDefaultsFor(profile);
            var grownUps = (resolved?.KidsModeGrownUps ?? new System.Collections.Generic.List<KidsGrownUp>())
                .Where(g => Guid.TryParse(g.UserId, out var id) && id != userId.Value && _userManager.GetUserById(id) != null)
                .ToList();
            if (grownUps.Count == 0) return Json(404, new { error = "No grown-ups are set for this account" });

            var kidName = _userManager.GetUserById(userId.Value)?.Name ?? "Your child";
            var (ask, fresh) = plugin.KidsAsks.Open(userId.Value.ToString("N"), kidName, grownUps, DateTime.UtcNow);
            if (fresh)
            {
                foreach (var grownUp in ask.GrownUps)
                {
                    plugin.Notifications.Send(Guid.Parse(grownUp.UserId), new UserNotification(
                        NotificationCategories.KidsAsk,
                        kidName + " wants to leave Kids Mode",
                        "Approve turns Kids Mode off on " + kidName + "'s device.",
                        "/kids-ask/" + ask.Id,
                        DedupeKey: ask.Id,
                        RequestId: ask.PushRequestId,
                        KeepInHistory: false));
                }
            }

            return Json(View(ask));
        }

        public object Get(GetKidsAskRequest request)
        {
            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) return Json(401, new { error = "User not authenticated" });

            var ask = Plugin.Instance?.KidsAsks.Get(request.Id ?? string.Empty, userId.Value.ToString("N"), DateTime.UtcNow);
            return ask == null ? Json(404, new { error = "This ask has ended" }) : Json(View(ask));
        }

        public async Task<object> Post(AnswerKidsAskRequest request)
        {
            var userId = AuthHelpers.GetCurrentUserId(Request, _authContext);
            if (userId == null) return Json(401, new { error = "User not authenticated" });

            var body = await MoonfinJson.ReadBodyAsync<KidsAskAnswerBody>(request.RequestStream).ConfigureAwait(false);
            var ask = Plugin.Instance?.KidsAsks.Answer(request.Id ?? string.Empty, userId.Value.ToString("N"), body?.Approve == true, DateTime.UtcNow);
            return ask == null ? Json(404, new { error = "This ask has ended" }) : Json(View(ask));
        }

        private static object View(KidsAsk ask) => new
        {
            id = ask.Id,
            kidName = ask.KidName,
            status = ask.Status,
            answeredBy = ask.AnsweredBy,
        };
    }
}
