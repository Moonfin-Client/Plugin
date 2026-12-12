using System;
using System.Collections.Generic;

namespace Moonfin.Reclaimerr;

/// <summary>
/// What a leaving-soon entry or a protection applies to, in Reclaimerr's own ids: a title, and
/// optionally one movie version, season or episode of it.
/// </summary>
/// <param name="MediaType">"movie" or "series".</param>
public sealed record ReclaimerrTarget(string MediaType, int MediaId, int? MovieVersionId = null, int? SeasonId = null, int? EpisodeId = null)
{
    /// <summary>
    /// Whether a protection of <paramref name="protection"/> covers all of this target. A
    /// narrower protection, like one episode of a leaving season, doesn't, so the warning stays.
    /// </summary>
    public bool IsCoveredBy(ReclaimerrTarget protection)
    {
        if (protection.MediaType != MediaType || protection.MediaId != MediaId)
        {
            return false;
        }

        if (protection.MovieVersionId.HasValue && protection.MovieVersionId != MovieVersionId)
        {
            return false;
        }

        return protection.EpisodeId.HasValue
            ? protection.EpisodeId == EpisodeId
            : !protection.SeasonId.HasValue || protection.SeasonId == SeasonId;
    }
}

/// <summary>One entry of Reclaimerr's leaving-soon feed, with the item ids of one media server.</summary>
/// <param name="Source">"candidate", "manual" or "delete_request".</param>
/// <param name="CandidateId">The cleanup candidate behind the entry. A schedule made from one carries it too.</param>
public sealed record ReclaimerrEntry(ReclaimerrTarget Target, string? Source, int? CandidateId, DateTime LeavingAtUtc, IReadOnlyList<string> ItemIds);

/// <summary>One library item that is leaving, merged from every entry that names it.</summary>
public sealed class ReclaimerrLeaving
{
    private readonly List<ReclaimerrTarget> _targets = new List<ReclaimerrTarget>();

    internal ReclaimerrLeaving(string itemId, DateTime leavingAtUtc)
    {
        ItemId = itemId;
        LeavingAtUtc = leavingAtUtc;
    }

    public string ItemId { get; }

    /// <summary>The soonest date of the entries.</summary>
    public DateTime LeavingAtUtc { get; private set; }

    /// <summary>False when any entry can't be kept, since keeping the rest wouldn't save the item.</summary>
    public bool CanKeep { get; private set; } = true;

    public IReadOnlyList<ReclaimerrTarget> Targets => _targets;

    internal void Add(ReclaimerrEntry entry)
    {
        if (entry.LeavingAtUtc < LeavingAtUtc)
        {
            LeavingAtUtc = entry.LeavingAtUtc;
        }

        // Only an automatic cleanup is a household's to stop. A protection would also block a
        // job an admin scheduled or approved, and that job doesn't resume.
        CanKeep &= entry.Source == "candidate" && entry.CandidateId.HasValue;
        if (!_targets.Contains(entry.Target))
        {
            _targets.Add(entry.Target);
        }
    }
}
