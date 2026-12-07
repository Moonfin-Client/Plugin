using System.Net.Mime;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moonfin.Reclaimerr;
using Moonfin.Server.Models;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

[ApiController]
[Route("Moonfin/Reclaimerr")]
[Produces(MediaTypeNames.Application.Json)]
public class ReclaimerrController : ControllerBase
{
    private readonly ReclaimerrLeavingSoonService _leavingSoon;
    private readonly ReclaimerrSource _source;
    private readonly ILogger<ReclaimerrController> _logger;

    public ReclaimerrController(
        ReclaimerrLeavingSoonService leavingSoon,
        ReclaimerrSource source,
        ILogger<ReclaimerrController> logger)
    {
        _leavingSoon = leavingSoon;
        _source = source;
        _logger = logger;
    }

    [HttpGet("LeavingSoon")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ReclaimerrLeavingSoonResponse>> GetLeavingSoon(CancellationToken cancellationToken)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { Error = "User not authenticated" });
        }

        try
        {
            return Ok(await _leavingSoon.BuildAsync(userId.Value, this.IsAdminFromClaims(), cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to build the Reclaimerr Leaving Soon row for user {UserId}", userId);
            return Ok(new ReclaimerrLeavingSoonResponse());
        }
    }

    [HttpPost("Test")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult> TestConnection([FromBody] ReclaimerrTestRequest? body, CancellationToken cancellationToken)
    {
        var config = MoonfinPlugin.Instance?.Configuration;
        var url = !string.IsNullOrWhiteSpace(body?.Url) ? body!.Url : config?.ReclaimerrUrl;
        var token = !string.IsNullOrWhiteSpace(body?.ApiToken) && body!.ApiToken != "********"
            ? body.ApiToken
            : config?.ReclaimerrApiToken;

        _source.Invalidate();
        var result = await _source.CheckAsync(url, token, cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            ok = result.Ok,
            version = result.Version,
            itemCount = result.ItemCount,
            error = result.Error,
        });
    }
}

public sealed class ReclaimerrTestRequest
{
    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("apiToken")]
    public string? ApiToken { get; set; }
}
