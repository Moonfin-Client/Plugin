using System;
using System.Net.Http.Headers;

namespace Moonfin.Downloads;

/// <summary>Reads whether a file response handed the browser the end of the file.</summary>
public static class PreparedDownloadDelivery
{
    public static bool ReachesEnd(string? rangeHeader, long length)
    {
        if (string.IsNullOrWhiteSpace(rangeHeader))
        {
            return true;
        }

        // The server sends the whole file for a header it cannot read or a unit other than bytes.
        if (!RangeHeaderValue.TryParse(rangeHeader, out var range)
            || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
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
