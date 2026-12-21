using System.Security.Claims;
using System.Text.Json;
using Jellyfin.Data.Entities;
using Jellyfin.Data.Events;
using MediaBrowser.Common.Extensions;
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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moonfin.LiveTv;
using Moonfin.Server.Api;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

public class LiveTvChannelGroupsServiceTests : IAsyncLifetime
{
    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory();
    private readonly Guid _viewer = Guid.NewGuid();
    private readonly LiveTvChannel _m3u = Channel("m3u_news"), _native = Channel("xtream_42");
    private TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<List<ChannelInfo>> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DateTime _start = DateTime.UtcNow.AddHours(-1);
    private TaskResult _import = new() { Status = TaskCompletionStatus.Completed };
    private TaskState _importState = TaskState.Idle;
    private bool _guideTaskRegistered = true;
    private int _calls;
    private bool _tunerReady;
    private bool _lastXtreamReadUsedCache;
    private List<ChannelInfo>? _readyXtreamChannels;
    private ITaskManager? _tasks;
    private IScheduledTaskWorker? _refreshTask;
    private event EventHandler<TaskCompletionEventArgs>? _taskCompleted;
    private event EventHandler<GenericEventArgs<IScheduledTaskWorker>>? _taskExecuting;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        _pending.TrySetResult([]);
        _cache.Delete(true);
        return Task.CompletedTask;
    }

    private static LiveTvChannel Channel(string id) => new() { Id = Guid.NewGuid(), Name = id, ExternalId = id, ServiceName = "Emby" };
    private static ChannelInfo XtreamStation(string id, string? group = null, string hostId = "native") =>
        new() { Id = id, TunerHostId = hostId, ChannelGroup = group };
    private static List<ChannelInfo> Stations(string group) => [XtreamStation("xtream_42", group)];
    private static TunerHostInfo Playlist(string hostId, string domain) =>
        new() { Id = hostId, Type = "m3u", Url = $"https://{domain}/channels.m3u" };
    private static TunerHostInfo[] SeparatePlaylists() => [Playlist("first", "news.example"), Playlist("second", "other.example")];
    private static string CreateM3uChannelId(TunerHostInfo playlist) => $"m3u_{playlist.Url.GetMD5():N}{Guid.NewGuid():N}";

    private static void AssertComplete(ChannelGroupResult? result, params (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.NotNull(result);
        Assert.False(result.Partial);
        Assert.Null(result.UnresolvedChannelIds);
        AssertGroups(result, expected);
    }

    private static void AssertPartial(ChannelGroupResult? result, params (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.NotNull(result);
        Assert.True(result.Partial);
        Assert.Empty(result.UnresolvedChannelIds!);
        AssertGroups(result, expected);
    }

    private void AssertXtreamPending(ChannelGroupResult? result, params (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.NotNull(result);
        Assert.True(result.Partial);
        var json = JsonSerializer.SerializeToElement(result);
        var unresolved = Assert.Single(json.GetProperty("unresolvedChannelIds").EnumerateArray());
        Assert.Equal(_native.Id.ToString("N"), unresolved.GetString());
        AssertGroups(result, expected);
    }

    private static void AssertGroups(ChannelGroupResult result, (LiveTvChannel Channel, string Group)[] expected)
    {
        Assert.Equal(expected.Length, result.Groups.Count);
        foreach (var (channel, group) in expected)
            Assert.Equal(group, Assert.Single(result.Groups[channel.Id.ToString("N")]));
    }

    private void AssertEmptyLineupOk(LiveTvChannelGroupsService service)
    {
        var response = Assert.IsType<OkObjectResult>(Controller(service).Get(default));
        var result = Assert.IsType<ChannelGroupResult>(response.Value);
        Assert.Empty(result.Channels);
        Assert.False(result.Partial);
    }

    private async Task<ChannelGroupResult> WaitForLineupAsync(LiveTvChannelGroupsService service, CancellationToken token,
        bool partial = false)
    {
        while (true)
        {
            if (service.GetLineup(_viewer, token) is { } lineup && lineup.Partial == partial) return lineup;
            await Task.Delay(20, token);
        }
    }

    private async Task RefreshUntilXtreamStartsAsync(LiveTvChannelGroupsService service, CancellationToken token)
    {
        _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        do
        {
            await service.RefreshSnapshotAsync(token);
            if (!_started.Task.IsCompletedSuccessfully)
                await Task.Delay(20, token);
        }
        while (!_started.Task.IsCompletedSuccessfully);
    }

    private async Task RefreshWhileXtreamIsBlockedAsync(LiveTvChannelGroupsService service)
    {
        var limit = TimeSpan.FromSeconds(5);
        using var deadline = new CancellationTokenSource(limit);
        var refresh = Task.Run(() => RefreshUntilXtreamStartsAsync(service, deadline.Token));
        try
        {
            await refresh.WaitAsync(limit);
        }
        finally
        {
            _pending.TrySetResult([]);
            await refresh.WaitAsync(limit).ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private TaskResult CreateNextGuideResult(int endMinute, TaskCompletionStatus status = TaskCompletionStatus.Completed) =>
        new()
        {
            StartTimeUtc = _import.EndTimeUtc,
            EndTimeUtc = _start.AddMinutes(endMinute),
            Status = status
        };

    private void AdvanceGuideTimes(int endMinute)
    {
        _import.StartTimeUtc = _import.EndTimeUtc;
        _import.EndTimeUtc = _start.AddMinutes(endMinute);
    }

    private LiveTvChannelGroupsSnapshotWorker CreateWorker(LiveTvChannelGroupsService service,
        CancellationToken applicationStarted, TimeSpan? reconcileInterval = null)
    {
        var lifetime = RecordingHostProxy.Create<IHostApplicationLifetime>((method, _) => method.Name == "get_ApplicationStarted"
            ? applicationStarted : CancellationToken.None);
        var logger = new NoOpLogger<LiveTvChannelGroupsSnapshotWorker>();
        return reconcileInterval is { } interval
            ? new(service, _tasks!, lifetime, logger) { ReconcileInterval = interval }
            : new(service, _tasks!, lifetime, logger);
    }

    private void WriteCache(string group, int minute) => WriteCache(group, _start.AddMinutes(minute));
    private void WriteCache(string group, DateTime writtenAt) => WriteHostCache("first", _m3u, group, writtenAt);
    private void WriteHostCache(string hostId, LiveTvChannel channel, string group, DateTime writtenAt)
    {
        var rows = new[] { new { Id = channel.ExternalId, ChannelGroup = group } };
        WriteCacheJson(hostId, JsonSerializer.Serialize(rows), writtenAt);
    }

    private void WriteCacheJson(string hostId, string json, DateTime writtenAt)
    {
        var path = Path.Combine(_cache.FullName, hostId + "_channels");
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, writtenAt);
    }

    private LiveTvChannelGroupsService Service(Func<Guid, BaseItem[]> channels,
        Func<BaseItem, bool>? includeInDtos = null, TunerHostInfo[]? configuredTuners = null, Action? onReadM3u = null,
        ILogger<LiveTvChannelGroupsService>? logger = null, TimeSpan? xtreamReadTimeout = null, Action? onReadImport = null,
        bool initializeGuide = true, TimeSpan? m3uReadTimeout = null, Action? onReadTaskState = null)
    {
        if (initializeGuide)
        {
            _import.StartTimeUtc = _start;
            _import.EndTimeUtc = _start.AddMinutes(5);
            WriteCache("News", 1);
        }
        LiveTvOptions ReadConfiguration()
        {
            onReadM3u?.Invoke();
            return new() { TunerHosts = configuredTuners ?? [new() { Id = "first", Type = "m3u" }, new() { Id = "native", Type = "xtream-library" }] };
        }
        TaskResult ReadImport()
        {
            onReadImport?.Invoke();
            return Volatile.Read(ref _import);
        }

        TaskState ReadTaskState()
        {
            onReadTaskState?.Invoke();
            return _importState;
        }

        var task = RecordingHostProxy.Create<IScheduledTask>((_, _) => "RefreshGuide");
        var worker = RecordingHostProxy.Create<IScheduledTaskWorker>((m, _) => m.Name switch {
            "get_ScheduledTask" => task, "get_State" => ReadTaskState(),
            "get_LastExecutionResult" => ReadImport(),
            _ => throw new NotSupportedException(m.Name)
        });
        _refreshTask = worker;
        _tasks = RecordingHostProxy.Create<ITaskManager>((method, args) =>
        {
            if (method.Name == "get_ScheduledTasks")
                return Volatile.Read(ref _guideTaskRegistered) ? new[] { worker } : Array.Empty<IScheduledTaskWorker>();
            if (method.Name == "add_TaskCompleted") _taskCompleted += (EventHandler<TaskCompletionEventArgs>)args![0]!;
            if (method.Name == "remove_TaskCompleted") _taskCompleted -= (EventHandler<TaskCompletionEventArgs>)args![0]!;
            if (method.Name == "add_TaskExecuting") _taskExecuting += (EventHandler<GenericEventArgs<IScheduledTaskWorker>>)args![0]!;
            if (method.Name == "remove_TaskExecuting") _taskExecuting -= (EventHandler<GenericEventArgs<IScheduledTaskWorker>>)args![0]!;
            return null;
        }, dispatchEvents: true);
        var tuner = RecordingHostProxy.Create<ITunerHost>((m, args) => {
            if (m.Name == "get_Type") return "xtream-library";
            Assert.Equal("GetChannels", m.Name);
            _lastXtreamReadUsedCache = (bool)args![0]!;
            Interlocked.Increment(ref _calls);
            var response = _tunerReady ? Task.FromResult(_readyXtreamChannels ?? Stations("New")) : _pending.Task;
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
            _tasks,
            logger ?? new NoOpLogger<LiveTvChannelGroupsService>(),
            RecordingHostProxy.Create<IDtoService>((_, args) =>
            {
                return ((IReadOnlyList<BaseItem>)args![0]!)
                    .Where(item => includeInDtos?.Invoke(item) ?? true)
                    .Select(item => new BaseItemDto { Id = item.Id, Name = item.ExternalId }).ToArray();
            }))
        {
            M3uReadTimeout = m3uReadTimeout ?? TimeSpan.FromSeconds(30),
            XtreamReadTimeout = xtreamReadTimeout ?? TimeSpan.FromSeconds(30)
        };
    }

    private LiveTvChannelGroupsController Controller(LiveTvChannelGroupsService service)
    {
        var viewer = new ClaimsPrincipal(new ClaimsIdentity([new Claim("Jellyfin-UserId", _viewer.ToString())], "test"));
        return new LiveTvChannelGroupsController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = viewer } },
        };
    }

    [Fact]
    public async Task GuideMetadataUsesOnlyTheReturnedChannels()
    {
        var hidden = Channel("m3u_missing");
        using var service = Service(_ => [_m3u, hidden], includeInDtos: item => item.Id == _m3u.Id);
        await service.RefreshSnapshotAsync(default);

        var result = service.GetLineup(_viewer, default);
        Assert.NotNull(result);
        var response = JsonSerializer.SerializeToElement(result);

        Assert.False(result.Partial);
        Assert.True(result.Supported);
        Assert.DoesNotContain(response.EnumerateObject(), property =>
            property.Name.Equals("programmeCategories", StringComparison.OrdinalIgnoreCase));
        var row = Assert.Single(response.GetProperty("channels").EnumerateArray());
        Assert.Equal(_m3u.Id.ToString("N"), row.GetProperty("Id").GetString());
        Assert.Equal("News", Assert.Single(result.Groups[_m3u.Id.ToString("N")]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GuidePreservesPaddingAndComparesSharedM3uCachesExactly(bool reverseTuners, bool differentPadding)
    {
        const string padded = " News | Local ";
        const string plain = "News | Local";
        var tuners = new[] { Playlist("first", "news.example"), Playlist("second", "news.example") };
        if (reverseTuners) Array.Reverse(tuners);
        using var service = Service(_ => [_m3u], configuredTuners: tuners);
        var rows = new[] { padded, " \t " }.Select(group => new { Id = _m3u.ExternalId, ChannelGroup = group });
        WriteCacheJson("first", JsonSerializer.Serialize(rows), _start.AddMinutes(1));
        WriteHostCache("second", _m3u, differentPadding ? plain : padded, _start.AddMinutes(1));
        await service.RefreshSnapshotAsync(default);

        var response = Assert.IsType<OkObjectResult>(Controller(service).Get(default));
        var json = JsonSerializer.SerializeToElement(response.Value);
        Assert.Equal(differentPadding, json.GetProperty("partial").GetBoolean());
        var row = Assert.Single(json.GetProperty("channels").EnumerateArray());
        string[] expected = differentPadding ? [] : [padded];
        Assert.Equal(expected, row.GetProperty("groups").EnumerateArray().Select(group => group.GetString()));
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
        await service.RefreshSnapshotAsync(default);

        var result = service.GetLineup(_viewer, default);

        Assert.NotNull(result);
        Assert.False(result.Partial);
        Assert.Equal(channelCount, result.Channels.Length);
        Assert.Equal(channelCount, result.Groups.Count);
        Assert.Equal(groupCount, result.Groups.Values.SelectMany(groups => groups).Distinct().Count());
    }

    [Fact]
    public async Task EmptyLineupDuringARefreshReturns503AfterOneLineupLookup()
    {
        var lineupLookups = 0;
        using var service = Service(id =>
        {
            if (id == Guid.Empty) return [_m3u];
            lineupLookups++;
            _importState = TaskState.Running;
            return [];
        });
        await service.RefreshSnapshotAsync(default);

        var response = Assert.IsType<StatusCodeResult>(Controller(service).Get(default));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, lineupLookups);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task CancelledGuideRequestStopsBuildingTheLineup(bool cancelBeforeLookup, bool cancelDuringConversion)
    {
        using var cancellation = new CancellationTokenSource();
        var lineupLookups = 0;
        var conversions = 0;
        using var service = Service(userId =>
        {
            if (userId == _viewer)
            {
                lineupLookups++;
                if (!cancelDuringConversion) cancellation.Cancel();
            }
            return [_m3u];
        }, includeInDtos: _ =>
        {
            conversions++;
            if (cancelDuringConversion) cancellation.Cancel();
            return true;
        });
        await service.RefreshSnapshotAsync(default);
        if (cancelBeforeLookup) cancellation.Cancel();

        var error = Assert.Throws<OperationCanceledException>(() => service.GetLineup(_viewer, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(cancelBeforeLookup ? 0 : 1, lineupLookups);
        Assert.Equal(cancelDuringConversion ? 1 : 0, conversions);
    }

    [Theory]
    [InlineData(TaskState.Idle)]
    [InlineData(TaskState.Running)]
    public void MissingSnapshotReturns503WithoutLookingUpLineup(TaskState state)
    {
        _importState = state;
        using var service = Service(_ => throw new InvalidOperationException("There is no saved snapshot"));

        var response = Assert.IsType<StatusCodeResult>(Controller(service).Get(default));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconciliationKeepsGroupsForARenamedM3uStation(bool retryM3u)
    {
        var other = Channel("m3u_other");
        var m3uReads = 0;
        _tunerReady = true;
        _readyXtreamChannels = [];
        using var service = Service(_ => retryM3u ? [_m3u, _native, other] : [_m3u, _native],
            configuredTuners: retryM3u ? SeparatePlaylists() : null,
            onReadM3u: () => Interlocked.Increment(ref m3uReads));
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (_m3u, "News"));

        _m3u.Name = "Local News";
        AssertPartial(service.GetLineup(_viewer, default), (_m3u, "News"));
        _readyXtreamChannels = Stations("Sports");
        if (retryM3u) File.Delete(Path.Combine(_cache.FullName, "first_channels"));

        await service.RefreshSnapshotAsync(default);

        var lineup = service.GetLineup(_viewer, default);
        if (retryM3u)
            AssertPartial(lineup, (_m3u, "News"), (_native, "Sports"));
        else
            AssertComplete(lineup, (_m3u, "News"), (_native, "Sports"));
        Assert.Equal(retryM3u ? 2 : 1, m3uReads);
    }

    [Fact]
    public async Task ARenameAcceptedDuringARetryStillMatchesTheNextImport()
    {
        _tunerReady = true;
        _readyXtreamChannels = [];
        using var service = Service(_ => [_m3u, _native]);
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (_m3u, "News"));

        _m3u.Name = "Local News";
        _readyXtreamChannels = Stations("Sports");
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (_native, "Sports"));

        AdvanceGuideTimes(10);
        File.Delete(Path.Combine(_cache.FullName, "first_channels"));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (_native, "Sports"));

        AdvanceGuideTimes(15);
        _m3u.Name = "A different station";
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (_native, "Sports"));
    }

    [Theory]
    [InlineData(TaskCompletionStatus.Failed)]
    [InlineData(TaskCompletionStatus.Cancelled)]
    public async Task RestartAfterAnUnsuccessfulRefreshPublishesM3uWhileXtreamIsStillLoading(TaskCompletionStatus status)
    {
        var showViewerChannels = true;
        var serverLookups = 0;
        var viewerLookups = 0;
        using var restarted = Service(id =>
        {
            if (id == _viewer)
            {
                viewerLookups++;
                return showViewerChannels ? [_m3u, _native] : [];
            }
            serverLookups++;
            return [_m3u, _native];
        });
        _import = CreateNextGuideResult(10, status);
        WriteCache("Sports", 11);

        var limit = TimeSpan.FromSeconds(5);
        var refresh = restarted.RefreshSnapshotAsync(default);
        Task refreshFinished;
        try
        {
            Assert.Same(_started.Task, await Task.WhenAny(_started.Task, refresh).WaitAsync(limit));
            Assert.False(refresh.IsCompleted);

            var response = Assert.IsType<OkObjectResult>(Controller(restarted).Get(default));
            var lineup = Assert.IsType<ChannelGroupResult>(response.Value);
            AssertXtreamPending(lineup, (_m3u, "Sports"));
            Assert.Equal(2, lineup.Channels.Length);
            Assert.Equal(1, viewerLookups);
        }
        finally
        {
            _pending.TrySetResult(Stations("Movies"));
            refreshFinished = refresh.WaitAsync(limit);
            await refreshFinished.ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        await refreshFinished;
        AssertPartial(restarted.GetLineup(_viewer, default), (_m3u, "Sports"), (_native, "Movies"));
        await restarted.RefreshSnapshotAsync(default);
        Assert.Equal(1, _calls);
        Assert.Equal(1, serverLookups);
        Assert.False(Directory.Exists(Path.Combine(_cache.FullName, "Moonfin")));

        showViewerChannels = false;
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(Controller(restarted).Get(default)).StatusCode);
    }

    [Theory]
    [InlineData(TaskCompletionStatus.Completed, false, false)]
    [InlineData(TaskCompletionStatus.Failed, false, false)]
    [InlineData(TaskCompletionStatus.Cancelled, false, false)]
    [InlineData(TaskCompletionStatus.Failed, true, false)]
    [InlineData(TaskCompletionStatus.Cancelled, true, false)]
    [InlineData(TaskCompletionStatus.Failed, true, true)]
    [InlineData(TaskCompletionStatus.Cancelled, true, true)]
    public async Task XtreamStartupRecoveryFollowsTheNewGuideRun(TaskCompletionStatus status, bool priorGuideSucceeded,
        bool secondPlaylistMissing)
    {
        var m3uReads = 0;
        var playlists = SeparatePlaylists();
        var second = Channel(CreateM3uChannelId(playlists[1]));
        using var restarted = Service(_ => secondPlaylistMissing ? [_m3u, second, _native] : [_m3u, _native],
            configuredTuners: secondPlaylistMissing ? playlists : null, onReadM3u: () => Interlocked.Increment(ref m3uReads));
        _import.Status = priorGuideSucceeded ? TaskCompletionStatus.Completed : TaskCompletionStatus.Failed;

        var limit = TimeSpan.FromSeconds(5);
        var recovery = restarted.RefreshSnapshotAsync(default);
        Task recoveryFinished;
        try
        {
            Assert.Same(_started.Task, await Task.WhenAny(_started.Task, recovery).WaitAsync(limit));
            using var publishDeadline = new CancellationTokenSource(limit);
            var provisional = await WaitForLineupAsync(restarted, publishDeadline.Token, partial: true);
            AssertXtreamPending(provisional, (_m3u, "News"));
            _importState = TaskState.Running;
            _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
        }
        finally
        {
            _pending.TrySetResult(Stations("Old import"));
            recoveryFinished = recovery.WaitAsync(limit);
            await recoveryFinished.ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        await recoveryFinished;
        AssertPartial(restarted.GetLineup(_viewer, default), (_m3u, "News"));

        _tunerReady = true;
        _readyXtreamChannels = Stations("New import");
        WriteCache("Sports", 6);
        _import = CreateNextGuideResult(10, status);
        _importState = TaskState.Idle;
        await restarted.RefreshSnapshotAsync(default);

        if (status == TaskCompletionStatus.Completed)
            AssertComplete(restarted.GetLineup(_viewer, default), (_m3u, "Sports"), (_native, "New import"));
        else
        {
            AssertPartial(restarted.GetLineup(_viewer, default), (_m3u, "News"), (_native, "New import"));
            Assert.Equal(1, m3uReads);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TimedOutXtreamStartupCanStillRecoverAfterAFailedGuideRun(bool withM3u, bool newSuccessfulImport)
    {
        var m3uReads = 0;
        (LiveTvChannel Channel, string Group)[] savedGroups = withM3u ? [(_m3u, "News")] : [];
        using var service = Service(_ => withM3u ? [_m3u, _native] : [_native], xtreamReadTimeout: TimeSpan.FromSeconds(1),
            onReadM3u: () => Interlocked.Increment(ref m3uReads));

        await RefreshWhileXtreamIsBlockedAsync(service);
        AssertXtreamPending(service.GetLineup(_viewer, default), savedGroups);

        _tunerReady = true;
        _readyXtreamChannels = [];
        if (newSuccessfulImport)
        {
            AdvanceGuideTimes(10);
            WriteCache("News", 6);
        }
        using var recoveryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await RefreshUntilXtreamStartsAsync(service, recoveryDeadline.Token);
        AssertPartial(service.GetLineup(_viewer, default), savedGroups);

        _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
        _import = CreateNextGuideResult(15, TaskCompletionStatus.Failed);
        _readyXtreamChannels = Stations("Recovered");

        var nativeId = _native.Id.ToString("N");
        ChannelGroupResult? recovered;
        while (true)
        {
            await service.RefreshSnapshotAsync(recoveryDeadline.Token);
            recovered = service.GetLineup(_viewer, recoveryDeadline.Token);
            if (recovered?.Groups.ContainsKey(nativeId) == true) break;
            await Task.Delay(20, recoveryDeadline.Token);
        }

        AssertPartial(recovered, [.. savedGroups, (_native, "Recovered")]);
        Assert.Equal(withM3u ? (newSuccessfulImport ? 2 : 1) : 0, m3uReads);
        Assert.True(_calls >= 3);
    }

    [Fact]
    public async Task RestartWithoutGuideHistoryRecoversM3uAndXtreamGroups()
    {
        using var restarted = Service(_ => [_m3u, _native]);
        _import = null!;
        _tunerReady = true;

        await restarted.RefreshSnapshotAsync(default);

        AssertPartial(restarted.GetLineup(_viewer, default), (_m3u, "News"), (_native, "New"));
        Assert.Equal(1, _calls);
    }

    [Theory]
    [InlineData("rewritten cache", "Sports")]
    [InlineData("missing cache", null)]
    [InlineData("invalid cache", null)]
    [InlineData("different channel", null)]
    [InlineData("row from the wrong playlist", null)]
    public async Task RestartRecoversOnlyReadableGroupsForCurrentChannels(string cacheState, string? secondGroup)
    {
        var first = Playlist("first", "news.example");
        var second = Playlist("second", "movies.example");
        _m3u.ExternalId = CreateM3uChannelId(first);
        var other = Channel(CreateM3uChannelId(second));
        using var restarted = Service(_ => [_m3u, other], configuredTuners: [first, second]);
        _import.Status = TaskCompletionStatus.Failed;

        switch (cacheState)
        {
            case "rewritten cache":
                WriteHostCache("second", other, "Sports", _start.AddMinutes(6));
                break;
            case "invalid cache":
                await File.WriteAllTextAsync(Path.Combine(_cache.FullName, "second_channels"), "[{");
                break;
            case "different channel":
                var absent = Channel(CreateM3uChannelId(second));
                WriteHostCache("second", absent, "Wrong", _start.AddMinutes(2));
                break;
            case "row from the wrong playlist":
                await File.WriteAllTextAsync(Path.Combine(_cache.FullName, "first_channels"),
                    JsonSerializer.Serialize(new[]
                    {
                        new { Id = _m3u.ExternalId, ChannelGroup = "News" },
                        new { Id = other.ExternalId, ChannelGroup = "Wrong" }
                    }));
                break;
        }

        await restarted.RefreshSnapshotAsync(default);

        var result = restarted.GetLineup(_viewer, default);
        if (secondGroup is null)
            AssertPartial(result, (_m3u, "News"));
        else
            AssertPartial(result, (_m3u, "News"), (other, secondGroup));
        Assert.Equal(2, result!.Channels.Length);
    }

    [Fact]
    public async Task WorkerRetriesStartupWhenTheGuideTaskAppearsDuringTheFirstLookup()
    {
        _guideTaskRegistered = false;
        var serverLookups = 0;
        using var service = Service(userId =>
        {
            if (userId == Guid.Empty && Interlocked.Increment(ref serverLookups) == 1)
                Volatile.Write(ref _guideTaskRegistered, true);
            return [_m3u];
        });
        using var started = new CancellationTokenSource();
        using var worker = CreateWorker(service, started.Token);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await worker.StartAsync(default);
        try
        {
            started.Cancel();
            AssertComplete(await WaitForLineupAsync(service, deadline.Token), (_m3u, "News"));
            Assert.Equal(2, serverLookups);
        }
        finally
        {
            await worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task WorkerPublishesCompletedRefreshesAndKeepsGroupsAfterFailure()
    {
        using var service = Service(_ => [_m3u]);
        // Leave the startup timer unarmed so only the completion event can publish Sports.
        using var worker = CreateWorker(service, CancellationToken.None);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await worker.StartAsync(default);
        try
        {
            await service.RefreshSnapshotAsync(deadline.Token);
            AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

            _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
            _import = CreateNextGuideResult(10, TaskCompletionStatus.Failed);
            WriteCache("Sports", 6);
            _taskCompleted?.Invoke(_refreshTask, new TaskCompletionEventArgs(_refreshTask!, _import));
            AssertPartial(service.GetLineup(_viewer, default), (_m3u, "News"));

            _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
            WriteCache("Sports", 11);
            _import = CreateNextGuideResult(15);
            _taskCompleted?.Invoke(_refreshTask, new TaskCompletionEventArgs(_refreshTask!, _import));
            AssertComplete(await WaitForLineupAsync(service, deadline.Token), (_m3u, "Sports"));

            _importState = TaskState.Running;
            var active = service.GetLineup(_viewer, default);
            Assert.NotNull(active);
            AssertGroups(active, [(_m3u, "Sports")]);
        }
        finally
        {
            await worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkerReconcilesARefreshWithoutACompletionEvent(bool failFirstLookup)
    {
        var attempts = 0;
        var failLookup = false;
        using var service = Service(userId =>
        {
            if (userId == _viewer) return [_m3u];
            Assert.Equal(Guid.Empty, userId);
            Interlocked.Increment(ref attempts);
            if (Volatile.Read(ref failLookup))
            {
                Volatile.Write(ref failLookup, false);
                throw new IOException("The lineup is temporarily unavailable");
            }
            return [_m3u];
        });
        using var started = new CancellationTokenSource();
        using var worker = CreateWorker(service, started.Token, TimeSpan.FromMilliseconds(20));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await worker.StartAsync(default);
        try
        {
            started.Cancel();
            AssertComplete(await WaitForLineupAsync(service, deadline.Token), (_m3u, "News"));

            _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
            WriteCache("Sports", 6);
            Volatile.Write(ref failLookup, failFirstLookup);
            Volatile.Write(ref _import, CreateNextGuideResult(10));

            AssertComplete(await WaitForLineupAsync(service, deadline.Token), (_m3u, "Sports"));
            Assert.Equal(failFirstLookup ? 3 : 2, Volatile.Read(ref attempts));
        }
        finally
        {
            await worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconciliationRetriesOnlyTheIncompleteTunerRead(bool failedM3u)
    {
        var m3uReads = 0;
        using var service = Service(_ => [_m3u, _native], onReadM3u: () => Interlocked.Increment(ref m3uReads));
        if (failedM3u)
        {
            _tunerReady = true;
            File.Delete(Path.Combine(_cache.FullName, "first_channels"));
        }
        else
        {
            _pending.SetException(new IOException("The Xtream tuner is temporarily unavailable"));
        }

        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), failedM3u ? (_native, "New") : (_m3u, "News"));

        _tunerReady = true;
        if (failedM3u) WriteCache("News", 1);
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (_native, "New"));

        await service.RefreshSnapshotAsync(default);
        Assert.Equal(failedM3u ? 2 : 1, m3uReads);
        Assert.Equal(failedM3u ? 1 : 2, _calls);
    }

    [Fact]
    public async Task M3uConfigurationReadFailureDoesNotHideAvailableXtreamGroups()
    {
        _tunerReady = true;
        var failConfigurationRead = true;
        using var service = Service(_ => [_m3u, _native], onReadM3u: () =>
        {
            if (failConfigurationRead) throw new IOException("Live TV configuration is temporarily unreadable");
        });

        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (_native, "New"));

        failConfigurationRead = false;
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (_native, "New"));
        Assert.Equal(1, _calls);
    }

    private async Task AssertXtreamProbeSettledAsync(LiveTvChannelGroupsService service, int expectedCalls,
        bool expectUncached = true)
    {
        await service.RefreshSnapshotAsync(default);
        await service.RefreshSnapshotAsync(default);
        Assert.Equal(expectedCalls, _calls);
        if (expectUncached) Assert.False(_lastXtreamReadUsedCache);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ReconciliationProbesAnInitiallyUngroupedXtreamLineupOnce(bool hadM3uLineup, bool categoriesRecover)
    {
        var m3uReads = 0;
        _tunerReady = true;
        _readyXtreamChannels = [XtreamStation(_native.ExternalId)];
        var hasXtream = !hadM3uLineup;
        using var service = Service(_ => hasXtream ? [_m3u, _native] : [_m3u],
            onReadM3u: () => Interlocked.Increment(ref m3uReads));
        if (hadM3uLineup)
        {
            await service.RefreshSnapshotAsync(default);
            AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));
            Assert.Equal(0, _calls);
            AdvanceGuideTimes(10);
            WriteCache("News", 6);
            hasXtream = true;
        }

        await service.RefreshSnapshotAsync(default);
        Assert.True(_lastXtreamReadUsedCache);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        if (categoriesRecover) _readyXtreamChannels = Stations("Sports");
        await AssertXtreamProbeSettledAsync(service, 2);
        Assert.Equal(hadM3uLineup ? 2 : 1, m3uReads);
        if (categoriesRecover)
            AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (_native, "Sports"));
        else
            AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ReconciliationProbesXtreamGroupsWhenTheImportedStationsChange(bool hadGroups, bool keepOldStation)
    {
        var station = _native;
        _tunerReady = true;
        _readyXtreamChannels = hadGroups ? Stations("News") : [XtreamStation(station.ExternalId)];
        using var service = Service(_ => keepOldStation && station != _native ? [_native, station] : [station]);
        await service.RefreshSnapshotAsync(default);
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), hadGroups ? [(_native, "News")] : []);

        station = Channel("xtream_43");
        AdvanceGuideTimes(10);
        _readyXtreamChannels = [XtreamStation(station.ExternalId)];
        if (keepOldStation)
            _readyXtreamChannels.Add(XtreamStation(_native.ExternalId));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default));

        _readyXtreamChannels[0].ChannelGroup = "Sports";
        await AssertXtreamProbeSettledAsync(service, hadGroups ? 3 : 4);
        AssertComplete(service.GetLineup(_viewer, default), (station, "Sports"));
    }

    [Fact]
    public async Task FailedXtreamCategoryProbeDoesNotRetainProvisionalGroups()
    {
        _tunerReady = true;
        _readyXtreamChannels = Stations("News");
        using var service = Service(_ => [_native]);
        await service.RefreshSnapshotAsync(default);

        AdvanceGuideTimes(10);
        _readyXtreamChannels = [XtreamStation(_native.ExternalId)];
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_native, "News"));

        _tunerReady = false;
        _pending.SetException(new IOException("The Xtream tuner is temporarily unavailable"));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default));

        _tunerReady = true;
        _readyXtreamChannels = Stations("Sports");
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_native, "Sports"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M3uRetriesCheckMissingCachesOnlyForImportedPlaylists(bool sharesPlaylist)
    {
        var first = Playlist("first", "news.example");
        var second = Playlist("second", sharesPlaylist ? "news.example" : "other.example");
        _m3u.ExternalId = CreateM3uChannelId(first);
        var m3uReads = 0;
        using var service = Service(_ => [_m3u], configuredTuners: [first, second],
            onReadM3u: () => Interlocked.Increment(ref m3uReads));

        await service.RefreshSnapshotAsync(default);
        await service.RefreshSnapshotAsync(default);

        var lineup = service.GetLineup(_viewer, default);
        if (sharesPlaylist)
            AssertPartial(lineup);
        else
            AssertComplete(lineup, (_m3u, "News"));
        Assert.Equal(sharesPlaylist ? 2 : 1, m3uReads);
    }

    // "Kids" has the same byte length as the original "News" group.
    [Fact]
    public Task ReconciliationReusesAnUnchangedM3uCacheWhileAnotherPlaylistRecovers() =>
        AssertM3uCacheRetryAsync("Kids", 1, "News", expectedReads: 2);

    [Fact]
    public async Task M3uTimeoutPreservesCacheReadsForTheNextRetry()
    {
        var other = Channel("m3u_other");
        var limit = TimeSpan.FromSeconds(5);
        var secondRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = RecordingHostProxy.Create<ILogger<LiveTvChannelGroupsService>>((method, _) =>
        {
            if (method.Name == nameof(ILogger.Log) && secondRead.TrySetResult())
                releaseSecondRead.Task.WaitAsync(limit).GetAwaiter().GetResult();
            return null;
        });
        using var service = Service(_ => [_m3u, other], configuredTuners: SeparatePlaylists(),
            logger: logger, m3uReadTimeout: TimeSpan.FromSeconds(1));

        using var setupDeadline = new CancellationTokenSource(limit);
        try
        {
            // Allow a new attempt if scheduling consumed the deadline before the second file was reached.
            do
            {
                await service.RefreshSnapshotAsync(setupDeadline.Token);
                if (!secondRead.Task.IsCompletedSuccessfully)
                    await Task.Delay(20, setupDeadline.Token);
            }
            while (!secondRead.Task.IsCompletedSuccessfully);

            AssertPartial(service.GetLineup(_viewer, default));

            // Reopening the first file would return a different label with the same size and timestamp.
            WriteCache("Kids", 1);
            WriteHostCache("second", other, "Movies", _start.AddMinutes(2));
        }
        finally
        {
            releaseSecondRead.TrySetResult();
        }

        using var recoveryDeadline = new CancellationTokenSource(limit);
        ChannelGroupResult? recovered;
        do
        {
            await service.RefreshSnapshotAsync(recoveryDeadline.Token);
            recovered = service.GetLineup(_viewer, recoveryDeadline.Token);
            if (recovered?.Partial != false)
                await Task.Delay(20, recoveryDeadline.Token);
        }
        while (recovered?.Partial != false);

        AssertComplete(recovered, (_m3u, "News"), (other, "Movies"));
    }

    [Theory]
    [InlineData("Kids", 2)]
    [InlineData("Sports", 1)]
    public Task ReconciliationRereadsAnM3uCacheWhenItsTimestampOrSizeChanges(string updatedGroup, int cacheMinute) =>
        AssertM3uCacheRetryAsync(updatedGroup, cacheMinute, updatedGroup);

    [Fact]
    public Task NewImportDoesNotReuseParsedM3uCachesWithUnchangedFileMetadata() =>
        AssertM3uCacheRetryAsync("Kids", 1, "Kids", newImport: true);

    private async Task AssertM3uCacheRetryAsync(string updatedGroup, int cacheMinute, string expectedGroup,
        bool newImport = false, int? expectedReads = null)
    {
        var other = Channel("m3u_other");
        var attempts = 0;
        using var service = Service(_ => [_m3u, other], configuredTuners: SeparatePlaylists(),
            onReadM3u: expectedReads.HasValue ? () => Interlocked.Increment(ref attempts) : null);
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (_m3u, "News"));

        if (newImport)
        {
            _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
            _import = new TaskResult
            {
                StartTimeUtc = _import.StartTimeUtc,
                EndTimeUtc = _import.EndTimeUtc,
                Status = TaskCompletionStatus.Completed
            };
        }
        WriteCache(updatedGroup, cacheMinute);
        WriteHostCache("second", other, "Movies", _start.AddMinutes(2));
        await service.RefreshSnapshotAsync(default);

        AssertComplete(service.GetLineup(_viewer, default), (_m3u, expectedGroup), (other, "Movies"));
        if (expectedReads is { } reads)
        {
            await service.RefreshSnapshotAsync(default);
            Assert.Equal(reads, attempts);
        }
    }

    [Fact]
    public async Task ReconciliationRetriesAReadableM3uCacheMissingAnImportedStation()
    {
        using var service = Service(_ => [_m3u]);
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        AdvanceGuideTimes(10);
        WriteCacheJson("first", "[]", _start.AddMinutes(6));
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default));

        WriteCache("Sports", 6);
        await service.RefreshSnapshotAsync(default);

        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "Sports"));
    }

    [Fact]
    public async Task SameImportTimeoutRetainsOnlyGroupsAlreadyVerifiedForIt()
    {
        var other = Channel("xtream_43");
        _tunerReady = true;
        _readyXtreamChannels = [.. Stations("News"), XtreamStation(other.ExternalId, "Sports")];
        using var service = Service(_ => [_native, other], xtreamReadTimeout: TimeSpan.FromSeconds(1));
        await service.RefreshSnapshotAsync(default);

        AdvanceGuideTimes(10);
        _readyXtreamChannels = Stations("Local");
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_native, "Local"), (other, "Sports"));

        _tunerReady = false;
        await RefreshWhileXtreamIsBlockedAsync(service);
        AssertPartial(service.GetLineup(_viewer, default), (_native, "Local"));

        _tunerReady = true;
        _readyXtreamChannels = [.. Stations("Local"),
            XtreamStation(_native.ExternalId, "News", hostId: "another"),
            XtreamStation(other.ExternalId, "Movies")];
        using var recoveryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var otherId = other.Id.ToString("N");
        var recovered = service.GetLineup(_viewer, recoveryDeadline.Token);
        while (recovered?.Groups.ContainsKey(otherId) != true)
        {
            await service.RefreshSnapshotAsync(recoveryDeadline.Token);
            recovered = service.GetLineup(_viewer, recoveryDeadline.Token);
            if (recovered?.Groups.ContainsKey(otherId) != true)
                await Task.Delay(20, recoveryDeadline.Token);
        }
        AssertPartial(recovered, (other, "Movies"));
    }

    [Fact]
    public async Task WorkerStopsWhileARefreshIsBlocked()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leftGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(5);
        using var service = Service(_ =>
        {
            entered.TrySetResult();
            try
            {
                release.Task.GetAwaiter().GetResult();
                return [_m3u];
            }
            finally
            {
                leftGate.TrySetResult();
            }
        });
        using var started = new CancellationTokenSource();
        using var worker = CreateWorker(service, started.Token);
        var existingListeners = _taskCompleted;

        await worker.StartAsync(default);
        try
        {
            started.Cancel();
            await entered.Task.WaitAsync(limit);
            await worker.StopAsync(default).WaitAsync(limit);
            Assert.False(leftGate.Task.IsCompleted);
            Assert.Equal(existingListeners, _taskCompleted);
        }
        finally
        {
            release.TrySetResult();
            if (entered.Task.IsCompletedSuccessfully) await leftGate.Task.WaitAsync(limit);
        }
    }

    [Fact]
    public async Task CancellationDuringTheFinalGuideHistoryReadDoesNotPublish()
    {
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        using var service = Service(_ => [], onReadImport: () =>
        {
            // An empty lineup has three history reads before the final check at publication.
            if (++reads == 4) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RefreshSnapshotAsync(cancellation.Token));

        Assert.Null(service.GetLineup(_viewer, default));
    }

    [Theory]
    [InlineData(TaskCompletionStatus.Failed)]
    [InlineData(TaskCompletionStatus.Cancelled)]
    public async Task EmptyLineupAfterAnUnsuccessfulRefreshReturns503(TaskCompletionStatus status)
    {
        var hasChannels = true;
        using var service = Service(_ => hasChannels ? [_m3u] : []);
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
        _import = CreateNextGuideResult(10, status);
        hasChannels = false;
        await service.RefreshSnapshotAsync(default);

        var response = Assert.IsType<StatusCodeResult>(Controller(service).Get(default));
        Assert.Equal(503, response.StatusCode);
    }

    [Fact]
    public async Task EmptyLineupReturns503WhenAnImportFinishesDuringTheFinalTaskStateRead()
    {
        var finishNextImport = false;
        var hasChannels = false;
        using var service = Service(userId =>
        {
            finishNextImport = userId == _viewer && !hasChannels;
            return hasChannels ? [_m3u] : [];
        }, onReadTaskState: () =>
        {
            if (!finishNextImport) return;
            finishNextImport = false;
            _importState = TaskState.Running;
            _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
            hasChannels = true;
            _import = CreateNextGuideResult(10);
            _importState = TaskState.Idle;
        });
        await service.RefreshSnapshotAsync(default);

        Assert.Equal(503, Assert.IsType<StatusCodeResult>(Controller(service).Get(default)).StatusCode);
    }

    [Fact]
    public async Task StableEmptyLineupReturnsOk()
    {
        using var service = Service(_ => []);
        await service.RefreshSnapshotAsync(default);

        AssertEmptyLineupOk(service);
    }

    [Fact]
    public async Task ReversedM3uImportTimesLeaveGroupsPartialUntilTheNextImport()
    {
        var reads = 0;
        using var service = Service(_ => [_m3u], onReadM3u: () => Interlocked.Increment(ref reads));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        _import.StartTimeUtc = _start.AddMinutes(11);
        _import.EndTimeUtc = _start.AddMinutes(10);
        await service.RefreshSnapshotAsync(default);
        await service.RefreshSnapshotAsync(default);

        Assert.Equal(1, reads);
        AssertPartial(service.GetLineup(_viewer, default));
    }

    [Theory]
    [InlineData("first")]
    [InlineData("third")]
    public async Task UnreadableM3uCacheCannotHideAConflictInTheSamePlaylist(string missingHost)
    {
        const string playlist = "news.example";
        using var service = Service(_ => [_m3u],
            configuredTuners: [Playlist("first", playlist), Playlist("second", playlist), Playlist("third", playlist)]);
        WriteHostCache("second", _m3u, "News", _start.AddMinutes(1));
        WriteHostCache("third", _m3u, "News", _start.AddMinutes(1));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        AdvanceGuideTimes(10);
        WriteHostCache("first", _m3u, "News", _start.AddMinutes(6));
        WriteHostCache("second", _m3u, missingHost == "first" ? "News" : "Movies", _start.AddMinutes(6));
        WriteHostCache("third", _m3u, "Music", _start.AddMinutes(6));
        File.Delete(Path.Combine(_cache.FullName, missingHost + "_channels"));

        await service.RefreshSnapshotAsync(default);

        AssertPartial(service.GetLineup(_viewer, default));
    }

    [Fact]
    public async Task SharedPlaylistKeepsGroupsBlankUntilBothCachesAgree()
    {
        var first = Playlist("first", "news.example");
        var second = Playlist("second", "news.example");
        var third = Playlist("third", "movies.example");
        _m3u.ExternalId = CreateM3uChannelId(first);
        var other = Channel(CreateM3uChannelId(third));
        using var service = Service(_ => [_m3u, other], configuredTuners: [first, second, third]);
        WriteHostCache("second", _m3u, "News", _start.AddMinutes(1));
        WriteHostCache("third", other, "Movies", _start.AddMinutes(1));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (other, "Movies"));

        AdvanceGuideTimes(10);
        WriteCache("News", 6);
        File.Delete(Path.Combine(_cache.FullName, "second_channels"));
        WriteHostCache("third", other, "Movies", _start.AddMinutes(6));
        await service.RefreshSnapshotAsync(default);

        var lineup = service.GetLineup(_viewer, default);
        AssertPartial(lineup, (other, "Movies"));
        Assert.Equal(2, lineup!.Channels.Length);

        WriteHostCache("second", _m3u, "Sports", _start.AddMinutes(7));
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (other, "Movies"));

        AdvanceGuideTimes(15);
        WriteCache("Sports", 11);
        WriteHostCache("second", _m3u, "Sports", _start.AddMinutes(11));
        WriteHostCache("third", other, "Movies", _start.AddMinutes(11));
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "Sports"), (other, "Movies"));
    }

    [Fact]
    public async Task GuideRequestKeepsItsLineupWhenTheGroupSnapshotMovesToANewImport()
    {
        var holdViewer = false;
        var lineupLookups = 0;
        var viewerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var limit = TimeSpan.FromSeconds(5);
        using var service = Service(userId =>
        {
            if (userId == _viewer && holdViewer)
            {
                Interlocked.Increment(ref lineupLookups);
                viewerEntered.TrySetResult();
                resume.Task.WaitAsync(limit).GetAwaiter().GetResult();
            }
            return [_m3u];
        }, configuredTuners: SeparatePlaylists());
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        holdViewer = true;
        var request = Task.Run(() => service.GetLineup(_viewer, default));
        try
        {
            await viewerEntered.Task.WaitAsync(limit);
            AdvanceGuideTimes(10);
            WriteCache("News", 6);
            WriteHostCache("second", _m3u, "Sports", _start.AddMinutes(6));
            await service.RefreshSnapshotAsync(default);

            AdvanceGuideTimes(15);
            WriteCache("Sports", 11);
            WriteHostCache("second", Channel("m3u_other"), "Movies", _start.AddMinutes(11));
            await service.RefreshSnapshotAsync(default);
        }
        finally
        {
            resume.TrySetResult();
            // Observe a request failure without masking an exception from the refresh setup.
            await ((Task)request).WaitAsync(limit).ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        var result = await request.WaitAsync(limit);
        AssertPartial(result);
        Assert.Single(result!.Channels);
        Assert.Equal(1, lineupLookups);

        holdViewer = false;
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "Sports"));
    }

    [Fact]
    public async Task ANewSnapshotRetainsPreviousGroupsWhenATunerIsUnavailable()
    {
        var other = Channel("m3u_other");
        using var service = Service(_ => [_m3u, other], configuredTuners: SeparatePlaylists());
        await service.RefreshSnapshotAsync(default);
        AssertPartial(service.GetLineup(_viewer, default), (_m3u, "News"));

        AdvanceGuideTimes(10);
        WriteHostCache("second", other, "Movies", _start.AddMinutes(6));
        await service.RefreshSnapshotAsync(default);

        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"), (other, "Movies"));
    }

    [Fact]
    public async Task ARejectedGroupSetCannotCarryForwardObsoleteGroups()
    {
        using var service = Service(_ => [_m3u]);
        await service.RefreshSnapshotAsync(default);
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "News"));

        AdvanceGuideTimes(10);
        var repeatedRows = Enumerable.Range(0, 257)
            .Select(index => new { Id = _m3u.ExternalId, ChannelGroup = $"Group {index}" });
        WriteCacheJson("first", JsonSerializer.Serialize(repeatedRows), _start.AddMinutes(6));

        await service.RefreshSnapshotAsync(default);

        AssertPartial(service.GetLineup(_viewer, default));
    }

    [Fact]
    public async Task M3uGroupsPublishWhileTheParallelXtreamReadIsPendingAtStartup()
    {
        var limit = TimeSpan.FromSeconds(10);
        var m3uStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewerLookups = 0;
        var m3uReads = 0;
        var hiddenXtream = Channel("xtream_hidden");
        using var service = Service(userId =>
        {
            if (userId == _viewer) viewerLookups++;
            return userId == _viewer ? [_m3u, _native] : [_m3u, _native, hiddenXtream];
        }, onReadM3u: () =>
        {
            Interlocked.Increment(ref m3uReads);
            m3uStarted.TrySetResult();
            _started.Task.WaitAsync(limit).GetAwaiter().GetResult();
        });

        var refresh = service.RefreshSnapshotAsync(default);
        try
        {
            await Task.WhenAll(m3uStarted.Task, _started.Task).WaitAsync(limit);
            using var publishDeadline = new CancellationTokenSource(limit);
            var provisional = await WaitForLineupAsync(service, publishDeadline.Token, partial: true);
            Assert.False(refresh.IsCompleted);
            AssertXtreamPending(provisional, (_m3u, "News"));
            Assert.Equal(2, provisional.Channels.Length);
            Assert.Equal(1, viewerLookups);

            viewerLookups = 0;
            _pending.SetResult([XtreamStation(_native.ExternalId, "New"), XtreamStation(hiddenXtream.ExternalId, "Hidden")]);

            await refresh.WaitAsync(limit);
            var tunerReads = (M3u: m3uReads, Xtream: _calls);
            var response = Assert.IsType<OkObjectResult>(Controller(service).Get(default));
            AssertComplete(Assert.IsType<ChannelGroupResult>(response.Value), (_m3u, "News"), (_native, "New"));
            Assert.Equal(1, viewerLookups);
            Assert.Equal(tunerReads, (m3uReads, _calls));
        }
        finally
        {
            _started.TrySetResult();
            _pending.TrySetResult([]);
            await refresh.WaitAsync(limit).ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    [Fact]
    public async Task GuideKeepsSavedGroupsWhileTheWorkerIsReadingGuideHistory()
    {
        var limit = TimeSpan.FromSeconds(5);
        var historyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHistory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockHistory = false;
        using var service = Service(_ => [_m3u], onReadImport: () =>
        {
            if (!blockHistory) return;
            historyEntered.TrySetResult();
            releaseHistory.Task.GetAwaiter().GetResult();
        });
        await service.RefreshSnapshotAsync(default);
        _taskExecuting?.Invoke(_refreshTask, new GenericEventArgs<IScheduledTaskWorker>(_refreshTask!));
        _import = CreateNextGuideResult(10);
        WriteCache("Sports", 6);
        blockHistory = true;

        var refresh = Task.Run(() => service.RefreshSnapshotAsync(default));
        Task refreshFinished;
        Task<ChannelGroupResult?>? request = null;
        try
        {
            await historyEntered.Task.WaitAsync(limit);
            request = Task.Run(() => service.GetLineup(_viewer, default));
            AssertPartial(await request.WaitAsync(limit), (_m3u, "News"));
            Assert.False(refresh.IsCompleted);
        }
        finally
        {
            releaseHistory.TrySetResult();
            refreshFinished = refresh.WaitAsync(limit);
            await refreshFinished.ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (request is not null)
                await ((Task)request).WaitAsync(limit).ConfigureAwait(
                    ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        await refreshFinished;
        AssertComplete(service.GetLineup(_viewer, default), (_m3u, "Sports"));
    }

}
