using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Avatars;

namespace Moonfin.Server.Api;

/// <summary>
/// Serves the built-in avatar pack. The pictures are anonymous because TV image nodes can't send
/// auth headers.
/// </summary>
[ApiController]
[Route("Moonfin/Avatars")]
public sealed class AvatarsController : ControllerBase
{
    /// <summary>Lists the pack: avatars.json as shipped.</summary>
    [HttpGet]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult List() => File(AvatarPack.Manifest, "application/json; charset=utf-8");

    /// <summary>The 512 px WebP.</summary>
    [HttpGet("{id}")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Full([FromRoute] string id) => Send(AvatarPack.Full(id), "image/webp");

    /// <summary>The 192 px PNG for picker grids.</summary>
    [HttpGet("{id}/Thumb")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Thumb([FromRoute] string id) => Send(AvatarPack.Thumb(id), "image/png");

    /// <summary>The 512 px WebP as base64 text, for apps that can't move binary bodies.</summary>
    [HttpGet("{id}/Base64")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Base64([FromRoute] string id) => Send(AvatarPack.Base64(id), "text/plain; charset=utf-8");

    private IActionResult Send(byte[]? bytes, string contentType)
    {
        if (bytes == null)
        {
            return NotFound();
        }

        Response.Headers["Cache-Control"] = AvatarPack.CacheControl;
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(bytes, contentType);
    }
}
