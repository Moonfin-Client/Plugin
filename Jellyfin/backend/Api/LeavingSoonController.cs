using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moonfin.LeavingSoon;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// Leaving Soon: the Home row of titles nobody added to, played or kept for a while, whether one
/// title is leaving, and Keep. It only warns; nothing here deletes anything.
/// </summary>
[ApiController]
[Route("Moonfin/LeavingSoon")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public class LeavingSoonController : ControllerBase
{
    private readonly LeavingSoonService _leaving;
    private readonly ILogger<LeavingSoonController> _logger;

    public LeavingSoonController(LeavingSoonService leaving, ILogger<LeavingSoonController> logger)
    {
        _leaving = leaving;
        _logger = logger;
    }

    private static LeavingSoonSettings? Settings => LeavingSoonService.Settings(MoonfinPlugin.Instance?.Configuration);

    /// <summary>The Leaving Soon Home row for the calling user, soonest first. Empty when the admin hasn't turned it on.</summary>
    [HttpGet("Row")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public ActionResult<LeavingSoonRowResponse> GetRow()
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(NotAuthenticated());
        }

        var settings = Settings;
        if (settings == null)
        {
            return Ok(new LeavingSoonRowResponse());
        }

        try
        {
            return Ok(_leaving.Tracker.Row(settings, _leaving.ViewerFor(userId.Value, this.IsAdminFromClaims())));
        }
        catch (Exception ex)
        {
            // Not an empty row, which would take the titles an app already shows off its Home.
            _logger.LogError(ex, "Failed to build the leaving soon row for user {UserId}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new LeavingSoonRowResponse { Success = false });
        }
    }

    /// <summary>Whether one item is leaving, for its details page.</summary>
    [HttpGet("Item/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<LeavingSoonItemResponse> GetItem([FromRoute] string itemId)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(NotAuthenticated());
        }

        var settings = Settings;
        var key = LeavingSoonService.ItemKey(itemId);
        if (settings == null || key == null)
        {
            return Ok(new LeavingSoonItemResponse());
        }

        try
        {
            return Ok(_leaving.Tracker.Item(settings, _leaving.ViewerFor(userId.Value, this.IsAdminFromClaims()), key));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check whether {ItemId} is leaving for user {UserId}", itemId, userId);
            return Ok(new LeavingSoonItemResponse());
        }
    }

    /// <summary>Restarts a leaving title's countdown. Pressing it again while it's kept is fine.</summary>
    [HttpPost("Keep/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<LeavingSoonKeepResponse> Keep([FromRoute] string itemId)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(NotAuthenticated());
        }

        var settings = Settings;
        if (settings == null)
        {
            return NotFound(new LeavingSoonKeepResponse { Error = "Leaving Soon is turned off" });
        }

        // Before the user or the item is looked up, so a refused caller costs nothing. Keep
        // checks it again for callers that skip this.
        var isAdmin = this.IsAdminFromClaims();
        if (settings.KeepAdminsOnly && !isAdmin)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new LeavingSoonKeepResponse { Error = LeavingSoonTracker.AdminsOnlyError });
        }

        try
        {
            var (status, body) = _leaving.Tracker.Keep(settings, _leaving.ViewerFor(userId.Value, isAdmin), LeavingSoonService.ItemKey(itemId));
            return StatusCode(status, body);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to keep {ItemId} for user {UserId}", itemId, userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new LeavingSoonKeepResponse { Error = "The item could not be kept" });
        }
    }

    private static LeavingSoonKeepResponse NotAuthenticated() => new LeavingSoonKeepResponse { Error = "User not authenticated" };
}
