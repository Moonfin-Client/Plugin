using System;
using System.Collections.Generic;

namespace Moonfin.Downloads;

public enum DownloadTrackKind
{
    Video,
    Audio,
    Subtitle,

    /// <summary>
    /// A track the download does not map itself, such as cover art or a data track. It stays
    /// in the list so the others keep the positions ffmpeg gives them.
    /// </summary>
    Other,
}

/// <summary>One track of the item, as the server's library reads it.</summary>
public sealed class DownloadTrack
{
    public DownloadTrackKind Kind { get; init; }

    public string? Codec { get; init; }

    /// <summary>ISO 639-2 code, as the server stores it.</summary>
    public string? Language { get; init; }

    public string? Title { get; init; }

    public bool IsDefault { get; init; }

    public bool IsForced { get; init; }

    public bool IsHearingImpaired { get; init; }

    /// <summary>A file kept beside the video, such as Film.de.srt, rather than a track inside it.</summary>
    public bool IsExternal { get; init; }

    /// <summary>The external file's path. Null for a track inside the video file.</summary>
    public string? Path { get; init; }

    public bool IsTextSubtitle { get; init; }

    /// <summary>
    /// The character set the server detected for an external text subtitle, when it is not
    /// already UTF-8. Matroska text tracks must be UTF-8, so ffmpeg reads the file in this set.
    /// </summary>
    public string? CharacterSet { get; init; }

    /// <summary>Bits per second, when the server knows it.</summary>
    public int? BitRate { get; init; }

    /// <summary>Size of an external file in bytes, when it could be read.</summary>
    public long? FileSizeBytes { get; init; }
}

/// <summary>One version of an item: its file and every track the server knows for it.</summary>
public sealed class DownloadSource
{
    public string Path { get; init; } = string.Empty;

    public long? SizeBytes { get; init; }

    /// <summary>Runtime in 100-nanosecond ticks.</summary>
    public long? RunTimeTicks { get; init; }

    /// <summary>
    /// The tracks in the order the server lists them. ffmpeg addresses a track by its position
    /// among the tracks of the same file, so this order is kept as it came.
    /// </summary>
    public IReadOnlyList<DownloadTrack> Tracks { get; init; } = Array.Empty<DownloadTrack>();
}

/// <summary>The size a client asked for. No video bitrate and no width means Original.</summary>
public sealed class DownloadPreset
{
    public int? MaxVideoBitrate { get; init; }

    public int? MaxWidth { get; init; }

    public int? AudioBitrate { get; init; }

    public bool IsOriginal => MaxVideoBitrate is null && MaxWidth is null;
}

/// <summary>
/// The video half of a conversion as the server's own encoder settings build it: the input
/// with its decoder options, then the video codec, filters and quality. Each part is a ready
/// ffmpeg argument string.
/// </summary>
public sealed class ConvertedVideo
{
    public string InputArguments { get; init; } = string.Empty;

    public string VideoArguments { get; init; } = string.Empty;
}
