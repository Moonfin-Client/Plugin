using System.Collections.Generic;

namespace Moonfin.Downloads.Tests;

/// <summary>
/// The test film's tracks as Jellyfin 12.4 lists them after scanning it: the German subtitle
/// file beside the film comes first, and the tracks inside the file follow in their own order.
/// </summary>
internal static class TestFilm
{
    public const string Folder = "/media/movies/Test Film (2020)";
    public const string FilmPath = Folder + "/Test Film (2020).mkv";
    public const string GermanPath = Folder + "/Test Film (2020).de.srt";
    public const string OutputPath = "/transcodes/moonbase-downloads/job/Test Film (2020).mkv.part";

    // Two hours, so size estimates read like a real film.
    public const long TwoHoursTicks = 2L * 60 * 60 * 10_000_000;

    public static DownloadTrack German(string? characterSet = null, long? size = 6_200) => new()
    {
        Kind = DownloadTrackKind.Subtitle,
        Codec = "subrip",
        Language = "deu",
        IsExternal = true,
        Path = GermanPath,
        IsTextSubtitle = true,
        CharacterSet = characterSet,
        FileSizeBytes = size,
    };

    public static readonly DownloadTrack Video = new() { Kind = DownloadTrackKind.Video, Codec = "h264", BitRate = 6_000_000 };

    public static readonly DownloadTrack FrenchAudio = new() { Kind = DownloadTrackKind.Audio, Codec = "ac3", Language = "fra", IsDefault = true };

    public static readonly DownloadTrack EnglishAudio = new() { Kind = DownloadTrackKind.Audio, Codec = "aac", Language = "eng" };

    public static readonly DownloadTrack FrenchSubtitle = new()
    {
        Kind = DownloadTrackKind.Subtitle, Codec = "subrip", Language = "fra", IsDefault = true, IsTextSubtitle = true,
    };

    public static readonly DownloadTrack EnglishSubtitle = new()
    {
        Kind = DownloadTrackKind.Subtitle, Codec = "subrip", Language = "eng", IsTextSubtitle = true,
    };

    public static DownloadSource Source(DownloadTrack? german = null, long? size = 4_500_000_000) => new()
    {
        Path = FilmPath,
        SizeBytes = size,
        RunTimeTicks = TwoHoursTicks,
        Tracks = new List<DownloadTrack>
        {
            german ?? German(), Video, FrenchAudio, EnglishAudio, FrenchSubtitle, EnglishSubtitle,
        },
    };

    public static DownloadSource WithoutSubtitleFile() => new()
    {
        Path = FilmPath,
        SizeBytes = 4_500_000_000,
        RunTimeTicks = TwoHoursTicks,
        Tracks = new List<DownloadTrack> { Video, FrenchAudio, EnglishAudio, FrenchSubtitle, EnglishSubtitle },
    };

    public static readonly DownloadPreset Original = new();

    // Moonfin's Medium download size.
    public static readonly DownloadPreset Medium = new() { MaxVideoBitrate = 2_000_000, MaxWidth = 1280, AudioBitrate = 128_000 };
}
