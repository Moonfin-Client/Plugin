using System.Globalization;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moonfin.Downloads;
using Moonfin.Server.Helpers;
using Moonfin.Server.Services;

namespace Moonfin.Server.Api;

/// <summary>
/// Downloads a film or episode as one Matroska file that keeps every audio track and
/// subtitle, including the subtitle files beside the video. The server prepares the file
/// first, a stream copy at Original size and a conversion for smaller sizes, then serves it
/// with its length so the browser can resume.
/// </summary>
[ApiController]
[Route("Moonfin/Downloads")]
[Authorize(Policy = "Download")]
public sealed class MoonfinDownloadsController : ControllerBase
{
    private readonly PreparedDownloadService _downloads;
    private readonly PreparedDownloadVideo _video;
    private readonly ILibraryManager _libraryManager;
    private readonly ISubtitleEncoder _subtitleEncoder;
    private readonly ILocalizationManager _localization;
    private readonly ILogger<MoonfinDownloadsController> _logger;

    public MoonfinDownloadsController(
        PreparedDownloadService downloads,
        PreparedDownloadVideo video,
        ILibraryManager libraryManager,
        ISubtitleEncoder subtitleEncoder,
        ILocalizationManager localization,
        ILogger<MoonfinDownloadsController> logger)
    {
        _downloads = downloads;
        _video = video;
        _libraryManager = libraryManager;
        _subtitleEncoder = subtitleEncoder;
        _localization = localization;
        _logger = logger;
    }

    /// <summary>
    /// Starts preparing a download. Original size with nothing beside the video answers ready
    /// at once with the server's own download link; anything else answers 202 with a download
    /// to poll.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status507InsufficientStorage)]
    public async Task<ActionResult<PreparedDownloadResponse>> Start(
        [FromBody] PreparedDownloadBody body,
        CancellationToken cancellationToken)
    {
        if (!PreparedDownloadService.Enabled)
        {
            return Refuse(StatusCodes.Status403Forbidden, "disabled");
        }

        if (this.GetUserIdFromClaims() is not { } userId
            || UserReflection.ResolveUser(HttpContext.RequestServices, userId) is not { } user)
        {
            return Unauthorized();
        }

        if (body.MaxVideoBitrate is <= 0 || body.MaxWidth is <= 0 || body.AudioBitrate is <= 0)
        {
            return Refuse(StatusCodes.Status400BadRequest, "invalid_size");
        }

        var preset = new DownloadPreset
        {
            MaxVideoBitrate = body.MaxVideoBitrate,
            MaxWidth = body.MaxWidth,
            AudioBitrate = body.AudioBitrate,
        };

        var item = _libraryManager.GetItemById(body.ItemId);
        if (item is not Video || !UserReflection.IsVisibleStandaloneTo(item, user))
        {
            return NotFound();
        }

        // The same checks as the server's own download route: the item must be a file it can
        // send, and the user must hold the download permission. Smaller sizes re-encode, so
        // they also need the permission to transcode video.
        if (UserReflection.ToDto(HttpContext.RequestServices, user) is not { Policy: { } policy } userDto
            || !policy.EnableContentDownloading
            || (!preset.IsOriginal && !policy.EnableVideoPlaybackTranscoding))
        {
            return Refuse(StatusCodes.Status403Forbidden, "forbidden");
        }

        var mediaSources = PreparedDownloadSources.MediaSources(item);
        var mediaSource = string.IsNullOrEmpty(body.MediaSourceId)
            ? mediaSources.FirstOrDefault()
            : mediaSources.FirstOrDefault(s => string.Equals(s.Id, body.MediaSourceId, StringComparison.OrdinalIgnoreCase));
        if (mediaSource is null)
        {
            return NotFound();
        }

        // Another version is an item of its own, perhaps in a library this person cannot open,
        // and the server's download link sends the item it names. So the version itself is
        // checked and linked, as /Items/{id}/Download checks the item it is given.
        var version = Guid.TryParse(mediaSource.Id, out var versionId)
            ? versionId == item.Id ? item : _libraryManager.GetItemById(versionId)
            : null;
        if (version is not Video versionVideo || !UserReflection.IsVisibleStandaloneTo(version, user))
        {
            return NotFound();
        }

        if (!versionVideo.CanDownload())
        {
            return Refuse(StatusCodes.Status400BadRequest, "unsupported");
        }

        var fileName = FileName(mediaSource.Path);
        var directLink = new PreparedDownloadResponse
        {
            Status = "ready",
            Progress = 1,
            RemainingSeconds = 0,
            SizeBytes = mediaSource.Size,
            FileName = Path.GetFileName(mediaSource.Path),
            FileUrl = "/Items/" + version.Id.ToString("N", CultureInfo.InvariantCulture) + "/Download",
        };

        // A disc image holds its tracks in a layout ffmpeg reads only through the server's own
        // disc handling, so it goes out whole or not at all. Disc folders were refused above:
        // the server cannot send a folder, and its own download refuses them the same way.
        var plainFile = mediaSource.Protocol == MediaProtocol.File
            && mediaSource.VideoType is null or VideoType.VideoFile
            && mediaSource.IsoType is null;
        if (!plainFile)
        {
            return preset.IsOriginal ? Ok(directLink) : Refuse(StatusCodes.Status400BadRequest, "unsupported");
        }

        var characterSets = await CharacterSetsAsync(mediaSource, cancellationToken).ConfigureAwait(false);
        var source = PreparedDownloadSources.ToDownloadSource(mediaSource, characterSets, FileSize, System.IO.File.Exists);

        if (!PreparedDownloadArguments.NeedsPreparation(source, preset))
        {
            return Ok(directLink);
        }

        var request = new PreparedDownloadRequest
        {
            UserId = userId,
            ItemId = item.Id,
            FileName = fileName,
            IsConversion = !preset.IsOriginal,
            EstimateBytes = PreparedDownloadEstimate.Bytes(
                source,
                preset,
                preset.IsOriginal ? null : _video.VideoBitrate(mediaSource, source, preset)),
            RunTimeTicks = source.RunTimeTicks,
            Arguments = outputPath => PreparedDownloadArguments.Build(
                source,
                preset,
                outputPath,
                preset.IsOriginal ? null : _video.Build(mediaSource, source, preset, outputPath)),
        };

        var start = _downloads.Jobs.Start(request, _downloads.FreeBytes());
        switch (start.Outcome)
        {
            case PreparedDownloadStartOutcome.Busy:
                return Conflict(new PreparedDownloadRefusal { Reason = "busy", JobId = start.Job?.Id });
            case PreparedDownloadStartOutcome.NotEnoughSpace:
                return StatusCode(StatusCodes.Status507InsufficientStorage, new PreparedDownloadRefusal
                {
                    Reason = "not_enough_space",
                    NeededBytes = start.Space.NeededBytes,
                    FreeBytes = start.Space.FreeBytes,
                });
        }

        await ActivityLogReflection.TryWriteAsync(
            HttpContext.RequestServices,
            _logger,
            string.Format(CultureInfo.InvariantCulture, _localization.GetLocalizedString("UserDownloadingItemWithValues"), userDto.Name, item.Name),
            "UserDownloadingContent",
            userId,
            string.Format(
                CultureInfo.InvariantCulture,
                _localization.GetLocalizedString("AppDeviceValues"),
                User.FindFirst("Jellyfin-Client")?.Value,
                User.FindFirst("Jellyfin-Device")?.Value),
            item.Id).ConfigureAwait(false);

        return StatusCode(StatusCodes.Status202Accepted, ToResponse(start.Job!));
    }

    /// <summary>Where a download stands. Each read tells the server the client is still waiting.</summary>
    [HttpGet("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public ActionResult<PreparedDownloadResponse> Status([FromRoute] string id)
    {
        if (this.GetUserIdFromClaims() is not { } userId)
        {
            return Unauthorized();
        }

        var lookup = _downloads.Jobs.Poll(id, userId, this.IsAdminFromClaims());
        return lookup switch
        {
            { Job: { } job } => Ok(ToResponse(job)),
            { Gone: true } => Refuse(StatusCodes.Status410Gone, "gone"),
            _ => NotFound(),
        };
    }

    /// <summary>The prepared file, with ranges so a paused or broken download resumes.</summary>
    [HttpGet("{id}/File")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public ActionResult GetFile([FromRoute] string id)
    {
        if (this.GetUserIdFromClaims() is not { } userId)
        {
            return Unauthorized();
        }

        var lookup = _downloads.Jobs.Find(id, userId, this.IsAdminFromClaims());
        if (lookup.Gone)
        {
            return Refuse(StatusCodes.Status410Gone, "gone");
        }

        if (lookup.Job is not { } job)
        {
            return NotFound();
        }

        if (job.State == PreparedDownloadState.Failed)
        {
            return Refuse(StatusCodes.Status409Conflict, "failed");
        }

        if (job.State != PreparedDownloadState.Ready || job.FilePath is null || job.SizeBytes is not { } length)
        {
            return Refuse(StatusCodes.Status409Conflict, "not_ready");
        }

        // The deletion clock starts once a response that sent the last byte finished whole.
        var range = Request.Headers.Range.ToString();
        var context = HttpContext;
        context.Response.OnCompleted(() =>
        {
            if (!context.RequestAborted.IsCancellationRequested
                && PreparedDownloadDelivery.Delivered(context.Response.StatusCode, range, length))
            {
                _downloads.Jobs.MarkDelivered(id);
            }

            return Task.CompletedTask;
        });

        return PhysicalFile(job.FilePath, "video/x-matroska", job.FileName, enableRangeProcessing: true);
    }

    /// <summary>Stops a download being prepared, or deletes a prepared file.</summary>
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public ActionResult Cancel([FromRoute] string id)
    {
        if (this.GetUserIdFromClaims() is not { } userId)
        {
            return Unauthorized();
        }

        var lookup = _downloads.Jobs.Cancel(id, userId, this.IsAdminFromClaims());
        return lookup switch
        {
            { Job: not null } => NoContent(),
            { Gone: true } => Refuse(StatusCodes.Status410Gone, "gone"),
            _ => NotFound(),
        };
    }

    private static PreparedDownloadResponse ToResponse(PreparedDownloadView job) => new()
    {
        Id = job.Id,
        Status = job.State switch
        {
            PreparedDownloadState.Queued => "queued",
            PreparedDownloadState.Preparing => "preparing",
            PreparedDownloadState.Ready => "ready",
            _ => "failed",
        },
        Progress = job.Progress,
        RemainingSeconds = job.RemainingSeconds,
        QueuePosition = job.QueuePosition,
        SizeBytes = job.SizeBytes,
        FileName = job.FileName,
        FileUrl = "/Moonfin/Downloads/" + job.Id + "/File",
        Error = job.FailureReason,
    };

    private ObjectResult Refuse(int statusCode, string reason) =>
        StatusCode(statusCode, new PreparedDownloadRefusal { Reason = reason });

    // The film's own name with a .mkv ending. Windows forbids more characters than the server's
    // own system may, and the browser saves the file under this name on the viewer's computer.
    private static string FileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '"', '\\', '/', ':', '*', '?', '<', '>', '|' }).ToHashSet();
        var safe = new string(name.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        return (safe.Length == 0 ? "download" : safe) + ".mkv";
    }

    private static long? FileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<MediaStream, string?>> CharacterSetsAsync(MediaSourceInfo mediaSource, CancellationToken cancellationToken)
    {
        var sets = new Dictionary<MediaStream, string?>();
        foreach (var stream in mediaSource.MediaStreams.Where(s => s.Type == MediaStreamType.Subtitle && s.IsExternal && s.IsTextSubtitleStream))
        {
            try
            {
                sets[stream] = await _subtitleEncoder
                    .GetSubtitleFileCharacterSet(stream, stream.Language ?? string.Empty, mediaSource, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Moonfin could not read the character set of {Path}", stream.Path);
            }
        }

        return sets;
    }
}

/// <summary>What a client asks to download. No video bitrate and no width means Original.</summary>
public sealed class PreparedDownloadBody
{
    [JsonPropertyName("itemId")]
    public Guid ItemId { get; set; }

    [JsonPropertyName("mediaSourceId")]
    public string? MediaSourceId { get; set; }

    [JsonPropertyName("maxVideoBitrate")]
    public int? MaxVideoBitrate { get; set; }

    [JsonPropertyName("maxWidth")]
    public int? MaxWidth { get; set; }

    [JsonPropertyName("audioBitrate")]
    public int? AudioBitrate { get; set; }
}

// The host serializes member names verbatim, so the documented camelCase is pinned here.
public sealed class PreparedDownloadResponse
{
    /// <summary>The download to poll, or null when the answer is the server's own download link.</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>queued, preparing, ready or failed.</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>From 0 to 1.</summary>
    [JsonPropertyName("progress")]
    public double Progress { get; set; }

    [JsonPropertyName("remainingSeconds")]
    public int? RemainingSeconds { get; set; }

    /// <summary>1 for the next conversion to start, while waiting for a free conversion slot.</summary>
    [JsonPropertyName("queuePosition")]
    public int? QueuePosition { get; set; }

    [JsonPropertyName("sizeBytes")]
    public long? SizeBytes { get; set; }

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    /// <summary>Where to fetch the file once ready, relative to the server address.</summary>
    [JsonPropertyName("fileUrl")]
    public string FileUrl { get; set; } = string.Empty;

    /// <summary>What ffmpeg reported when the download failed.</summary>
    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

/// <summary>
/// Why a download was refused: disabled, forbidden, invalid_size, unsupported, busy (with the
/// download already being prepared), not_enough_space (with the sizes), not_ready, failed or gone.
/// </summary>
public sealed class PreparedDownloadRefusal
{
    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("jobId")]
    public string? JobId { get; set; }

    [JsonPropertyName("neededBytes")]
    public long? NeededBytes { get; set; }

    [JsonPropertyName("freeBytes")]
    public long? FreeBytes { get; set; }
}
