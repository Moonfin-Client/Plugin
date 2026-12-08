using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Data.Events;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moonfin.LiveTv;

namespace Moonfin.Server.Services;

public sealed class LiveTvChannelGroupsService(
    ILiveTvManager liveTv, ITunerHostManager tuners, IServerConfigurationManager config,
    IUserManager users, ITaskManager tasks, ILogger<LiveTvChannelGroupsService> logger,
    IHostApplicationLifetime lifetime, IDtoService dtos) : IDisposable
{
    // Each tuner type keeps its own snapshots and retained channel groups.
    private readonly ChannelGroupReader _m3uReader = new();
    private readonly ChannelGroupReader _xtreamReader = new();
    private readonly GuideImportTracker _guideImport = new(tasks);
    private bool _refreshXtreamCache;
    private static readonly TimeSpan GuideSourceWait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan XtreamProviderWait = TimeSpan.FromSeconds(30);

    internal async Task<ChannelGroupResult> GetAsync(Guid userId, CancellationToken token)
    {
        var initial = _guideImport.State();
        (long Generation, long CompletedAt)? import = initial.Ready ? (initial.Generation, initial.CompletedAt) : null;
        bool ImportCurrent() => initial.Ready && _guideImport.State() == initial;
        var query = new LiveTvChannelQuery { UserId = userId, AddCurrentProgram = false };
        var options = new DtoOptions(false) { EnableImages = true, EnableUserData = true, AddCurrentProgram = false };
        var visible = liveTv.GetInternalChannels(query, options, token).Items;
        // Jellyfin moved the User type between 10.10 and 10.11.
        var viewer = new Lazy<object>(() => typeof(IUserManager).GetMethod(nameof(IUserManager.GetUserById), [typeof(Guid)])!
            .Invoke(users, [userId]) ?? throw new InvalidOperationException("Guide user is unavailable"));
        var channelsByXtream = ChannelsWithGroupSupport(visible).ToLookup(c => IsNativeXtreamChannel(c.ExternalId));
        var result = new ChannelGroupResult();

        void MarkUnavailable(ChannelGroupResult target, IEnumerable<(string ClientId, string ExternalId)> channels)
        {
            foreach (var channel in channels)
            {
                var reader = IsNativeXtreamChannel(channel.ExternalId) ? _xtreamReader : _m3uReader;
                target.MarkChannelPartial(channel.ClientId, reader.CanReusePreviousGroups(channel.ExternalId));
            }
        }

        async Task AddGroupsAsync(ChannelGroupReader reader, IEnumerable<(string ClientId, string ExternalId)> channels,
            Func<ChannelGroupSnapshot, CancellationToken, Task> read, bool reuseVerifiedImport = false,
            CancellationToken? sourceCompletionToken = null)
        {
            if (!channels.Any()) return;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(GuideSourceWait);
            var sourceRead = reader.GetAsync(channels.Select(c => c.ExternalId), import, ImportCurrent, read,
                deadline.Token, reuseVerifiedImport, sourceCompletionToken);
            try
            {
                var snapshot = await sourceRead.WaitAsync(deadline.Token);
                snapshot.AddVisibleChannelsTo(result, channels);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
            {
                MarkUnavailable(result, channels);
            }
            finally
            {
                if (sourceCompletionToken.HasValue && deadline.IsCancellationRequested)
                {
                    // A detached read can fault after the viewer has stopped waiting.
                    _ = sourceRead.ContinueWith(failed => logger.LogDebug(failed.Exception, "Could not complete the M3U channel group read"),
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
        }

        // Cache opens and JSON deserialization can block synchronously. Keep the
        // reader gate until completion so a slow import-current read can warm the cache.
        await AddGroupsAsync(_m3uReader, channelsByXtream[false],
            (snapshot, sourceToken) => Task.Run(() => ReadM3uAsync(snapshot, sourceToken), sourceToken),
            reuseVerifiedImport: true, sourceCompletionToken: lifetime.ApplicationStopping);
        await AddGroupsAsync(_xtreamReader, channelsByXtream[true],
            (snapshot, sourceToken) => ReadXtreamAsync(snapshot, ImportCurrent, sourceToken));
        if (ImportCurrent())
        {
            result.SetChannels(GetVisibleChannelDtos(visible, options, viewer));
            if (ImportCurrent()) return result;
        }

        // A refresh can replace channels while their groups or DTOs are being read.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = _guideImport.State();
            visible = liveTv.GetInternalChannels(query, options, token).Items;
            var refreshed = new ChannelGroupResult { PartialRequest = true, UnresolvedChannelIds = [] };
            MarkUnavailable(refreshed, ChannelsWithGroupSupport(visible));
            refreshed.SetChannels(GetVisibleChannelDtos(visible, options, viewer));
            if (before.Active && !visible.Select(channel => channel.Id).SequenceEqual(
                liveTv.GetInternalChannels(query, options, token).Items.Select(channel => channel.Id)))
                continue;
            if (_guideImport.State() == before) return refreshed;
        }
        return new ChannelGroupResult { PartialRequest = true };
    }

    // Jellyfin lists its built-in tuners under the service name "Emby".
    private static IEnumerable<(string ClientId, string ExternalId)> ChannelsWithGroupSupport(IEnumerable<BaseItem> visible)
    {
        foreach (var channel in visible.OfType<LiveTvChannel>())
        {
            if (channel.ServiceName == "Emby" && channel.ExternalId is { } id &&
                (id.StartsWith("m3u_", StringComparison.Ordinal) || IsNativeXtreamChannel(id)))
                yield return (channel.Id.ToString("N"), id);
        }
    }

    private IReadOnlyList<BaseItemDto> GetVisibleChannelDtos(IReadOnlyList<BaseItem> channels, DtoOptions options, Lazy<object> viewer)
    {
        if (channels.Count == 0) return [];

        // Jellyfin 12 adds skipVisibilityCheck; leave visibility checks enabled.
        var method = typeof(IDtoService).GetMethod(nameof(IDtoService.GetBaseItemDtos))!;
        object?[] args = method.GetParameters().Length == 4
            ? [channels, options, viewer.Value, null]
            : [channels, options, viewer.Value, null, false];
        return (IReadOnlyList<BaseItemDto>)method.Invoke(dtos, args)!;
    }

    private async Task ReadM3uAsync(ChannelGroupSnapshot result, CancellationToken token)
    {
        var worker = tasks.ScheduledTasks.FirstOrDefault(task => task.ScheduledTask.Key == "RefreshGuide");
        var import = worker?.LastExecutionResult;
        if (worker != null && import?.Status != TaskCompletionStatus.Completed)
        {
            result.MissingTuner = true;
            return;
        }
        var configured = ((LiveTvOptions)config.GetConfiguration("livetv")).TunerHosts;
        // Read the imported M3U lineup instead of downloading the playlist again.
        // Jellyfin's tuner may refetch it even with caching enabled.
        // Jellyfin derives M3U channel IDs from the playlist URL and stream URL, not the tuner ID.
        // When two tuners share a playlist, an unreadable cache can hide a conflicting source.
        foreach (var sources in configured.Where(host => IsM3u(host.Type)).GroupBy(host => host.Url, StringComparer.Ordinal))
        {
            var caches = new List<(string HostId, ImportedM3uChannel[] Channels)>();
            foreach (var host in sources)
            {
                token.ThrowIfCancellationRequested();
                var channels = await ReadM3uCacheAsync(host, import, token);
                if (channels == null)
                {
                    result.MissingTuner = true;
                    caches.Clear();
                    break;
                }
                caches.Add((host.Id, channels.Where(channel => result.IncludesVisibleId(channel?.Id)).ToArray()));
            }

            if (caches.Count == 0) continue;
            // Keep conflict history bounded independently of playlist URL length.
            Guid? playlist = sources.Key == null ? null
                : new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(sources.Key)).AsSpan(0, 16));
            foreach (var (hostId, channels) in caches)
            {
                if (caches.Count == 1)
                {
                    foreach (var channel in channels)
                        result.Add(hostId, channel.Id, channel.ChannelGroup is { } group ? [group] : null,
                            playlist: playlist);
                    continue;
                }

                foreach (var station in channels.GroupBy(channel => channel.Id, StringComparer.Ordinal))
                    result.Add(hostId, station.Key, station.Select(channel => channel.ChannelGroup).OfType<string>(),
                        playlist: playlist);
            }
        }
    }

    private async Task<ImportedM3uChannel[]?> ReadM3uCacheAsync(TunerHostInfo host, TaskResult? import, CancellationToken token)
    {
        if (string.IsNullOrEmpty(host.Id) || Path.GetFileName(host.Id) != host.Id) return null;
        var path = Path.Combine(config.ApplicationPaths.CachePath, host.Id + "_channels");
        try
        {
            // Other Jellyfin operations can rewrite the cache without importing the lineup.
            var written = File.GetLastWriteTimeUtc(path);
            if (import != null && (written < import.StartTimeUtc || written > import.EndTimeUtc)) return null;
            var bytes = await File.ReadAllBytesAsync(path, token);
            if (File.GetLastWriteTimeUtc(path) != written) return null;
            return ReadImportedChannels(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogDebug("Could not read the imported M3U lineup for tuner {HostId}", host.Id);
            return null;
        }
    }

    private static ImportedM3uChannel[] ReadImportedChannels(ReadOnlySpan<byte> bytes)
    {
        // Jellyfin may leave extra bytes from an older, longer lineup on disk.
        // Read one complete array and reject a truncated one.
        var preamble = Encoding.UTF8.Preamble;
        if (bytes.StartsWith(preamble)) bytes = bytes[preamble.Length..];
        var reader = new Utf8JsonReader(bytes);
        return JsonSerializer.Deserialize<ImportedM3uChannel[]>(ref reader)
            ?? throw new JsonException("Expected an imported channel list");
    }

    private async Task ReadXtreamAsync(ChannelGroupSnapshot result, Func<bool> importCurrent, CancellationToken token)
    {
        try
        {
            var xtream = tuners.TunerHosts.FirstOrDefault(t => string.Equals(t.Type, "xtream-library", StringComparison.OrdinalIgnoreCase));
            if (xtream == null)
            {
                result.MissingTuner = true;
                return;
            }
            // Let the adapter warm its own cache after the viewer's deadline. The reader still
            // allows a single outstanding call and discards results for a canceled viewer.
            token.ThrowIfCancellationRequested();
            if (!importCurrent()) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            request.CancelAfter(XtreamProviderWait);
            List<ChannelInfo> channels;
            try
            {
                channels = await xtream.GetChannels(!_refreshXtreamCache, request.Token);
                _refreshXtreamCache = false;
            }
            finally
            {
                // The adapter can publish its cache even when the call fails or its result is discarded.
                _refreshXtreamCache |= !importCurrent() || request.IsCancellationRequested;
            }
            token.ThrowIfCancellationRequested();
            request.Token.ThrowIfCancellationRequested();
            foreach (var channel in channels)
                result.Add(channel.TunerHostId, channel.Id, [channel.ChannelGroup]);
        }
        catch (Exception) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            result.MissingTuner = true;
            logger.LogWarning("Could not read channel groups from Xtream Library");
        }
    }

    private static bool IsM3u(string type) => string.Equals(type, "m3u", StringComparison.OrdinalIgnoreCase);
    private static bool IsNativeXtreamChannel(string id) => id.StartsWith("xtream_", StringComparison.Ordinal);

    public void Dispose() => _guideImport.Dispose();

    private sealed class GuideImportTracker : IDisposable
    {
        private readonly ITaskManager _tasks;
        private readonly object _lock = new();
        private long _generation;
        private DateTime _startedAtUtc;

        public GuideImportTracker(ITaskManager tasks)
        {
            _tasks = tasks;
            tasks.TaskExecuting += OnTaskExecuting;
        }

        public (long Generation, long CompletedAt, bool Ready, bool Active) State()
        {
            lock (_lock)
            {
                var import = _tasks.ScheduledTasks.FirstOrDefault(task => task.ScheduledTask.Key == "RefreshGuide");
                if (import == null) return (_generation, 0, true, false);
                if (import.State != TaskState.Idle) return (_generation, 0, false, true);
                TaskResult? result;
                try
                {
                    result = import.LastExecutionResult;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return (_generation, 0, false, false);
                }
                // Jellyfin records the execution start after raising TaskExecuting and may publish
                // the result without raising TaskCompleted if writing its task history fails.
                if (_generation != 0 && (result == null || result.StartTimeUtc < _startedAtUtc)) return (_generation, 0, false, false);
                return (_generation, result?.EndTimeUtc.Ticks ?? 0, true, false);
            }
        }

        private void OnTaskExecuting(object? sender, GenericEventArgs<IScheduledTaskWorker> args)
        {
            if (args.Argument.ScheduledTask.Key != "RefreshGuide") return;
            lock (_lock)
            {
                _generation++;
                _startedAtUtc = DateTime.UtcNow;
            }
        }

        public void Dispose() => _tasks.TaskExecuting -= OnTaskExecuting;
    }

    private sealed record ImportedM3uChannel(string? Id, string? ChannelGroup);
}
