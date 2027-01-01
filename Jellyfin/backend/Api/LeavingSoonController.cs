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
/// title is leaving, and Keep. The idle countdown only warns. The only titles that are ever
/// deleted are the ones an admin approved from a user's deletion request, by a scheduled task
/// that is off until an admin turns it on.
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

    private static LeavingSoonDeleteSettings DeleteSettings => LeavingSoonService.DeleteSettings(MoonfinPlugin.Instance?.Configuration);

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
            return Ok(_leaving.Tracker.Row(settings, ViewerFor(userId.Value)));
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

        var key = LeavingSoonService.ItemKey(itemId);
        if (key == null)
        {
            return Ok(new LeavingSoonItemResponse());
        }

        try
        {
            return Ok(_leaving.Requests.Item(Settings, DeleteSettings, ViewerFor(userId.Value), key));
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
            var (status, body) = _leaving.Tracker.Keep(settings, ViewerFor(userId.Value), LeavingSoonService.ItemKey(itemId));
            return StatusCode(status, body);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to keep {ItemId} for user {UserId}", itemId, userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new LeavingSoonKeepResponse { Error = "The item could not be kept" });
        }
    }

    /// <summary>Asks for a movie or series to be deleted. An admin has to approve it, with a date, before anything happens.</summary>
    [HttpPost("RequestDelete/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<LeavingSoonRequestResponse>> RequestDelete([FromRoute] string itemId, CancellationToken cancellationToken)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new LeavingSoonRequestResponse { Error = "User not authenticated" });
        }

        // Before the body is read, so a refused caller costs nothing.
        var deleteSettings = DeleteSettings;
        if (!deleteSettings.RequestsEnabled)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new LeavingSoonRequestResponse { Error = "Deletion requests are turned off" });
        }

        // Read here rather than by model binding: a body over the cap makes Kestrel throw while binding, which Jellyfin turns into a 500 instead of a 413.
        var bytes = await LeavingSoonBody.ReadCappedAsync(Request.Body, cancellationToken).ConfigureAwait(false);
        if (bytes == null)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new LeavingSoonRequestResponse { Error = "The request body is too large" });
        }

        if (!LeavingSoonBody.TryParse<LeavingSoonRequestBody>(bytes, out var body))
        {
            return BadRequest(new LeavingSoonRequestResponse { Error = "The request body is not valid" });
        }

        try
        {
            var (status, answer) = _leaving.Requests.RequestDelete(deleteSettings, ViewerFor(userId.Value), LeavingSoonService.ItemKey(itemId), body.Reason);
            return StatusCode(status, answer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save a deletion request of {ItemId} for user {UserId}", itemId, userId);
            return StatusCode(StatusCodes.Status500InternalServerError, new LeavingSoonRequestResponse { Error = "The request could not be saved" });
        }
    }

    /// <summary>The deletion requests, for the admin's queue. Admins only.</summary>
    [HttpGet("Requests")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<LeavingSoonRequestList> GetRequests([FromQuery] string? status)
    {
        if (this.GetUserIdFromClaims() == null)
        {
            return Unauthorized(new LeavingSoonRequestList { Success = false, Error = "User not authenticated" });
        }

        if (!this.IsAdminFromClaims())
        {
            return StatusCode(StatusCodes.Status403Forbidden, new LeavingSoonRequestList { Success = false, Error = LeavingSoonRequests.AdminOnly });
        }

        try
        {
            var (code, body) = _leaving.Requests.List(AdminViewer(), status);
            return StatusCode(code, body);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to list the deletion requests");
            return StatusCode(StatusCodes.Status500InternalServerError, new LeavingSoonRequestList { Success = false, Error = "The requests could not be read" });
        }
    }

    /// <summary>Schedules a request for deletion on a date. Admins only.</summary>
    [HttpPost("Requests/{id}/Approve")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<LeavingSoonAdminActionResponse>> Approve([FromRoute] string id, CancellationToken cancellationToken) =>
        AdminAction<LeavingSoonApproveBody>(cancellationToken, (viewer, body) => _leaving.Requests.Approve(DeleteSettings, viewer, id, body.DeleteAt));

    /// <summary>Turns a waiting request down, with an optional note. Admins only.</summary>
    [HttpPost("Requests/{id}/Reject")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<LeavingSoonAdminActionResponse>> Reject([FromRoute] string id, CancellationToken cancellationToken) =>
        AdminAction<LeavingSoonRejectBody>(cancellationToken, (viewer, body) => _leaving.Requests.Reject(viewer, id, body.Note));

    /// <summary>Takes a scheduled request off its date. Admins only.</summary>
    [HttpPost("Requests/{id}/Cancel")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<ActionResult<LeavingSoonAdminActionResponse>> Cancel([FromRoute] string id, CancellationToken cancellationToken) =>
        AdminAction<LeavingSoonRejectBody>(cancellationToken, (viewer, _) => _leaving.Requests.Cancel(viewer, id));

    // Admins only, checked before the body is read. Reads the capped body and answers with what the action says.
    private async Task<ActionResult<LeavingSoonAdminActionResponse>> AdminAction<TBody>(
        CancellationToken cancellationToken,
        Func<LeavingSoonViewer?, TBody, (int Status, LeavingSoonAdminActionResponse Body)> action)
        where TBody : class, new()
    {
        if (this.GetUserIdFromClaims() == null)
        {
            return Unauthorized(new LeavingSoonAdminActionResponse { Error = "User not authenticated" });
        }

        if (!this.IsAdminFromClaims())
        {
            return StatusCode(StatusCodes.Status403Forbidden, new LeavingSoonAdminActionResponse { Error = LeavingSoonRequests.AdminOnly });
        }

        var bytes = await LeavingSoonBody.ReadCappedAsync(Request.Body, cancellationToken).ConfigureAwait(false);
        if (bytes == null)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new LeavingSoonAdminActionResponse { Error = "The request body is too large" });
        }

        if (!LeavingSoonBody.TryParse<TBody>(bytes, out var body))
        {
            return BadRequest(new LeavingSoonAdminActionResponse { Error = "The request body is not valid" });
        }

        try
        {
            var (status, answer) = action(AdminViewer(), body);
            return StatusCode(status, answer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to change a deletion request");
            return StatusCode(StatusCodes.Status500InternalServerError, new LeavingSoonAdminActionResponse { Error = "The request could not be changed" });
        }
    }

    // Jellyfin puts the user's name in the Name claim.
    private LeavingSoonViewer? ViewerFor(Guid userId) =>
        _leaving.ViewerFor(userId, this.IsAdminFromClaims(), User.Identity?.Name);

    // An admin's own account, which the queue only needs the name and the admin flag of.
    private LeavingSoonViewer AdminViewer() =>
        new LeavingSoonViewer(true, _ => new Dictionary<string, LeavingSoonVisibleItem>(), null, this.GetUserIdFromClaims()?.ToString("N") ?? string.Empty, User.Identity?.Name ?? string.Empty);

    private static LeavingSoonKeepResponse NotAuthenticated() => new LeavingSoonKeepResponse { Error = "User not authenticated" };
}
