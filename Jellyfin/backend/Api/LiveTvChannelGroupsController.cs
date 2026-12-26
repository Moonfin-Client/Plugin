using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

[ApiController]
[Authorize(Policy = Policies.LiveTvAccess)]
[Route("Moonfin/LiveTv/ChannelGroups")]
public sealed class LiveTvChannelGroupsController(LiveTvChannelGroupsService groups) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public IActionResult Get(CancellationToken cancellationToken)
    {
        var userId = this.GetUserIdFromClaims();
        if (!userId.HasValue || userId == Guid.Empty) return Unauthorized();
        var lineup = groups.GetLineup(userId.Value, cancellationToken);
        return lineup is null ? StatusCode(StatusCodes.Status503ServiceUnavailable) : Ok(lineup);
    }
}
