using System.Reflection;
using System.Text.Json;
using Emby.Plugins.Moonfin.Api;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Querying;
using Moonfin.LeavingSoon;
using Moonfin.LeavingSoon.Tests;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// What is Emby's own about Leaving Soon: the JSON MoonfinJson writes, which has to match
/// Jellyfin's to the character, the settings' defaults, how an app's id is read, and that the
/// visibility filter never asks the library for no ids at all.
/// </summary>
public sealed class LeavingSoonContractTests
{
    [Fact]
    public void TheAnswersMatchTheJsonJellyfinWrites()
    {
        Assert.Equal(LeavingSoonJsonShape.EmptyRow, JsonSerializer.Serialize(new LeavingSoonRowResponse(), MoonfinJson.Options));
        Assert.Equal(LeavingSoonJsonShape.Row, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleRow(), MoonfinJson.Options));
        Assert.Equal(LeavingSoonJsonShape.NotLeaving, JsonSerializer.Serialize(new LeavingSoonItemResponse(), MoonfinJson.Options));
        Assert.Equal(LeavingSoonJsonShape.Leaving, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleItem(), MoonfinJson.Options));
        Assert.Equal(LeavingSoonJsonShape.Kept, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleKept(), MoonfinJson.Options));
        Assert.Equal(LeavingSoonJsonShape.Refused, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleRefused(), MoonfinJson.Options));
    }

    [Fact]
    public void TheScheduleNamesAnItemExactlyAsItsCardDoes()
    {
        var id = new Guid("aaaaaaaa-0000-0000-0000-000000000001");

        // MapItemToDto writes the item's GUID as Id, so this is what the card carries.
        using var card = JsonDocument.Parse(JsonSerializer.Serialize(new { Id = id }, MoonfinJson.Options));

        Assert.Equal(card.RootElement.GetProperty("Id").GetString(), LeavingSoonRowService.ClientIdOf(id));
    }

    [Fact]
    public void LeavingSoonIsOffUntilAnAdminTurnsItOn()
    {
        var config = new PluginConfiguration();

        Assert.False(config.LeavingSoonEnabled);
        Assert.Equal(90, config.LeavingSoonInactiveDays);
        Assert.Equal(14, config.LeavingSoonGraceDays);
        Assert.False(config.LeavingSoonKeepAdminsOnly);
        Assert.Empty(config.LeavingSoonLibraryIds);
        Assert.Null(LeavingSoonRowService.Settings(config));

        config.LeavingSoonEnabled = true;
        config.LeavingSoonLibraryIds = new List<string> { "12", "007", "not-a-library" };
        Assert.Equal(new[] { "12", "7" }, LeavingSoonRowService.Settings(config)!.LibraryIds!.OrderBy(id => id, StringComparer.Ordinal).ToArray());

        // A pick that names no library covers nothing, rather than every library.
        config.LeavingSoonLibraryIds = new List<string> { "not-a-library" };
        Assert.False(LeavingSoonRowService.Settings(config)!.Covers(new[] { "12" }));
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

    [Fact]
    public void TheVisibilityFilterNeverAsksForNoIds()
    {
        var queries = 0;
        var library = DispatchProxy.Create<ILibraryManager, LibraryProxy>();
        ((LibraryProxy)(object)library).OnQuery = () => queries++;
        var service = new LeavingSoonRowService(Path.GetTempPath(), null!, NoOpLogger.Create());
        var user = new User { Id = Guid.NewGuid(), Name = "sam" };

        // Nothing usable to ask for would otherwise be a query for the whole library.
        Assert.Empty(service.Visible(new[] { "abc", "0", "-1" }, user, library));
        Assert.Empty(service.Visible(Array.Empty<string>(), user, library));
        Assert.Empty(service.Visible(new[] { "12" }, user, libraryManager: null));
        Assert.Equal(0, queries);
    }

    public class LibraryProxy : DispatchProxy
    {
        public Action OnQuery { get; set; } = () => { };

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetItemsResult")
            {
                OnQuery();
                return new QueryResult<BaseItem> { Items = Array.Empty<BaseItem>() };
            }

            throw new NotImplementedException(method?.Name);
        }
    }

    private class NoOpLogger : DispatchProxy
    {
        public static ILogger Create() => Create<ILogger, NoOpLogger>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }
}
