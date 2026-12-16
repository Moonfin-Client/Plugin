using System.Net.Mime;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Services;
using Moonfin.Themes;

namespace Moonfin.Server.Api;

/// <summary>
/// API controller for Moonfin custom theme uploads and sync payload retrieval.
/// </summary>
[ApiController]
[Route("Moonfin")]
[Produces(MediaTypeNames.Application.Json)]
public class MoonfinThemesController : ControllerBase
{
    private readonly MoonfinThemeStore _themeStore;
    private readonly MoonfinSettingsService _settingsService;

    public MoonfinThemesController(MoonfinThemeStore themeStore, MoonfinSettingsService settingsService)
    {
        _themeStore = themeStore;
        _settingsService = settingsService;
    }

    /// <summary>
    /// Returns all uploaded custom themes for authenticated clients. Apps that read version 2
    /// themes ask with schemaVersion=2, and everyone else gets version 1 copies.
    /// </summary>
    [HttpGet("Themes")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult> GetThemes([FromQuery] int? schemaVersion)
    {
        var config = MoonfinPlugin.Instance?.Configuration;
        if (config?.EnableSettingsSync != true)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "Settings sync is disabled" });
        }

        var themes = await _themeStore.ListThemesAsync(asVersion1: !(schemaVersion >= 2)).ConfigureAwait(false);
        return Ok(themes);
    }

    /// <summary>
    /// Returns one uploaded custom theme by ID.
    /// </summary>
    [HttpGet("Themes/{themeId}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult> GetThemeById([FromRoute] string themeId, [FromQuery] int? schemaVersion)
    {
        var config = MoonfinPlugin.Instance?.Configuration;
        if (config?.EnableSettingsSync != true)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "Settings sync is disabled" });
        }

        var theme = await _themeStore.GetThemeAsync(themeId, asVersion1: !(schemaVersion >= 2)).ConfigureAwait(false);
        if (!theme.HasValue)
        {
            return NotFound(new { error = "Theme not found" });
        }

        return Ok(theme.Value);
    }

    /// <summary>
    /// Returns uploaded theme metadata for the admin panel.
    /// </summary>
    [HttpGet("Admin/Themes")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetAdminThemes()
    {
        return Ok(new { items = _themeStore.GetThemeIndex() });
    }

    /// <summary>
    /// Returns one uploaded theme's stored file unchanged, for the admin page's Download button.
    /// </summary>
    [HttpGet("Admin/Themes/{themeId}")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DownloadTheme([FromRoute] string themeId)
    {
        var json = await _themeStore.GetStoredThemeTextAsync(themeId).ConfigureAwait(false);
        if (json == null)
        {
            return NotFound(new { error = "Theme not found" });
        }

        return Content(json, MediaTypeNames.Application.Json);
    }

    /// <summary>
    /// Uploads or replaces a custom theme JSON payload.
    /// </summary>
    [HttpPost("Admin/Themes")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> UploadTheme()
    {
        // The body is read here rather than bound, so bad JSON gets the same error shape as a bad theme.
        ThemeUpload? themePayload;
        try
        {
            themePayload = await ThemeUpload.ReadAsync(Request.Body, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or EndOfStreamException)
        {
            return BadRequest(new
            {
                error = "Invalid JSON body.",
                errors = new[] { "Invalid JSON body." }
            });
        }

        if (themePayload == null)
        {
            return BadRequest(new
            {
                error = "Theme validation failed.",
                errors = new[] { ThemeUpload.TooLargeError }
            });
        }

        if (themePayload.Root.ValueKind != JsonValueKind.Object)
        {
            return BadRequest(new
            {
                error = "Theme payload must be a JSON object.",
                errors = new[] { "Theme payload must be a JSON object." }
            });
        }

        var userId = this.GetUserIdFromClaims();
        var saveResult = await _themeStore.SaveThemeAsync(themePayload, userId).ConfigureAwait(false);

        if (saveResult.Entry == null)
        {
            return BadRequest(new
            {
                error = "Theme validation failed.",
                errors = saveResult.Errors
            });
        }

        _settingsService.BroadcastSystemEvent("themesChanged");

        return Ok(new
        {
            success = true,
            item = saveResult.Entry,
            warnings = saveResult.Warnings
        });
    }

    /// <summary>
    /// Deletes one uploaded custom theme by ID.
    /// </summary>
    [HttpDelete("Admin/Themes/{themeId}")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteTheme([FromRoute] string themeId)
    {
        var removed = await _themeStore.DeleteThemeAsync(themeId).ConfigureAwait(false);
        if (!removed)
        {
            return NotFound(new { error = "Theme not found" });
        }

        _settingsService.BroadcastSystemEvent("themesChanged");

        return Ok(new { success = true });
    }
}
