using Moonfin.Server.Helpers;
using Xunit;

namespace Moonfin.Server.Tests;

public class QuickConnectPageTests
{
    [Theory]
    [InlineData("123456", "123456")]
    [InlineData("123 456", "123456")]
    [InlineData("12345", null)]
    [InlineData("1234567", null)]
    [InlineData("12a456", null)]
    [InlineData("<b>456", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlySixDigitsAreACode(string? code, string? expected) =>
        Assert.Equal(expected, QuickConnectPage.Normalize(code));

    [Fact]
    public void ThePageCarriesTheAppLinkAndTheWebAppAndEscapesTheServerName()
    {
        var page = QuickConnectPage.Page("Lake <side>", "abc123", "https://media.example.com/jellyfin", "123456", hasWebApp: true);

        Assert.Contains("moonfin://quickconnect?server=abc123&amp;code=123456&amp;address=https%3A%2F%2Fmedia.example.com%2Fjellyfin", page);
        Assert.Contains("href=\"https://media.example.com/jellyfin/Moonfin/Web/#/quick-connect?code=123456&amp;serverId=abc123&amp;address=https%3A%2F%2Fmedia.example.com%2Fjellyfin\"", page);
        Assert.Contains("123 456", page);
        Assert.Contains("Lake &lt;side&gt;", page);
        Assert.DoesNotContain("Lake <side>", page);
        Assert.DoesNotContain("{{", page);
    }

    [Fact]
    public void WithoutTheWebAppTheBrowserGoesToJellyfinsOwnPage()
    {
        var page = QuickConnectPage.Page(null, "abc123", "https://media.example.com", "123456", hasWebApp: false);

        Assert.Contains("href=\"https://media.example.com/web/#/quickconnect?code=123456\"", page);
        Assert.DoesNotContain("/Moonfin/Web/", page);
        Assert.Contains("this server", page);
    }
}
