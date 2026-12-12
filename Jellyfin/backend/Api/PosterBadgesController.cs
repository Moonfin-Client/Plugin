using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Net.Mime;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moonfin.PosterBadges;
using Moonfin.ReleaseInfo;
using Moonfin.Server.Helpers;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// Serves the badges the admin's rules give each item, for clients to draw on posters.
/// </summary>
[ApiController]
[Route("Moonfin/PosterBadges")]
[Produces(MediaTypeNames.Application.Json)]
[Authorize]
public class PosterBadgesController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ILocalizationManager _localization;
    private readonly ReleaseInfoService _releaseInfo;
    private readonly ILogger<PosterBadgesController> _logger;

    public PosterBadgesController(
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        ILocalizationManager localization,
        ReleaseInfoService releaseInfo,
        ILogger<PosterBadgesController> logger)
    {
        _libraryManager = libraryManager;
        _mediaSourceManager = mediaSourceManager;
        _localization = localization;
        _releaseInfo = releaseInfo;
        _logger = logger;
    }

    /// <summary>
    /// The badges for up to 200 items, keyed by the id the client sent. Items with no
    /// badge are left out. The profile is the client's device, "tv", "desktop" or "mobile".
    /// </summary>
    [HttpGet("Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetItemBadges([FromQuery] string? ids = null, [FromQuery] string? profile = null)
    {
        var config = MoonfinPlugin.Instance?.Configuration;
        var defaults = config?.PosterBadgeDefaults ?? new PosterBadgeDefaults();
        var userId = this.GetUserIdFromClaims();
        var rules = PosterBadgeMatcher.ForViewer(config?.PosterBadgeRules, userId?.ToString(), profile);
        var version = PosterBadgeMatcher.Version(config?.PosterBadgeRules, defaults, _releaseInfo.VersionStamp());
        // Release values are only worked out when one of this viewer's labels reads them.
        var readsRelease = PosterBadgeMatcher.UsesReleaseFields(rules);
        if (rules.Count == 0)
        {
            // Lets a client stop asking while this viewer has no rules.
            return Ok(new { enabled = false, version, defaults = defaults.Look(), items = new Dictionary<string, object>() });
        }

        // No ids asks only whether this viewer gets any label, so a client can hide a
        // setting that would do nothing.
        if (string.IsNullOrWhiteSpace(ids))
        {
            return Ok(new { enabled = true, version, maxPerCorner = Math.Max(1, defaults.MaxPerCorner), defaults = defaults.Look(), items = new Dictionary<string, object>() });
        }

        // Capped so one request cant be turned into an unbounded amount of work.
        var requested = ids
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(200);

        var answer = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        // Labels come from the file, so a viewer only gets them for items they can see.
        // Without a user there is no telling, so nothing is answered.
        var viewer = userId.HasValue ? UserReflection.ResolveUser(HttpContext.RequestServices, userId.Value) : null;
        if (viewer == null)
        {
            return Ok(new { enabled = true, version, maxPerCorner = Math.Max(1, defaults.MaxPerCorner), defaults = defaults.Look(), items = answer });
        }

        var clock = Stopwatch.StartNew();

        foreach (var raw in requested)
        {
            // A whole-request budget for admin patterns that backtrack badly. Items past
            // it get no labels this session; a per-item retry would need the client to ask again.
            if (clock.Elapsed > RequestBudget)
            {
                _logger.LogWarning("Poster badges: stopped after {Seconds}s, a label pattern is too slow", RequestBudget.TotalSeconds);
                break;
            }

            if (!Guid.TryParse(raw, out var itemGuid))
            {
                continue;
            }

            // A collection has nothing to label. A series or season has no file, only a rating.
            var item = _libraryManager.GetItemById(itemGuid);
            if (item == null || (item is Folder && !HasRatingOnly(item)) || !UserReflection.IsVisibleTo(item, viewer))
            {
                continue;
            }

            try
            {
                var file = HasRatingOnly(item) ? (null, null) : FileFor(item);
                // Unread tracks would pass every "no such track" rule, so an unread file counts as
                // none: only labels from the rating can show.
                if (file.Streams == null)
                {
                    file = (null, null);
                }

                var rating = RatingOf(item);
                var release = readsRelease ? _releaseInfo.FactsFor(item) : null;
                var badges = PosterBadgeMatcher.Match(rules, file.Path, file.Streams, defaults, rating, AgeOf(rating), ReleaseInfoService.ItemType(item), release);

                if (badges.Count > 0)
                {
                    answer[raw] = badges.Select(b => b.ToJson());
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Poster badges: tracks unreadable for {Item}", item.Id);
            }
        }

        return Ok(new { enabled = true, version, maxPerCorner = Math.Max(1, defaults.MaxPerCorner), defaults = defaults.Look(), items = answer });
    }

    /// <summary>
    /// Tries the rules the admin page holds, saved or not, on one movie or episode: which
    /// labels show, why the others dont, and the track values the conditions read.
    /// </summary>
    [HttpPost("Test")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<object> Test([FromBody] PosterBadgeTestRequest request)
    {
        if (request == null || !Guid.TryParse(request.ItemId, out var itemGuid))
        {
            return BadRequest(new { error = "Pick a movie or an episode." });
        }

        // A collection has nothing to label.
        var item = _libraryManager.GetItemById(itemGuid);
        if (item == null || (item is Folder && !HasRatingOnly(item)))
        {
            return BadRequest(new { error = "Pick a movie, an episode or a series." });
        }

        var rules = request.Rules ?? new List<PosterBadgeRule>();
        var defaults = request.Defaults ?? new PosterBadgeDefaults();
        var file = HasRatingOnly(item) ? (null, null) : FileFor(item);
        var rating = RatingOf(item);
        var age = AgeOf(rating) ?? PosterBadgeRating.AgeInText(rating);
        var itemType = ReleaseInfoService.ItemType(item);
        var release = _releaseInfo.FactsFor(item);

        return Ok(new
        {
            name = item.Name,
            path = file.Path,
            rating = PosterBadgeRating.Clean(rating),
            age,
            tracks = PosterBadgeTest.DescribeTracks(file.Streams),
            itemType,
            release = ReleaseTest(item, release),
            results = PosterBadgeTest.Explain(rules, file.Path, file.Streams, rating, itemType, release).Select(r => new { index = r.Index, outcome = r.Outcome, conditions = r.Conditions }),
            badges = PosterBadgeMatcher.Match(rules, file.Path, file.Streams, defaults, rating, age, itemType, release).Select(b => b.ToJson()),
            maxPerCorner = Math.Max(1, defaults.MaxPerCorner),
        });
    }

    /// <summary>
    /// What the test shows of the item's release data: its values, and why there are none.
    /// The test queues a fetch like any request, so trying again a moment later shows them.
    /// </summary>
    private object ReleaseTest(BaseItem item, ReleaseFacts facts)
    {
        var key = ReleaseInfoService.KeyFor(item);
        // The entry the facts were read from, so the state matches the values shown.
        var entry = key == null ? null : facts.Entry;
        var config = MoonfinPlugin.Instance?.Configuration;
        var seerrOn = config?.SeerrEnabled == true && !string.IsNullOrEmpty(config.GetEffectiveSeerrUrl());
        // Fetching only runs for saved labels that read a release field.
        string state = !seerrOn ? "seerrOff"
            : !_releaseInfo.Enabled ? "notSaved"
            : key == null ? (item is Episode ? "episode" : "noTmdbId")
            : entry == null ? (_releaseInfo.HasAdminSession ? "pending" : "noSession")
            : entry.NotFound ? "notFound"
            // After a change of country the old dates no longer count until they are fetched again.
            : !ReleaseFacts.FitsLookup(entry, _releaseInfo.Lookup) ? (_releaseInfo.HasAdminSession ? "pending" : "noSession")
            : "ready";

        return new
        {
            state,
            key,
            fetchedAt = entry?.FetchedAt,
            facts = facts.Describe().Select(f => new { field = f.Field, value = f.Value, source = f.Source }),
        };
    }

    /// <summary>A series or season: no file of its own, but a rating.</summary>
    private static bool HasRatingOnly(BaseItem item) => item is Series || item is Season;

    /// <summary>The item's own age rating, else its series'. Episodes and seasons seldom have one.</summary>
    private static string? RatingOf(BaseItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.OfficialRating))
        {
            return item.OfficialRating;
        }

        return item is Episode episode ? episode.Series?.OfficialRating
            : item is Season season ? season.Series?.OfficialRating
            : null;
    }

    /// <summary>
    /// Jellyfin's own reading of a rating, from the tables it ships for each country, so R
    /// and TV-MA get an age though their text has no number. 10.11 renamed GetRatingLevel,
    /// which answered a number, to GetRatingScore, which answers a score and a sub-score.
    /// </summary>
    private static readonly MethodInfo? RatingScoreMethod =
        typeof(ILocalizationManager).GetMethod("GetRatingScore", new[] { typeof(string), typeof(string) })
        ?? typeof(ILocalizationManager).GetMethod("GetRatingLevel", new[] { typeof(string), typeof(string) });

    /// <summary>The age Jellyfin gives the rating, or null when it doesnt know it.</summary>
    private int? AgeOf(string? rating)
    {
        var text = PosterBadgeRating.Clean(rating);
        if (text == null || RatingScoreMethod == null)
        {
            return null;
        }

        try
        {
            return AgeFrom(RatingScoreMethod.Invoke(_localization, new object?[] { text, null }));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Poster badges: no age for rating {Rating}", text);
            return null;
        }
    }

    /// <summary>The age in either answer: 10.10's number, or 10.11's score.</summary>
    private static int? AgeFrom(object? score) =>
        score is int level ? level : score?.GetType().GetProperty("Score")?.GetValue(score) as int?;

    /// <summary>How long one request for up to 200 items may spend matching.</summary>
    private static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(3);

    /// <summary>
    /// GetStaticMediaSources takes a User whose type moved between 10.10 and 10.11, so it is
    /// looked up by name rather than called directly.
    /// </summary>
    private static readonly Lazy<MethodInfo?> StaticSources = new(() => typeof(IMediaSourceManager)
        .GetMethods()
        .FirstOrDefault(m => m.Name == "GetStaticMediaSources" && m.GetParameters().Length == 3));

    /// <summary>
    /// The path and tracks labels are read from: the version with the largest picture when the
    /// movie is stored several times, else the item's own file.
    /// </summary>
    private (string? Path, IEnumerable? Streams) FileFor(BaseItem item)
    {
        try
        {
            var sources = StaticSources.Value?.Invoke(_mediaSourceManager, new object?[] { item, false, null }) as IEnumerable;
            var picked = PosterBadgeVersions.Pick(sources);
            if (picked != null)
            {
                return picked.Value;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Poster badges: versions unreadable for {Item}", item.Id);
        }

        return (item.Path, AnimeMediaStreamReader.GetStreams(_mediaSourceManager, item));
    }

    /// <summary>The built-in labels, for the admin page to list.</summary>
    [HttpGet("Presets")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<object> GetPresets() => Ok(PosterBadgePresets.All.Select(p => new
    {
        id = p.Id,
        label = p.Label,
        group = p.Group,
        color = p.Color,
        description = p.Description,
    }));
}
