using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Dto;

namespace Moonfin.LiveTv
{
    internal sealed class ChannelGroupResult
    {
        private List<string>? _ambiguousChannelIds;
        internal bool PartialRequest { get; init; }

        [JsonPropertyName("supported")] public bool Supported { get; private set; }
        [JsonPropertyName("partial")] public bool Partial => PartialRequest ||
            UnresolvedChannelIds is { Count: > 0 } || _ambiguousChannelIds is { Count: > 0 };
        [JsonIgnore]
        public Dictionary<string, string[]> Groups { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal);
        [JsonPropertyName("channels")] public object[] Channels { get; private set; } = Array.Empty<object>();

        public void SetChannels(IEnumerable<BaseItemDto> channels)
        {
            var visibleChannels = channels.Select(channel =>
            {
                var id = channel.Id.ToString("N");
                return new
                {
                    Id = id, channel.Name, channel.ChannelNumber, channel.ServerId,
                    Type = Convert.ToString(channel.Type), MediaType = Convert.ToString(channel.MediaType),
                    channel.ImageTags, channel.UserData,
                    groups = Groups.TryGetValue(id, out var labels) ? labels : Array.Empty<string>()
                };
            }).ToArray();
            Channels = visibleChannels;
            Supported = visibleChannels.Any(channel => channel.groups.Length != 0);

            // Jellyfin applies the viewer's visibility rules when producing the channel DTOs.
            if (UnresolvedChannelIds is { Count: > 0 } || _ambiguousChannelIds is { Count: > 0 })
            {
                var visibleIds = visibleChannels.Select(channel => channel.Id).ToHashSet(StringComparer.Ordinal);
                UnresolvedChannelIds?.RemoveAll(id => !visibleIds.Contains(id));
                _ambiguousChannelIds?.RemoveAll(id => !visibleIds.Contains(id));
            }
        }

        // Include only IDs we couldn't match in a partial result.
        // The other channels were checked, even if they have no group.
        [JsonPropertyName("unresolvedChannelIds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? UnresolvedChannelIds { get; set; }

        internal void MarkChannelPartial(string id, bool mayReusePreviousGroups)
        {
            UnresolvedChannelIds ??= new List<string>();
            if (mayReusePreviousGroups) UnresolvedChannelIds.Add(id);
            else (_ambiguousChannelIds ??= new List<string>()).Add(id);
        }
    }

    internal sealed class ChannelGroupSnapshot
    {
        internal const int MaxSharedChannels = 100_000;
        private const int MaxGroupsPerChannel = 256;
        internal readonly record struct Source(string? HostId, string ExternalId, HashSet<string> Groups, Guid? Playlist);

        private readonly HashSet<string> _visibleIds;
        private readonly Dictionary<string, Source> _channels = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Guid?> _ambiguous = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _incompleteGroups = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _reused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string>? _recoveredPlaylistConflicts;
        private bool _conflictHistoryOverflow;
        public bool MissingTuner { get; set; }

        // A conflict confined to one M3U playlist can recover when that playlist has a complete read.
        public bool UpdateConflicts(IDictionary<string, Guid?> known, bool overflow = false, int limit = MaxSharedChannels)
        {
            var knownCount = known.Count;
            if (knownCount != 0)
            {
                foreach (var id in _visibleIds)
                {
                    if (!known.TryGetValue(id, out var playlist)) continue;
                    if (!_reused.Contains(id) && IsVerified(id) &&
                        (!MissingTuner || (playlist != null && playlist == _channels[id].Playlist)))
                    {
                        known.Remove(id);
                        knownCount--;
                        if (MissingTuner)
                            (_recoveredPlaylistConflicts ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(id);
                    }
                    else
                    {
                        if (playlist != null && _channels.TryGetValue(id, out var observed) && observed.Playlist != playlist)
                            playlist = null;
                        _ambiguous.TryAdd(id, playlist);
                    }
                }
            }
            foreach (var (id, playlist) in _ambiguous)
            {
                if (known.TryGetValue(id, out var previousPlaylist))
                {
                    if (playlist != previousPlaylist) known[id] = null;
                }
                else if (knownCount < limit)
                {
                    known.Add(id, playlist);
                    knownCount++;
                }
                else overflow = true;
            }
            _conflictHistoryOverflow = overflow;
            return overflow;
        }

        public ChannelGroupSnapshot(IEnumerable<string> visibleIds) =>
            _visibleIds = new HashSet<string>(visibleIds, StringComparer.OrdinalIgnoreCase);

        public bool Covers(IEnumerable<string> visibleIds) => _visibleIds.IsSupersetOf(visibleIds);

        public int ChannelCount => _visibleIds.Count;

        public bool CanShare => ChannelCount <= MaxSharedChannels;

        public bool IncludesVisibleId(string? id) =>
            !string.IsNullOrEmpty(id) && _visibleIds.Contains(id) && !_reused.Contains(id);

        public bool HasVerifiedGroups => _visibleIds.All(IsVerified);

        private bool HasExactGroups(string id) => !_incompleteGroups.Contains(id) &&
            _channels.TryGetValue(id, out var source) && source.ExternalId == id;

        // Once history was dropped, an unverified station could have a forgotten conflict.
        private bool IsAmbiguous(string id) => _ambiguous.ContainsKey(id) ||
            (_conflictHistoryOverflow && _visibleIds.Contains(id) && !_reused.Contains(id) &&
                _recoveredPlaylistConflicts?.Contains(id) != true &&
                (MissingTuner || !HasExactGroups(id)));

        private bool IsVerified(string id) => !IsAmbiguous(id) && HasExactGroups(id);

        public void RetainVerifiedGroups(Dictionary<string, Source> verified, Queue<string> retainedOrder)
        {
            foreach (var id in _visibleIds)
            {
                if (_reused.Contains(id) || verified.ContainsKey(id) || !IsVerified(id)) continue;
                if (verified.Count == MaxSharedChannels) verified.Remove(retainedOrder.Dequeue());
                verified.Add(id, _channels[id]);
                retainedOrder.Enqueue(id);
            }
        }

        public void ReuseVerifiedGroups(Dictionary<string, Source> verified, IReadOnlyDictionary<string, Guid?> conflicts)
        {
            foreach (var id in _visibleIds)
            {
                if (conflicts.ContainsKey(id) || !verified.TryGetValue(id, out var source)) continue;
                _channels.Add(id, source);
                _reused.Add(id);
            }
        }

        public void Add(string? hostId, string? externalId, IEnumerable<string>? labels, Guid? playlist = null)
        {
            if (externalId == null || !IncludesVisibleId(externalId)) return;
            if (_ambiguous.TryGetValue(externalId, out var conflictingPlaylist))
            {
                if (conflictingPlaylist != playlist) _ambiguous[externalId] = null;
                return;
            }
            if (!_channels.TryGetValue(externalId, out var source))
            {
                source = new Source(hostId, externalId, new HashSet<string>(StringComparer.Ordinal), playlist);
                _channels.Add(externalId, source);
            }
            else if (source.HostId != hostId || source.ExternalId != externalId)
            {
                // Two complete M3U caches for the same playlist may agree on the exact station.
                var samePlaylist = playlist != null && source.ExternalId == externalId && source.Playlist == playlist;
                if (!_incompleteGroups.Contains(externalId) && samePlaylist &&
                    source.Groups.SetEquals((labels ?? Array.Empty<string>()).Where(label => !string.IsNullOrWhiteSpace(label)).Select(label => label.Trim())))
                    return;
                _channels.Remove(externalId);
                _ambiguous.Add(externalId, samePlaylist ? playlist : null);
                return;
            }

            if (labels == null) return;
            foreach (var label in labels)
            {
                if (string.IsNullOrWhiteSpace(label)) continue;
                var name = label.Trim();
                if (source.Groups.Count == MaxGroupsPerChannel && !source.Groups.Contains(name))
                {
                    _incompleteGroups.Add(externalId);
                    continue;
                }
                source.Groups.Add(name);
            }
        }

        public void AddVisibleChannelsTo(ChannelGroupResult result, IEnumerable<(string ClientId, string ExternalId)> channels)
        {
            foreach (var channel in channels)
            {
                var externalId = channel.ExternalId;
                var ambiguous = externalId != null && IsAmbiguous(externalId);
                if (string.IsNullOrEmpty(externalId) || ambiguous ||
                    !_channels.TryGetValue(externalId, out var source) || source.ExternalId != externalId)
                {
                    // The tuner may return no channels after losing its cache.
                    // A duplicate channel ID has no safe group. Only a missing tuner result
                    // can reuse the viewer's previous group.
                    result.MarkChannelPartial(channel.ClientId, mayReusePreviousGroups: !ambiguous);
                    continue;
                }
                if (_incompleteGroups.Contains(externalId))
                    result.MarkChannelPartial(channel.ClientId, mayReusePreviousGroups: true);
                if (source.Groups.Count > 0)
                    result.Groups[channel.ClientId] = source.Groups.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            }
        }
    }

    // Overlapping requests can share a tuner read if it covers their channels.
    internal sealed class ChannelGroupReader
    {
        private sealed class WaitingReaders
        {
            public ((long Generation, long CompletedAt)? Import, long Revision, ChannelGroupSnapshot Snapshot)? Completed { get; set; }
        }

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1);
        private readonly ConcurrentDictionary<string, Guid?> _conflicts = new(StringComparer.OrdinalIgnoreCase);
        private bool _conflictHistoryOverflow;
        private readonly Dictionary<string, ChannelGroupSnapshot.Source> _verified = new(StringComparer.Ordinal);
        private readonly Queue<string> _retainedOrder = new();
        private WaitingReaders _waitingReaders = new();
        private ChannelGroupSnapshot? _lastRead;
        private (long Generation, long CompletedAt)? _lastImport;
        private (long Generation, long CompletedAt)? _verifiedImport;
        private bool _lastReadVerified;
        private long _sourceReadRevision;

        // Partial responses must check conflict history without waiting for the reader gate.
        public bool CanReusePreviousGroups(string externalId) =>
            !Volatile.Read(ref _conflictHistoryOverflow) && !_conflicts.ContainsKey(externalId);

        public async Task<ChannelGroupSnapshot> GetAsync(
            IEnumerable<string> visibleIds, (long Generation, long CompletedAt)? import, Func<bool> importCurrent,
            Func<ChannelGroupSnapshot, CancellationToken, Task> read, CancellationToken token, bool reuseVerifiedImport = false,
            CancellationToken? sourceCompletionToken = null)
        {
            var previous = Volatile.Read(ref _lastRead);
            var waiting = Volatile.Read(ref _waitingReaders);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (!importCurrent()) return new ChannelGroupSnapshot(visibleIds);
                if (reuseVerifiedImport && _verifiedImport != import)
                {
                    _verified.Clear();
                    _retainedOrder.Clear();
                    _verifiedImport = import;
                }
                var cacheImport = reuseVerifiedImport && import is { CompletedAt: > 0 };
                if (_lastRead != null && _lastImport == import &&
                    (_lastRead != previous || (cacheImport && _lastReadVerified)) && _lastRead.Covers(visibleIds))
                    return _lastRead;
                if (waiting.Completed is { } completed && completed.Import == import &&
                    completed.Revision == _sourceReadRevision && completed.Snapshot.Covers(visibleIds))
                    return completed.Snapshot;

                var current = new ChannelGroupSnapshot(visibleIds);
                if (cacheImport && _verified.Count != 0)
                    current.ReuseVerifiedGroups(_verified, _conflicts);
                var fullyVerified = cacheImport && current.HasVerifiedGroups;
                if (!fullyVerified)
                {
                    // The viewer can cancel while waiting for the gate, but an active
                    // M3U read may finish and retain groups after the viewer times out.
                    token.ThrowIfCancellationRequested();
                    var sourceToken = sourceCompletionToken ?? token;
                    await read(current, sourceToken).ConfigureAwait(false);
                    sourceToken.ThrowIfCancellationRequested();
                    if (!importCurrent()) return new ChannelGroupSnapshot(visibleIds);
                    Volatile.Write(ref _conflictHistoryOverflow, current.UpdateConflicts(_conflicts, _conflictHistoryOverflow));
                    _sourceReadRevision++;
                    if (cacheImport && current.CanShare)
                    {
                        current.RetainVerifiedGroups(_verified, _retainedOrder);
                        fullyVerified = current.HasVerifiedGroups;
                    }
                }
                _lastImport = import;
                _lastReadVerified = fullyVerified;
                var share = _verified.Count + current.ChannelCount <= ChannelGroupSnapshot.MaxSharedChannels;
                Volatile.Write(ref _lastRead, share ? current : null);
                if (!share && current.CanShare)
                {
                    // Only viewers already waiting can reuse this read. Later callers can retry missing stations.
                    var waitingReaders = Interlocked.Exchange(ref _waitingReaders, new WaitingReaders());
                    waitingReaders.Completed = (import, _sourceReadRevision, current);
                }
                return current;
            }
            finally { _gate.Release(); }
        }
    }
}
