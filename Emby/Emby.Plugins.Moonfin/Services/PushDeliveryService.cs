using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;
using Moonfin.Notifications;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// What a push says and how the phone should file it. A request id marks a Seerr request, which
    /// iOS shows with Approve and Deny.
    /// </summary>
    public sealed record PushMessage(
        string Title,
        string Body,
        string Route,
        string Category,
        string? RequestId = null,
        string? Image = null,
        string? Tag = null)
    {
        public string Channel => NotificationCategories.ChannelFor(Category);
    }

    public sealed record PushTokenResult(string Token, bool Ok, bool Dead, string? Error)
    {
        // FCM's own passing failures, a network error, and the relay itself being down.
        public bool Retryable => !Ok && !Dead &&
            Error is "UNAVAILABLE" or "INTERNAL" or "network_error" or "relay unavailable" or "500" or "502" or "503" or "504";
    }

    public sealed record PushDeviceOutcome(string? Platform, string? DeviceId, bool Ok, bool Dead, string? Error);

    /// <summary>
    /// Delivers a push to every registered device of a user, so backgrounded or closed clients still
    /// get it. The hosted relay is the default and needs no service account, but a self-hoster who
    /// configures their own gets direct FCM instead. Both take the same message, and dead tokens are pruned.
    /// </summary>
    public class PushDeliveryService
    {
        private readonly NotificationStore _store;
        private readonly RelaySender _relaySender;
        private readonly FcmSender _fcmSender;
        private readonly ILogger _logger;

        public PushDeliveryService(NotificationStore store, RelaySender relaySender, FcmSender fcmSender, ILogger logger)
        {
            _store = store;
            _relaySender = relaySender;
            _fcmSender = fcmSender;
            _logger = logger;
        }

        /// <summary>Sends in the background so a slow or failing push never holds up the caller.</summary>
        public void Queue(Guid userId, PushMessage message) => _ = Task.Run(async () =>
        {
            try
            {
                await SendAsync(userId, message, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warn("Push delivery failed for user " + userId + ": " + ex.Message);
            }
        });

        /// <summary>
        /// Sends to every registered device of the user and reports each one. Empty when push is off
        /// or the user has no devices.
        /// </summary>
        public async Task<IReadOnlyList<PushDeviceOutcome>> SendAsync(Guid userId, PushMessage message, CancellationToken cancellationToken)
        {
            var config = Plugin.Instance?.Configuration;
            if (config == null || !config.PushEnabled)
                return Array.Empty<PushDeviceOutcome>();

            var devices = _store.GetUserDevices(userId).Where(d => !string.IsNullOrWhiteSpace(d.Token)).ToList();
            if (devices.Count == 0)
                return Array.Empty<PushDeviceOutcome>();

            // iOS draws Approve and Deny from the category on the push itself. Everything else gets the
            // same message, which the OS shows even when the app was force-closed.
            var groups = message.RequestId == null
                ? new[] { (IosRequest: false, Devices: devices) }
                : new[]
                {
                    (IosRequest: true, Devices: devices.Where(IsIos).ToList()),
                    (IosRequest: false, Devices: devices.Where(d => !IsIos(d)).ToList())
                };

            var outcomes = new List<PushDeviceOutcome>();
            foreach (var group in groups.Where(g => g.Devices.Count > 0))
            {
                var tokens = group.Devices.Select(d => d.Token).ToList();
                var results = config.HasServiceAccount
                    ? await _fcmSender.SendAsync(tokens, message, group.IosRequest, cancellationToken).ConfigureAwait(false)
                    : await _relaySender.SendAsync(tokens, message, group.IosRequest, cancellationToken).ConfigureAwait(false);

                foreach (var device in group.Devices)
                {
                    var result = results.FirstOrDefault(r => r.Token == device.Token)
                        ?? new PushTokenResult(device.Token, false, false, "no answer");
                    if (result.Dead)
                        _store.RemoveDeviceByToken(userId, device.Token);

                    outcomes.Add(new PushDeviceOutcome(device.Platform, device.DeviceId, result.Ok, result.Dead, result.Error));
                }
            }

            if (outcomes.Any(o => !o.Ok))
            {
                _logger.Info("push: user " + userId + " sent " + outcomes.Count(o => o.Ok) + " of " + outcomes.Count +
                    ", pruned " + outcomes.Count(o => o.Dead) + " dead tokens", 0);
            }

            return outcomes;
        }

        private static bool IsIos(DeviceRegistration d) =>
            string.Equals(d.Platform, "ios", StringComparison.OrdinalIgnoreCase);
    }
}
