using MediaBrowser.Controller;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Helpers;
using Moonfin.WatchParty;

namespace Moonfin.Server.Api;

/// <summary>The page behind the QR code a TV shows for Quick Connect.</summary>
[ApiController]
public class QuickConnectController : ControllerBase
{
    private readonly IServerApplicationHost _appHost;

    public QuickConnectController(IServerApplicationHost appHost)
    {
        _appHost = appHost;
    }

    /// <summary>
    /// Offers to open the code in the Moonfin app or the web app. Needs no sign-in, and never
    /// looks the code up, so it tells nobody whether a code is in use.
    /// </summary>
    [HttpGet("Moonfin/QuickConnect/{code}")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Open([FromRoute] string code)
    {
        var normalized = QuickConnectPage.Normalize(code);
        if (normalized == null)
        {
            return NotFound();
        }

        // The address this phone came in at, not Moonbase's public server URL: that one may only
        // work inside the server's own network, and this one just did work.
        var publicBase = WatchPartyInvite.PublicBase(
            Request.Scheme,
            Request.Host.Value ?? string.Empty,
            Request.Headers["X-Forwarded-Proto"].FirstOrDefault(),
            Request.Headers["X-Forwarded-Host"].FirstOrDefault(),
            Request.PathBase.Value);

        Response.Headers["Cache-Control"] = "no-store";
        return Content(
            QuickConnectPage.Page(_appHost.FriendlyName, _appHost.SystemId, publicBase, normalized, MoonfinWebController.HasWebApp()),
            "text/html; charset=utf-8");
    }
}
