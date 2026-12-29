using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Moonfin.Downloads;

namespace Moonfin.Server.Services;

/// <summary>
/// The video half of a conversion, built by the server's own encoder settings so a download
/// uses the same hardware encoder, decoder and filters as playback does.
/// </summary>
public sealed class PreparedDownloadVideo
{
    private readonly EncodingHelper _encodingHelper;
    private readonly IServerConfigurationManager _configManager;
    private readonly ILogger<PreparedDownloadVideo> _logger;

    public PreparedDownloadVideo(
        EncodingHelper encodingHelper,
        IServerConfigurationManager configManager,
        ILogger<PreparedDownloadVideo> logger)
    {
        _encodingHelper = encodingHelper;
        _configManager = configManager;
        _logger = logger;
    }

    public ConvertedVideo Build(MediaSourceInfo mediaSource, DownloadSource source, DownloadPreset preset, string outputPath)
    {
        try
        {
            var (state, options) = Settle(mediaSource, preset);
            state.OutputFilePath = outputPath;

            var codec = _encodingHelper.GetVideoEncoder(state, options);
            var input = _encodingHelper.GetInputModifier(state, options, null) + " " + _encodingHelper.GetInputArgument(state, options, null);
            var video = _encodingHelper.GetProgressiveVideoArguments(state, options, codec, EncoderPreset.superfast);

            return new ConvertedVideo { InputArguments = input.Trim(), VideoArguments = video.Trim() };
        }
        catch (Exception ex)
        {
            // A server whose encoder helper changed shape still converts, in software.
            _logger.LogWarning(ex, "Moonfin prepared download fell back to software H.264 for {Path}", mediaSource.Path);
            return PreparedDownloadArguments.SoftwareVideo(source, preset);
        }
    }

    /// <summary>
    /// The video bitrate the conversion will write, for its size estimate: the film's own when
    /// its video is copied, else the encoder's target, which Jellyfin raises for a film of low
    /// bitrate up to the preset.
    /// </summary>
    public int? VideoBitrate(MediaSourceInfo mediaSource, DownloadSource source, DownloadPreset preset)
    {
        try
        {
            var (state, _) = Settle(mediaSource, preset);
            return state.OutputVideoCodec == "copy" ? state.VideoStream?.BitRate : state.OutputVideoBitrate;
        }
        catch (Exception)
        {
            // Build falls back to software H.264 the same way, at this bitrate.
            return PreparedDownloadArguments.VideoBitrate(source, preset);
        }
    }

    private (EncodingJobInfo State, EncodingOptions Options) Settle(MediaSourceInfo mediaSource, DownloadPreset preset)
    {
        var options = _configManager.GetEncodingOptions();
        var request = new BaseEncodingJobOptions
        {
            MediaSourceId = mediaSource.Id,
            Container = "mkv",
            VideoCodec = "h264",
            AudioCodec = "aac",
            VideoBitRate = preset.MaxVideoBitrate,
            MaxWidth = preset.MaxWidth,
            AudioBitRate = preset.AudioBitrate,
            EnableAutoStreamCopy = true,
            AllowVideoStreamCopy = true,
            Context = EncodingContext.Static,
        };

        var state = new EncodingJobInfo(TranscodingJobType.Progressive)
        {
            BaseRequest = request,
            IsVideoRequest = true,
            IsInputVideo = true,
            SupportedVideoCodecs = ["h264"],
            SupportedAudioCodecs = ["aac"],
            OutputContainer = "mkv",
        };

        _encodingHelper.AttachMediaSourceInfo(state, options, mediaSource, null);

        // Jellyfin takes the audio track with the lowest number, on 12.4 an audio file beside
        // the film when there is one, and opens that file as a second input. The download
        // opens every file beside the film itself, numbered from input 1, so the encoder
        // keeps to the film's own audio.
        if (state.AudioStream is { IsExternal: true })
        {
            state.AudioStream = mediaSource.MediaStreams?.FirstOrDefault(s => s.Type == MediaStreamType.Audio && !s.IsExternal);
        }

        // TryStreamCopy gained a parameter in 12, so its video half is done here: a film that
        // already fits the size is copied, as Jellyfin's own conversions do.
        state.OutputVideoCodec = "h264";
        state.OutputVideoBitrate = _encodingHelper.GetVideoBitrateParamValue(request, state.VideoStream, "h264");
        if (state.VideoStream is not null && _encodingHelper.CanStreamCopyVideo(state, state.VideoStream))
        {
            state.OutputVideoCodec = "copy";
        }

        return (state, options);
    }
}
