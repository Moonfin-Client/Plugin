using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moonfin.Server.Services;
using Moonfin.Tmdb;

namespace Moonfin.Server.Api;

/// <summary>
/// Proxy controller for TMDB API requests.
/// Provides episode-level ratings that MDBList doesn't cover.
/// The user's API key is stored in their settings and never exposed to the client.
/// </summary>
[ApiController]
[Route("Moonfin/Tmdb")]
public class TmdbController : ControllerBase
{
    private readonly MoonfinSettingsService _settingsService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly StudioLogoCacheService _studioCache;
    private readonly StudioLogoFetchService _studioFetch;
    private readonly TmdbThumbService _thumbs;

    // Cache: key = "tmdbId:season" => (response, timestamp)
    private static readonly ConcurrentDictionary<string, (TmdbSeasonRatingsResponse Response, DateTimeOffset CachedAt)> _seasonCache = new();
    // Cache: key = "tmdbId:season:episode" => (response, timestamp)
    private static readonly ConcurrentDictionary<string, (TmdbEpisodeRatingResponse Response, DateTimeOffset CachedAt)> _episodeCache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);
    // Cache: key = "tmdbId" => (response, timestamp)
    private static readonly ConcurrentDictionary<string, (TmdbNextEpisodeResponse Response, DateTimeOffset CachedAt)> _nextEpisodeCache = new();
    private static readonly TimeSpan NextEpisodeCacheTtl = TimeSpan.FromHours(6);
    private static readonly ConcurrentDictionary<string, (TmdbPersonLinksResponse Response, DateTimeOffset CachedAt)> _personLinksCache = new();
    private static readonly ConcurrentDictionary<string, (TmdbReviewsResponse Response, DateTimeOffset CachedAt)> _reviewsCache = new();

    private static TimeSpan StudioCacheMaxAge =>
        TimeSpan.FromDays(MoonfinPlugin.Instance?.Configuration?.StudioLogosMaxAgeDays ?? 30);

    public TmdbController(
        MoonfinSettingsService settingsService,
        IHttpClientFactory httpClientFactory,
        StudioLogoCacheService studioCache,
        StudioLogoFetchService studioFetch,
        TmdbThumbService thumbs)
    {
        _settingsService = settingsService;
        _httpClientFactory = httpClientFactory;
        _studioCache = studioCache;
        _studioFetch = studioFetch;
        _thumbs = thumbs;
    }

    /// <summary>
    /// Fetches episode rating from TMDB for a single episode.
    /// Uses the authenticated user's TMDB API key from their settings.
    /// </summary>
    /// <param name="tmdbId">TMDB series ID.</param>
    /// <param name="season">Season number.</param>
    /// <param name="episode">Episode number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("EpisodeRating")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TmdbEpisodeRatingResponse>> GetEpisodeRating(
        [FromQuery] string tmdbId,
        [FromQuery] int season,
        [FromQuery] int episode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            return BadRequest(new { Error = "Missing required parameter: tmdbId" });
        }

        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Ok(new TmdbEpisodeRatingResponse
            {
                Success = false,
                Error = "No TMDB API key configured. Add your key in Moonfin Settings, or ask your server admin to set a server-wide key."
            });
        }

        var episodeCacheKey = $"{tmdbId.Trim()}:{season}:{episode}";
        if (_episodeCache.TryGetValue(episodeCacheKey, out var cachedEp) && DateTimeOffset.UtcNow - cachedEp.CachedAt < CacheTtl)
        {
            return Ok(cachedEp.Response);
        }

        try
        {
            var url = $"https://api.themoviedb.org/3/tv/{Uri.EscapeDataString(tmdbId.Trim())}/season/{season}/episode/{episode}";
            var client = CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(request, apiKey);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if ((int)response.StatusCode == 429)
            {
                return Ok(new TmdbEpisodeRatingResponse
                {
                    Success = false,
                    Error = "TMDB rate limit reached. Try again later."
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return Ok(new TmdbEpisodeRatingResponse
                {
                    Success = false,
                    Error = $"TMDB returned status {(int)response.StatusCode}"
                });
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var data = JsonSerializer.Deserialize<TmdbEpisodeApiResponse>(json, JsonOptions);

            var result = new TmdbEpisodeRatingResponse
            {
                Success = true,
                VoteAverage = data?.VoteAverage,
                VoteCount = data?.VoteCount,
                Name = data?.Name,
                AirDate = data?.AirDate,
                SeasonNumber = data?.SeasonNumber,
                EpisodeNumber = data?.EpisodeNumber,
                StillPath = data?.StillPath
            };

            _episodeCache[episodeCacheKey] = (result, DateTimeOffset.UtcNow);

            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Ok(new TmdbEpisodeRatingResponse
            {
                Success = false,
                Error = $"Failed to fetch from TMDB: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// Fetches all episode ratings for an entire season from TMDB.
    /// More efficient than fetching individual episodes — returns all at once.
    /// </summary>
    /// <param name="tmdbId">TMDB series ID.</param>
    /// <param name="season">Season number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("SeasonRatings")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TmdbSeasonRatingsResponse>> GetSeasonRatings(
        [FromQuery] string tmdbId,
        [FromQuery] int season,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            return BadRequest(new { Error = "Missing required parameter: tmdbId" });
        }

        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Ok(new TmdbSeasonRatingsResponse
            {
                Success = false,
                Error = "No TMDB API key configured. Add your key in Moonfin Settings, or ask your server admin to set a server-wide key."
            });
        }

        var seasonCacheKey = $"{tmdbId.Trim()}:{season}";
        if (_seasonCache.TryGetValue(seasonCacheKey, out var cached) && DateTimeOffset.UtcNow - cached.CachedAt < CacheTtl)
        {
            return Ok(cached.Response);
        }

        try
        {
            var url = $"https://api.themoviedb.org/3/tv/{Uri.EscapeDataString(tmdbId.Trim())}/season/{season}";
            var client = CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(request, apiKey);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if ((int)response.StatusCode == 429)
            {
                return Ok(new TmdbSeasonRatingsResponse
                {
                    Success = false,
                    Error = "TMDB rate limit reached. Try again later."
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return Ok(new TmdbSeasonRatingsResponse
                {
                    Success = false,
                    Error = $"TMDB returned status {(int)response.StatusCode}"
                });
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var data = JsonSerializer.Deserialize<TmdbSeasonApiResponse>(json, JsonOptions);

            var episodes = new List<TmdbEpisodeRatingResponse>();
            if (data?.Episodes != null)
            {
                foreach (var ep in data.Episodes)
                {
                    var epResult = new TmdbEpisodeRatingResponse
                    {
                        Success = true,
                        VoteAverage = ep.VoteAverage,
                        VoteCount = ep.VoteCount,
                        Name = ep.Name,
                        AirDate = ep.AirDate,
                        SeasonNumber = ep.SeasonNumber,
                        EpisodeNumber = ep.EpisodeNumber,
                        StillPath = ep.StillPath
                    };
                    episodes.Add(epResult);

                    if (ep.EpisodeNumber.HasValue)
                    {
                        var epCacheKey = $"{tmdbId.Trim()}:{season}:{ep.EpisodeNumber.Value}";
                        _episodeCache[epCacheKey] = (epResult, DateTimeOffset.UtcNow);
                    }
                }
            }

            var result = new TmdbSeasonRatingsResponse
            {
                Success = true,
                SeasonName = data?.Name,
                Episodes = episodes
            };

            _seasonCache[seasonCacheKey] = (result, DateTimeOffset.UtcNow);

            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Ok(new TmdbSeasonRatingsResponse
            {
                Success = false,
                Error = $"Failed to fetch from TMDB: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// Fetches the next episode to air for a TV series from TMDB.
    /// Uses the authenticated user's TMDB API key from their settings or server default.
    /// </summary>
    /// <param name="tmdbId">TMDB series ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("NextEpisode")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TmdbNextEpisodeResponse>> GetNextEpisode(
        [FromQuery] string tmdbId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            return BadRequest(new { Error = "Missing required parameter: tmdbId" });
        }

        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Ok(new TmdbNextEpisodeResponse
            {
                Success = false,
                Error = "No TMDB API key configured. Add your key in Moonfin Settings, or ask your server admin to set a server-wide key."
            });
        }

        var cacheKey = tmdbId.Trim();
        if (_nextEpisodeCache.TryGetValue(cacheKey, out var cached) && DateTimeOffset.UtcNow - cached.CachedAt < NextEpisodeCacheTtl)
        {
            return Ok(cached.Response);
        }

        try
        {
            var url = $"https://api.themoviedb.org/3/tv/{Uri.EscapeDataString(cacheKey)}";
            var client = CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(request, apiKey);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if ((int)response.StatusCode == 429)
            {
                return Ok(new TmdbNextEpisodeResponse
                {
                    Success = false,
                    Error = "TMDB rate limit reached. Try again later."
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return Ok(new TmdbNextEpisodeResponse
                {
                    Success = false,
                    Error = $"TMDB returned status {(int)response.StatusCode}"
                });
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var data = JsonSerializer.Deserialize<TmdbSeriesApiResponse>(json, JsonOptions);
            var nextEp = data?.NextEpisodeToAir;

            var result = new TmdbNextEpisodeResponse
            {
                Success = nextEp != null,
                AirDate = nextEp?.AirDate,
                SeasonNumber = nextEp?.SeasonNumber,
                EpisodeNumber = nextEp?.EpisodeNumber,
                Name = nextEp?.Name
            };

            _nextEpisodeCache[cacheKey] = (result, DateTimeOffset.UtcNow);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Ok(new TmdbNextEpisodeResponse
            {
                Success = false,
                Error = $"Failed to fetch from TMDB: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// A person's IMDb id, official site and social accounts as TMDB lists them, for the links
    /// on the person page.
    /// </summary>
    /// <param name="tmdbId">TMDB person ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("PersonLinks")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TmdbPersonLinksResponse>> GetPersonLinks(
        [FromQuery] string tmdbId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            return BadRequest(new { Error = "Missing required parameter: tmdbId" });
        }

        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Ok(new TmdbPersonLinksResponse
            {
                Success = false,
                Error = "No TMDB API key configured. Add your key in Moonfin Settings, or ask your server admin to set a server-wide key."
            });
        }

        var cacheKey = tmdbId.Trim();
        if (_personLinksCache.TryGetValue(cacheKey, out var cached) && DateTimeOffset.UtcNow - cached.CachedAt < CacheTtl)
        {
            return Ok(cached.Response);
        }

        try
        {
            var url = $"https://api.themoviedb.org/3/person/{Uri.EscapeDataString(cacheKey)}?append_to_response=external_ids";
            var client = CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyAuth(request, apiKey);

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if ((int)response.StatusCode == 429)
            {
                return Ok(new TmdbPersonLinksResponse
                {
                    Success = false,
                    Error = "TMDB rate limit reached. Try again later."
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return Ok(new TmdbPersonLinksResponse
                {
                    Success = false,
                    Error = $"TMDB returned status {(int)response.StatusCode}"
                });
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var links = TmdbPersonLinks.Parse(doc.RootElement);

            var result = new TmdbPersonLinksResponse
            {
                Success = true,
                ImdbId = links.ImdbId,
                Homepage = links.Homepage,
                Instagram = links.Instagram,
                Twitter = links.Twitter,
                Facebook = links.Facebook,
                TikTok = links.TikTok,
                YouTube = links.YouTube
            };

            _personLinksCache[cacheKey] = (result, DateTimeOffset.UtcNow);
            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Ok(new TmdbPersonLinksResponse
            {
                Success = false,
                Error = $"Failed to fetch from TMDB: {ex.Message}"
            });
        }
    }

    /// <summary>
    /// Returns TMDB's user reviews for a movie or show, in the viewer's language when TMDB has
    /// any in it and in English otherwise.
    /// </summary>
    [HttpGet("Reviews")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TmdbReviewsResponse>> GetReviews(
        [FromQuery] string tmdbId,
        [FromQuery] string? type,
        [FromQuery] string? language,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            return BadRequest(new { Error = "Missing required parameter: tmdbId" });
        }

        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Ok(new TmdbReviewsResponse
            {
                Success = false,
                Error = "No TMDB API key configured. Add your key in Moonfin Settings, or ask your server admin to set a server-wide key."
            });
        }

        var mediaType = string.Equals(type?.Trim(), "tv", StringComparison.OrdinalIgnoreCase) ? "tv" : "movie";
        var lang = TmdbReview.RequestLanguage(language);
        var cacheKey = $"{mediaType}:{tmdbId.Trim()}:{lang}";
        if (_reviewsCache.TryGetValue(cacheKey, out var cached) && DateTimeOffset.UtcNow - cached.CachedAt < CacheTtl)
        {
            return Ok(cached.Response);
        }

        try
        {
            var result = await FetchReviewsAsync(mediaType, tmdbId.Trim(), lang, apiKey, cancellationToken);
            if (result.Success && TmdbReview.ShouldAskInEnglish(result.TotalResults, lang))
            {
                result = await FetchReviewsAsync(mediaType, tmdbId.Trim(), "en-US", apiKey, cancellationToken);
            }

            if (result.Success)
            {
                _reviewsCache[cacheKey] = (result, DateTimeOffset.UtcNow);
            }

            return Ok(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Ok(new TmdbReviewsResponse
            {
                Success = false,
                Error = $"Failed to fetch from TMDB: {ex.Message}"
            });
        }
    }

    private async Task<TmdbReviewsResponse> FetchReviewsAsync(
        string mediaType,
        string tmdbId,
        string language,
        string apiKey,
        CancellationToken cancellationToken)
    {
        var url = $"https://api.themoviedb.org/3/{mediaType}/{Uri.EscapeDataString(tmdbId)}/reviews?language={Uri.EscapeDataString(language)}";
        var client = CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyAuth(request, apiKey);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode == 429)
        {
            return new TmdbReviewsResponse { Success = false, Error = "TMDB rate limit reached. Try again later." };
        }

        if (!response.IsSuccessStatusCode)
        {
            return new TmdbReviewsResponse { Success = false, Error = $"TMDB returned status {(int)response.StatusCode}" };
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return new TmdbReviewsResponse
        {
            Success = true,
            TotalResults = TmdbReview.TotalResults(doc.RootElement),
            Reviews = TmdbReview.ParseList(doc.RootElement)
        };
    }

    /// <summary>
    /// Returns the TMDB production companies (studios) for a movie or show, serving
    /// from the server-side cache and filling it from TMDB on a miss. Each company
    /// reports whether a logo is available via <c>StudioImage/{companyId}</c>.
    /// </summary>
    [HttpGet("ProductionCompanies")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<StudioCompaniesResponse>> GetProductionCompanies(
        [FromQuery] string tmdbId,
        [FromQuery] string type,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            return BadRequest(new { Error = "Missing required parameter: tmdbId" });
        }

        var mediaType = string.Equals(type?.Trim(), "tv", StringComparison.OrdinalIgnoreCase) ? "tv" : "movie";

        var cached = _studioCache.TryGetItem(mediaType, tmdbId.Trim(), StudioCacheMaxAge);
        if (cached != null)
        {
            return Ok(new StudioCompaniesResponse { Success = true, Companies = cached });
        }

        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Ok(new StudioCompaniesResponse { Success = false, Error = "No TMDB API key configured." });
        }

        try
        {
            var companies = await _studioFetch.FetchAndCacheItemAsync(mediaType, tmdbId.Trim(), apiKey, cancellationToken);
            if (companies == null)
            {
                return Ok(new StudioCompaniesResponse { Success = false, Error = "Failed to fetch from TMDB." });
            }

            await _studioCache.FlushAsync();
            return Ok(new StudioCompaniesResponse { Success = true, Companies = companies });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Ok(new StudioCompaniesResponse { Success = false, Error = $"Failed to fetch from TMDB: {ex.Message}" });
        }
    }

    /// <summary>
    /// Lists every cached studio and network that has a logo. A studio item carries
    /// no TMDB id, so clients match it to an entry here by name.
    /// </summary>
    [HttpGet("StudioLogos")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<StudioCompaniesResponse> GetStudioLogos()
    {
        return Ok(new StudioCompaniesResponse { Success = true, Companies = _studioCache.GetCompaniesWithLogos() });
    }

    /// <summary>
    /// Serves a cached studio logo PNG, re-downloading from TMDB if the file was
    /// evicted but the company is still known.
    /// </summary>
    [HttpGet("StudioImage/{companyId}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStudioImage(
        [FromRoute] int companyId,
        CancellationToken cancellationToken)
    {
        var ensured = await _studioFetch.EnsureImageAsync(companyId, cancellationToken);
        if (!ensured)
        {
            return NotFound();
        }

        var path = _studioCache.GetImagePath(companyId);
        if (!System.IO.File.Exists(path))
        {
            return NotFound();
        }

        Response.Headers["Cache-Control"] = "public,max-age=31536000,immutable";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(path, "image/png");
    }

    /// <summary>
    /// Redirects to the wide TMDB image for a movie or show the server doesn't have, so a client
    /// can load it like any other image URL.
    /// </summary>
    /// <param name="type">movie or tv.</param>
    /// <param name="tmdbId">TMDB id of the title.</param>
    /// <param name="imdbId">IMDb id, used when there is no TMDB id.</param>
    /// <param name="scheme">http for a client that can't follow a redirect from http to https, like a Roku on a plain http server.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("Thumb")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetThumb(
        [FromQuery] string? type,
        [FromQuery] long? tmdbId,
        [FromQuery] string? imdbId,
        [FromQuery] string? scheme,
        CancellationToken cancellationToken)
    {
        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return NotFound();
        }

        var mediaType = string.Equals(type, "tv", StringComparison.OrdinalIgnoreCase) ? "tv" : "movie";
        var path = await _thumbs.GetPathAsync(mediaType, tmdbId, imdbId, apiKey, cancellationToken);
        if (string.IsNullOrEmpty(path))
        {
            return NotFound();
        }

        var imageScheme = string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase) ? "http" : "https";
        Response.Headers["Cache-Control"] = "public,max-age=86400";
        return Redirect($"{imageScheme}://image.tmdb.org/t/p/w1280{path}");
    }

    /// <summary>
    /// The overview, score, genres, runtime, logo, plain backdrop and trailer TMDB holds for a
    /// movie or show the server doesn't have, so a client can show it like a library title.
    /// Image paths are TMDB paths.
    /// </summary>
    /// <param name="type">movie or tv.</param>
    /// <param name="tmdbId">TMDB id of the title.</param>
    /// <param name="imdbId">IMDb id, used when there is no TMDB id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpGet("Details")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TmdbTitleDetails>> GetDetails(
        [FromQuery] string? type,
        [FromQuery] long? tmdbId,
        [FromQuery] string? imdbId,
        CancellationToken cancellationToken)
    {
        var apiKey = await GetUserApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return NotFound();
        }

        var mediaType = string.Equals(type, "tv", StringComparison.OrdinalIgnoreCase) ? "tv" : "movie";
        var details = await _thumbs.GetDetailsAsync(mediaType, tmdbId, imdbId, apiKey, cancellationToken);
        return details == null ? NotFound() : Ok(details);
    }

    /// <summary>Checks the key in the admin page form, so it can be tried before saving.</summary>
    [HttpPost("Test")]
    [Authorize(Policy = "RequiresElevation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> TestKey([FromBody] TmdbTestRequest? request, CancellationToken cancellationToken)
    {
        var error = await TmdbKeyTest.RunAsync(CreateClient(), request?.Key, ApplyAuth, cancellationToken);
        return Ok(new { ok = error == null, error });
    }

    private async Task<string?> GetUserApiKey()
    {
        var userId = this.GetUserIdFromClaims();
        if (userId == null) return null;

        // Resolve the full profile (device → global → admin defaults) to get user settings
        var resolved = await _settingsService.GetResolvedProfileAsync(userId.Value, "global");
        var apiKey = resolved?.TmdbApiKey;

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            apiKey = MoonfinPlugin.Instance?.Configuration?.TmdbApiKey;
        }

        return apiKey;
    }

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Moonfin/1.0");
        return client;
    }

    /// <summary>
    /// Applies TMDB authentication. Supports both API key (v3) and Bearer token (v4).
    /// Keys starting with "eyJ" are treated as Bearer tokens.
    /// </summary>
    private static void ApplyAuth(HttpRequestMessage request, string apiKey)
    {
        if (apiKey.StartsWith("eyJ", StringComparison.Ordinal))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        }
        else
        {
            var uriBuilder = new UriBuilder(request.RequestUri!);
            var query = System.Web.HttpUtility.ParseQueryString(uriBuilder.Query);
            query["api_key"] = apiKey;
            uriBuilder.Query = query.ToString();
            request.RequestUri = uriBuilder.Uri;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };
}

/// <summary>
/// Request body for the TMDB key test.
/// </summary>
public class TmdbTestRequest
{
    /// <summary>The key to try, as typed on the admin page.</summary>
    public string? Key { get; set; }
}

// ===== Response Models =====

/// <summary>
/// Single episode rating response returned to the client.
/// </summary>
public class TmdbEpisodeRatingResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("voteAverage")]
    public float? VoteAverage { get; set; }

    [JsonPropertyName("voteCount")]
    public int? VoteCount { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("airDate")]
    public string? AirDate { get; set; }

    [JsonPropertyName("seasonNumber")]
    public int? SeasonNumber { get; set; }

    [JsonPropertyName("episodeNumber")]
    public int? EpisodeNumber { get; set; }

    /// <summary>TMDB still image path (e.g. /abcdef.jpg).</summary>
    [JsonPropertyName("stillPath")]
    public string? StillPath { get; set; }
}

/// <summary>
/// Season ratings response with all episodes.
/// </summary>
public class TmdbSeasonRatingsResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("seasonName")]
    public string? SeasonName { get; set; }

    [JsonPropertyName("episodes")]
    public List<TmdbEpisodeRatingResponse> Episodes { get; set; } = new();
}

/// <summary>
/// Production companies (studios) response returned to the client.
/// </summary>
public class StudioCompaniesResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("companies")]
    public List<StudioCompanyInfo> Companies { get; set; } = new();
}

/// <summary>
/// Next episode to air response returned to the client.
/// </summary>
public class TmdbNextEpisodeResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("airDate")]
    public string? AirDate { get; set; }

    [JsonPropertyName("seasonNumber")]
    public int? SeasonNumber { get; set; }

    [JsonPropertyName("episodeNumber")]
    public int? EpisodeNumber { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

/// <summary>
/// A person's links returned to the client. Each account is a handle or id, null when TMDB
/// has none.
/// </summary>
public class TmdbPersonLinksResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("imdbId")]
    public string? ImdbId { get; set; }

    [JsonPropertyName("homepage")]
    public string? Homepage { get; set; }

    [JsonPropertyName("instagram")]
    public string? Instagram { get; set; }

    [JsonPropertyName("twitter")]
    public string? Twitter { get; set; }

    [JsonPropertyName("facebook")]
    public string? Facebook { get; set; }

    [JsonPropertyName("tiktok")]
    public string? TikTok { get; set; }

    [JsonPropertyName("youtube")]
    public string? YouTube { get; set; }
}

public class TmdbReviewsResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("totalResults")]
    public int TotalResults { get; set; }

    [JsonPropertyName("reviews")]
    public List<TmdbReview> Reviews { get; set; } = new();
}

// ===== Raw TMDB API Models =====

internal class TmdbSeriesApiResponse
{
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("next_episode_to_air")]
    public TmdbEpisodeApiResponse? NextEpisodeToAir { get; set; }
}

internal class TmdbEpisodeApiResponse
{
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("vote_average")]
    public float? VoteAverage { get; set; }

    [JsonPropertyName("vote_count")]
    public int? VoteCount { get; set; }

    [JsonPropertyName("season_number")]
    public int? SeasonNumber { get; set; }

    [JsonPropertyName("episode_number")]
    public int? EpisodeNumber { get; set; }

    [JsonPropertyName("air_date")]
    public string? AirDate { get; set; }

    [JsonPropertyName("still_path")]
    public string? StillPath { get; set; }
}

internal class TmdbSeasonApiResponse
{
    [JsonPropertyName("id")]
    public int? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("episodes")]
    public List<TmdbEpisodeApiResponse>? Episodes { get; set; }
}
