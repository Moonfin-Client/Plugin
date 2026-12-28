using System.Reflection;
using MediaBrowser.Model.Querying;
using Jellyfin.Data.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Tasks;
using Moonfin.LiveTv;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

internal sealed class RecordingHostTestContext : IDisposable
{
    public Dictionary<Guid, BaseItem> Items { get; } = new();

    public InternalItemsQuery? LastQuery { get; private set; }

    public User User { get; } = new("viewer", "auth", "reset");

    /// <summary>The configured recording paths, which IRecordingsManager hands out without item ids.</summary>
    public List<string> RecordingLocations { get; } = new();

    /// <summary>Library folders by path, for FindByPath.</summary>
    public Dictionary<string, BaseItem> FoldersByPath { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ILiveTvManager LiveTv { get; }

    public ILibraryManager Library { get; }

    public JellyfinLiveTvRecordingHost Host { get; }

    public RecordingHostTestContext(Func<MethodInfo, object?[]?, object?>? liveTvHandler = null)
    {
        LiveTv = RecordingHostProxy.Create<ILiveTvManager>(liveTvHandler);
        Library = RecordingHostProxy.Create<ILibraryManager>((method, args) =>
        {
            if (method.Name == "GetItemById") return Items.GetValueOrDefault((Guid)args![0]!);
            if (method.Name == "FindByPath") return FoldersByPath.GetValueOrDefault((string)args![0]!);
            if (method.Name == "GetItemsResult")
            {
                LastQuery = (InternalItemsQuery)args![0]!;
                return new QueryResult<BaseItem> { Items = Items.Values.ToArray() };
            }
            throw new NotSupportedException(method.Name);
        });
        var users = RecordingHostProxy.Create<IUserManager>((method, _) =>
            method.Name == "GetUserById" ? User : throw new NotSupportedException(method.Name));
        var services = RecordingHostProxy.Create<IServiceProvider>((_, args) =>
            (Type)args![0]! == typeof(IUserManager) ? users : null);
        Host = new JellyfinLiveTvRecordingHost(
            LiveTv, RecordingHostProxy.Create<IRecordingsManager>(RecordingsHandler), Library,
            RecordingHostProxy.Create<ITaskManager>(), services, new NoOpLogger<JellyfinLiveTvRecordingHost>());
    }

    public void Dispose() => Host.Dispose();

    // As Jellyfin's RecordingsManager.GetRecordingFolders: one folder info per configured path,
    // with Locations and Name set and ItemId never set.
    private object? RecordingsHandler(MethodInfo method, object?[]? args) =>
        method.Name == "GetRecordingFolders"
            ? RecordingLocations.Select(l => new MediaBrowser.Model.Entities.VirtualFolderInfo { Locations = [l], Name = "Recordings" }).ToList()
            : throw new NotSupportedException(method.Name);
}

public class RecordingHostProxy : DispatchProxy
{
    private Func<MethodInfo, object?[]?, object?>? _handler;

    /// <summary>The handlers added to each event, by event name.</summary>
    public Dictionary<string, Delegate> EventHandlers { get; } = new();

    public static T Create<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = Create<T, RecordingHostProxy>();
        ((RecordingHostProxy)(object)proxy)._handler = handler;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name.StartsWith("add_", StringComparison.Ordinal))
        {
            EventHandlers[method.Name[4..]] = (Delegate)args![0]!;
        }

        if (method.Name.StartsWith("add_", StringComparison.Ordinal) || method.Name.StartsWith("remove_", StringComparison.Ordinal))
        {
            return null;
        }

        return _handler != null ? _handler(method, args) : throw new NotSupportedException(method.Name);
    }
}

public sealed class LiveTvRecordingHostTests : IDisposable
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledTimersRetainTheServicesManualFlag(bool isManual)
    {
        var service = RecordingHostProxy.Create<ILiveTvService>((method, _) => method.Name switch
        {
            "get_Name" => "Dvr",
            "GetTimersAsync" => Task.FromResult<IEnumerable<TimerInfo>>(new[]
            {
                new TimerInfo { Id = "raw-id", IsManual = isManual },
            }),
            _ => throw new NotSupportedException(method.Name),
        });
        using var context = new RecordingHostTestContext((method, _) => method.Name switch
        {
            "get_Services" => new[] { service },
            "GetTimers" => Task.FromResult(new QueryResult<MediaBrowser.Model.LiveTv.TimerInfoDto>
            {
                Items = new[]
                {
                    new MediaBrowser.Model.LiveTv.TimerInfoDto
                    {
                        Id = "api-id", ExternalId = "raw-id", ServiceName = "Dvr",
                        Status = MediaBrowser.Model.LiveTv.RecordingStatus.Cancelled,
                    },
                },
            }),
            _ => throw new NotSupportedException(method.Name),
        });
        Assert.Equal(isManual, (await context.Host.GetTimersAsync(CancellationToken.None)).Single().IsManual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AServiceThatFailsToListItsTimersLeavesTheManualFlagUnknown(bool timesOut)
    {
        Exception failure = timesOut ? new TaskCanceledException("timeout") : new InvalidOperationException("offline");
        var service = RecordingHostProxy.Create<ILiveTvService>((method, _) => method.Name switch
        {
            "get_Name" => "Dvr",
            "GetTimersAsync" => Task.FromException<IEnumerable<TimerInfo>>(failure),
            _ => throw new NotSupportedException(method.Name),
        });
        using var context = new RecordingHostTestContext((method, _) => method.Name switch
        {
            "get_Services" => new[] { service },
            "GetTimers" => Task.FromResult(new QueryResult<MediaBrowser.Model.LiveTv.TimerInfoDto>
            {
                Items = new[]
                {
                    new MediaBrowser.Model.LiveTv.TimerInfoDto
                    {
                        Id = "api-id", ExternalId = "raw-id", ServiceName = "Dvr",
                        Status = MediaBrowser.Model.LiveTv.RecordingStatus.Cancelled,
                    },
                },
            }),
            _ => throw new NotSupportedException(method.Name),
        });
        Assert.Null((await context.Host.GetTimersAsync(CancellationToken.None)).Single().IsManual);
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "moonfin-recording-host-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void MovieGuideQueriesAndProjectionRetainOnlyContentIdentity()
    {
        using var context = new RecordingHostTestContext();
        var movie = new LiveTvProgram
        {
            Id = Guid.NewGuid(),
            Name = "The Movie",
            Overview = "The plot.",
            IsMovie = true,
            ProductionYear = 1990,
            StartDate = DateTime.UtcNow.AddDays(1),
        };
        var channel = new LiveTvChannel { Id = Guid.NewGuid(), Name = "WXIXDT3", Number = "19.3" };
        context.Items.Add(channel.Id, channel);
        movie.ChannelId = channel.Id;
        movie.ProviderIds["Imdb"] = "tt123";
        movie.ProviderIds["ProgramEtag"] = "airing-specific-value";
        context.Items.Add(movie.Id, movie);
        var projected = context.Host.GetProgram(movie.Id.ToString("N"))!;
        Assert.True(projected.Key!.IsMovie);
        Assert.Equal(movie.Overview, projected.Overview);
        Assert.Equal(1990, projected.ProductionYear);
        Assert.Single(projected.ContentIds);
        var showing = SuggestedShowing.FromProgram(projected);
        Assert.Equal("19.3", showing.ChannelNumber);
        Assert.Equal("WXIXDT3", showing.ChannelName);
        Assert.Equal("tt123", projected.ContentIds["Imdb"]);
        Assert.Single(context.Host.FindAirings(projected.Key, DateTime.UtcNow));
        Assert.True(context.LastQuery!.IsMovie);
        Assert.Null(context.LastQuery.IndexNumber);
        Assert.Null(context.LastQuery.ParentIndexNumber);
        Assert.Equal(movie.Name, context.LastQuery.Name);
        context.Host.FindProgramsByName(movie.Name, DateTime.UtcNow);
        Assert.Null(context.LastQuery!.IsMovie);
        Assert.Null(context.LastQuery.IndexNumber);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LibraryVisibilityIsRequiredEvenWhenParentalRulesAllowTheItem(bool allowed)
    {
        using var context = new RecordingHostTestContext();
        var item = new AccessCheckedVideo { Id = Guid.NewGuid(), Allowed = allowed };
        context.Items.Add(item.Id, item);

        Assert.Equal(allowed, context.Host.IsVisibleTo(item.Id, context.User.Id));
    }

    [Fact]
    public void AGuideProgramAlsoRequiresAccessToItsChannel()
    {
        using var context = new RecordingHostTestContext();
        var channel = new AccessCheckedChannel { Id = Guid.NewGuid() };
        var program = new AccessCheckedProgram { Id = Guid.NewGuid(), ChannelId = channel.Id };
        context.Items.Add(channel.Id, channel);
        context.Items.Add(program.Id, program);

        Assert.False(context.Host.IsVisibleTo(program.Id, context.User.Id));
    }

    [Fact]
    public void TwoPlayableSiblingsRemainAmbiguous()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "show.mkv"), "data");
        File.WriteAllText(Path.Combine(_dir, "show.mp4"), "data");
        using var context = new RecordingHostTestContext();

        Assert.Equal(2, context.Host.FindRenamedSiblings(Path.Combine(_dir, "show.ts")).Count);
    }

    [Fact]
    public void MetadataAndSubtitlesBesideARemuxAreNotSiblings()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "show.mkv"), "video");
        File.WriteAllText(Path.Combine(_dir, "show.nfo"), "metadata");
        File.WriteAllText(Path.Combine(_dir, "show.srt"), "subtitles");
        using var context = new RecordingHostTestContext();

        Assert.Equal(new[] { Path.Combine(_dir, "show.mkv") }, context.Host.FindRenamedSiblings(Path.Combine(_dir, "show.ts")));
    }

    private sealed class AccessCheckedVideo : Video
    {
        public bool Allowed { get; init; }

        public override bool IsVisible(User user) => true;

        public override bool IsVisibleStandalone(User user) => Allowed;
    }

    private sealed class AccessCheckedChannel : LiveTvChannel
    {
        public override bool IsVisibleStandalone(User user) => false;
    }

    private sealed class AccessCheckedProgram : LiveTvProgram
    {
        public override bool IsVisibleStandalone(User user) => true;
    }

    // Final fix wave, fix round 1 (N1): the recording folders carry no item ids.

    [Fact]
    public void AnItemUnderARecordingLocationIsARecordingAndOneElsewhereIsNot()
    {
        using var context = new RecordingHostTestContext();
        context.RecordingLocations.Add("/config/data/livetv/recordings");
        context.RecordingLocations.Add("/media/recorded shows/");
        var folder = new Folder { Id = Guid.NewGuid(), Path = "/config/data/livetv/recordings" };
        context.FoldersByPath[folder.Path] = folder;
        var finished = AddVideo(context, "/config/data/livetv/recordings/Bonanza/Season 1/Bonanza S01E01.ts");
        var show = AddVideo(context, "/media/Recorded Shows/Bonanza/S01E02.ts");
        var movie = AddVideo(context, "/media/movies/Film (1990)/Film.mkv");
        var lookalike = AddVideo(context, "/config/data/livetv/recordings-old/a.ts");

        Assert.True(context.Host.IsLiveTvRecording(finished.Id, Guid.NewGuid()));
        Assert.True(context.Host.IsLiveTvRecording(show.Id, Guid.NewGuid()));
        Assert.False(context.Host.IsLiveTvRecording(movie.Id, Guid.NewGuid()));
        Assert.False(context.Host.IsLiveTvRecording(lookalike.Id, Guid.NewGuid()));
        Assert.False(context.Host.IsLiveTvRecording(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void WithNoRecordingFolderInTheLibraryAnItemElsewhereIsUnknown()
    {
        using var context = new RecordingHostTestContext();
        context.RecordingLocations.Add("/config/data/livetv/recordings");
        var recording = AddVideo(context, "/config/data/livetv/recordings/a.ts");
        var movie = AddVideo(context, "/media/movies/Film.mkv");

        Assert.True(context.Host.IsLiveTvRecording(recording.Id, Guid.NewGuid()));
        Assert.Null(context.Host.IsLiveTvRecording(movie.Id, Guid.NewGuid()));
    }

    [Theory]
    [InlineData(@"D:\Recordings\Show\a.ts", @"D:\Recordings", true)]
    [InlineData(@"D:\Recordings\Show\a.ts", @"d:\recordings\", true)]
    [InlineData("/rec/a.ts", "/rec/", true)]
    [InlineData("/rec", "/rec", false)]
    [InlineData("/recordings/a.ts", "/rec", false)]
    [InlineData("/rec/a.ts", "/", false)]
    public void IsUnderLocationNeedsAWholeFolderName(string path, string location, bool expected)
    {
        Assert.Equal(expected, JellyfinLiveTvRecordingHost.IsUnderLocation(path, location));
    }

    [Theory]
    [InlineData(ItemUpdateType.MetadataEdit, false)]
    [InlineData(ItemUpdateType.MetadataEdit | ItemUpdateType.ImageUpdate, false)]
    [InlineData(ItemUpdateType.MetadataImport | ItemUpdateType.MetadataDownload, true)]
    public void OnlyAnUpdateWithoutAnEditIsAServerRefresh(ItemUpdateType reason, bool expected)
    {
        using var context = new RecordingHostTestContext();
        var video = AddVideo(context, "/rec/a.ts");
        LibraryItem? raised = null;
        context.Host.ItemUpdated += (_, item) => raised = item;

        ((RecordingHostProxy)(object)context.Library).EventHandlers["ItemUpdated"]
            .DynamicInvoke(context.Library, new ItemChangeEventArgs { Item = video, UpdateReason = reason });

        Assert.Equal(expected, raised?.RefreshedByServer);
    }

    private static Video AddVideo(RecordingHostTestContext context, string path)
    {
        var video = new Video { Id = Guid.NewGuid(), Path = path };
        context.Items.Add(video.Id, video);
        return video;
    }
}
