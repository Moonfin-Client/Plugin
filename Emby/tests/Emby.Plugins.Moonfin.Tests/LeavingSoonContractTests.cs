using System.Text;
using Emby.Plugins.Moonfin.Api;
using Emby.Plugins.Moonfin.Services;
using Moonfin.Reclaimerr;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// What is Emby's own about Leaving Soon: the defaults of its settings, how an app's item id is
/// read and how a delete request's body is read. The answers themselves are shared and tested
/// with the Reclaimerr code.
/// </summary>
public sealed class LeavingSoonContractTests
{
    [Fact]
    public void TheConnectorAndDeleteRequestsAreOffUntilAnAdminSetsThemUp()
    {
        var config = new PluginConfiguration();

        Assert.False(config.ReclaimerrEnabled);
        Assert.Null(config.ReclaimerrUrl);
        Assert.Null(config.ReclaimerrApiKey);
        Assert.Equal(30, config.ReclaimerrKeepDays);
        Assert.False(config.ReclaimerrKeepAdminsOnly);
        Assert.False(config.ReclaimerrAllowDeleteRequests);
    }

    [Theory]
    [InlineData("4711", "4711")]
    [InlineData("007", "7")]
    [InlineData("0", null)]
    [InlineData("-4", null)]
    [InlineData("1e3", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("aaaaaaaa-0000-0000-0000-000000000001", "88")]
    [InlineData("aaaaaaaa000000000000000000000001", "88")]
    [InlineData("aaaaaaaa000000000000000000000002", null)]
    [InlineData("00000000000000000000000000000000", null)]
    public void AnAppsIdBecomesTheItemNumber(string? sent, string? number)
    {
        // The GUID of item 88 says nothing about the 88.
        var known = new Guid("aaaaaaaa-0000-0000-0000-000000000001");

        Assert.Equal(number, LeavingSoonRowService.ItemKey(sent, guid => guid == known ? 88 : null));
    }

    [Theory]
    [InlineData("", true, null)]
    [InlineData("{}", true, null)]
    [InlineData("{\"reason\":\"Seen it\"}", true, "Seen it")]
    [InlineData("{\"reason\":", false, null)]
    [InlineData("[]", false, null)]
    public void ADeleteRequestBodyMayBeEmptyButNotBroken(string body, bool valid, string? reason)
    {
        Assert.Equal(valid, LeavingSoonService.TryReadReason(Encoding.UTF8.GetBytes(body), out var read));
        Assert.Equal(reason, read);
    }

    [Fact]
    public async Task ADeleteRequestBodyIsReadUpToItsCapAndNotBeyond()
    {
        var atCap = new MemoryStream(new byte[LeavingSoonRequestDeleteBody.MaxBodyBytes]);
        var overCap = new MemoryStream(new byte[LeavingSoonRequestDeleteBody.MaxBodyBytes + 1]);

        Assert.Equal(LeavingSoonRequestDeleteBody.MaxBodyBytes, (await LeavingSoonService.ReadCappedAsync(atCap))!.Length);
        Assert.Null(await LeavingSoonService.ReadCappedAsync(overCap));
        Assert.Empty((await LeavingSoonService.ReadCappedAsync(null))!);
    }
}
