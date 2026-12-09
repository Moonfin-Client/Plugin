using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Sends push through the hosted relay, which holds the shared service account and forwards to
    /// FCM. The plugin only posts device tokens plus the payload, so distributed builds never carry
    /// the owner's credentials. One request carries all of a user's tokens. The relay reports which
    /// ones are dead so the caller can prune them.
    /// </summary>
    public class RelaySender
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

        private readonly ILogger _logger;

        public RelaySender(ILogger logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Posts the tokens and message to the relay and reports each token. A failed call, or a token
        /// FCM couldn't take for a passing reason, is tried once more. A token is only reported dead
        /// when the relay says FCM no longer knows it, so nothing is pruned on a transient error.
        /// </summary>
        public async Task<IReadOnlyList<PushTokenResult>> SendAsync(
            IReadOnlyList<string> tokens,
            PushMessage message,
            bool iosRequest,
            CancellationToken cancellationToken = default)
        {
            if (tokens.Count == 0)
                return Array.Empty<PushTokenResult>();

            var config = Plugin.Instance?.Configuration;
            var relayUrl = config?.PushRelayUrl;
            var appKey = config?.GetRelayAppKey();
            if (config?.PushRelayEnabled != true || string.IsNullOrWhiteSpace(relayUrl) || string.IsNullOrWhiteSpace(appKey))
                return tokens.Select(t => new PushTokenResult(t, false, false, "relay off")).ToList();

            var results = new Dictionary<string, PushTokenResult>(StringComparer.Ordinal);
            var pending = tokens.ToList();
            for (var attempt = 0; attempt < 2 && pending.Count > 0; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);

                foreach (var result in await PostAsync(relayUrl!, appKey!, pending, message, iosRequest, cancellationToken).ConfigureAwait(false))
                    results[result.Token] = result;

                pending = pending.Where(t => results.TryGetValue(t, out var r) && r.Retryable).ToList();
            }

            return tokens.Select(t => results.TryGetValue(t, out var r) ? r : new PushTokenResult(t, false, false, "no answer")).ToList();
        }

        private async Task<IReadOnlyList<PushTokenResult>> PostAsync(
            string relayUrl,
            string appKey,
            IReadOnlyList<string> tokens,
            PushMessage message,
            bool iosRequest,
            CancellationToken cancellationToken)
        {
            var data = new Dictionary<string, string> { ["category"] = message.Category };
            if (iosRequest && message.RequestId != null)
            {
                data["requestId"] = message.RequestId;
                data["kind"] = "request";
            }

            var payload = new Dictionary<string, object>
            {
                ["tokens"] = tokens,
                ["title"] = message.Title,
                ["body"] = message.Body,
                ["route"] = message.Route,
                ["data"] = data,
                ["channelId"] = message.Channel,
                ["threadId"] = message.Category
            };
            if (iosRequest)
                payload["apnsCategory"] = "seerr_request";
            if (!string.IsNullOrEmpty(message.Tag))
                payload["collapseKey"] = message.Tag!;
            if (!string.IsNullOrEmpty(message.Image))
                payload["image"] = message.Image!;

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

                using var request = new HttpRequestMessage(HttpMethod.Post, relayUrl);
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + appKey);
                request.Content = new StringContent(
                    JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

                using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    _logger.Warn("Push relay returned status " + status);
                    var error = status >= 500 || status == 429 ? "relay unavailable" : "relay status " + status;
                    return tokens.Select(t => new PushTokenResult(t, false, false, error)).ToList();
                }

                var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ParseResults(responseBody);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) || !cancellationToken.IsCancellationRequested)
            {
                _logger.Warn("Push relay request failed: " + ex.Message);
                return tokens.Select(t => new PushTokenResult(t, false, false, "network_error")).ToList();
            }
        }

        // Reads results[] as token, ok, dead and status. Malformed bodies report nothing, so nothing is pruned.
        private static IReadOnlyList<PushTokenResult> ParseResults(string responseBody)
        {
            var results = new List<PushTokenResult>();
            if (string.IsNullOrWhiteSpace(responseBody)) return results;

            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                if (!doc.RootElement.TryGetProperty("results", out var entries) ||
                    entries.ValueKind != JsonValueKind.Array)
                    return results;

                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object ||
                        !entry.TryGetProperty("token", out var tokenProp) ||
                        tokenProp.ValueKind != JsonValueKind.String ||
                        string.IsNullOrEmpty(tokenProp.GetString()))
                        continue;

                    var ok = entry.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
                    var dead = entry.TryGetProperty("dead", out var deadProp) && deadProp.ValueKind == JsonValueKind.True;
                    var status = entry.TryGetProperty("status", out var statusProp) && statusProp.ValueKind == JsonValueKind.String
                        ? statusProp.GetString()
                        : null;
                    results.Add(new PushTokenResult(tokenProp.GetString()!, ok, dead, ok ? null : status));
                }
            }
            catch
            {
                // Not JSON or not the expected shape, so nothing is reported.
            }

            return results;
        }
    }
}
