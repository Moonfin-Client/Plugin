using System.Reflection;
using System.Text.Json;
using Emby.Plugins.Moonfin.Api;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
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
        LeavingSoonJsonShape.AssertShapes(answer => JsonSerializer.Serialize(answer, answer.GetType(), MoonfinJson.Options));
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
    public void RequestsAndTheDeleteAreOffAndTheDryRunIsOnUntilAnAdminSaysOtherwise()
    {
        var config = new PluginConfiguration();

        Assert.False(config.LeavingSoonRequestsEnabled);
        Assert.False(config.LeavingSoonDeleteEnabled);
        Assert.True(config.LeavingSoonDeleteDryRun);

        var settings = LeavingSoonRowService.DeleteSettings(config);
        Assert.Equal((false, false, true, 14), (settings.RequestsEnabled, settings.DeleteEnabled, settings.DryRun, settings.GraceDays));

        // Without a configuration it is as safe.
        var none = LeavingSoonRowService.DeleteSettings(null);
        Assert.Equal((false, false, true), (none.RequestsEnabled, none.DeleteEnabled, none.DryRun));

        config.LeavingSoonGraceDays = 30;
        Assert.Equal(30, LeavingSoonRowService.DeleteSettings(config).GraceDays);

        // Both only work while the row is on, as that is where users see a scheduled title's date.
        config.LeavingSoonRequestsEnabled = true;
        config.LeavingSoonDeleteEnabled = true;
        var rowOff = LeavingSoonRowService.DeleteSettings(config);
        Assert.Equal((false, false), (rowOff.RequestsEnabled, rowOff.DeleteEnabled));
        config.LeavingSoonEnabled = true;
        var rowOn = LeavingSoonRowService.DeleteSettings(config);
        Assert.Equal((true, true), (rowOn.RequestsEnabled, rowOn.DeleteEnabled));
    }

    [Fact]
    public void ADryRunSavedAsOffInTheConfigurationStaysOff()
    {
        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
        using var written = new StringWriter();
        serializer.Serialize(written, new PluginConfiguration { LeavingSoonDeleteDryRun = false, LeavingSoonDeleteEnabled = true });

        using var read = new StringReader(written.ToString());
        var config = (PluginConfiguration)serializer.Deserialize(read)!;

        Assert.False(config.LeavingSoonDeleteDryRun);
        Assert.True(config.LeavingSoonDeleteEnabled);

        // A configuration saved before the switch existed keeps the safe default.
        using var older = new StringReader("<PluginConfiguration><LeavingSoonEnabled>true</LeavingSoonEnabled></PluginConfiguration>");
        Assert.True(((PluginConfiguration)serializer.Deserialize(older)!).LeavingSoonDeleteDryRun);
    }

    [Fact]
    public void OnlyAMovieOrSeriesIsFoundAndDeletedThroughTheLibrary()
    {
        var movie = new Movie { InternalId = 11, Name = "Heat", ProductionYear = 1995, Path = "/media/Heat" };
        var series = new Series { InternalId = 12, Name = "Lost" };
        var episode = new Episode { InternalId = 13, Name = "Pilot" };
        var manager = DispatchProxy.Create<ILibraryManager, DeletingLibraryManager>();
        var fake = (DeletingLibraryManager)(object)manager;
        fake.Items.AddRange(new BaseItem[] { movie, series, episode });
        var adapter = new EmbyLeavingSoonLibrary(() => manager);

        Assert.Equal(new LeavingSoonLibraryItem("11", "Heat", 1995, "Movie", "/media/Heat"), adapter.Find("11"));
        Assert.Equal("Series", adapter.Find("12")!.Type);
        Assert.Null(adapter.Find("13"));
        Assert.Null(adapter.Find("99"));
        Assert.Null(adapter.Find("not-a-number"));
        Assert.Null(adapter.Find("0"));
        Assert.Empty(fake.Deleted);

        adapter.Delete("11");
        var only = Assert.Single(fake.Deleted);
        Assert.Same(movie, only.Item);
        Assert.True(only.WithFiles);

        Assert.Throws<InvalidOperationException>(() => adapter.Delete("13"));
        Assert.Throws<InvalidOperationException>(() => adapter.Delete("99"));
        Assert.Single(fake.Deleted);
    }

    /// <summary>Answers item lookups by number and records deletes, without deleting anything.</summary>
    public class DeletingLibraryManager : DispatchProxy
    {
        public List<BaseItem> Items { get; } = new();

        public List<(BaseItem Item, bool WithFiles)> Deleted { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetItemById" && args?[0] is long number)
            {
                return Items.FirstOrDefault(item => item.InternalId == number);
            }

            if (method?.Name == "DeleteItem" && args?[0] is BaseItem item && args[1] is DeleteOptions options)
            {
                Deleted.Add((item, options.DeleteFileLocation));
                return null;
            }

            throw new NotImplementedException(method?.Name);
        }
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
