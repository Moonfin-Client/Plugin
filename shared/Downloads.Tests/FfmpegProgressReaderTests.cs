using System;
using Xunit;

namespace Moonfin.Downloads.Tests;

public class FfmpegProgressReaderTests
{
    private static readonly string[] Blocks =
    {
        "frame=230", "fps=0.00", "stream_0_0_q=34.0", "bitrate=1103.8kbits/s", "total_size=1310720",
        "out_time_us=9500000", "out_time_ms=9500000", "out_time=00:00:09.500000", "dup_frames=0",
        "drop_frames=0", "speed=18.6x", "progress=continue",
        "frame=480", "fps=0.00", "stream_0_0_q=-1.0", "bitrate=2148.7kbits/s", "total_size=5371635",
        "out_time_us=20000000", "out_time_ms=20000000", "out_time=00:00:20.000000", "dup_frames=0",
        "drop_frames=0", "speed=20.5x", "progress=end",
    };

    private const long TwentySecondsTicks = 20L * 10_000_000;

    [Fact]
    public void ABlockGivesTheShareOfTheRuntimeWrittenAndTheTimeLeftAtCurrentSpeed()
    {
        var reader = new FfmpegProgressReader(TwentySecondsTicks);
        FfmpegProgress? first = null;
        foreach (var line in Blocks.AsSpan(0, 12))
        {
            first = reader.Read(line) ?? first;
        }

        Assert.Equal(new FfmpegProgress(0.475, 1, 1_310_720, false), first);
    }

    [Fact]
    public void TheLastBlockIsComplete()
    {
        var reader = new FfmpegProgressReader(TwentySecondsTicks);
        FfmpegProgress? last = null;
        foreach (var line in Blocks)
        {
            last = reader.Read(line) ?? last;
        }

        Assert.Equal(new FfmpegProgress(1, 0, 5_371_635, true), last);
    }

    [Fact]
    public void LinesInsideABlockReportNothing()
    {
        var reader = new FfmpegProgressReader(TwentySecondsTicks);

        Assert.Null(reader.Read("out_time_us=9500000"));
        Assert.Null(reader.Read("speed=18.6x"));
    }

    [Fact]
    public void ScientificSpeedIsRead()
    {
        var reader = new FfmpegProgressReader(TwentySecondsTicks);
        reader.Read("out_time_us=10000000");
        reader.Read("speed=2.5e+01x");

        Assert.Equal(1, reader.Read("progress=continue")?.RemainingSeconds);

        reader.Read("out_time_us=10000000");
        reader.Read("speed=2e-01x");

        Assert.Equal(50, reader.Read("progress=continue")?.RemainingSeconds);
    }

    [Fact]
    public void UnknownTimesGiveNoShareAndNoTimeLeft()
    {
        var early = new FfmpegProgressReader(TwentySecondsTicks);
        early.Read("out_time_us=N/A");
        early.Read("speed=N/A");
        Assert.Equal(new FfmpegProgress(0, null, 0, false), early.Read("progress=continue"));

        var noRuntime = new FfmpegProgressReader(null);
        noRuntime.Read("out_time_us=9500000");
        noRuntime.Read("speed=18.6x");
        Assert.Equal(new FfmpegProgress(0, null, 0, false), noRuntime.Read("progress=continue"));
    }
}
