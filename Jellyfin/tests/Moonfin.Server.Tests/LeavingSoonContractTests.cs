using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Moonfin.LeavingSoon;
using Moonfin.LeavingSoon.Tests;
using Moonfin.Server.Api;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// What is Jellyfin's own about Leaving Soon: the JSON its API writes, the ping flag, the
/// settings' defaults, how a route id is read, and that the visibility filter never asks the
/// library for no ids at all.
/// </summary>
public sealed class LeavingSoonContractTests
{
    private static readonly JsonSerializerOptions ApiOptions = JellyfinApiOptions();

    [Fact]
    public void TheScheduleNamesAnItemExactlyAsItsCardDoes()
    {
        var id = new Guid("aaaaaaaa-0000-0000-0000-000000000001");

        // The card mapper writes the item's GUID as Id, so this is what the card carries.
        using var card = JsonDocument.Parse(JsonSerializer.Serialize(new { Id = id }, ApiOptions));

        Assert.Equal(card.RootElement.EnumerateObject().Single().Value.GetString(), LeavingSoonService.ClientIdOf(id));
    }

    [Fact]
    public void TheAnswersMatchTheJsonEmbyWrites()
    {
        Assert.Equal(LeavingSoonJsonShape.EmptyRow, JsonSerializer.Serialize(new LeavingSoonRowResponse(), ApiOptions));
        Assert.Equal(LeavingSoonJsonShape.Row, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleRow(), ApiOptions));
        Assert.Equal(LeavingSoonJsonShape.NotLeaving, JsonSerializer.Serialize(new LeavingSoonItemResponse(), ApiOptions));
        Assert.Equal(LeavingSoonJsonShape.Leaving, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleItem(), ApiOptions));
        Assert.Equal(LeavingSoonJsonShape.Kept, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleKept(), ApiOptions));
        Assert.Equal(LeavingSoonJsonShape.Refused, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleRefused(), ApiOptions));
        LeavingSoonJsonShape.AssertShapes(answer => JsonSerializer.Serialize(answer, answer.GetType(), ApiOptions));
    }

    [Fact]
    public void ThePingFlagHasTheNameTheClientsRead()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new MoonfinPingResponse { LeavingSoonSupported = true }));

        Assert.True(doc.RootElement.GetProperty("leavingSoonSupported").GetBoolean());
    }

    [Fact]
    public void ThePingFlagForRequestsHasTheNameTheClientsRead()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new MoonfinPingResponse { LeavingSoonRequestsSupported = true }));

        Assert.True(doc.RootElement.GetProperty("leavingSoonRequestsSupported").GetBoolean());
    }

    [Fact]
    public void RequestsAndTheDeleteAreOffAndTheDryRunIsOnUntilAnAdminSaysOtherwise()
    {
        var config = new PluginConfiguration();

        Assert.False(config.LeavingSoonRequestsEnabled);
        Assert.False(config.LeavingSoonDeleteEnabled);
        Assert.True(config.LeavingSoonDeleteDryRun);

        var settings = LeavingSoonService.DeleteSettings(config);
        Assert.Equal((false, false, true, 14), (settings.RequestsEnabled, settings.DeleteEnabled, settings.DryRun, settings.GraceDays));

        // Without a configuration it is as safe.
        var none = LeavingSoonService.DeleteSettings(null);
        Assert.Equal((false, false, true), (none.RequestsEnabled, none.DeleteEnabled, none.DryRun));

        config.LeavingSoonGraceDays = 30;
        Assert.Equal(30, LeavingSoonService.DeleteSettings(config).GraceDays);

        // Both only work while the row is on, as that is where users see a scheduled title's date.
        config.LeavingSoonRequestsEnabled = true;
        config.LeavingSoonDeleteEnabled = true;
        var rowOff = LeavingSoonService.DeleteSettings(config);
        Assert.Equal((false, false), (rowOff.RequestsEnabled, rowOff.DeleteEnabled));
        config.LeavingSoonEnabled = true;
        var rowOn = LeavingSoonService.DeleteSettings(config);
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
        var movie = new Movie { Id = new Guid("aaaaaaaa-0000-0000-0000-000000000001"), Name = "Heat", ProductionYear = 1995, Path = "/media/Heat" };
        var series = new Series { Id = new Guid("aaaaaaaa-0000-0000-0000-000000000002"), Name = "Lost" };
        var episode = new Episode { Id = new Guid("aaaaaaaa-0000-0000-0000-000000000003"), Name = "Pilot" };
        var items = new[] { (BaseItem)movie, series, episode }.ToDictionary(item => item.Id);
        var deleted = new List<(BaseItem Item, bool WithFiles)>();
        var library = new FakeLibraryManager
        {
            ItemByIdHandler = id => items.TryGetValue(id, out var item) ? item : null,
            DeleteItemHandler = (item, options) => deleted.Add((item, options.DeleteFileLocation))
        };
        var adapter = new JellyfinLeavingSoonLibrary(library);

        Assert.Equal(new LeavingSoonLibraryItem("aaaaaaaa000000000000000000000001", "Heat", 1995, "Movie", "/media/Heat"), adapter.Find("aaaaaaaa000000000000000000000001"));
        Assert.Equal("Series", adapter.Find("aaaaaaaa000000000000000000000002")!.Type);
        Assert.Null(adapter.Find("aaaaaaaa000000000000000000000003"));
        Assert.Null(adapter.Find("aaaaaaaa000000000000000000000009"));
        Assert.Null(adapter.Find("not-a-guid"));
        Assert.Null(adapter.Find("00000000000000000000000000000000"));
        Assert.Empty(deleted);

        adapter.Delete("aaaaaaaa000000000000000000000001");
        var only = Assert.Single(deleted);
        Assert.Same(movie, only.Item);
        Assert.True(only.WithFiles);

        Assert.Throws<InvalidOperationException>(() => adapter.Delete("aaaaaaaa000000000000000000000003"));
        Assert.Throws<InvalidOperationException>(() => adapter.Delete("aaaaaaaa000000000000000000000009"));
        Assert.Single(deleted);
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
        Assert.Null(LeavingSoonService.Settings(config));

        config.LeavingSoonEnabled = true;
        config.LeavingSoonLibraryIds = new List<string> { "AAAAAAAA-0000-0000-0000-000000000001", "not-a-library", "00000000000000000000000000000000" };
        var settings = LeavingSoonService.Settings(config)!;
        Assert.Equal(new[] { "aaaaaaaa000000000000000000000001" }, settings.LibraryIds!.ToArray());

        // A pick that names no library covers nothing, rather than every library.
        config.LeavingSoonLibraryIds = new List<string> { "not-a-library" };
        Assert.False(LeavingSoonService.Settings(config)!.Covers(new[] { "aaaaaaaa000000000000000000000001" }));
    }

    [Theory]
    [InlineData("aaaaaaaa-0000-0000-0000-000000000001", "aaaaaaaa000000000000000000000001")]
    [InlineData("AAAAAAAA000000000000000000000001", "aaaaaaaa000000000000000000000001")]
    [InlineData("00000000000000000000000000000000", null)]
    [InlineData("4711", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ARouteIdBecomesTheItemKey(string? sent, string? key)
    {
        Assert.Equal(key, LeavingSoonService.ItemKey(sent));
    }

    [Fact]
    public void TheVisibilityFilterNeverAsksForNoIdsAndFailsClosedForAUserItCannotUse()
    {
        var queries = 0;
        var library = new FakeLibraryManager
        {
            ItemsResultHandler = _ =>
            {
                queries++;
                return new List<BaseItem>();
            }
        };
        var service = Service(library);

        // Nothing usable to ask for would otherwise be a query for the whole library.
        Assert.Empty(service.Visible(new[] { "not-a-guid", "00000000000000000000000000000000" }, new object(), Guid.NewGuid()));
        Assert.Empty(service.Visible(Array.Empty<string>(), new object(), Guid.NewGuid()));

        // A user the query won't take sees nothing rather than everything.
        Assert.Empty(service.Visible(new[] { "aaaaaaaa000000000000000000000001" }, new object(), Guid.NewGuid()));
        Assert.Equal(0, queries);
    }

    // Only the library manager is reached on the paths these tests take.
    private static LeavingSoonService Service(FakeLibraryManager library) => new LeavingSoonService(
        library,
        null!,
        new EmptyServiceProvider(),
        null!,
        null!,
        new NoOpLogger<LeavingSoonService>());

    /// <summary>
    /// The options Jellyfin's API writes with. They are read by reflection so the tests still
    /// build if Jellyfin.Extensions stops reaching this project; the stand-in matches what they
    /// do to these answers: names as written, nulls left out, GUIDs without dashes.
    /// </summary>
    private static JsonSerializerOptions JellyfinApiOptions()
    {
        var defaults = Type.GetType("Jellyfin.Extensions.Json.JsonDefaults, Jellyfin.Extensions");
        var options = defaults?.GetProperty("Options", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? defaults?.GetField("Options", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        return options as JsonSerializerOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = null,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new GuidWithoutDashes() }
        };
    }

    private sealed class GuidWithoutDashes : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetGuid();

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString("N"));
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
