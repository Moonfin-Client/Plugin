using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Data.Events;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Moonfin.LiveTv;

namespace Moonfin.Server.Services;

public sealed class LiveTvChannelGroupsService(
    ILiveTvManager liveTv, ITunerHostManager tuners, IServerConfigurationManager config,
    IUserManager users, ITaskManager tasks, ILogger<LiveTvChannelGroupsService> logger,
    IDtoService dtos) : IDisposable
{
    internal const string RefreshGuideTaskKey = "RefreshGuide";
    private const string M3uChannelIdPrefix = "m3u_";
    private static readonly TimeSpan DefaultTunerReadTimeout = TimeSpan.FromSeconds(30);
    // The refresh worker reads each tuner type independently and tracks its channel ID conflicts.
    private readonly ChannelGroupReader _m3uReader = new();
    private readonly ChannelGroupReader _xtreamReader = new();
    private readonly GuideImportTracker _guideImport = new(tasks);
    private readonly HashSet<string> _warnedM3uCacheFailures = new(StringComparer.Ordinal);
    private volatile Snapshot? _published;
    private bool _refreshXtreamCache;
    internal TimeSpan M3uReadTimeout { get; init; } = DefaultTunerReadTimeout;
    internal TimeSpan XtreamReadTimeout { get; init; } = DefaultTunerReadTimeout;

    internal ChannelGroupResult? GetLineup(Guid userId, CancellationToken token)
    {
        var snapshot = _published;
        if (snapshot is null) return null;

        var initialImport = snapshot.Import;
        var settled = initialImport.Successful && _guideImport.IsSettled(initialImport);
        var query = new LiveTvChannelQuery { UserId = userId, AddCurrentProgram = false };
        var options = new DtoOptions(false) { EnableImages = true, EnableUserData = true, AddCurrentProgram = false };
        token.ThrowIfCancellationRequested();
        var visible = liveTv.GetInternalChannels(query, options, token).Items;
        token.ThrowIfCancellationRequested();
        var lineup = GetVisibleChannelDtos(visible, options, userId);
        token.ThrowIfCancellationRequested();

        // The worker decides which memberships are safe to publish. Use the latest published
        // snapshot for the whole join, even if a new one arrived during the lineup lookup.
        snapshot = _published ?? snapshot;
        var partial = !settled || snapshot.Import != initialImport || !_guideImport.IsSettled(initialImport);
        if (lineup.Count == 0 && partial) return null;
        var result = new ChannelGroupResult { Partial = partial };
        var visibleIds = lineup.Select(channel => channel.Id).ToHashSet();
        foreach (var channel in GroupCapableChannels(visible))
        {
            token.ThrowIfCancellationRequested();
            if (!visibleIds.Contains(channel.Id)) continue;

            // A display-name edit within the same completed import does not replace the station.
            var membership = snapshot.Find(channel.Id, channel.ExternalId, channel.Name, allowRename: !partial);
            if (membership is null)
                result.Partial = true;
            else if ((snapshot.RetainedXtreamGroups?.GetValueOrDefault(channel.Id) ?? membership.Groups) is { Length: > 0 } groups)
                result.Groups[channel.Id.ToString("N")] = groups;
        }

        result.SetChannels(lineup, token);
        return result;
    }

    internal async Task RefreshSnapshotAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var initial = _guideImport.State();
        var previous = _published;
        if (!initial.Ready || (initial.Successful && initial.CompletedAt <= 0)) return;

        var sameImport = previous?.Import == initial ? previous : null;
        var resumedRecovery = !initial.Successful && sameImport is null ? previous : null;
        // Allow unfinished Xtream startup recovery after a failed or canceled guide refresh.
        if (resumedRecovery is { Import.Successful: true, StartupXtreamPending: false }) return;
        var startupXtreamPending = previous is null or { StartupXtreamPending: true };
        var retry = sameImport ?? resumedRecovery;

        // An observed refresh can complete earlier on the wall clock after a clock correction.
        if (previous is { Import.Successful: true } && previous.Import.Generation == initial.Generation &&
            previous.Import.CompletedAt > initial.CompletedAt) return;
        // At startup, readable caches can supply groups even if guide history is stale.
        // If an import fails after a successful snapshot, keep its M3U groups during Xtream recovery.
        var useCachedM3u = initial.Successful
            ? sameImport?.UseCachedM3u ?? (previous is null && initial.Generation == 0)
            : previous is null or { Import.Successful: false, UseCachedM3u: true };
        var readM3u = retry?.RetryM3u ?? true;
        // Recover existing Xtream stations even when guide history is missing or records a failed refresh.
        var readXtream = retry?.RetryXtream ?? true;
        if (!readM3u && !readXtream && resumedRecovery is null) return;

        bool ImportCurrent() => _guideImport.State() == initial;
        // Read the server lineup once to cover viewers who haven't opened the guide yet.
        // The snapshot contains only group memberships. Requests still query Jellyfin as the viewer.
        var allChannels = liveTv.GetInternalChannels(new LiveTvChannelQuery { AddCurrentProgram = false }, new DtoOptions(false), token).Items;
        if (!ImportCurrent()) return;

        var channelsByXtream = GroupCapableChannels(allChannels).ToLookup(channel => IsNativeXtreamChannel(channel.ExternalId));
        if (resumedRecovery is not null)
        {
            // Jellyfin may have imported more stations before the guide run failed.
            bool HasNewChannels(bool xtream) => channelsByXtream[xtream].Any(channel =>
                resumedRecovery.Find(channel.Id, channel.ExternalId, channel.Name) is null);
            readM3u |= HasNewChannels(false);
            readXtream |= HasNewChannels(true);
        }
        readM3u &= initial.Successful || useCachedM3u;
        var m3uChannels = readM3u ? channelsByXtream[false] : [];
        var xtreamChannels = readXtream ? channelsByXtream[true] : [];
        if (!useCachedM3u && !initial.HasValidTimeWindow && m3uChannels.Any())
        {
            logger.LogWarning("M3U channel groups require another Jellyfin guide refresh because the last refresh ended before it started");
            m3uChannels = [];
        }
        var m3uPlaylists = m3uChannels.ToLookup(channel => GetM3uPlaylistPrefix(channel.ExternalId));
        var recoverXtream = !initial.Successful && xtreamChannels.Any();
        var publishM3uFirst = m3uChannels.Any() && (recoverXtream || (previous is null && xtreamChannels.Any()));
        var memberships = new Dictionary<Guid, ChannelGroups>();
        void CollectGroups(Dictionary<Guid, ChannelGroups> groupsByChannel, ChannelGroupReader.ConflictHistory conflicts,
            ChannelGroupSnapshot? snapshot, IEnumerable<LiveTvChannel> channels, bool read)
        {
            foreach (var channel in channels)
            {
                var name = channel.Name;
                Guid? playlist = null;
                var groups = snapshot?.GetVerifiedGroups(channel.ExternalId, out playlist);
                if (groups is not null)
                {
                    groupsByChannel[channel.Id] = new(channel.ExternalId, name, groups, playlist);
                    continue;
                }
                if (previous?.Find(channel.Id, channel.ExternalId, name,
                    allowRename: sameImport is not null) is not { } saved) continue;

                // A timed-out retry provides no new evidence against groups verified for this import.
                var verified = sameImport is not null && saved.Verified;
                var reusable = snapshot is null ? verified :
                    conflicts.CanReusePreviousGroups(channel.ExternalId) &&
                    snapshot.CanReusePreviousGroups(channel.ExternalId, saved.Groups, saved.Playlist);
                if (!read || reusable)
                    groupsByChannel[channel.Id] = saved.Name == name && saved.Verified == verified
                        ? saved : saved with { Name = name, Verified = verified };
            }
        }

        void PublishSnapshot(Snapshot snapshot, ChannelGroupReader.ConflictHistory m3uConflicts,
            ChannelGroupReader.ConflictHistory xtreamConflicts, bool refreshXtreamCache = false)
        {
            token.ThrowIfCancellationRequested();
            _guideImport.PublishIfCurrent(initial, () =>
            {
                token.ThrowIfCancellationRequested();
                _m3uReader.PublishedConflicts = m3uConflicts;
                _xtreamReader.PublishedConflicts = xtreamConflicts;
                if (refreshXtreamCache) _refreshXtreamCache = true;
                _published = snapshot;
            });
        }

        Task<ChannelGroupSnapshot?> ReadXtreamGroupsAsync(IEnumerable<LiveTvChannel> channels) =>
            ReadGroupsAsync(_xtreamReader, channels, XtreamReadTimeout,
                (snapshot, sourceToken) => Task.Run(() => ReadXtreamAsync(snapshot, ImportCurrent, sourceToken), sourceToken),
                ImportCurrent, token);

        var xtreamRead = ReadXtreamGroupsAsync(recoverXtream ? [] : xtreamChannels);
        async Task<(ChannelGroupReader.ConflictHistory Conflicts, bool Retry, IReadOnlyDictionary<string, M3uFile>? Files)>
            ReadAndStageM3uAsync()
        {
            var (m3u, files) = await ReadM3uSnapshotAsync(m3uPlaylists, useCachedM3u ? null : initial,
                sameImport?.M3uFiles, ImportCurrent, token);
            var conflicts = _m3uReader.StageConflicts(m3u);
            var retry = m3uChannels.Any() && (m3u is null || m3u.MissingTuner);
            var retryFiles = retry ? files : null;
            CollectGroups(memberships, conflicts, m3u, channelsByXtream[false], readM3u);

            if (publishM3uFirst && (recoverXtream ||
                (!xtreamRead.IsCompleted && memberships.Values.Any(channel => channel.Groups.Length > 0))))
            {
                // A viewer may read this snapshot while the worker adds Xtream groups to memberships.
                var readyGroups = new Dictionary<Guid, ChannelGroups>(memberships);
                var knownXtreamConflicts = _xtreamReader.PublishedConflicts;
                CollectGroups(readyGroups, knownXtreamConflicts, null, channelsByXtream[true], read: false);
                PublishSnapshot(new Snapshot(initial, readyGroups, retry, RetryXtream: true,
                    M3uFiles: retryFiles, UseCachedM3u: useCachedM3u, RetainedXtreamGroups: sameImport?.RetainedXtreamGroups,
                    StartupXtreamPending: startupXtreamPending), conflicts, knownXtreamConflicts);
            }

            return (conflicts, retry, retryFiles);
        }

        var m3uRead = ReadAndStageM3uAsync();
        if (recoverXtream)
        {
            await m3uRead;
            if (!ImportCurrent()) return;
            xtreamRead = ReadXtreamGroupsAsync(xtreamChannels);
        }

        await Task.WhenAll(m3uRead, xtreamRead);
        if (!ImportCurrent()) return;
        var (m3uConflicts, retryM3u, retryFiles) = await m3uRead;
        var xtream = await xtreamRead;
        var xtreamConflicts = _xtreamReader.StageConflicts(xtream);
        CollectGroups(memberships, xtreamConflicts, xtream, channelsByXtream[true], readXtream);

        // A category lookup failure looks like an ungrouped station. Probe once when the Xtream
        // lineup gains stations or its known groups disappear, then allow an ungrouped lineup to settle.
        var recheckXtreamCategories = xtream is { MissingTuner: false } &&
            xtreamChannels.All(channel => memberships.TryGetValue(channel.Id, out var item) && item.Groups.Length == 0) &&
            (previous is null ||
                xtreamChannels.Any(channel =>
                    previous.Find(channel.Id, channel.ExternalId, channel.Name, allowRename: true) is null) ||
                previous.Channels.Values.Any(channel => IsNativeXtreamChannel(channel.ExternalId) && channel.Groups.Length > 0));
        // Keep these labels separate from observed memberships so the retry can settle on an empty result.
        Dictionary<Guid, string[]>? retainedXtreamGroups = null;
        if (recheckXtreamCategories && previous is not null)
        {
            foreach (var channel in xtreamChannels)
            {
                if (previous.Find(channel.Id, channel.ExternalId, channel.Name) is { Groups.Length: > 0 } saved)
                    (retainedXtreamGroups ??= [])[channel.Id] = saved.Groups;
            }
        }
        var retryXtream = recheckXtreamCategories || (xtreamChannels.Any() && (xtream is null || xtream.MissingTuner));
        var snapshot = new Snapshot(initial, memberships, RetryM3u: retryM3u, RetryXtream: retryXtream,
            M3uFiles: retryFiles, UseCachedM3u: useCachedM3u, RetainedXtreamGroups: retainedXtreamGroups,
            StartupXtreamPending: startupXtreamPending && retryXtream);
        PublishSnapshot(snapshot, m3uConflicts, xtreamConflicts, recheckXtreamCategories);
    }

    private async Task<(ChannelGroupSnapshot? M3u, IReadOnlyDictionary<string, M3uFile> Files)>
        ReadM3uSnapshotAsync(ILookup<Guid?, LiveTvChannel> m3uPlaylists,
            GuideImportState? import, IReadOnlyDictionary<string, M3uFile>? previousM3uFiles,
            Func<bool> importCurrent, CancellationToken token)
    {
        // Cache opens and JSON deserialization can block synchronously.
        var m3uFiles = previousM3uFiles is null
            ? new ConcurrentDictionary<string, M3uFile>(StringComparer.Ordinal)
            : new ConcurrentDictionary<string, M3uFile>(previousM3uFiles, StringComparer.Ordinal);
        var m3u = await ReadGroupsAsync(_m3uReader, m3uPlaylists.SelectMany(playlist => playlist), M3uReadTimeout,
            (snapshot, sourceToken) => Task.Run(
                () => ReadM3uAsync(snapshot, m3uPlaylists, import, previousM3uFiles, m3uFiles, sourceToken), sourceToken),
            importCurrent, token);
        // Keep a copy of completed reads if the timed-out worker can still change its file list.
        IReadOnlyDictionary<string, M3uFile> completedFiles = m3u is null
            ? new Dictionary<string, M3uFile>(m3uFiles.ToArray(), StringComparer.Ordinal)
            : m3uFiles;
        return (m3u, completedFiles);
    }

    private async Task<ChannelGroupSnapshot?> ReadGroupsAsync(ChannelGroupReader reader, IEnumerable<LiveTvChannel> channels,
        TimeSpan timeout, Func<ChannelGroupSnapshot, CancellationToken, Task> read, Func<bool> importCurrent,
        CancellationToken token)
    {
        if (!channels.Any()) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var sourceRead = reader.ReadAsync(channels.Select(c => c.ExternalId), importCurrent, read, deadline.Token);
        try
        {
            return await sourceRead.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (deadline.IsCancellationRequested)
            {
                // A tuner that ignores cancellation can fault after the refresh worker stops waiting.
                _ = sourceRead.ContinueWith(failed => logger.LogDebug(failed.Exception, "Could not complete the Live TV channel group read"),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    // Jellyfin lists its built-in tuners under the service name "Emby".
    private static IEnumerable<LiveTvChannel> GroupCapableChannels(IEnumerable<BaseItem> channels) => channels.OfType<LiveTvChannel>()
        .Where(channel => channel.ServiceName == "Emby" && channel.ExternalId is { } id &&
            (id.StartsWith(M3uChannelIdPrefix, StringComparison.Ordinal) || IsNativeXtreamChannel(id)));

    private IReadOnlyList<BaseItemDto> GetVisibleChannelDtos(IReadOnlyList<BaseItem> channels, DtoOptions options, Guid userId)
    {
        if (channels.Count == 0) return [];

        // Jellyfin moved the User type between 10.10 and 10.11.
        var viewer = typeof(IUserManager).GetMethod(nameof(IUserManager.GetUserById), [typeof(Guid)])!
            .Invoke(users, [userId]) ?? throw new InvalidOperationException("Guide user is unavailable");

        // Jellyfin 12 adds skipVisibilityCheck; leave visibility checks enabled.
        var method = typeof(IDtoService).GetMethod(nameof(IDtoService.GetBaseItemDtos))!;
        object?[] args = method.GetParameters().Length == 4
            ? [channels, options, viewer, null]
            : [channels, options, viewer, null, false];
        return (IReadOnlyList<BaseItemDto>)method.Invoke(dtos, args)!;
    }

    private async Task ReadM3uAsync(ChannelGroupSnapshot result, ILookup<Guid?, LiveTvChannel> importedPlaylists,
        GuideImportState? import, IReadOnlyDictionary<string, M3uFile>? previousFiles,
        ConcurrentDictionary<string, M3uFile> readFiles, CancellationToken token)
    {
        LiveTvOptions options;
        try
        {
            options = (LiveTvOptions)config.GetConfiguration("livetv");
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not read the Jellyfin Live TV configuration for M3U channel groups");
            result.MissingTuner = true;
            return;
        }
        var configured = options.TunerHosts;
        var hasUnknownPlaylist = importedPlaylists.Contains(null);
        // Read the imported M3U lineup instead of downloading the playlist again.
        // Jellyfin's tuner may refetch it even with caching enabled.
        // Jellyfin derives M3U channel IDs from the playlist URL and stream URL, not the tuner ID.
        // When two tuners share a playlist, an unreadable cache can hide a conflicting source.
        foreach (var sources in configured.Where(host => IsM3u(host.Type)).GroupBy(host => host.Url, StringComparer.Ordinal))
        {
            // Keep conflict history independent of playlist URL length.
            var playlist = sources.Key is { } url
                ? new M3uPlaylist(url.GetMD5(), new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(url)).AsSpan(0, 16)))
                : null;
            if (!hasUnknownPlaylist && playlist is not null && !importedPlaylists.Contains(playlist.ChannelIdPrefix)) continue;

            var caches = new List<(string HostId, ImportedM3uChannel[] Channels)>();
            var completePlaylist = true;
            foreach (var host in sources)
            {
                token.ThrowIfCancellationRequested();
                var channels = await ReadM3uCacheAsync(host, playlist, import, previousFiles, readFiles, token);
                if (channels == null)
                {
                    result.MissingTuner = true;
                    completePlaylist = false;
                    continue;
                }
                var matchingChannels = channels.Where(channel => channel?.Id is { } id && result.IncludesVisibleId(id) &&
                    (GetM3uPlaylistPrefix(id) is not { } prefix || prefix == playlist?.ChannelIdPrefix));
                caches.Add((host.Id, matchingChannels.ToArray()));
            }

            if (caches.Count == 0) continue;
            if (completePlaylist && playlist is not null) result.MarkPlaylistComplete(playlist.Id);

            foreach (var (hostId, channels) in caches)
            {
                if (caches.Count == 1)
                {
                    foreach (var channel in channels)
                        result.Add(hostId, channel.Id, channel.ChannelGroup is { } group ? [group] : null,
                            playlist: playlist?.Id, completePlaylist: completePlaylist);
                    continue;
                }

                foreach (var station in channels.GroupBy(channel => channel.Id, StringComparer.Ordinal))
                    result.Add(hostId, station.Key, station.Select(channel => channel.ChannelGroup).OfType<string>(),
                        playlist: playlist?.Id, completePlaylist: completePlaylist);
            }
        }
        result.CheckForMissingM3uStations();
    }

    private static Guid? GetM3uPlaylistPrefix(string id)
    {
        const int HashLength = 32;
        // Jellyfin uses the playlist and stream URL hashes.
        return id.Length == M3uChannelIdPrefix.Length + (2 * HashLength) &&
            Guid.TryParseExact(id.AsSpan(M3uChannelIdPrefix.Length, HashLength), "N", out var playlist) &&
            Guid.TryParseExact(id.AsSpan(M3uChannelIdPrefix.Length + HashLength), "N", out _) ? playlist : null;
    }

    private async Task<ImportedM3uChannel[]?> ReadM3uCacheAsync(TunerHostInfo host, M3uPlaylist? playlist,
        GuideImportState? import, IReadOnlyDictionary<string, M3uFile>? previousFiles,
        ConcurrentDictionary<string, M3uFile> readFiles, CancellationToken token)
    {
        if (string.IsNullOrEmpty(host.Id) || Path.GetFileName(host.Id) != host.Id) return null;
        // Prefer Jellyfin's native channel groups once available and keep this cache as a fallback.
        // https://github.com/jellyfin/jellyfin/pull/18770
        var path = Path.Combine(config.ApplicationPaths.CachePath, host.Id + "_channels");
        try
        {
            var cache = new FileInfo(path);
            if (!cache.Exists)
            {
                LogM3uCacheFailure(host.Id, "the cache file is missing or inaccessible");
                return null;
            }

            // Other Jellyfin operations can rewrite the cache without importing the lineup.
            var written = cache.LastWriteTimeUtc;
            if (import != null && (written.Ticks < import.StartedAt || written.Ticks > import.CompletedAt)) return null;
            var length = cache.Length;
            if (previousFiles?.GetValueOrDefault(path) is { } previous &&
                previous.Playlist == playlist && previous.WrittenAt == written && previous.Length == length)
            {
                readFiles[path] = previous;
                return previous.Channels;
            }

            var bytes = await File.ReadAllBytesAsync(path, token);
            cache.Refresh();
            if (!cache.Exists || cache.LastWriteTimeUtc != written || cache.Length != length) return null;
            var channels = ReadImportedChannels(bytes);
            token.ThrowIfCancellationRequested();
            readFiles[path] = new(written, length, channels, playlist);
            return channels;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogM3uCacheFailure(host.Id, ex is JsonException ? "the cache file could not be parsed" : "the cache file could not be read", ex);
            return null;
        }
    }

    private void LogM3uCacheFailure(string hostId, string reason, Exception? error = null)
    {
        // The M3U reader serializes cache reads, including a read that ran past its deadline.
        var level = _warnedM3uCacheFailures.Add(hostId) ? LogLevel.Warning : LogLevel.Debug;
        logger.Log(level, error, "Could not load the imported M3U lineup for tuner {HostId} because {Reason}", hostId, reason);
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
            // Keep one provider call in flight, even if it takes time to honor cancellation.
            token.ThrowIfCancellationRequested();
            if (!importCurrent()) return;
            List<ChannelInfo> channels;
            try
            {
                channels = await xtream.GetChannels(!_refreshXtreamCache, token);
                _refreshXtreamCache = false;
            }
            finally
            {
                // The adapter can publish its cache even when the call fails or its result is discarded.
                _refreshXtreamCache |= !importCurrent() || token.IsCancellationRequested;
            }
            token.ThrowIfCancellationRequested();
            foreach (var channel in channels)
                result.Add(channel.TunerHostId, channel.Id, [channel.ChannelGroup]);
            // One provider can fail while the adapter still returns stations from others.
            if (result.HasUnobservedStations)
            {
                result.MissingTuner = true;
                _refreshXtreamCache = true;
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            result.MissingTuner = true;
            logger.LogWarning("Could not read channel groups from Xtream Library");
        }
    }

    private static bool IsM3u(string type) => string.Equals(type, "m3u", StringComparison.OrdinalIgnoreCase);
    private static bool IsNativeXtreamChannel(string id) => id.StartsWith("xtream_", StringComparison.Ordinal);

    public void Dispose() => _guideImport.Dispose();

    private sealed record ChannelGroups(string ExternalId, string Name, string[] Groups, Guid? Playlist,
        bool Verified = true);

    private sealed record Snapshot(GuideImportState Import, IReadOnlyDictionary<Guid, ChannelGroups> Channels,
        bool RetryM3u, bool RetryXtream, IReadOnlyDictionary<string, M3uFile>? M3uFiles, bool UseCachedM3u,
        IReadOnlyDictionary<Guid, string[]>? RetainedXtreamGroups, bool StartupXtreamPending = false)
    {
        internal ChannelGroups? Find(Guid id, string externalId, string name, bool allowRename = false) =>
            Channels.TryGetValue(id, out var channel) && channel.ExternalId == externalId && (allowRename || channel.Name == name)
                ? channel : null;
    }

    private sealed record GuideImportState(long Generation, long CompletedAt, bool Ready, bool Successful, long StartedAt = 0)
    {
        public bool HasValidTimeWindow => StartedAt > 0 && StartedAt <= CompletedAt;
    }

    private sealed class GuideImportTracker : IDisposable
    {
        private readonly ITaskManager _tasks;
        private readonly object _lock = new();
        private long _generation;
        private TaskResult? _previousResult;
        private bool _previousResultKnown;
        private TaskResult? _completionEventResult;
        private volatile GuideImportState? _observed;

        public GuideImportTracker(ITaskManager tasks)
        {
            _tasks = tasks;
            tasks.TaskExecuting += OnTaskExecuting;
            tasks.TaskCompleted += OnTaskCompleted;
        }

        private IScheduledTaskWorker? FindGuideTask() =>
            _tasks.ScheduledTasks.FirstOrDefault(task => task.ScheduledTask.Key == RefreshGuideTaskKey);

        // Jellyfin can hold its history lock during a disk write. The viewer uses the worker's
        // last observation and the task's live state without taking either history lock.
        public bool IsSettled(GuideImportState published) =>
            FindGuideTask()?.State == TaskState.Idle && _observed == published &&
            Volatile.Read(ref _generation) == published.Generation;

        public GuideImportState State()
        {
            lock (_lock)
            {
                var import = FindGuideTask();
                if (import == null) return _observed = new(_generation, 0, true, false);
                var idle = import.State == TaskState.Idle;
                if (!TryReadResult(import, out var result)) return _observed = new(_generation, 0, false, false);

                // Jellyfin replaces the previous result object before writing history and raising
                // TaskCompleted. Use that identity through the idle gap, even if the write fails.
                var finished = _generation == 0 || (result != null && (_previousResultKnown
                    ? !ReferenceEquals(result, _previousResult)
                    : ReferenceEquals(result, _completionEventResult)));
                return _observed = new(_generation, result?.EndTimeUtc.Ticks ?? 0, idle && finished,
                    result?.Status == TaskCompletionStatus.Completed, result?.StartTimeUtc.Ticks ?? 0);
            }
        }

        public void PublishIfCurrent(GuideImportState expected, Action publish)
        {
            lock (_lock)
            {
                if (State() == expected) publish();
            }
        }

        private void OnTaskExecuting(object? sender, GenericEventArgs<IScheduledTaskWorker> args)
        {
            if (args.Argument.ScheduledTask.Key != RefreshGuideTaskKey) return;
            lock (_lock)
            {
                Interlocked.Increment(ref _generation);
                _previousResultKnown = TryReadResult(args.Argument, out _previousResult);
                _completionEventResult = null;
            }
        }

        private void OnTaskCompleted(object? sender, TaskCompletionEventArgs args)
        {
            if (args.Task?.ScheduledTask?.Key != RefreshGuideTaskKey) return;
            lock (_lock) _completionEventResult = args.Result;
        }

        private static bool TryReadResult(IScheduledTaskWorker task, out TaskResult? result)
        {
            try
            {
                result = task.LastExecutionResult;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result = null;
                return false;
            }
        }

        public void Dispose()
        {
            _tasks.TaskExecuting -= OnTaskExecuting;
            _tasks.TaskCompleted -= OnTaskCompleted;
        }
    }

    private sealed record M3uPlaylist(Guid ChannelIdPrefix, Guid Id);

    private sealed record M3uFile(DateTime WrittenAt, long Length, ImportedM3uChannel[] Channels,
        M3uPlaylist? Playlist);

    private sealed record ImportedM3uChannel(string? Id, string? ChannelGroup);
}
