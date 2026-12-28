using System;
using System.Globalization;

namespace Moonfin.Downloads;

/// <summary>One block of ffmpeg's -progress output, read against the item's runtime.</summary>
public readonly record struct FfmpegProgress(double Fraction, int? RemainingSeconds, long WrittenBytes, bool Ended);

/// <summary>Reads ffmpeg's -progress output line by line.</summary>
public sealed class FfmpegProgressReader
{
    private readonly long? _runTimeTicks;
    private long? _outTimeMicroseconds;
    private double? _speed;
    private long _writtenBytes;

    public FfmpegProgressReader(long? runTimeTicks)
    {
        _runTimeTicks = runTimeTicks is > 0 ? runTimeTicks : null;
    }

    /// <summary>The progress so far when <paramref name="line"/> ends a block, otherwise null.</summary>
    public FfmpegProgress? Read(string? line)
    {
        var equals = line?.IndexOf('=') ?? -1;
        if (equals <= 0)
        {
            return null;
        }

        var key = line!.AsSpan(0, equals);
        var value = line.AsSpan(equals + 1).Trim();

        switch (key)
        {
            case "out_time_us":
                _outTimeMicroseconds = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0
                    ? us
                    : null;
                return null;
            case "total_size":
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size >= 0)
                {
                    _writtenBytes = size;
                }

                return null;
            case "speed":
                _speed = value.EndsWith("x", StringComparison.Ordinal)
                    && double.TryParse(value[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var speed)
                    && speed > 0
                        ? speed
                        : null;
                return null;
            case "progress":
                return value.SequenceEqual("end") ? new FfmpegProgress(1, 0, _writtenBytes, true) : Current();
            default:
                return null;
        }
    }

    private FfmpegProgress Current()
    {
        if (_runTimeTicks is not { } runTime || _outTimeMicroseconds is not { } outTime)
        {
            return new FfmpegProgress(0, null, _writtenBytes, false);
        }

        // out_time_us is in microseconds; a tick is a tenth of one.
        var writtenTicks = outTime * 10.0;
        var fraction = Math.Min(1, writtenTicks / runTime);

        int? remaining = null;
        if (_speed is { } speed)
        {
            var leftSeconds = Math.Max(0, runTime - writtenTicks) / TimeSpan.TicksPerSecond / speed;
            remaining = (int)Math.Min(int.MaxValue, Math.Ceiling(leftSeconds));
        }

        return new FfmpegProgress(fraction, remaining, _writtenBytes, false);
    }
}
