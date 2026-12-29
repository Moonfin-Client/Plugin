using System;
using System.Net.Http.Headers;

namespace Moonfin.Downloads;

/// <summary>Reads whether a finished file response handed the browser the end of the file.</summary>
public static class PreparedDownloadDelivery
{
    /// <param name="statusCode">The status the response was sent with.</param>
    /// <param name="rangeHeader">The Range header the browser sent.</param>
    /// <param name="length">The file's length in bytes.</param>
    public static bool Delivered(int statusCode, string? rangeHeader, long length) => statusCode switch
    {
        // The server sends the whole file whenever it does not honour the range: a stale
        // If-Range, more than one range, or a header it cannot read.
        200 => true,
        206 => ReachesEnd(rangeHeader, length),
        _ => false,
    };

    private static bool ReachesEnd(string? rangeHeader, long length)
    {
        if (!RangeHeaderValue.TryParse(rangeHeader, out var range))
        {
            return false;
        }

        foreach (var part in range.Ranges)
        {
            // A range with no start is the last N bytes; one with no end runs to the last byte.
            if (part.From is null || part.To is null || part.To >= length - 1)
            {
                return true;
            }
        }

        return false;
    }
}
