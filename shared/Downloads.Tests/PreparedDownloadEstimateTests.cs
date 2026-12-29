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

    // Two hours at Medium, encoded at its 2 Mbit/s: video plus two audio tracks at 128 kbit/s
    // each is 7200 s x 2,256,000 bit/s / 8 = 2,030,400,000 bytes, plus the 6,200-byte subtitle file.
    [Fact]
    public void ConvertedIsTheRuntimeAtTheVideoBitrateAndThePresetsAudioBitrateForEveryTrack()
    {
        Assert.Equal(2_030_406_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), TestFilm.Medium, videoBitrate: 2_000_000));
    }

    // From the review of this change: a 1 Mbit/s film that fits the preset has its video
    // copied, so it was counted at the preset's 2 Mbit/s and refused on a disk with room for it.
    [Fact]
    public void ACopiedVideoIsCountedAtItsOwnBitrate()
    {
        var lowBitrate = new DownloadSource
        {
            Path = TestFilm.FilmPath,
            RunTimeTicks = TestFilm.TwoHoursTicks,
            Tracks = new[] { new DownloadTrack { Kind = DownloadTrackKind.Video, BitRate = 1_000_000 }, TestFilm.FrenchAudio },
        };

        // 7200 s x (1,000,000 + 128,000) bit/s / 8.
        Assert.Equal(1_015_200_000, PreparedDownloadEstimate.Bytes(lowBitrate, TestFilm.Medium, videoBitrate: 1_000_000));
    }

    // From the review of this change: an audio file beside the film was counted at its full size
    // on top of its converted AAC track. Three audio tracks at 128 kbit/s and 2 Mbit/s of video
    // is 7200 s x 2,384,000 bit/s / 8 = 2,145,600,000 bytes, plus the 6,200-byte subtitle file.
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

        Assert.Equal(2_145_606_200, PreparedDownloadEstimate.Bytes(source, TestFilm.Medium, videoBitrate: 2_000_000));
    }

    // From the review of this change: picture subtitles inside the film are copied, and were not
    // counted; a guessed bitrate for one the server does not know then refused downloads that
    // fit. One PGS track at a known 40 kbit/s, one without a bitrate, two audio tracks at
    // 128 kbit/s and 2 Mbit/s of video: 7200 s x 2,296,000 bit/s / 8 = 2,066,400,000 bytes, plus
    // the 6,200-byte subtitle file.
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

        Assert.Equal(2_066_406_200, PreparedDownloadEstimate.Bytes(source, TestFilm.Medium, videoBitrate: 2_000_000));
    }

    // From the review of this change: a size with a width and no bitrate settles at 0 in
    // Jellyfin's encoder, and was counted as no video at all. Like any unknown video bitrate,
    // it falls back to the film's own size.
    [Fact]
    public void AWidthWithoutABitrateIsEstimatedAtTheFilmsOwnSize()
    {
        var widthOnly = new DownloadPreset { MaxWidth = 1280, AudioBitrate = 128_000 };

        Assert.Equal(4_500_006_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), widthOnly, videoBitrate: 0));
    }

    // A copied video whose bitrate the server does not know falls back to the film's own size.
    [Fact]
    public void WithoutAVideoBitrateTheEstimateIsTheFilmsOwnSize()
    {
        Assert.Equal(4_500_006_200, PreparedDownloadEstimate.Bytes(TestFilm.Source(), TestFilm.Medium, videoBitrate: null));
    }

    // Some files carry no runtime; the estimate falls back to the film's own size.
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

    // Files still being written take space that the disk does not show as used yet.
    [Fact]
    public void CountsWhatDownloadsBeingPreparedWillStillWrite()
    {
        var check = PreparedDownloadEstimate.CheckSpace(2_030_406_200, 6_000_000_000, pendingBytes: 3_000_000_000);

        Assert.False(check.Enough);
        Assert.Equal(3_000_000_000, check.FreeBytes);
    }

    // A disk the server cannot measure (some network shares) never blocks a download.
    [Fact]
    public void UnknownFreeSpaceAllowsTheDownload()
    {
        Assert.True(PreparedDownloadEstimate.CheckSpace(2_030_406_200, null, pendingBytes: 0).Enough);
    }
}
