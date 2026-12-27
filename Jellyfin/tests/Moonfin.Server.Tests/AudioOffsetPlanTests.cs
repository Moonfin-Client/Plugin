using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// The remux copies video from a keyframe and reads the audio from a shifted point, so the cut
/// point and the audio's start decide whether the client's clock and the shift come out right.
/// </summary>
public sealed class AudioOffsetPlanTests
{
    [Fact]
    public void SeekTries_StepBackToTheStart()
    {
        Assert.Equal([100, 97, 90, 70, 0], AudioOffsetPlan.SeekTries(100));
        Assert.Equal([2, 0], AudioOffsetPlan.SeekTries(2));
    }

    [Fact]
    public void AudioStart_ReadsLaterAudioFromBeforeTheCut()
    {
        // Audio 300 ms late: the sound under the picture at 100 s is from 99.7 s
        var (seek, pad) = AudioOffsetPlan.AudioStart(100, 300);
        Assert.Equal(99.7, seek, 3);
        Assert.Equal(0, pad);
    }

    [Fact]
    public void AudioStart_ReadsEarlierAudioFromAfterTheCut()
    {
        var (seek, pad) = AudioOffsetPlan.AudioStart(100, -300);
        Assert.Equal(100.3, seek, 3);
        Assert.Equal(0, pad);
    }

    [Fact]
    public void AudioStart_PadsWithSilenceWhenThereIsNoneThatEarly()
    {
        var (seek, pad) = AudioOffsetPlan.AudioStart(0.2, 1000);
        Assert.Equal(0, seek);
        Assert.Equal(0.8, pad, 3);
    }

    [Fact]
    public void ClampOffset_KeepsShiftsWithinTenSeconds()
    {
        Assert.Equal(10_000, AudioOffsetPlan.ClampOffset(60_000));
        Assert.Equal(-10_000, AudioOffsetPlan.ClampOffset(-60_000));
        Assert.Equal(-250, AudioOffsetPlan.ClampOffset(-250));
    }

    [Fact]
    public void AudioEncoding_KeepsSurroundUpToFivePointOne()
    {
        Assert.Equal((6, "640k"), AudioOffsetPlan.AudioEncoding(8));
        Assert.Equal((2, "192k"), AudioOffsetPlan.AudioEncoding(2));
        Assert.Equal((2, "192k"), AudioOffsetPlan.AudioEncoding(null));
    }

    [Fact]
    public void ParseFirstFrame_ReadsWhenThePictureStarts()
    {
        var output = "#software: Lavf62\n#tb 0: 1/90000\n#media_type 0: video\n0,     893493,     901000,     3753,     5133, 0xfe87017b\n";
        Assert.Equal(10.0111, AudioOffsetPlan.ParseFirstFrame(output)!.Value, 4);
        Assert.Equal(0, AudioOffsetPlan.ParseFirstFrame("#tb 0: 1/1000\n0, -80, -20, 41, 9, 0x0\n"));
        Assert.Null(AudioOffsetPlan.ParseFirstFrame("#tb 0: 1/90000\n"));
        Assert.Null(AudioOffsetPlan.ParseFirstFrame("#tb 0: 1/90000\n0, 1, NOPTS, 1, 1, 0x0\n"));
        Assert.Null(AudioOffsetPlan.ParseFirstFrame(string.Empty));
    }

    [Fact]
    public void FirstFrameArguments_SeekTheWayTheRemuxDoes()
    {
        // The same seek has to land both on the same keyframe, so neither may round it
        var seek = 13.333333;
        var first = AudioOffsetPlan.FirstFrameArguments("/m/a.mp4", 0, seek);
        var video = AudioOffsetPlan.VideoArguments("/m/a.mp4", 0, 1, "aac", 2, seek, 12, 0, "/t/job");
        Assert.Equal(["-ss", "13.333333", "-i"], first.GetRange(first.IndexOf("-ss"), 3));
        Assert.Equal(["-ss", "13.333333", "-i"], video.GetRange(video.IndexOf("-ss"), 3));
        Assert.Contains("-start_at_zero", first);
    }

    [Fact]
    public void VideoArguments_CopiesThePictureFromTheKeyframeAndWritesTheMaster()
    {
        var args = AudioOffsetPlan.VideoArguments("/m/a.mkv", 0, 2, "eac3", 6, 100, 98, 300, "/t/job");
        Assert.Single(args, a => a == "-i");
        Assert.Equal(["-ss", "100", "-i"], args.GetRange(args.IndexOf("-i") - 2, 3));
        Assert.Equal("copy", args[args.IndexOf("-c:v") + 1]);
        Assert.Equal("master.m3u8", args[args.IndexOf("-master_pl_name") + 1]);
        Assert.Equal("v:0,agroup:aud a:0,agroup:aud,default:yes", args[args.IndexOf("-var_stream_map") + 1]);
    }

    [Fact]
    public void AudioArguments_ReadTheSoundFromTheShiftedPoint()
    {
        var args = AudioOffsetPlan.AudioArguments("/m/a.mkv", 2, "eac3", 6, 100, -300, "/t/job");
        Assert.Single(args, a => a == "-i");
        // Opened ten seconds early and cut exactly at 100.3 after
        Assert.Equal(["-ss", "90.3", "-i", "/m/a.mkv", "-ss", "10"], args.GetRange(args.IndexOf("-i") - 2, 6));
        Assert.Equal("0:2", args[args.IndexOf("-map") + 1]);
        // DD+ is copied, so Atmos in it survives
        Assert.Equal("copy", args[args.IndexOf("-c:a") + 1]);
        Assert.EndsWith("audio.m3u8", args[^1]);
    }

    [Fact]
    public void AudioArguments_EncodeWhatRokuCantPlayAndPaddedStarts()
    {
        var truehd = AudioOffsetPlan.AudioArguments("/m/a.mkv", 1, "truehd", 8, 100, 0, "/t/job");
        Assert.Equal("ac3", truehd[truehd.IndexOf("-c:a") + 1]);
        Assert.Equal("6", truehd[truehd.IndexOf("-ac") + 1]);

        var padded = AudioOffsetPlan.AudioArguments("/m/a.mkv", 1, "ac3", 6, 0.2, 1000, "/t/job");
        Assert.Equal("adelay=800:all=1", padded[padded.IndexOf("-af") + 1]);
        Assert.Equal("ac3", padded[padded.IndexOf("-c:a") + 1]);
    }

    [Theory]
    [InlineData(0, 1000, "ac3", "ac3")]
    [InlineData(0, -1000, "aac", "copy")]
    [InlineData(100, 1000, "aac", "copy")]
    public void VideoArguments_ListTheCodecTheShiftedAudioEndsUpIn(double start, int offsetMs, string listed, string codec)
    {
        // The master's codecs come from this audio, and Roku trusts them
        var video = AudioOffsetPlan.VideoArguments("/m/a.mkv", 0, 1, "aac", 2, start, start, offsetMs, "/t/job");
        var audio = AudioOffsetPlan.AudioArguments("/m/a.mkv", 1, "aac", 2, start, offsetMs, "/t/job");
        Assert.Equal(listed, video[video.IndexOf("-c:a") + 1]);
        // Without a bitrate ffmpeg leaves the video out of the master
        Assert.Contains("-b:a", video);
        Assert.Equal(codec, audio[audio.IndexOf("-c:a") + 1]);
        Assert.Equal(codec == "copy", audio.Contains("aac_adtstoasc"));
        Assert.Equal(codec == "ac3", AudioOffsetPlan.EncodesAudio("aac", start, offsetMs));
    }

    [Fact]
    public void FullPlaylist_ListsTheWholeStreamAtOnce()
    {
        // Roku plays a playlist without an end as live, and puts the sound seconds away from the picture
        var video = AudioOffsetPlan.FullPlaylist("stream_0.m3u8", 14.5);
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MAP:URI=\"init_0.mp4\"\n#EXTINF:6,\nseg_0_00000.m4s\n", video);
        Assert.EndsWith("#EXTINF:2.5,\nseg_0_00002.m4s\n#EXT-X-ENDLIST\n", video);
        var audio = AudioOffsetPlan.FullPlaylist("audio.m3u8", 14.5);
        Assert.Equal(video.Replace("init_0.mp4", "audio_init.mp4").Replace("seg_0_", "aseg_"), audio);
    }

    [Fact]
    public void BothRemuxes_CutTheSegmentsThePlaylistLists()
    {
        var video = AudioOffsetPlan.VideoArguments("/m/a.mkv", 0, 1, "ac3", 6, 100, 98, 0, "/t/job");
        var audio = AudioOffsetPlan.AudioArguments("/m/a.mkv", 1, "ac3", 6, 98, 0, "/t/job");
        foreach (var args in new[] { video, audio })
        {
            Assert.Equal("6", args[args.IndexOf("-hls_time") + 1]);
            Assert.Equal("split_by_time", args[args.IndexOf("-hls_flags") + 1]);
        }
    }

    [Fact]
    public void SegmentOf_FindsTheListAndThePlace()
    {
        Assert.Equal(("stream_0.m3u8", 42), AudioOffsetPlan.SegmentOf("seg_0_00042.m4s"));
        Assert.Equal(("audio.m3u8", 7), AudioOffsetPlan.SegmentOf("aseg_00007.m4s"));
        Assert.Null(AudioOffsetPlan.SegmentOf("init_0.mp4"));
        Assert.Null(AudioOffsetPlan.SegmentOf("seg_1_00042.m4s"));
    }

    [Fact]
    public void MayBeMissing_OnlyAtTheEndOfTheTitle()
    {
        Assert.True(AudioOffsetPlan.MayBeMissing(99, 600));
        Assert.True(AudioOffsetPlan.MayBeMissing(96, 600));
        Assert.False(AudioOffsetPlan.MayBeMissing(50, 600));
        Assert.False(AudioOffsetPlan.MayBeMissing(100, 600));
    }

    [Fact]
    public void EmptySegment_IsWellFormedAndHoldsNoSamples()
    {
        var bytes = AudioOffsetPlan.EmptySegment(7);
        var types = new List<string>();
        for (var at = 0; at < bytes.Length;)
        {
            types.Add(System.Text.Encoding.ASCII.GetString(bytes, at + 4, 4));
            at += (bytes[at] << 24) | (bytes[at + 1] << 16) | (bytes[at + 2] << 8) | bytes[at + 3];
        }

        Assert.Equal(["styp", "moof", "mdat"], types);
        Assert.Equal([0, 0, 0, 8, (byte)'m', (byte)'d', (byte)'a', (byte)'t'], bytes[^8..]);
    }

    [Fact]
    public void ListsVideo_NeedsAStreamInTheMaster()
    {
        Assert.False(AudioOffsetPlan.ListsVideo("#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,URI=\"stream_1.m3u8\"\n"));
        Assert.True(AudioOffsetPlan.ListsVideo("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nstream_0.m3u8\n"));
    }

    [Fact]
    public void PointMasterAtShiftedAudio_SwapsTheAudioRendition()
    {
        var master = "#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"group_aud\",URI=\"stream_1.m3u8\"\n#EXT-X-STREAM-INF:AUDIO=\"group_aud\"\nstream_0.m3u8\n";
        var pointed = AudioOffsetPlan.PointMasterAtShiftedAudio(master);
        Assert.Contains("URI=\"audio.m3u8\"", pointed);
        Assert.DoesNotContain("stream_1.m3u8", pointed);
        Assert.Contains("\nstream_0.m3u8", pointed);
    }

    [Theory]
    [InlineData("master.m3u8", true)]
    [InlineData("stream_0.m3u8", true)]
    [InlineData("init_0.mp4", true)]
    [InlineData("seg_0_00042.m4s", true)]
    [InlineData("audio.m3u8", true)]
    [InlineData("audio_init.mp4", true)]
    [InlineData("aseg_00042.m4s", true)]
    [InlineData("stream_1.m3u8", false)]
    [InlineData("seg_1_00042.m4s", false)]
    [InlineData("seg_0_0004a.m4s", false)]
    [InlineData("../master.m3u8", false)]
    [InlineData("aseg_00042.m4s.tmp", false)]
    public void IsServedFile_OnlyNamesTheJobsOwnFiles(string name, bool served)
    {
        Assert.Equal(served, AudioOffsetPlan.IsServedFile(name));
    }
}
