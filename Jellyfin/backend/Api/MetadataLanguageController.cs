using System.Net.Mime;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Helpers;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// Titles, overviews and taglines in the viewer's own language, for a server whose library is in
/// another one. Asked from the library's own metadata providers; see <see cref="MetadataTranslationService"/>.
/// </summary>
[ApiController]
[Route("Moonfin/Metadata")]
[Authorize]
public class MetadataLanguageController : ControllerBase
{
    private const int MaxItems = 200;

    private readonly ILibraryManager _libraryManager;
    private readonly MetadataTranslationService _translations;

    public MetadataLanguageController(ILibraryManager libraryManager, MetadataTranslationService translations)
    {
        _libraryManager = libraryManager;
        _translations = translations;
    }

    /// <summary>
    /// The title, overview and tagline of up to 200 items in <paramref name="language"/>, keyed by the id
    /// the client sent. Items already in that language, of a type the providers can't translate
    /// (only movies, series, seasons and episodes) or with nothing from any provider are left out,
    /// and the client keeps the server's text for them. A field is null when no provider has it.
    /// </summary>
    /// <param name="ids">Comma-separated item ids.</param>
    /// <param name="language">A language code such as "en", "en-US" or "pt-BR".</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("Translations")]
    [Produces(MediaTypeNames.Application.Json)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MetadataTranslationsResponse>> GetTranslations(
        [FromQuery] string? ids,
        [FromQuery] string? language,
        CancellationToken cancellationToken)
    {
        if (MetadataLanguage.Parse(language) is not { } code)
        {
            return BadRequest(new MetadataTranslationsResponse { Success = false, Error = "language must be a code like en, en-US or pt-BR" });
        }

        var items = new Dictionary<string, MetadataTranslation>(StringComparer.OrdinalIgnoreCase);
        var viewer = Viewer();
        if (viewer == null || string.IsNullOrWhiteSpace(ids))
        {
            return Ok(new MetadataTranslationsResponse { Success = true, Items = items });
        }

        var requested = ids
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxItems)
            // GetItemById throws on the empty id instead of returning null.
            .Select(raw => (Raw: raw, Item: Guid.TryParse(raw, out var id) && id != Guid.Empty ? _libraryManager.GetItemById(id) : null))
            // Standalone: an id asked for directly, so library access counts too, not only parental rules.
            .Where(r => r.Item != null && MetadataTranslationService.Supports(r.Item) && UserReflection.IsVisibleStandaloneTo(r.Item, viewer))
            .ToList();

        // The service queues the provider calls, so these run a few at a time.
        var results = await Task.WhenAll(requested.Select(async r =>
            (r.Raw, Text: await _translations.GetTextAsync(r.Item!, code.Language, code.Country, cancellationToken).ConfigureAwait(false))))
            .ConfigureAwait(false);

        foreach (var (raw, text) in results)
        {
            if (text != null)
            {
                items[raw] = text;
            }
        }

        return Ok(new MetadataTranslationsResponse { Success = true, Items = items });
    }

    private object? Viewer()
    {
        var userId = this.GetUserIdFromClaims();
        return userId.HasValue ? UserReflection.ResolveUser(HttpContext.RequestServices, userId.Value) : null;
    }

}

/// <summary>The answer of <c>Moonfin/Metadata/Translations</c>.</summary>
public class MetadataTranslationsResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    /// <summary>Gets or sets the translations, keyed by the item id the client sent.</summary>
    [JsonPropertyName("items")]
    public Dictionary<string, MetadataTranslation> Items { get; set; } = new();
}
