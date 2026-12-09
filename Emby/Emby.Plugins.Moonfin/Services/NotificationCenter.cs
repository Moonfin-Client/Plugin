using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using Moonfin.Notifications;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// One notification for one user. <see cref="DedupeKey"/> names what it's about when the route
    /// alone doesn't (every issue shares one route). <see cref="InApp"/> is off for sources whose app
    /// screen already shows them, and <see cref="KeepInHistory"/> is off for ones that go stale.
    /// <see cref="PushBody"/> replaces the body on the lock screen when the app text says too much.
    /// </summary>
    public sealed record UserNotification(
        string Category,
        string Title,
        string Body,
        string Route,
        string? DedupeKey = null,
        string? RequestId = null,
        string? Image = null,
        bool InApp = true,
        bool KeepInHistory = true,
        string? PushBody = null);

    /// <summary>
    /// The one way every source notifies a user: drops repeats, keeps a history, tells open apps over
    /// the session websocket, and pushes to the user's phones unless they're in quiet hours. Pushes
    /// held for quiet hours go out as one summary once the hours end.
    /// </summary>
    public sealed class NotificationCenter : IDisposable
    {
        private static readonly TimeSpan QuietCheckInterval = TimeSpan.FromMinutes(1);

        private readonly NotificationStore _store;
        private readonly MoonfinSettingsService _settings;
        private readonly PushDeliveryService _push;
        private readonly IUserManager _users;
        private readonly ILogger _logger;
        private readonly NotificationDedupe _dedupe = new NotificationDedupe();
        // Held counts live only in memory, so a restart during quiet hours loses the summary push,
        // though the history still has every notification.
        private readonly ConcurrentDictionary<Guid, int> _held = new ConcurrentDictionary<Guid, int>();
        private readonly Timer _quietTimer;

        public NotificationCenter(
            NotificationStore store,
            MoonfinSettingsService settings,
            PushDeliveryService push,
            IUserManager users,
            ILogger logger)
        {
            _store = store;
            _settings = settings;
            _push = push;
            _users = users;
            _logger = logger;
            _quietTimer = new Timer(_ => ReleaseHeld(), null, QuietCheckInterval, QuietCheckInterval);
        }

        public void Dispose() => _quietTimer.Dispose();

        public EffectiveNotificationPrefs PrefsOf(Guid userId) => _store.GetEffectivePrefs(userId);

        /// <summary>
        /// Everyone a notification could reach: users with a notifications file plus every server
        /// user, so an admin default that turns something on reaches users who never opened the settings.
        /// </summary>
        public IEnumerable<Guid> CandidateUsers()
        {
            var ids = new HashSet<Guid>(_store.GetKnownUsers());
            try
            {
                ids.UnionWith(_users.GetUserList(new UserQuery()).Where(u => u != null && u.Id != Guid.Empty).Select(u => u.Id));
            }
            catch (Exception ex)
            {
                _logger.Warn("notify: couldn't list server users, using saved notification users only: " + ex.Message);
            }

            return ids;
        }

        /// <summary>The title and body for a template key, with the admin's wording when set.</summary>
        public static (string Category, string Title, string Body) Compose(string key, IReadOnlyDictionary<string, string?> values)
        {
            var template = NotificationTemplates.Find(key)
                ?? throw new ArgumentException("Unknown notification template " + key, nameof(key));
            var custom = Plugin.Instance?.Configuration?.NotificationTemplates?
                .FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.Ordinal));
            var (title, body) = NotificationTemplates.Render(key, values, custom?.Title, custom?.Body);
            return (template.Category, title, body);
        }

        public void Send(Guid userId, UserNotification notification)
        {
            try
            {
                var now = DateTime.UtcNow;
                if (!_dedupe.ShouldSend(userId, notification.Category, notification.DedupeKey, notification.Route, now))
                {
                    _logger.Info("notify: dropped a repeat " + notification.Category + " for user " + userId);
                    return;
                }

                string? historyId = null;
                if (notification.KeepInHistory)
                {
                    historyId = Guid.NewGuid().ToString("N");
                    _store.AppendHistory(userId, new NotificationHistoryEntry
                    {
                        Id = historyId,
                        Category = notification.Category,
                        Title = notification.Title,
                        Body = notification.Body,
                        Route = notification.Route,
                        Image = notification.Image,
                        CreatedUtc = now
                    });
                }

                if (notification.InApp)
                    _settings.NotifyUser(userId, InAppEvent(notification, historyId));

                if (_store.GetEffectivePrefs(userId).IsQuietAt(now))
                {
                    _held.AddOrUpdate(userId, 1, (_, count) => count + 1);
                    return;
                }

                _push.Queue(userId, ToPush(notification));
            }
            catch (Exception ex)
            {
                _logger.Warn("notify: " + notification.Category + " for user " + userId + " failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Sends the user a test in the app and to every phone, waiting for the phones so the app can
        /// say how each one went. Quiet hours and repeat checks don't apply.
        /// </summary>
        public Task<IReadOnlyList<PushDeviceOutcome>> SendTestAsync(Guid userId, CancellationToken cancellationToken)
        {
            var test = new UserNotification(
                NotificationCategories.Test, "Moonfin Push Test", "Notifications are working properly!", string.Empty,
                KeepInHistory: false);
            _settings.NotifyUser(userId, InAppEvent(test, null));
            return _push.SendAsync(userId, ToPush(test), cancellationToken);
        }

        // Same "seerrNotification" type as always, so older apps keep showing these.
        private static string InAppEvent(UserNotification n, string? historyId)
        {
            var payload = new Dictionary<string, object?>
            {
                ["type"] = "seerrNotification",
                ["category"] = n.Category,
                ["title"] = n.Title,
                ["body"] = n.Body,
                ["route"] = n.Route
            };
            if (historyId != null)
                payload["id"] = historyId;

            if (n.RequestId != null)
            {
                payload["requestId"] = n.RequestId;
                payload["kind"] = "request";
            }

            if (n.Image != null)
                payload["image"] = n.Image;

            return JsonSerializer.Serialize(payload);
        }

        private static PushMessage ToPush(UserNotification n) => new PushMessage(
            n.Title,
            n.PushBody ?? n.Body,
            n.Route,
            n.Category,
            n.RequestId,
            n.Image,
            NotificationTags.For(n.Category, n.DedupeKey, n.Route));

        private void ReleaseHeld()
        {
            if (_held.IsEmpty) return;

            var now = DateTime.UtcNow;
            foreach (var userId in _held.Keys.ToList())
            {
                try
                {
                    if (_store.GetEffectivePrefs(userId).IsQuietAt(now) || !_held.TryRemove(userId, out var count))
                        continue;

                    var body = count == 1
                        ? "1 notification came in during quiet hours"
                        : count + " notifications came in during quiet hours";
                    _push.Queue(userId, new PushMessage("While you were away", body, "/notifications", NotificationCategories.QuietSummary));
                    _logger.Info("notify: quiet hours ended for user " + userId + ", sent a summary of " + count);
                }
                catch (Exception ex)
                {
                    _logger.Warn("notify: quiet hours summary for user " + userId + " failed: " + ex.Message);
                }
            }
        }
    }
}
