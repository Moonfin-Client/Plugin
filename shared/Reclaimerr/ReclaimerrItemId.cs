using System;
using System.Globalization;

namespace Moonfin.Reclaimerr;

/// <summary>
/// A media server's item id in the one spelling Reclaimerr stores and clients are answered with:
/// Jellyfin's GUID without dashes, or Emby's own item number.
/// </summary>
public static class ReclaimerrItemId
{
    /// <summary>Null when <paramref name="id"/> isn't an item id of that service.</summary>
    public static string? Normalize(string service, string? id)
    {
        if (service == "emby")
        {
            return long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? number.ToString(CultureInfo.InvariantCulture)
                : null;
        }

        return Guid.TryParse(id, out var guid) && guid != Guid.Empty ? guid.ToString("N") : null;
    }
}
