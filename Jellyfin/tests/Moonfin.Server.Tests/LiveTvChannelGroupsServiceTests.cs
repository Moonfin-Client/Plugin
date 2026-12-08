using System.Text.Json;
using Jellyfin.Data.Entities;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Moonfin.LiveTv;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

public class LiveTvChannelGroupsServiceTests : IDisposable
{
    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory();
    private readonly Guid _viewer = Guid.NewGuid();
    private readonly LiveTvChannel _m3u = Channel("m3u_news"), _native = Channel("xtream_42");
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<List<ChannelInfo>> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DateTime _start = DateTime.UtcNow.AddHours(-1);
    private readonly TaskResult _import = new() { Status = TaskCompletionStatus.Completed };
    private int _calls;
    private bool _tunerReady;

    public void Dispose() { _pending.TrySetResult([]); _cache.Delete(true); }
    private static LiveTvChannel Channel(string id) => new() { Id = Guid.NewGuid(), ExternalId = id, ServiceName = "Emby" };
    private static List<ChannelInfo> Stations(string group) => [new() { Id = "xtream_42", TunerHostId = "native", ChannelGroup = group }];
    private static TunerHostInfo Playlist(string hostId, string domain) =>
        new() { Id = hostId, Type = "m3u", Url = $"https://{domain}/channels.m3u" };
    private static TunerHostInfo[] SeparatePlaylists() => [Playlist("first", "news.example"), Playlist("second", "other.example")];

    private static void AssertComplete(ChannelGroupResult result, params (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.False(result.Partial);
        AssertGroups(result, expected);
    }

    private static void AssertPartial(ChannelGroupResult result, LiveTvChannel unresolved, params (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.True(result.Partial);
        Assert.Equal(unresolved.Id.ToString("N"), Assert.Single(result.UnresolvedChannelIds!));
        AssertGroups(result, expected);
    }

    private static void AssertGroups(ChannelGroupResult result, (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.Equal(expected.Length, result.Groups.Count);
        foreach (var (channel, group) in expected)
            Assert.Equal(group, Assert.Single(result.Groups[channel.Id.ToString("N")]));
    }

    private static JsonElement AssertUnresolvedChannelDto(ChannelGroupResult result, LiveTvChannel expected)
    {
        var id = expected.Id.ToString("N");
        var row = JsonSerializer.SerializeToElement(Assert.Single(result.Channels));
        Assert.Equal(id, row.GetProperty("Id").GetString());
        Assert.Equal(id, Assert.Single(result.UnresolvedChannelIds!));
        return row;
    }

    private void WriteCache(string group, int minute) => WriteCache(group, _start.AddMinutes(minute));
    private void WriteCache(string group, DateTime writtenAt) => WriteHostCache("first", _m3u, group, writtenAt);
    private void WriteHostCache(string hostId, LiveTvChannel channel, string group, DateTime writtenAt)
    {
        var path = Path.Combine(_cache.FullName, hostId + "_channels");
        var rows = new[] { new { Id = channel.ExternalId, ChannelGroup = group } };
        File.WriteAllText(path, JsonSerializer.Serialize(rows));
        File.SetLastWriteTimeUtc(path, writtenAt);
    }

    private LiveTvChannelGroupsService Service(Func<Guid, BaseItem[]> channels, bool hasImport = true, Action? onBuildDtos = null,
        Func<BaseItem, bool>? includeInDtos = null, TunerHostInfo[]? configuredTuners = null, Action? onReadM3u = null)
    {
        _import.StartTimeUtc = _start;
        _import.EndTimeUtc = _start.AddMinutes(5);
        WriteCache("News", 1);
        LiveTvOptions ReadConfiguration()
        {
            onReadM3u?.Invoke();
            return new() { TunerHosts = configuredTuners ?? [new() { Id = "first", Type = "m3u" }, new() { Id = "native", Type = "xtream-library" }] };
        }
        var task = RecordingHostProxy.Create<IScheduledTask>((_, _) => "RefreshGuide");
        var worker = RecordingHostProxy.Create<IScheduledTaskWorker>((m, _) => m.Name switch {
            "get_ScheduledTask" => task, "get_State" => TaskState.Idle,
            "get_LastExecutionResult" => _import,
            _ => throw new NotSupportedException(m.Name)
        });
        var tuner = RecordingHostProxy.Create<ITunerHost>((m, _) => {
            if (m.Name == "get_Type") return "xtream-library";
            Assert.Equal("GetChannels", m.Name);
            Interlocked.Increment(ref _calls);
            var response = _tunerReady ? Task.FromResult(Stations("New")) : _pending.Task;
            _started.TrySetResult();
            return response;
        });
        return new(
            RecordingHostProxy.Create<ILiveTvManager>((_, args) => new QueryResult<BaseItem> { Items = channels(((LiveTvChannelQuery)args![0]!).UserId) }),
            RecordingHostProxy.Create<ITunerHostManager>((_, _) => new[] { tuner }),
            RecordingHostProxy.Create<IServerConfigurationManager>((m, _) => m.Name switch {
                "get_ApplicationPaths" => RecordingHostProxy.Create<IServerApplicationPaths>((_, _) => _cache.FullName),
                "GetConfiguration" => ReadConfiguration(),
                _ => throw new NotSupportedException(m.Name)
            }),
            RecordingHostProxy.Create<IUserManager>((_, _) => new User("viewer", "auth", "reset")),
            RecordingHostProxy.Create<ITaskManager>((method, _) => method.Name == "get_ScheduledTasks"
                ? hasImport ? new[] { worker } : Array.Empty<IScheduledTaskWorker>()
                : null, dispatchEvents: true),
            new NoOpLogger<LiveTvChannelGroupsService>(), RecordingHostProxy.Create<IHostApplicationLifetime>((_, _) => CancellationToken.None),
            RecordingHostProxy.Create<IDtoService>((_, args) =>
            {
                onBuildDtos?.Invoke();
                return ((IReadOnlyList<BaseItem>)args![0]!)
                    .Where(item => includeInDtos?.Invoke(item) ?? true)
                    .Select(item => new BaseItemDto { Id = item.Id, Name = item.ExternalId }).ToArray();
            }));
    }

    [Fact]
    public async Task GuideMetadataUsesOnlyTheReturnedChannels()
    {
        var hidden = Channel("m3u_missing");
        using var service = Service(_ => [_m3u, hidden], includeInDtos: item => item.Id == _m3u.Id);

        var result = await service.GetAsync(_viewer, default);
        var response = JsonSerializer.SerializeToElement(result);

        Assert.False(result.Partial);
        Assert.True(result.Supported);
        Assert.False(response.TryGetProperty("programmeCategories", out _));
        var row = Assert.Single(response.GetProperty("channels").EnumerateArray());
        Assert.Equal(_m3u.Id.ToString("N"), row.GetProperty("Id").GetString());
        Assert.Equal("News", Assert.Single(result.Groups[_m3u.Id.ToString("N")]));
    }

    [Fact]
    public async Task LargeM3uLineupReturnsAllGroups()
    {
        const int channelCount = 100_000;
        const int groupCount = 300;
        var channels = Enumerable.Range(0, channelCount).Select(i => Channel($"m3u_{i}")).ToArray();
        using var service = Service(_ => channels);
        var cachePath = Path.Combine(_cache.FullName, "first_channels");
        await using (var cache = File.Create(cachePath))
        {
            await JsonSerializer.SerializeAsync(cache, channels.Select((channel, index) => new
            {
                Id = channel.ExternalId,
                ChannelGroup = $"Group {index % groupCount}"
            }));
        }
        File.SetLastWriteTimeUtc(cachePath, _start.AddMinutes(1));

        var result = await service.GetAsync(_viewer, default);

        Assert.False(result.Partial);
        Assert.Equal(channelCount, result.Channels.Length);
        Assert.Equal(channelCount, result.Groups.Count);
        Assert.Equal(groupCount, result.Groups.Values.SelectMany(groups => groups).Distinct().Count());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task RefreshWhileBuildingDtosDiscardsSupersededLineups(int refreshes)
    {
        var intermediate = Channel("xtream_99");
        var final = Channel("xtream_100");
        BaseItem[] visible = [_m3u];
        var dtoPasses = 0;
        using var service = Service(_ => visible, onBuildDtos: () =>
        {
            if (++dtoPasses > refreshes) return;
            visible = dtoPasses == 1 ? [intermediate] : [final];
            _import.EndTimeUtc = _start.AddMinutes(5 * (dtoPasses + 1));
        });

        var result = await service.GetAsync(_viewer, default);

        Assert.True(result.Partial);
        Assert.Equal(Math.Min(refreshes + 1, 3), dtoPasses);
        if (refreshes == 3)
        {
            Assert.Empty(result.Channels);
            Assert.False(result.Supported);
            return;
        }
        var channel = AssertUnresolvedChannelDto(result, refreshes == 1 ? intermediate : final);
        Assert.Empty(channel.GetProperty("groups").EnumerateArray());
    }

    [Fact]
    public async Task RefreshDoesNotOfferPreviousGroupsForAKnownConflict()
    {
        var missing = Channel("m3u_missing");
        var refresh = false;
        using var service = Service(_ => [_m3u, missing], configuredTuners: SeparatePlaylists(), onBuildDtos: () =>
        {
            if (!refresh) return;
            refresh = false;
            _import.EndTimeUtc = _start.AddMinutes(6);
        });
        WriteHostCache("second", _m3u, "Sports", _start.AddMinutes(1));
        AssertPartial(await service.GetAsync(_viewer, default), missing);

        refresh = true;
        var result = await service.GetAsync(_viewer, default);

        AssertPartial(result, missing);
        Assert.Equal(2, result.Channels.Length);
    }

    [Fact]
    public async Task APartialLineupRetainsVerifiedGroupsAndRetriesUnresolvedStations()
    {
        var other = Channel("m3u_other");
        using var service = Service(_ => [_m3u, other], configuredTuners: SeparatePlaylists());
        AssertPartial(await service.GetAsync(_viewer, default), other, (_m3u, "News"));

        WriteCache("Sports", 6);
        AssertPartial(await service.GetAsync(_viewer, default), other, (_m3u, "News"));

        WriteHostCache("second", other, "Movies", _start.AddMinutes(1));
        AssertComplete(await service.GetAsync(_viewer, default), (_m3u, "News"), (other, "Movies"));

        _import.StartTimeUtc = _import.EndTimeUtc;
        _import.EndTimeUtc = _start.AddMinutes(10);
        AssertPartial(await service.GetAsync(_viewer, default), other, (_m3u, "Sports"));
    }

    [Fact]
    public async Task StalledM3uReadTimesOutForViewersAndWarmsTheCache()
    {
        var limit = TimeSpan.FromSeconds(10);
        var m3uStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseM3u = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        _tunerReady = true;
        using var service = Service(_ => [_m3u, _native], onReadM3u: () =>
        {
            Interlocked.Increment(ref reads);
            m3uStarted.TrySetResult();
            releaseM3u.Task.WaitAsync(limit).GetAwaiter().GetResult();
        });
        try
        {
            var first = service.GetAsync(_viewer, default);
            await m3uStarted.Task.WaitAsync(limit);
            var second = service.GetAsync(_viewer, default);

            foreach (var result in await Task.WhenAll(first, second).WaitAsync(limit))
                AssertPartial(result, _m3u, (_native, "New"));
            Assert.Equal(1, reads);
        }
        finally
        {
            releaseM3u.TrySetResult();
        }

        AssertComplete(await service.GetAsync(_viewer, default).WaitAsync(limit), (_m3u, "News"), (_native, "New"));
        AssertComplete(await service.GetAsync(_viewer, default).WaitAsync(limit), (_m3u, "News"), (_native, "New"));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task StalledTunerDoesNotStackRequestsAndCanBeRetriedAfterItFinishes()
    {
        using var service = Service(id => id == _viewer ? [_m3u, _native] : [_m3u], hasImport: false);
        var limit = TimeSpan.FromSeconds(10);
        var first = service.GetAsync(_viewer, default);
        await _started.Task.WaitAsync(limit);
        var second = service.GetAsync(_viewer, default);
        var m3u = _m3u.Id.ToString("N");
        var native = _native.Id.ToString("N");
        Assert.Equal("News", Assert.Single((await service.GetAsync(Guid.NewGuid(), default).WaitAsync(limit)).Groups[m3u]));
        foreach (var result in await Task.WhenAll(first, second).WaitAsync(limit))
            AssertPartial(result, _native, (_m3u, "News"));
        Assert.Equal(1, _calls);
        _tunerReady = true;
        _pending.SetResult(Stations("Old"));
        var recovered = await service.GetAsync(_viewer, default).WaitAsync(limit);
        Assert.Equal(2, _calls);
        Assert.False(recovered.Partial);
        Assert.Equal("New", Assert.Single(recovered.Groups[native]));
    }
}
