using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Moonfin.Server.Services;

/// <summary>
/// Sends push messages through the FCM HTTP v1 API. Auth is hand-rolled: a service
/// account signs a JWT which is exchanged for a short-lived OAuth2 access token.
/// The access token is cached in memory until shortly before it expires.
/// </summary>
public class FcmSender
{
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";
    private const string DefaultTokenUri = "https://oauth2.googleapis.com/token";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<FcmSender> _logger;

    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _cachedToken;
    private DateTimeOffset _tokenExpiry = DateTimeOffset.MinValue;

    // Tracks the account the cached token was minted for, so a config change invalidates it.
    private string? _tokenAccountEmail;

    public FcmSender(IHttpClientFactory httpClientFactory, ILogger<FcmSender> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Sends the message to each token and reports how each went. A token that fails for a passing
    /// reason is tried once more. Never throws for the expected failure paths.
    /// </summary>
    public async Task<IReadOnlyList<PushTokenResult>> SendAsync(
        IReadOnlyList<string> tokens,
        PushMessage message,
        bool iosRequest,
        CancellationToken cancellationToken = default)
    {
        var account = LoadServiceAccount();
        if (account == null)
        {
            return tokens.Select(t => new PushTokenResult(t, false, false, "no service account")).ToList();
        }

        string accessToken;
        try
        {
            accessToken = await GetAccessTokenAsync(account, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to mint FCM access token");
            return tokens.Select(t => new PushTokenResult(t, false, false, "auth_failed")).ToList();
        }

        var results = new List<PushTokenResult>();
        foreach (var token in tokens)
        {
            var result = await SendOneAsync(account, accessToken, token, message, iosRequest, cancellationToken);
            if (result.Retryable)
            {
                await Task.Delay(RetryDelay, cancellationToken);
                result = await SendOneAsync(account, accessToken, token, message, iosRequest, cancellationToken);
            }

            results.Add(result);
        }

        return results;
    }

    /// <summary>
    /// The FCM v1 message for one token. iOS requests carry the category that draws Approve and
    /// Deny, plus the request id the buttons act on.
    /// </summary>
    internal static Dictionary<string, object> BuildMessage(string token, PushMessage message, bool iosRequest)
    {
        var data = new Dictionary<string, string> { ["route"] = message.Route, ["category"] = message.Category };
        var aps = new Dictionary<string, object> { ["sound"] = "default", ["thread-id"] = message.Category };
        if (iosRequest && message.RequestId != null)
        {
            data["requestId"] = message.RequestId;
            data["kind"] = "request";
            aps["category"] = "seerr_request";
        }

        var notification = new Dictionary<string, object> { ["title"] = message.Title, ["body"] = message.Body };
        var androidNotification = new Dictionary<string, object> { ["channel_id"] = message.Channel };
        var android = new Dictionary<string, object> { ["priority"] = "high", ["notification"] = androidNotification };
        var apnsHeaders = new Dictionary<string, string> { ["apns-priority"] = "10" };

        if (!string.IsNullOrEmpty(message.Tag))
        {
            androidNotification["tag"] = message.Tag;
            android["collapse_key"] = message.Tag;
            apnsHeaders["apns-collapse-id"] = message.Tag;
        }

        if (!string.IsNullOrEmpty(message.Image))
        {
            notification["image"] = message.Image;
        }

        return new Dictionary<string, object>
        {
            ["message"] = new Dictionary<string, object>
            {
                ["token"] = token,
                ["notification"] = notification,
                ["data"] = data,
                ["android"] = android,
                ["apns"] = new Dictionary<string, object>
                {
                    ["headers"] = apnsHeaders,
                    ["payload"] = new Dictionary<string, object> { ["aps"] = aps }
                }
            }
        };
    }

    private async Task<PushTokenResult> SendOneAsync(
        ServiceAccount account,
        string accessToken,
        string token,
        PushMessage message,
        bool iosRequest,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return new PushTokenResult(token, false, false, "empty token");
        }

        var url = $"https://fcm.googleapis.com/v1/projects/{account.ProjectId}/messages:send";

        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
            request.Content = new StringContent(
                JsonSerializer.Serialize(BuildMessage(token, message, iosRequest)), Encoding.UTF8, "application/json");

            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new PushTokenResult(token, true, false, null);
            }

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (IsTokenDead(response.StatusCode, responseBody))
            {
                return new PushTokenResult(token, false, true, "UNREGISTERED");
            }

            var status = ExtractErrorStatus(responseBody) ?? ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _logger.LogWarning("FCM send failed with status {Status}: {Detail}", (int)response.StatusCode, status);
            return new PushTokenResult(token, false, false, status);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "FCM send request failed");
            return new PushTokenResult(token, false, false, "network_error");
        }
    }

    private ServiceAccount? LoadServiceAccount()
    {
        var json = MoonfinPlugin.Instance?.Configuration?.GetFcmServiceAccountJson();
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var clientEmail = GetString(root, "client_email");
            var privateKey = GetString(root, "private_key");
            var projectId = GetString(root, "project_id");
            var tokenUri = GetString(root, "token_uri") ?? DefaultTokenUri;

            if (string.IsNullOrEmpty(clientEmail) ||
                string.IsNullOrEmpty(privateKey) ||
                string.IsNullOrEmpty(projectId))
            {
                _logger.LogInformation("FCM service account is missing required fields; push disabled");
                return null;
            }

            return new ServiceAccount(clientEmail, privateKey, projectId, tokenUri);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "FCM service account JSON could not be parsed; push disabled");
            return null;
        }
    }

    private async Task<string> GetAccessTokenAsync(ServiceAccount account, CancellationToken cancellationToken)
    {
        // Refresh ~5 minutes before expiry.
        if (_cachedToken != null &&
            _tokenAccountEmail == account.ClientEmail &&
            DateTimeOffset.UtcNow < _tokenExpiry - TimeSpan.FromMinutes(5))
        {
            return _cachedToken;
        }

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_cachedToken != null &&
                _tokenAccountEmail == account.ClientEmail &&
                DateTimeOffset.UtcNow < _tokenExpiry - TimeSpan.FromMinutes(5))
            {
                return _cachedToken;
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var jwt = BuildSignedJwt(account, now);

            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
                new KeyValuePair<string, string>("assertion", jwt)
            });

            using var response = await client.PostAsync(account.TokenUri, form, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Token endpoint returned {(int)response.StatusCode}");
            }

            using var doc = JsonDocument.Parse(responseBody);
            var accessToken = GetString(doc.RootElement, "access_token");
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp) &&
                exp.ValueKind == JsonValueKind.Number
                ? exp.GetInt32()
                : 3600;

            if (string.IsNullOrEmpty(accessToken))
            {
                throw new InvalidOperationException("Token endpoint returned no access token");
            }

            _cachedToken = accessToken;
            _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            _tokenAccountEmail = account.ClientEmail;
            return accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static string BuildSignedJwt(ServiceAccount account, long now)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { alg = "RS256", typ = "JWT" })));

        var claims = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            iss = account.ClientEmail,
            scope = Scope,
            aud = account.TokenUri,
            iat = now,
            exp = now + 3600
        })));

        var signingInput = header + "." + claims;

        using var rsa = RSA.Create();
        rsa.ImportFromPem(account.PrivateKey);
        var signature = rsa.SignData(
            Encoding.UTF8.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        return signingInput + "." + Base64Url(signature);
    }

    private static bool IsTokenDead(System.Net.HttpStatusCode status, string responseBody)
    {
        if (status == System.Net.HttpStatusCode.NotFound)
        {
            return true;
        }

        var errorStatus = ExtractErrorStatus(responseBody);
        return string.Equals(errorStatus, "UNREGISTERED", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(errorStatus, "NOT_FOUND", StringComparison.OrdinalIgnoreCase);
    }

    // Pulls error.status from an FCM error body without exposing the rest of it.
    private static string? ExtractErrorStatus(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("status", out var statusProp))
            {
                return statusProp.GetString();
            }
        }
        catch
        {
            // Non-JSON body; nothing to extract.
        }

        return null;
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record ServiceAccount(
        string ClientEmail, string PrivateKey, string ProjectId, string TokenUri);
}
