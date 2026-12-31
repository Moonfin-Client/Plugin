using System.Collections.Generic;
using Xunit;

namespace Moonfin.Downloads.Tests;

public class PreparedDownloadArgumentsTests
{
    private const string FilmInput = "-i file:\"" + TestFilm.FilmPath + "\"";
    private const string GermanInput = "-i file:\"" + TestFilm.GermanPath + "\"";
    private const string Output = "-progress pipe:1 -nostats -f matroska -y \"" + TestFilm.OutputPath + "\"";

    private const string EveryTrack = "-map 0:0 -map 0:1 -map 0:2 -map 0:3 -map 0:4 -map 1:s:0 -map 0:t?";

    [Fact]
    public void Original_CopiesEveryTrackAndAddsTheSubtitleFileWithItsLanguage()
    {
        var args = PreparedDownloadArguments.Build(TestFilm.Source(), TestFilm.Original, TestFilm.OutputPath);

        Assert.Equal(
            "-hide_banner -nostdin -loglevel error " + FilmInput + " " + GermanInput + " " + EveryTrack +
            " -c copy -metadata:s:s:2 language=deu -disposition:s:2 0 " + Output,
            args);
    }

    [Fact]
    public void Converted_TurnsEveryAudioTrackIntoStereoAacAndCopiesEverySubtitle()
    {
        var video = new ConvertedVideo
        {
            InputArguments = "-analyzeduration 200M -probesize 1G " + FilmInput,
            VideoArguments = "-codec:v:0 libx264 -preset superfast -crf 23 -maxrate 2000000 -bufsize 4000000",
        };

        var args = PreparedDownloadArguments.Build(TestFilm.Source(), TestFilm.Medium, TestFilm.OutputPath, video);

        Assert.Equal(
            "-hide_banner -nostdin -loglevel error -analyzeduration 200M -probesize 1G " + FilmInput + " " + GermanInput +
            " " + EveryTrack +
            " -codec:v:0 libx264 -preset superfast -crf 23 -maxrate 2000000 -bufsize 4000000" +
            " -c:a aac -ac 2 -b:a 128000 -c:s copy -metadata:s:s:2 language=deu -disposition:s:2 0 " + Output,
            args);
    }

    [Fact]
    public void Converted_WithAHardwareDecoderNoautoscaleComesAfterTheFilesBesideTheFilm()
    {
        var video = new ConvertedVideo
        {
            InputArguments = "-analyzeduration 200M -probesize 1G -f matroska -init_hw_device videotoolbox=vt" +
                             " -hwaccel videotoolbox -noautorotate " + FilmInput + " -noautoscale",
            VideoArguments = "-codec:v:0 h264_videotoolbox -prio_speed 1 -b:v 2000000 -qmin -1 -qmax -1",
        };

        var args = PreparedDownloadArguments.Build(TestFilm.Source(), TestFilm.Medium, TestFilm.OutputPath, video);

        Assert.Contains(" -noautorotate " + FilmInput + " " + GermanInput + " -noautoscale " + EveryTrack + " ", args);
    }

    [Fact]
    public void Converted_KeepsTrackLanguages()
    {
        var args = PreparedDownloadArguments.Build(
            TestFilm.Source(), TestFilm.Medium, TestFilm.OutputPath, PreparedDownloadArguments.SoftwareVideo(TestFilm.Source(), TestFilm.Medium));

        Assert.DoesNotContain("-map_metadata", args);
    }

    [Fact]
    public void MovTextSubtitlesBecomeSrt()
    {
        var source = new DownloadSource
        {
            Path = "/media/movies/Clip (2019)/Clip (2019).mp4",
            Tracks = new List<DownloadTrack>
            {
                TestFilm.German(),
                TestFilm.Video,
                TestFilm.EnglishAudio,
                new() { Kind = DownloadTrackKind.Subtitle, Codec = "mov_text", Language = "eng", IsTextSubtitle = true },
            },
        };

        var args = PreparedDownloadArguments.Build(source, TestFilm.Original, TestFilm.OutputPath);

        Assert.Contains(" -c copy -c:s:0 srt ", args);
    }

    [Fact]
    public void SubtitleFileInAnotherCharacterSetIsReadInItAndWrittenAsSrt()
    {
        var args = PreparedDownloadArguments.Build(
            TestFilm.Source(TestFilm.German("windows-1252")), TestFilm.Original, TestFilm.OutputPath);

        Assert.Contains(FilmInput + " -sub_charenc windows-1252 " + GermanInput + " ", args);
        Assert.Contains(" -c copy -c:s:2 srt ", args);
    }

    [Fact]
    public void SubtitleFileFlagsCarryOver()
    {
        var forced = new DownloadTrack
        {
            Kind = DownloadTrackKind.Subtitle, Codec = "subrip", Language = "deu", Title = "Forced \"signs\"",
            IsForced = true, IsDefault = true, IsExternal = true, IsTextSubtitle = true,
            Path = TestFilm.Folder + "/Test Film (2020).de.forced.srt",
        };

        var args = PreparedDownloadArguments.Build(TestFilm.Source(forced), TestFilm.Original, TestFilm.OutputPath);

        Assert.Contains(
            " -metadata:s:s:2 language=deu -metadata:s:s:2 \"title=Forced \\\"signs\\\"\" -disposition:s:2 default+forced ",
            args);
    }

    [Fact]
    public void WithoutASubtitleFileTheTracksKeepTheirOwnDefaultFlags()
    {
        var args = PreparedDownloadArguments.Build(
            TestFilm.WithoutSubtitleFile(), TestFilm.Medium, TestFilm.OutputPath,
            PreparedDownloadArguments.SoftwareVideo(TestFilm.WithoutSubtitleFile(), TestFilm.Medium));

        Assert.Contains(" -disposition:v:0 -attached_pic ", args);
    }

    [Fact]
    public void SoftwareVideoEncodesH264AtThePresetsBitrateAndWidth()
    {
        var video = PreparedDownloadArguments.SoftwareVideo(TestFilm.Source(), TestFilm.Medium);

        Assert.Equal(FilmInput, video.InputArguments);
        Assert.Equal(
            "-codec:v:0 libx264 -preset veryfast -b:v 2000000 -maxrate 2000000 -bufsize 4000000" +
            " -vf \"scale=trunc(min(iw\\,1280)/2)*2:-2,format=yuv420p\"",
            video.VideoArguments);
    }

    [Fact]
    public void PictureSubtitleMatroskaCannotHoldIsLeftOut()
    {
        var source = new DownloadSource
        {
            Path = TestFilm.FilmPath,
            Tracks = new List<DownloadTrack>
            {
                TestFilm.Video,
                TestFilm.EnglishAudio,
                new() { Kind = DownloadTrackKind.Subtitle, Codec = "xsub", Language = "eng" },
                TestFilm.EnglishSubtitle,
                TestFilm.German(),
            },
        };

        var args = PreparedDownloadArguments.Build(source, TestFilm.Original, TestFilm.OutputPath);

        Assert.Contains(" -map 0:0 -map 0:1 -map 0:3 -map 1:s:0 -map 0:t? ", args);
        Assert.Contains(" -metadata:s:s:1 language=deu ", args);
    }

    [Fact]
    public void TracksLeftOutStillCountForThePositionsAfterThem()
    {
        var recording = new DownloadSource
        {
            Path = "/media/recordings/Tatort (2024)/Tatort (2024).ts",
            Tracks = new List<DownloadTrack>
            {
                new() { Kind = DownloadTrackKind.Video, Codec = "h264" },
                new() { Kind = DownloadTrackKind.Audio, Codec = "mp2", Language = "deu" },
                new() { Kind = DownloadTrackKind.Other, Codec = "scte_35" },
                new() { Kind = DownloadTrackKind.Audio, Codec = "ac3", Language = "deu" },
                new() { Kind = DownloadTrackKind.Subtitle, Codec = "DVBTXT", Language = "deu" },
                new() { Kind = DownloadTrackKind.Subtitle, Codec = "DVBSUB", Language = "deu" },
            },
        };

        var args = PreparedDownloadArguments.Build(recording, TestFilm.Original, TestFilm.OutputPath);

        Assert.Contains(" -map 0:0 -map 0:1 -map 0:3 -map 0:5 -map 0:t? ", args);
    }

    [Fact]
    public void AnAudioFileBesideTheFilmIsMappedByItsAudioTracksOnly()
    {
        var dub = new DownloadTrack
        {
            Kind = DownloadTrackKind.Audio, Codec = "aac", Language = "fra", IsExternal = true,
            Path = TestFilm.Folder + "/Test Film (2020).fr.mka",
        };
        var film = new DownloadSource
        {
            Path = TestFilm.FilmPath,
            Tracks = new List<DownloadTrack> { TestFilm.German(), TestFilm.Video, TestFilm.EnglishAudio, dub },
        };

        var args = PreparedDownloadArguments.Build(film, TestFilm.Original, TestFilm.OutputPath);

        Assert.Contains(" -map 0:0 -map 0:1 -map 1:a:0 -map 2:s:0 -map 0:t? ", args);
    }

    [Fact]
    public void SoftwareVideoNeverRaisesTheFilmsBitrate()
    {
        var oneMegabit = new DownloadSource
        {
            Path = TestFilm.FilmPath,
            Tracks = new[] { new DownloadTrack { Kind = DownloadTrackKind.Video, Codec = "h264", BitRate = 1_000_000 } },
        };

        var video = PreparedDownloadArguments.SoftwareVideo(oneMegabit, TestFilm.Medium);

        Assert.StartsWith("-codec:v:0 libx264 -preset veryfast -b:v 1000000 -maxrate 1000000 -bufsize 2000000 ", video.VideoArguments);
    }

    [Theory]
    [InlineData("/media/Plain.mkv", "\"/media/Plain.mkv\"")]
    [InlineData("/media/Say \"Hi\".mkv", "\"/media/Say \\\"Hi\\\".mkv\"")]
    [InlineData("C:\\Films\\Odd\\\"Name.mkv", "\"C:\\Films\\Odd\\\\\\\"Name.mkv\"")]
    public void QuoteSurvivesTheProcessCommandLineSplit(string value, string quoted) =>
        Assert.Equal(quoted, PreparedDownloadArguments.Quote(value));

    [Fact]
    public void OnlyOriginalWithNothingBesideTheFileNeedsNoPreparation()
    {
        Assert.False(PreparedDownloadArguments.NeedsPreparation(TestFilm.WithoutSubtitleFile(), TestFilm.Original));
        Assert.True(PreparedDownloadArguments.NeedsPreparation(TestFilm.Source(), TestFilm.Original));
        Assert.True(PreparedDownloadArguments.NeedsPreparation(TestFilm.WithoutSubtitleFile(), TestFilm.Medium));
    }
}
