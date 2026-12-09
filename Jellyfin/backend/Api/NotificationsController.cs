using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// API controller for Moonfin push notification preferences, device registration,
/// and the inbound Seerr webhook.
/// </summary>
[ApiController]
[Route("Moonfin/Notifications")]
[Produces(MediaTypeNames.Application.Json)]
public class NotificationsController : ControllerBase
{
    private const string WebhookSecretHeader = "X-Moonfin-Webhook-Secret";

    private readonly NotificationStore _store;
    private readonly SeerrWebhookService _webhookService;
    private readonly SeerrProvisioningService _provisioning;
    private readonly NotificationCenter _center;

    public NotificationsController(
        NotificationStore store,
        SeerrWebhookService webhookService,
        SeerrProvisioningService provisioning,
        NotificationCenter center)
    {
        _store = store;
        _webhookService = webhookService;
        _provisioning = provisioning;
        _center = center;
    }

    /// <summary>
    /// Saves the caller's notification choices. Only the fields sent change, so the ones the
    /// user never touched keep following the admin defaults.
    /// </summary>
    [HttpPost("Prefs")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public IActionResult SavePrefs([FromBody] NotificationPrefsUpdate request)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        if (request.Validate() is { } error)
        {
            return BadRequest(new { error });
        }

        _store.SavePrefs(userId.Value, request);
        return Ok(new { success = true });
    }

    /// <summary>
    /// Returns the caller's notification choices with the admin and built-in defaults filled in.
    /// </summary>
    [HttpGet("Prefs")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetPrefs()
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        var prefs = _store.GetEffectivePrefs(userId.Value);
        return Ok(new
        {
            notifyOnNewRequests = prefs.NotifyOnNewRequests,
            notifyOnLibraryAdded = prefs.NotifyOnLibraryAdded,
            notifyOnIssues = prefs.NotifyOnIssues,
            notifyOnNewMedia = prefs.NotifyOnNewMedia,
            notifyOnRecordings = prefs.NotifyOnRecordings,
            newMediaScope = prefs.NewMediaScope,
            newMediaLibraryIds = prefs.NewMediaLibraryIds,
            quietHoursEnabled = prefs.QuietHoursEnabled,
            quietHoursStart = prefs.QuietHoursStart,
            quietHoursEnd = prefs.QuietHoursEnd
        });
    }

    /// <summary>The caller's recent notifications, newest first.</summary>
    [HttpGet("History")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetHistory([FromQuery] int? limit)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        var history = _store.GetHistory(userId.Value);
        var take = Math.Clamp(limit ?? NotificationHistory.MaxItems, 1, NotificationHistory.MaxItems);
        return Ok(new
        {
            items = history.Items.Take(take),
            unreadCount = history.UnreadCount,
            lastReadUtc = history.LastReadUtc
        });
    }

    /// <summary>Marks every notification in the caller's history as read.</summary>
    [HttpPost("History/Read")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult MarkHistoryRead()
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        _store.MarkHistoryRead(userId.Value, DateTime.UtcNow);
        return Ok(new { success = true });
    }

    /// <summary>Clears the caller's notification history.</summary>
    [HttpDelete("History")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult ClearHistory()
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        _store.ClearHistory(userId.Value);
        return Ok(new { success = true });
    }

    /// <summary>
    /// Registers a push token for the caller so backgrounded clients receive notifications.
    /// </summary>
    [HttpPost("Register")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult RegisterDevice([FromBody] DeviceRegistrationRequest request)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        if (string.IsNullOrWhiteSpace(request.Token))
        {
            return BadRequest(new { error = "Token is required" });
        }

        _store.RegisterDevice(userId.Value, request.Token, request.Platform, request.DeviceId);
        return Ok(new { success = true });
    }

    /// <summary>
    /// Removes a registered push token for the caller.
    /// </summary>
    [HttpDelete("Register")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult UnregisterDevice([FromBody] DeviceRegistrationRequest request)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        _store.UnregisterDevice(userId.Value, request.Token, request.DeviceId);
        return Ok(new { success = true });
    }

    /// <summary>
    /// Sends the caller a test notification in the app and to every phone, and reports how each
    /// phone took it.
    /// </summary>
    [HttpPost("Test")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SendTestNotification()
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { error = "User not authenticated" });
        }

        var pushEnabled = MoonfinPlugin.Instance?.Configuration?.PushEnabled == true;
        var devicesCount = _store.GetUserDevices(userId.Value).Count;
        var outcomes = await _center.SendTestAsync(userId.Value, HttpContext.RequestAborted);

        return Ok(new
        {
            success = true,
            pushEnabled,
            devicesCount,
            devices = outcomes.Select(o => new
            {
                platform = o.Platform,
                deviceId = o.DeviceId,
                ok = o.Ok,
                dead = o.Dead,
                error = o.Error
            })
        });
    }

    /// <summary>
    /// The notifications admins can reword, with the built-in text and the placeholders each one
    /// takes, for the admin page's editor.
    /// </summary>
    [HttpGet("Templates")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetTemplates()
    {
        return Ok(Moonfin.Notifications.NotificationTemplates.Defaults.Select(t => new
        {
            key = t.Key,
            category = t.Category,
            label = t.Label,
            title = t.Title,
            body = t.Body,
            placeholders = t.Placeholders
        }));
    }

    /// <summary>
    /// Returns the webhook URL and secret an admin should paste into Seerr's webhook agent.
    /// </summary>
    [HttpGet("WebhookInfo")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> WebhookInfo()
    {
        var config = MoonfinPlugin.Instance?.Configuration;
        var secret = config?.SeerrWebhookSecret ?? string.Empty;
        var baseUrl = ResolvePublicBaseUrl(config?.PublicServerUrl);
        var url = $"{baseUrl}/Moonfin/Seerr/Webhook?secret={Uri.EscapeDataString(secret)}";

        var currentTypes = await _provisioning.GetLiveWebhookTypesAsync(HttpContext.RequestAborted);

        return Ok(new
        {
            url,
            secret,
            secretHeader = WebhookSecretHeader,
            notificationTypes = new[]
            {
                "MEDIA_PENDING", "MEDIA_APPROVED", "MEDIA_AVAILABLE", "MEDIA_DECLINED",
                "MEDIA_FAILED", "MEDIA_AUTO_APPROVED",
                "ISSUE_CREATED", "ISSUE_COMMENT", "ISSUE_RESOLVED", "ISSUE_REOPENED"
            },
            status = _provisioning.LastStatus.ToString(),
            message = _provisioning.LastMessage,
            likelyUnreachable = _provisioning.LastResolvedUrlLikelyUnreachable,
            currentTypes,
            expectedTypes = SeerrProvisioningService.TargetTypes
        });
    }

    /// <summary>
    /// Clears the provisioning throttle and re-registers Moonfin's webhook in Seerr immediately.
    /// </summary>
    [HttpPost("Reprovision")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reprovision()
    {
        var result = await _provisioning.ForceReprovisionAsync(HttpContext.RequestAborted);
        return Ok(new
        {
            status = result.Status.ToString(),
            message = result.Message
        });
    }

    /// <summary>
    /// Inbound Seerr webhook. Authenticated by a shared secret rather than a Jellyfin token.
    /// </summary>
    [HttpPost("/Moonfin/Seerr/Webhook")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SeerrWebhook([FromQuery] string? secret)
    {
        var configured = MoonfinPlugin.Instance?.Configuration?.SeerrWebhookSecret;
        var presented = secret;
        if (string.IsNullOrEmpty(presented) &&
            Request.Headers.TryGetValue(WebhookSecretHeader, out var headerValue))
        {
            presented = headerValue.ToString();
        }

        if (!IsSecretValid(configured, presented))
        {
            return Unauthorized();
        }

        try
        {
            using var reader = new StreamReader(Request.Body, Encoding.UTF8);
            var raw = await reader.ReadToEndAsync();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return Ok();
            }

            using var doc = JsonDocument.Parse(raw);
            var payload = doc.RootElement.Clone();
            _ = Task.Run(() => _webhookService.HandleWebhookAsync(payload));
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "Invalid JSON payload" });
        }

        return Ok();
    }

    private static bool IsSecretValid(string? configured, string? presented)
    {
        if (string.IsNullOrEmpty(configured) || string.IsNullOrEmpty(presented))
        {
            return false;
        }

        var a = Encoding.UTF8.GetBytes(configured);
        var b = Encoding.UTF8.GetBytes(presented);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private string ResolvePublicBaseUrl(string? configuredUrl)
    {
        if (!string.IsNullOrWhiteSpace(configuredUrl))
        {
            return configuredUrl.TrimEnd('/');
        }

        return $"{Request.Scheme}://{Request.Host.Value}";
    }
}

/// <summary>Request body for registering or removing a push device.</summary>
public class DeviceRegistrationRequest
{
    public string? Token { get; set; }
    public string? Platform { get; set; }
    public string? DeviceId { get; set; }
}
