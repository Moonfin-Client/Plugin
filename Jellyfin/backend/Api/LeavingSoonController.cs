using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moonfin.Reclaimerr;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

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

    private static ReclaimerrSettings? Settings => LeavingSoonService.Settings(MoonfinPlugin.Instance?.Configuration);

    /// <summary>
    /// The Leaving Soon Home row for the calling user. Empty when the connector is off or
    /// Reclaimerr can't be reached.
    /// </summary>
    [HttpGet("Row")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<LeavingSoonRowResponse>> GetRow(CancellationToken cancellationToken)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { Error = "User not authenticated" });
        }

        try
        {
            return Ok(await _leaving.Rows.RowAsync(Settings, ViewerFor(userId.Value), cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to build the leaving soon row for user {UserId}", userId);
            return Ok(new LeavingSoonRowResponse());
        }
    }

    /// <summary>Whether one item is leaving, for its details page.</summary>
    [HttpGet("Item/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<LeavingSoonItemResponse>> GetItem([FromRoute] Guid itemId, CancellationToken cancellationToken)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { Error = "User not authenticated" });
        }

        try
        {
            return Ok(await _leaving.Rows.ItemAsync(Settings, ViewerFor(userId.Value), IdOf(itemId), cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check whether {ItemId} is leaving for user {UserId}", itemId, userId);
            return Ok(new LeavingSoonItemResponse());
        }
    }

    /// <summary>Keeps a leaving item for the number of days the admin set.</summary>
    [HttpPost("Keep/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<LeavingSoonActionResponse>> Keep([FromRoute] Guid itemId, CancellationToken cancellationToken)
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null)
        {
            return Unauthorized(new { Error = "User not authenticated" });
        }

        var (status, body) = await _leaving.Rows.KeepAsync(Settings, ViewerFor(userId.Value), IdOf(itemId), cancellationToken).ConfigureAwait(false);
        return StatusCode(status, body);
    }

    // Jellyfin puts the username in the Name claim.
    private LeavingSoonViewer? ViewerFor(Guid userId) =>
        _leaving.ViewerFor(userId, User.Identity?.Name, this.IsAdminFromClaims());

    private static string? IdOf(Guid itemId) => itemId == Guid.Empty ? null : itemId.ToString("N");
}
