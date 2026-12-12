using System;
using Moonfin.Romm;

namespace Moonfin.Reclaimerr;

/// <summary>The Reclaimerr connection an admin configured, already checked for usable values.</summary>
public sealed class ReclaimerrSettings
{
    public const int MinKeepDays = 1;
    public const int MaxKeepDays = 3650;

    private ReclaimerrSettings(string baseUrl, string apiKey, int keepDays, bool keepAdminsOnly, bool allowDeleteRequests)
    {
        BaseUrl = baseUrl;
        ApiKey = apiKey;
        KeepDays = keepDays;
        KeepAdminsOnly = keepAdminsOnly;
        AllowDeleteRequests = allowDeleteRequests;
    }

    public string BaseUrl { get; }

    public string ApiKey { get; }

    public int KeepDays { get; }

    public bool KeepAdminsOnly { get; }

    public bool AllowDeleteRequests { get; }

    internal string Signature => BaseUrl + "\n" + ApiKey;

    /// <summary>Null unless the connector is on and the address and key are both usable.</summary>
    public static ReclaimerrSettings? From(bool enabled, string? url, string? apiKey, int keepDays, bool keepAdminsOnly, bool allowDeleteRequests = false)
    {
        // The RomM rules fit any bearer token service: an http(s) address with no credentials
        // or query, and a token without whitespace.
        var baseUrl = RommClient.NormalizeBaseUrl(url);
        var key = RommClient.NormalizeToken(apiKey);
        return !enabled || baseUrl == null || key == null
            ? null
            : new ReclaimerrSettings(baseUrl, key, Math.Clamp(keepDays, MinKeepDays, MaxKeepDays), keepAdminsOnly, allowDeleteRequests);
    }
}
