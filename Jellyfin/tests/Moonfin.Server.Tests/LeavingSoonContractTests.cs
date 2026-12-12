using System.Text.Json;
using Moonfin.Reclaimerr;
using Moonfin.Server.Api;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// Pins the JSON the clients read for Leaving Soon, since they parse these names by hand, and
/// the defaults of the settings behind it.
/// </summary>
public sealed class LeavingSoonContractTests
{
    private static readonly DateTime Date = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheAnswersSerializeWithTheNamesTheClientsRead()
    {
        var row = new LeavingSoonRowResponse
        {
            Items = [new { Id = "abc", Name = "Elf" }],
            Schedule = [new LeavingSoonScheduleEntry { ItemId = "abc", LeavingAt = Date, CanKeep = true }]
        };

        Assert.Equal(
            "{\"success\":true,\"items\":[{\"Id\":\"abc\",\"Name\":\"Elf\"}],\"schedule\":[{\"itemId\":\"abc\",\"leavingAt\":\"2026-12-20T00:00:00Z\",\"canKeep\":true}]}",
            JsonSerializer.Serialize(row));
        Assert.Equal("{\"success\":true,\"items\":[],\"schedule\":[]}", JsonSerializer.Serialize(new LeavingSoonRowResponse()));
        Assert.Equal(
            "{\"leaving\":false,\"leavingAt\":null,\"canKeep\":false,\"canRequestDelete\":false}",
            JsonSerializer.Serialize(new LeavingSoonItemResponse()));
        Assert.Equal(
            "{\"success\":true,\"keptUntil\":\"2026-12-20T00:00:00Z\",\"error\":null}",
            JsonSerializer.Serialize(new LeavingSoonActionResponse { Success = true, KeptUntil = Date }));
        Assert.Equal("{\"success\":true,\"error\":null}", JsonSerializer.Serialize(new LeavingSoonActionResponse { Success = true }));
        Assert.Equal("{\"success\":false,\"error\":\"Item not found\"}", JsonSerializer.Serialize(new LeavingSoonActionResponse { Error = "Item not found" }));
        Assert.Equal("Seen it", JsonSerializer.Deserialize<LeavingSoonRequestDeleteBody>("{\"reason\":\"Seen it\"}")!.Reason);
    }

    [Fact]
    public void ThePingFlagHasTheNameTheClientsRead()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new MoonfinPingResponse { LeavingSoonSupported = true }));

        Assert.True(doc.RootElement.GetProperty("leavingSoonSupported").GetBoolean());
    }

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
}
