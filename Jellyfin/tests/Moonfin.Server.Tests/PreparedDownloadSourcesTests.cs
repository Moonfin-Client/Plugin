using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Moonfin.Downloads;
using Moonfin.Downloads.Tests;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// Turns a version of a film, as the server lists it, into the tracks the one-file download
/// writes.
/// </summary>
public sealed class PreparedDownloadSourcesTests
{
    private static readonly IReadOnlyDictionary<MediaStream, string?> NoCharacterSets = new Dictionary<MediaStream, string?>();

    private static MediaStream FilmVideo() => new() { Index = 1, Type = MediaStreamType.Video, Codec = "h264" };

    private static MediaSourceInfo Film(params MediaStream[] streams) => new()
    {
        Id = "3632e0ac6007d572721e94f625d3ab14",
        Path = TestFilm.FilmPath,
        Protocol = MediaProtocol.File,
        Size = 49_631_231,
        RunTimeTicks = 600_230_000,
        MediaStreams = streams.ToList(),
    };

    // The test film as Jellyfin 12.4 listed it after a scan, with the character set it read
    // for the German file beside it. Every track comes out in one file, and the German one is
    // read as Latin-1 and written as UTF-8.
    [Fact]
    public void TheServersListingGivesEveryTrackInOneFile()
    {
        var german = new MediaStream
        {
            Index = 0, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "deu", IsExternal = true, Path = TestFilm.GermanPath,
        };
        var film = Film(
            german,
            FilmVideo(),
            new MediaStream { Index = 2, Type = MediaStreamType.Audio, Codec = "ac3", Language = "fra", IsDefault = true },
            new MediaStream { Index = 3, Type = MediaStreamType.Audio, Codec = "aac", Language = "eng" },
            new MediaStream { Index = 4, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "fra", IsDefault = true },
            new MediaStream { Index = 5, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng" });

        var source = PreparedDownloadSources.ToDownloadSource(
            film, new Dictionary<MediaStream, string?> { [german] = "iso-8859-1" }, _ => 1_618, _ => false);

        Assert.Equal(
            "-hide_banner -nostdin -loglevel error -i file:\"" + TestFilm.FilmPath + "\"" +
            " -sub_charenc iso-8859-1 -i file:\"" + TestFilm.GermanPath + "\"" +
            " -map 0:0 -map 0:1 -map 0:2 -map 0:3 -map 0:4 -map 1:s:0 -map 0:t?" +
            " -c copy -c:s:2 srt -metadata:s:s:2 language=deu -disposition:s:2 0" +
            " -progress pipe:1 -nostats -f matroska -y \"" + TestFilm.OutputPath + "\"",
            PreparedDownloadArguments.Build(source, TestFilm.Original, TestFilm.OutputPath));
    }

    // ffmpeg opens a VobSub pair through its .idx, which holds the timings and the palette.
    [Fact]
    public void AVobSubFileIsReadThroughItsIdx()
    {
        var sub = TestFilm.Folder + "/Test Film (2020).en.sub";
        var idx = TestFilm.Folder + "/Test Film (2020).en.idx";
        var vobSub = new MediaStream
        {
            Index = 0, Type = MediaStreamType.Subtitle, Codec = "dvd_subtitle", Language = "eng", IsExternal = true, Path = sub,
        };

        var source = PreparedDownloadSources.ToDownloadSource(
            Film(vobSub, FilmVideo()), NoCharacterSets, _ => 84_000, path => path == idx);

        Assert.Equal(idx, source.Tracks[0].Path);
    }

    // An MP4 keeps its cover art as a track of its own, and ffmpeg counts it with the rest.
    [Fact]
    public void CoverArtStaysInTheListSoTheTracksAfterItKeepTheirPositions()
    {
        var cover = new MediaStream { Index = 1, Type = MediaStreamType.EmbeddedImage, Codec = "mjpeg" };
        var audio = new MediaStream { Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Language = "eng" };

        var source = PreparedDownloadSources.ToDownloadSource(
            Film(new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264" }, cover, audio),
            NoCharacterSets, _ => null, _ => false);

        Assert.Equal(
            new[] { DownloadTrackKind.Video, DownloadTrackKind.Other, DownloadTrackKind.Audio },
            source.Tracks.Select(t => t.Kind));
    }
}
