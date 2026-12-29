using System.Collections.Generic;
using Xunit;

namespace Moonfin.Downloads.Tests;

// A browser download from Moonfin Web lost every audio track but one and every subtitle when
// converted, and the subtitle files beside a film even at Original. These pin the one-file
// command that keeps them all.
public class PreparedDownloadArgumentsTests
{
    private const string FilmInput = "-i file:\"" + TestFilm.FilmPath + "\"";
    private const string GermanInput = "-i file:\"" + TestFilm.GermanPath + "\"";
    private const string Output = "-progress pipe:1 -nostats -f matroska -y \"" + TestFilm.OutputPath + "\"";

    // The positions count tracks inside the film only (video 0, audio 1 and 2, subtitles 3 and
    // 4), since Jellyfin lists the German file first; the German file is ffmpeg's second input.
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
        // The video half as Jellyfin's EncodingHelper builds it for a 2 Mbit/s H.264 conversion.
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

    // Review finding on the pull request: with a hardware decoder Jellyfin ends its input
    // arguments with -noautoscale, an output option. Left before the German file's -i, ffmpeg
    // stopped with "Error opening input files: Invalid argument" on Jellyfin 12.4 with
    // VideoToolbox decoding.
    [Fact]
    public void Converted_WithAHardwareDecoderNoautoscaleComesAfterTheFilesBesideTheFilm()
    {
        // The halves Jellyfin 12.4 built for the test film at Medium with VideoToolbox.
        var video = new ConvertedVideo
        {
            InputArguments = "-analyzeduration 200M -probesize 1G -f matroska -init_hw_device videotoolbox=vt" +
                             " -hwaccel videotoolbox -noautorotate " + FilmInput + " -noautoscale",
            VideoArguments = "-codec:v:0 h264_videotoolbox -prio_speed 1 -b:v 2000000 -qmin -1 -qmax -1",
        };

        var args = PreparedDownloadArguments.Build(TestFilm.Source(), TestFilm.Medium, TestFilm.OutputPath, video);

        Assert.Contains(" -noautorotate " + FilmInput + " " + GermanInput + " -noautoscale " + EveryTrack + " ", args);
    }

    // Jellyfin's own converter passes -map_metadata -1, which removes the language of every
    // track; a file whose tracks are all "unknown" is the bug this feature exists to fix.
    [Fact]
    public void Converted_KeepsTrackLanguages()
    {
        var args = PreparedDownloadArguments.Build(
            TestFilm.Source(), TestFilm.Medium, TestFilm.OutputPath, PreparedDownloadArguments.SoftwareVideo(TestFilm.Source(), TestFilm.Medium));

        Assert.DoesNotContain("-map_metadata", args);
    }

    // Matroska rejects mov_text, the subtitle format of MP4 files, and ffmpeg then writes nothing.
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

    // Matroska text tracks must be UTF-8. A subtitle file saved as Windows-1252 would otherwise
    // show its umlauts as garbage.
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

    // ffmpeg marks the first subtitle as default when no track it copies has the flag, and an
    // explicit disposition anywhere turns that off. Without one, a film whose subtitles were all
    // off would open with French subtitles showing.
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

    // A picture subtitle in a format Matroska cannot hold can't be turned into text, and mapping
    // it would make ffmpeg fail the whole file.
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

    // A television recording carries a data track between its audio tracks and teletext that
    // Matroska cannot hold. The data track still counts for the positions of the tracks after it.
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

    // Review finding on the pull request: Jellyfin keeps only the audio of an audio file beside
    // the film, so a cover picture stored first in that file is not in its list. A plain 1:0
    // would copy the picture instead of the dub; counting audio tracks only reaches the dub.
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
