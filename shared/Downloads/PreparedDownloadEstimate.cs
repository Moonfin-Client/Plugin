using System;
using System.Linq;

namespace Moonfin.Downloads;

/// <summary>What a free-space check found.</summary>
public readonly record struct SpaceCheck(bool Enough, long NeededBytes, long? FreeBytes);

/// <summary>How big a prepared file will be, and whether the disk has room for it.</summary>
public static class PreparedDownloadEstimate
{
    /// <summary>Space every check leaves free on the disk, so a download never fills it.</summary>
    public const long ReserveBytes = 1L << 30;

    /// <summary>
    /// Bits per second counted for a picture subtitle inside the film whose bitrate the server
    /// does not know. Jellyfin reads a subtitle's bitrate only from ffprobe's stream figure,
    /// which a Matroska subtitle track rarely has.
    /// </summary>
    public const int PictureSubtitleBitrate = 100_000;

    /// <param name="source">The film and the tracks the download carries.</param>
    /// <param name="preset">The size asked for.</param>
    /// <param name="videoBitrate">
    /// The video bitrate a conversion writes, as the server's encoder settles it: the film's own
    /// when its video is copied. Null when it is not known; 0 is not known either, as Jellyfin's
    /// encoder settles a size with no bitrate, which it then encodes without a cap.
    /// </param>
    public static long Bytes(DownloadSource source, DownloadPreset preset, int? videoBitrate)
    {
        var plan = PreparedDownloadArguments.Plan(source);
        var files = plan.Tracks.Where(t => t.Source.IsExternal).Sum(t => t.Source.FileSizeBytes ?? 0);

        // A conversion writes every audio track again as AAC, counted below, and copies only the
        // subtitle files beside the film.
        var subtitleFiles = plan.Tracks
            .Where(t => t.Source.IsExternal && t.Source.Kind == DownloadTrackKind.Subtitle)
            .Sum(t => t.Source.FileSizeBytes ?? 0);

        // Without a runtime or a video bitrate to count from, the estimate is the film's own size.
        if (preset.IsOriginal
            || source.RunTimeTicks is not > 0
            || videoBitrate is not { } bitrate
            || bitrate <= 0)
        {
            return (source.SizeBytes ?? 0) + files;
        }

        var audioTracks = plan.Tracks.Count(t => t.Source.Kind == DownloadTrackKind.Audio);

        // Subtitles inside the film are copied as they are. A text track without a bitrate is a
        // few hundred kilobytes, so only a picture track is counted when its bitrate is unknown.
        var subtitles = plan.Tracks
            .Select(t => t.Source)
            .Where(t => t.Kind == DownloadTrackKind.Subtitle && !t.IsExternal)
            .Sum(t => (double)(t.BitRate is > 0 ? t.BitRate.Value : t.IsTextSubtitle ? 0 : PictureSubtitleBitrate));
        var bitsPerSecond = bitrate
            + ((double)audioTracks * (preset.AudioBitrate ?? PreparedDownloadArguments.DefaultAudioBitrate))
            + subtitles;
        var seconds = source.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond;

        return (long)Math.Round(seconds * bitsPerSecond / 8) + subtitleFiles;
    }

    /// <param name="estimateBytes">What the new download will write.</param>
    /// <param name="freeBytes">Free space on the disk, or null when it cannot be measured.</param>
    /// <param name="pendingBytes">What downloads already being prepared will still write.</param>
    public static SpaceCheck CheckSpace(long estimateBytes, long? freeBytes, long pendingBytes)
    {
        var needed = estimateBytes + ReserveBytes;
        if (freeBytes is not { } free)
        {
            return new SpaceCheck(true, needed, null);
        }

        var available = Math.Max(0, free - pendingBytes);
        return new SpaceCheck(available >= needed, needed, available);
    }
}
