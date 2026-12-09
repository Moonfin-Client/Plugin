using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Notifications;
using Moonfin.Server.Models;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// A child in Kids Mode asking their grown-ups to leave it. The grown-ups come from the child's
/// settings, which only an admin sets, and the child's app waits on the answer here.
/// </summary>
[ApiController]
[Route("Moonfin/Notifications/KidsAsk")]
[Authorize]
[Produces(MediaTypeNames.Application.Json)]
public class KidsAskController : ControllerBase
{
    private readonly KidsAskStore _asks;
    private readonly MoonfinSettingsService _settings;
    private readonly NotificationCenter _center;
    private readonly IUserDirectory _users;

    public KidsAskController(KidsAskStore asks, MoonfinSettingsService settings, NotificationCenter center, IUserDirectory users)
    {
        _asks = asks;
        _settings = settings;
        _center = center;
        _users = users;
    }

    /// <summary>Asks the caller's grown-ups to let them leave Kids Mode.</summary>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Ask([FromBody] KidsAskRequest request)
    {
        if (this.GetUserIdFromClaims() is not { } userId)
        {
            return Unauthorized();
        }

        var profile = (request.Profile ?? "global").ToLowerInvariant();
        if (!MoonfinUserSettings.ValidProfiles.Contains(profile))
        {
            return BadRequest(new { error = "Invalid profile: " + request.Profile });
        }

        var resolved = await _settings.GetResolvedProfileAsync(userId, profile) ?? _settings.AdminDefaultsFor(profile);
        var users = _users.Users();
        var grownUps = (resolved?.KidsModeGrownUps ?? [])
            .Where(g => Guid.TryParse(g.UserId, out var id) && id != userId && users.Any(u => u.Id == id))
            .ToList();
        if (grownUps.Count == 0)
        {
            return NotFound(new { error = "No grown-ups are set for this account" });
        }

        var kidName = users.FirstOrDefault(u => u.Id == userId)?.Name ?? "Your child";
        var (ask, fresh) = _asks.Open(userId.ToString("N"), kidName, grownUps, DateTime.UtcNow);
        if (fresh)
        {
            foreach (var grownUp in ask.GrownUps)
            {
                _center.Send(Guid.Parse(grownUp.UserId), new UserNotification(
                    NotificationCategories.KidsAsk,
                    kidName + " wants to leave Kids Mode",
                    "Approve turns Kids Mode off on " + kidName + "'s device.",
                    "/kids-ask/" + ask.Id,
                    DedupeKey: ask.Id,
                    RequestId: ask.PushRequestId,
                    KeepInHistory: false));
            }
        }

        return Ok(View(ask));
    }

    /// <summary>Where an ask stands, for the child waiting on it or a grown-up about to answer.</summary>
    [HttpGet("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Get([FromRoute] string id)
    {
        if (this.GetUserIdFromClaims() is not { } userId)
        {
            return Unauthorized();
        }

        var ask = _asks.Get(id, userId.ToString("N"), DateTime.UtcNow);
        return ask == null ? NotFound(new { error = "This ask has ended" }) : Ok(View(ask));
    }

    /// <summary>A grown-up's answer. The first one stands.</summary>
    [HttpPost("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Answer([FromRoute] string id, [FromBody] KidsAskAnswer answer)
    {
        if (this.GetUserIdFromClaims() is not { } userId)
        {
            return Unauthorized();
        }

        var ask = _asks.Answer(id, userId.ToString("N"), answer.Approve, DateTime.UtcNow);
        return ask == null ? NotFound(new { error = "This ask has ended" }) : Ok(View(ask));
    }

    private static object View(KidsAsk ask) => new
    {
        id = ask.Id,
        kidName = ask.KidName,
        status = ask.Status,
        answeredBy = ask.AnsweredBy,
    };
}

/// <summary>The profile the child's app syncs, so its grown-ups resolve the way its settings do.</summary>
public class KidsAskRequest
{
    public string? Profile { get; set; }
}

public class KidsAskAnswer
{
    public bool Approve { get; set; }
}
