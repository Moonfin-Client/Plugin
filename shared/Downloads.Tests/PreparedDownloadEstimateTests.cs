using System.Linq;
using Xunit;

namespace Moonfin.Downloads.Tests;

public class PreparedDownloadEstimateTests
{
    [Fact]
    public void OriginalIsTheFilmPlusTheSubtitleFilesBesideIt()
    {
        Assert.Equal(4_500_006_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), TestFilm.Original, videoBitrate: null));
    }

    [Fact]
    public void ConvertedIsTheRuntimeAtTheVideoBitrateAndThePresetsAudioBitrateForEveryTrack()
    {
        Assert.Equal(7200L * (2_000_000 + 2 * 128_000) / 8 + 6_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), TestFilm.Medium, videoBitrate: 2_000_000));
    }

    [Fact]
    public void ACopiedVideoIsCountedAtItsOwnBitrate()
    {
        var lowBitrate = new DownloadSource
        {
            Path = TestFilm.FilmPath,
            RunTimeTicks = TestFilm.TwoHoursTicks,
            Tracks = new[] { new DownloadTrack { Kind = DownloadTrackKind.Video, BitRate = 1_000_000 }, TestFilm.FrenchAudio },
        };

        Assert.Equal(7200L * (1_000_000 + 128_000) / 8, PreparedDownloadEstimate.Bytes(lowBitrate, TestFilm.Medium, videoBitrate: 1_000_000));
    }

    [Fact]
    public void AnAudioFileBesideTheFilmIsCountedAsItsConvertedTrackOnly()
    {
        var film = TestFilm.Source();
        var dub = new DownloadTrack
        {
            Kind = DownloadTrackKind.Audio, Codec = "aac", Language = "fra", IsExternal = true,
            Path = TestFilm.Folder + "/Test Film (2020).fr.mka", FileSizeBytes = 900_000_000,
        };
        var source = new DownloadSource
        {
            Path = film.Path, SizeBytes = film.SizeBytes, RunTimeTicks = film.RunTimeTicks, Tracks = film.Tracks.Append(dub).ToList(),
        };

        Assert.Equal(7200L * (2_000_000 + 3 * 128_000) / 8 + 6_200, PreparedDownloadEstimate.Bytes(source, TestFilm.Medium, videoBitrate: 2_000_000));
    }

    [Fact]
    public void ASubtitleInsideTheFilmIsCountedOnlyAtABitrateTheServerKnows()
    {
        var film = TestFilm.Source();
        var source = new DownloadSource
        {
            Path = film.Path, SizeBytes = film.SizeBytes, RunTimeTicks = film.RunTimeTicks,
            Tracks = film.Tracks.Concat(new[]
            {
                new DownloadTrack { Kind = DownloadTrackKind.Subtitle, Codec = "hdmv_pgs_subtitle", Language = "fra", BitRate = 40_000 },
                new DownloadTrack { Kind = DownloadTrackKind.Subtitle, Codec = "hdmv_pgs_subtitle", Language = "eng" },
            }).ToList(),
        };

        Assert.Equal(7200L * (2_000_000 + 40_000 + 2 * 128_000) / 8 + 6_200, PreparedDownloadEstimate.Bytes(source, TestFilm.Medium, videoBitrate: 2_000_000));
    }

    [Fact]
    public void AWidthWithoutABitrateIsEstimatedAtTheFilmsOwnSize()
    {
        var widthOnly = new DownloadPreset { MaxWidth = 1280, AudioBitrate = 128_000 };

        Assert.Equal(4_500_006_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), widthOnly, videoBitrate: 0));
    }

    [Fact]
    public void WithoutAVideoBitrateTheEstimateIsTheFilmsOwnSize()
    {
        Assert.Equal(4_500_006_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), TestFilm.Medium, videoBitrate: null));
    }

    [Fact]
    public void WithoutARuntimeTheEstimateIsTheFilmsOwnSize()
    {
        var noRuntime = new DownloadSource { Path = TestFilm.FilmPath, SizeBytes = 4_500_000_000, Tracks = TestFilm.Source().Tracks };

        Assert.Equal(4_500_006_200, PreparedDownloadEstimate.Bytes(noRuntime, TestFilm.Medium, videoBitrate: 2_000_000));
    }

    [Fact]
    public void RefusesWhenTheFileWouldLeaveLessThanTheReserve()
    {
        const long free = 3_000_000_000;

        var check = PreparedDownloadEstimate.CheckSpace(2_030_406_200, free, pendingBytes: 0);

        Assert.False(check.Enough);
        Assert.Equal(2_030_406_200 + PreparedDownloadEstimate.ReserveBytes, check.NeededBytes);
        Assert.Equal(free, check.FreeBytes);
    }

    [Fact]
    public void AcceptsWhenTheReserveStaysFree()
    {
        Assert.True(PreparedDownloadEstimate.CheckSpace(2_030_406_200, 3_200_000_000, pendingBytes: 0).Enough);
    }

    [Fact]
    public void CountsWhatDownloadsBeingPreparedWillStillWrite()
    {
        var check = PreparedDownloadEstimate.CheckSpace(2_030_406_200, 6_000_000_000, pendingBytes: 3_000_000_000);

        Assert.False(check.Enough);
        Assert.Equal(3_000_000_000, check.FreeBytes);
    }

    [Fact]
    public void UnknownFreeSpaceAllowsTheDownload()
    {
        Assert.True(PreparedDownloadEstimate.CheckSpace(2_030_406_200, null, pendingBytes: 0).Enough);
    }
}
