using System.Net.Mime;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Helpers;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// The release data Moonbase keeps from Seerr, for clients that want to show it themselves:
/// days since a movie came out in cinemas, digitally or on disc, and a series' status,
/// seasons and episodes.
/// </summary>
[ApiController]
[Route("Moonfin/ReleaseInfo")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public class ReleaseInfoController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly ReleaseInfoService _releaseInfo;

    public ReleaseInfoController(ILibraryManager libraryManager, ReleaseInfoService releaseInfo)
    {
        _libraryManager = libraryManager;
        _releaseInfo = releaseInfo;
    }

    /// <summary>
    /// The values of up to 200 movies, series and seasons the caller can see, keyed by the id
    /// sent. Items without release data yet are left out, and their data is fetched.
    /// </summary>
    [HttpGet("Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetItems([FromQuery] string? ids = null)
    {
        var items = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var enabled = _releaseInfo.Enabled;
        var userId = this.GetUserIdFromClaims();
        var viewer = userId.HasValue ? UserReflection.ResolveUser(HttpContext.RequestServices, userId.Value) : null;
        if (!enabled || viewer == null || string.IsNullOrWhiteSpace(ids))
        {
            return Ok(new { enabled, items });
        }

        foreach (var raw in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(200))
        {
            if (!Guid.TryParse(raw, out var itemGuid))
            {
                continue;
            }

            var item = _libraryManager.GetItemById(itemGuid);
            if (item == null || ReleaseInfoService.KeyFor(item) == null || !UserReflection.IsVisibleTo(item, viewer))
            {
                continue;
            }

            var facts = _releaseInfo.FactsFor(item).Describe();
            if (facts.Count > 0)
            {
                items[raw] = new
                {
                    type = ReleaseInfoService.ItemType(item),
                    facts = facts.Select(f => new { field = f.Field, value = f.Value, source = f.Source }),
                };
            }
        }

        return Ok(new { enabled, items });
    }

    /// <summary>Whether release data can be fetched, for the admin page.</summary>
    [HttpGet("Status")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetStatus()
    {
        var config = MoonfinPlugin.Instance?.Configuration;
        return Ok(new
        {
            seerrEnabled = config?.SeerrEnabled == true && !string.IsNullOrEmpty(config.GetEffectiveSeerrUrl()),
            inUse = _releaseInfo.Enabled,
            adminSession = _releaseInfo.HasAdminSession,
            stored = _releaseInfo.StoredCount,
            pending = _releaseInfo.Queue.PendingCount,
        });
    }
}
