using System;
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
        [JsonPropertyName("supported")] public bool Supported { get; private set; }
        [JsonPropertyName("partial")] public bool Partial { get; set; }
        [JsonIgnore]
        public Dictionary<string, string[]> Groups { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal);
        [JsonPropertyName("channels")] public object[] Channels { get; private set; } = Array.Empty<object>();

        public void SetChannels(IEnumerable<BaseItemDto> channels, CancellationToken token)
        {
            var visibleChannels = channels.Select(channel =>
            {
                token.ThrowIfCancellationRequested();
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
        }

        // An empty list tells the client to use the server's saved groups without restoring unverified labels from its own cache.
        [JsonPropertyName("unresolvedChannelIds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[]? UnresolvedChannelIds => Partial ? Array.Empty<string>() : null;
    }

    internal sealed class ChannelGroupSnapshot
    {
        private const int MaxTrackedConflicts = 100_000;
        private const int MaxGroupsPerChannel = 256;
        private readonly record struct Source(string? HostId, string ExternalId, HashSet<string> Groups, Guid? Playlist,
            bool CompletePlaylist);

        private readonly HashSet<string> _visibleIds;
        private readonly Dictionary<string, Source> _channels = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Guid?> _ambiguous = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _incompleteGroups = new HashSet<string>(StringComparer.Ordinal);
        private HashSet<Guid>? _completePlaylists;
        private HashSet<string>? _recoveredPlaylistConflicts;
        private bool _conflictHistoryOverflow;
        private bool _withholdUnobservedGroups;
        public bool MissingTuner { get; set; }

        // A conflict confined to one M3U playlist can recover when that playlist has a complete read.
        public bool UpdateConflicts(IDictionary<string, Guid?> known, bool overflow = false, int limit = MaxTrackedConflicts)
        {
            var knownCount = known.Count;
            HashSet<string>? recovered = null;
            if (knownCount != 0)
            {
                foreach (var id in _visibleIds)
                {
                    if (!known.TryGetValue(id, out var playlist)) continue;
                    if (IsVerified(id) && (!MissingTuner || (playlist != null && playlist == _channels[id].Playlist)))
                    {
                        if (MissingTuner)
                        {
                            // Keep the bounded history entry so a later retry can prove the same recovery.
                            (recovered ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(id);
                        }
                        else
                        {
                            known.Remove(id);
                            knownCount--;
                        }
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
            _recoveredPlaylistConflicts = recovered;
            _conflictHistoryOverflow = overflow;
            return overflow;
        }

        public ChannelGroupSnapshot(IEnumerable<string> visibleIds) =>
            _visibleIds = new HashSet<string>(visibleIds, StringComparer.OrdinalIgnoreCase);

        public bool IncludesVisibleId(string? id) => !string.IsNullOrEmpty(id) && _visibleIds.Contains(id);

        internal bool HasUnobservedStations =>
            _visibleIds.Any(id => !_channels.ContainsKey(id) && !_ambiguous.ContainsKey(id));

        internal void MarkPlaylistComplete(Guid playlist) =>
            (_completePlaylists ??= new HashSet<Guid>()).Add(playlist);

        internal void CheckForMissingM3uStations()
        {
            if (MissingTuner || !HasUnobservedStations) return;
            MissingTuner = true;
            _withholdUnobservedGroups = true;
        }

        private bool HasExactGroups(string id) => !_incompleteGroups.Contains(id) &&
            _channels.TryGetValue(id, out var source) && source.ExternalId == id && source.CompletePlaylist;

        // Once history was dropped, an unverified station could have a forgotten conflict.
        private bool IsAmbiguous(string id) => _ambiguous.ContainsKey(id) ||
            (_conflictHistoryOverflow && _visibleIds.Contains(id) &&
                _recoveredPlaylistConflicts?.Contains(id) != true &&
                (MissingTuner || !HasExactGroups(id)));

        private bool IsVerified(string id) => !IsAmbiguous(id) && HasExactGroups(id);

        internal string[]? GetVerifiedGroups(string? id) => GetVerifiedGroups(id, out _);

        internal string[]? GetVerifiedGroups(string? id, out Guid? playlist)
        {
            playlist = null;
            if (string.IsNullOrEmpty(id) || !IsVerified(id)) return null;
            var source = _channels[id];
            playlist = source.Playlist;
            return source.Groups.OrderBy(group => group, StringComparer.Ordinal).ToArray();
        }

        internal bool CanReusePreviousGroups(string id, string[] groups, Guid? playlist)
        {
            if (_incompleteGroups.Contains(id)) return false;
            if (!_channels.TryGetValue(id, out var source))
                return !_withholdUnobservedGroups && (playlist == null || _completePlaylists?.Contains(playlist.Value) != true);
            return source.CompletePlaylist || source.ExternalId != id || GroupsMatchIgnoringPadding(source.Groups, groups);
        }

        private static bool GroupsMatchIgnoringPadding(HashSet<string> groups, IEnumerable<string> labels) =>
            groups.SetEquals(labels) || groups.Select(label => label.Trim()).ToHashSet(StringComparer.Ordinal)
                .SetEquals(labels.Select(label => label.Trim()));

        public void Add(string? hostId, string? externalId, IEnumerable<string>? labels, Guid? playlist = null,
            bool completePlaylist = true)
        {
            if (externalId == null || !IncludesVisibleId(externalId)) return;
            if (_ambiguous.TryGetValue(externalId, out var conflictingPlaylist))
            {
                if (conflictingPlaylist != playlist) _ambiguous[externalId] = null;
                return;
            }
            if (!_channels.TryGetValue(externalId, out var source))
            {
                source = new Source(hostId, externalId, new HashSet<string>(StringComparer.Ordinal), playlist, completePlaylist);
                _channels.Add(externalId, source);
            }
            else if (source.HostId != hostId || source.ExternalId != externalId)
            {
                // Matching M3U caches can contribute all original labels for the same station.
                var samePlaylist = playlist != null && source.ExternalId == externalId && source.Playlist == playlist;
                if (!samePlaylist || _incompleteGroups.Contains(externalId) ||
                    !GroupsMatchIgnoringPadding(source.Groups,
                        (labels ?? Array.Empty<string>()).Where(label => !string.IsNullOrWhiteSpace(label))))
                {
                    _channels.Remove(externalId);
                    _ambiguous.Add(externalId, samePlaylist ? playlist : null);
                    return;
                }
            }

            if (labels == null) return;
            foreach (var label in labels)
            {
                if (string.IsNullOrWhiteSpace(label)) continue;
                if (source.Groups.Count == MaxGroupsPerChannel && !source.Groups.Contains(label))
                {
                    _incompleteGroups.Add(externalId);
                    continue;
                }
                source.Groups.Add(label);
            }
        }
    }

    // A timed-out background read can still be running when the next refresh starts.
    internal sealed class ChannelGroupReader
    {
        internal sealed record ConflictHistory(Dictionary<string, Guid?> Known, bool Overflow)
        {
            public bool CanReusePreviousGroups(string externalId) => !Overflow && !Known.ContainsKey(externalId);
        }

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1);
        internal ConflictHistory PublishedConflicts { get; set; } = new(new(StringComparer.OrdinalIgnoreCase), false);

        // The worker prepares conflicts off the request path and commits them only for a current import.
        internal ConflictHistory StageConflicts(ChannelGroupSnapshot? snapshot)
        {
            var previous = PublishedConflicts;
            if (snapshot is null) return previous;
            var known = new Dictionary<string, Guid?>(previous.Known, StringComparer.OrdinalIgnoreCase);
            return new(known, snapshot.UpdateConflicts(known, previous.Overflow));
        }

        public async Task<ChannelGroupSnapshot?> ReadAsync(IEnumerable<string> visibleIds, Func<bool> importCurrent,
            Func<ChannelGroupSnapshot, CancellationToken, Task> read, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (!importCurrent()) return null;

                var current = new ChannelGroupSnapshot(visibleIds);
                await read(current, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return importCurrent() ? current : null;
            }
            finally { _gate.Release(); }
        }
    }
}
