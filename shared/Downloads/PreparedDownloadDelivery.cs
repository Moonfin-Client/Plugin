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
            if (part.From is null || part.To is null || part.To >= length - 1)
            {
                return true;
            }
        }

        return false;
    }
}
