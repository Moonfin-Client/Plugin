using System.Collections;
using System.Reflection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Moonfin.Downloads;

namespace Moonfin.Server.Services;

/// <summary>Reads an item's versions and tracks the way a prepared download needs them.</summary>
internal static class PreparedDownloadSources
{
    // GetMediaSources returns List on 10.10 and IReadOnlyList from 10.11, so a compiled call
    // would fail on newer servers; both are lists of MediaSourceInfo.
    private static readonly MethodInfo? GetMediaSourcesMethod = typeof(BaseItem)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .FirstOrDefault(m => m.Name == nameof(BaseItem.GetMediaSources)
            && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(bool));

    public static IReadOnlyList<MediaSourceInfo> MediaSources(BaseItem item) =>
        GetMediaSourcesMethod?.Invoke(item, [false]) is IEnumerable sources
            ? sources.OfType<MediaSourceInfo>().ToList()
            : Array.Empty<MediaSourceInfo>();

    /// <param name="source">One version of the item, with every track the server stored for it.</param>
    /// <param name="characterSets">The character set the server detected for each subtitle file beside the video.</param>
    /// <param name="fileSize">The size of a file beside the video, or null when it cannot be read.</param>
    /// <param name="fileExists">Whether a file exists, used to find the .idx beside a VobSub .sub.</param>
    public static DownloadSource ToDownloadSource(
        MediaSourceInfo source,
        IReadOnlyDictionary<MediaStream, string?> characterSets,
        Func<string, long?> fileSize,
        Func<string, bool> fileExists)
    {
        var tracks = (source.MediaStreams ?? Array.Empty<MediaStream>()).Select(stream =>
        {
            var path = stream.IsExternal ? ExternalPath(stream, fileExists) : null;
            return new DownloadTrack
            {
                Kind = stream.Type switch
                {
                    MediaStreamType.Video => DownloadTrackKind.Video,
                    MediaStreamType.Audio => DownloadTrackKind.Audio,
                    MediaStreamType.Subtitle => DownloadTrackKind.Subtitle,
                    _ => DownloadTrackKind.Other,
                },
                Codec = stream.Codec,
                Language = stream.Language,
                Title = stream.Title,
                IsDefault = stream.IsDefault,
                IsForced = stream.IsForced,
                IsHearingImpaired = stream.IsHearingImpaired,
                IsExternal = stream.IsExternal,
                Path = path,
                IsTextSubtitle = stream.Type == MediaStreamType.Subtitle && stream.IsTextSubtitleStream,
                CharacterSet = characterSets.TryGetValue(stream, out var characterSet) ? characterSet : null,
                BitRate = stream.BitRate,
                FileSizeBytes = path is null ? null : fileSize(path),
            };
        }).ToList();

        return new DownloadSource
        {
            Path = source.Path,
            SizeBytes = source.Size,
            RunTimeTicks = source.RunTimeTicks,
            Tracks = tracks,
        };
    }

    // ffmpeg reads a VobSub pair through its .idx; Jellyfin lists the .sub, and its own
    // encoder makes the same swap.
    private static string? ExternalPath(MediaStream stream, Func<string, bool> fileExists)
    {
        var path = stream.Path;
        if (path is not null && path.EndsWith(".sub", StringComparison.OrdinalIgnoreCase))
        {
            var idx = Path.ChangeExtension(path, ".idx");
            if (fileExists(idx))
            {
                return idx;
            }
        }

        return path;
    }
}
