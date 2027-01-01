using System.Net;
using System.Text;
using Moonfin.WatchParty;

namespace Moonfin.Server.Helpers;

/// <summary>
/// The anonymous page a TV's Quick Connect QR code opens: it hands the code to the Moonfin app or
/// the web app, where a signed-in user confirms it. It never checks or approves the code itself.
/// </summary>
public static class QuickConnectPage
{
    private static readonly Lazy<string> Template = new(() =>
    {
        using var stream = typeof(QuickConnectPage).Assembly.GetManifestResourceStream("Moonfin.Server.Web.quickconnect.html");
        if (stream == null)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    /// <summary>The code's digits, or null when it can't be a Quick Connect code (Jellyfin's have six).</summary>
    public static string? Normalize(string? code)
    {
        var trimmed = code?.Replace(" ", string.Empty, StringComparison.Ordinal);
        return trimmed is { Length: 6 } && trimmed.All(char.IsAsciiDigit) ? trimmed : null;
    }

    public static string DeepLink(string serverId, string code, string publicBase) =>
        "moonfin://quickconnect?server=" + Uri.EscapeDataString(serverId)
        + "&code=" + code
        + "&address=" + Uri.EscapeDataString(publicBase);

    /// <summary>
    /// The page for an already normalized code. Without the Moonfin web app on this server, the
    /// browser goes on to Jellyfin's own Quick Connect page.
    /// </summary>
    public static string Page(string? serverName, string serverId, string publicBase, string code, bool hasWebApp)
    {
        // The web app may be signed in to another server, so it gets this one's id and address too.
        var web = hasWebApp
            ? publicBase + "/Moonfin/Web/#/quick-connect?code=" + code
                + "&serverId=" + Uri.EscapeDataString(serverId)
                + "&address=" + Uri.EscapeDataString(publicBase)
            : publicBase + "/web/#/quickconnect?code=" + code;
        var host = Uri.TryCreate(publicBase, UriKind.Absolute, out var uri) ? uri.Authority : publicBase;
        return Template.Value
            .Replace("{{host}}", WebUtility.HtmlEncode(host), StringComparison.Ordinal)
            .Replace("{{shown}}", WatchPartyInvite.Display(code), StringComparison.Ordinal)
            .Replace("{{link}}", WebUtility.HtmlEncode(DeepLink(serverId, code, publicBase)), StringComparison.Ordinal)
            .Replace("{{web}}", WebUtility.HtmlEncode(web), StringComparison.Ordinal)
            .Replace("{{name}}", WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(serverName) ? "this server" : serverName), StringComparison.Ordinal);
    }
}
