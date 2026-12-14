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
        private const int MaxGroupsPerChannel = 256;
        private readonly record struct Source(string? HostId, string ExternalId, HashSet<string> Groups, Guid? Playlist);

        private readonly HashSet<string> _visibleIds;
        private readonly Dictionary<string, Source> _channels = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _incompleteGroups = new HashSet<string>(StringComparer.Ordinal);
        private Dictionary<Guid, bool>? _playlistReads;
        private bool _withholdUnobservedGroups;
        public bool MissingTuner { get; set; }

        public ChannelGroupSnapshot(IEnumerable<string> visibleIds) =>
            _visibleIds = new HashSet<string>(visibleIds, StringComparer.OrdinalIgnoreCase);

        public bool IncludesVisibleId(string? id) => !string.IsNullOrEmpty(id) && _visibleIds.Contains(id);

        internal bool HasUnobservedStations =>
            _visibleIds.Any(id => !_channels.ContainsKey(id) && !_ambiguous.Contains(id));

        internal void RecordPlaylistRead(Guid playlist, bool complete) =>
            (_playlistReads ??= new Dictionary<Guid, bool>())[playlist] = complete;

        internal void CheckForMissingM3uStations()
        {
            if (MissingTuner || !HasUnobservedStations) return;
            MissingTuner = true;
            _withholdUnobservedGroups = true;
        }

        internal string[]? GetVerifiedGroups(string? id) => GetVerifiedGroups(id, out _);

        internal string[]? GetVerifiedGroups(string? id, out Guid? playlist)
        {
            playlist = null;
            if (string.IsNullOrEmpty(id) || _incompleteGroups.Contains(id) ||
                !_channels.TryGetValue(id, out var source) || source.ExternalId != id) return null;

            playlist = source.Playlist;
            return source.Groups.OrderBy(group => group, StringComparer.Ordinal).ToArray();
        }

        internal bool CanReusePreviousGroups(string id, Guid? playlist)
        {
            if (_ambiguous.Contains(id) || _incompleteGroups.Contains(id)) return false;
            var observed = _channels.ContainsKey(id);
            if (playlist is { } key && _playlistReads?.TryGetValue(key, out var complete) == true)
                return complete && observed;

            return observed || !_withholdUnobservedGroups;
        }

        private static bool GroupsMatchIgnoringPadding(HashSet<string> groups, IEnumerable<string> labels) =>
            groups.SetEquals(labels) || groups.Select(label => label.Trim()).ToHashSet(StringComparer.Ordinal)
                .SetEquals(labels.Select(label => label.Trim()));

        public void Add(string? hostId, string? externalId, IEnumerable<string>? labels, Guid? playlist = null)
        {
            if (externalId is null || !IncludesVisibleId(externalId) || _ambiguous.Contains(externalId)) return;
            if (!_channels.TryGetValue(externalId, out var source))
            {
                source = new Source(hostId, externalId, new HashSet<string>(StringComparer.Ordinal), playlist);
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
                    _ambiguous.Add(externalId);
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
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1);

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
