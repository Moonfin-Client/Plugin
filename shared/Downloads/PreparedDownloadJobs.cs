using System;
using System.Collections.Generic;
using System.Linq;

namespace Moonfin.Downloads;

public enum PreparedDownloadState
{
    Queued,
    Preparing,
    Ready,
    Failed,
}

/// <summary>What a client asked to download, once the server has checked it may.</summary>
public sealed class PreparedDownloadRequest
{
    public Guid UserId { get; init; }

    public Guid ItemId { get; init; }

    /// <summary>The name the browser saves the file under, such as Test Film (2020).mkv.</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>True when the video is re-encoded; those wait for a free conversion slot.</summary>
    public bool IsConversion { get; init; }

    public long EstimateBytes { get; init; }

    /// <summary>Runtime in 100-nanosecond ticks, which progress is measured against.</summary>
    public long? RunTimeTicks { get; init; }

    /// <summary>The ffmpeg arguments that write the file to the given path.</summary>
    public Func<string, string> Arguments { get; init; } = _ => string.Empty;
}

/// <summary>How one run ended: the finished file, or why it failed.</summary>
public sealed record PreparedDownloadResult(string? FilePath, long SizeBytes, string? FailureReason)
{
    public static PreparedDownloadResult Ready(string filePath, long sizeBytes) => new(filePath, sizeBytes, null);

    public static PreparedDownloadResult Failed(string reason) => new(null, 0, reason);
}

/// <summary>A running ffmpeg for one download.</summary>
public interface IPreparedDownloadRun
{
    /// <summary>Stops ffmpeg and returns once it has exited.</summary>
    void Stop();
}

/// <summary>Writes download files and removes them. The server's ffmpeg in production.</summary>
public interface IPreparedDownloadRunner
{
    IPreparedDownloadRun Start(
        string jobId,
        PreparedDownloadRequest request,
        Action<FfmpegProgress> progress,
        Action<PreparedDownloadResult> finished);

    void DeleteFiles(string jobId);
}

/// <summary>A download as its owner sees it when polling.</summary>
public sealed record PreparedDownloadView(
    string Id,
    Guid UserId,
    string FileName,
    PreparedDownloadState State,
    double Progress,
    int? RemainingSeconds,
    int? QueuePosition,
    long? SizeBytes,
    string? FilePath,
    string? FailureReason);

public enum PreparedDownloadStartOutcome
{
    Started,

    /// <summary>The user already has a download queued or being prepared.</summary>
    Busy,

    NotEnoughSpace,
}

public sealed record PreparedDownloadStart(PreparedDownloadStartOutcome Outcome, PreparedDownloadView? Job, SpaceCheck Space);

/// <summary>What a lookup found. Neither a view nor gone means no such download for this user.</summary>
public sealed record PreparedDownloadLookup(PreparedDownloadView? Job, bool Gone);

/// <summary>
/// Every download being prepared or kept for its owner: who may start one, the queue for
/// conversions, and when each file is deleted.
/// </summary>
public sealed class PreparedDownloadJobs
{
    /// <summary>A download nobody polls for this long is stopped; its tab was closed.</summary>
    public static readonly TimeSpan AbandonAfter = TimeSpan.FromMinutes(5);

    /// <summary>A file is kept this long after the last response that sent its end.</summary>
    public static readonly TimeSpan KeepAfterDelivery = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan KeepReady = TimeSpan.FromHours(24);

    public static readonly TimeSpan KeepFailed = TimeSpan.FromMinutes(30);

    /// <summary>How long a removed download still answers as gone rather than unknown.</summary>
    public static readonly TimeSpan KeepGone = TimeSpan.FromHours(24);

    /// <summary>
    /// Free space below which downloads being prepared stop: half the space a new download
    /// must leave free, so a sweep stops them before they reach it.
    /// </summary>
    public const long LowSpaceBytes = PreparedDownloadEstimate.ReserveBytes / 2;

    private readonly object _gate = new();
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly List<Job> _queue = new();
    private readonly Dictionary<string, Gone> _gone = new(StringComparer.Ordinal);

    // Conversions removed while ffmpeg may still be exiting: each keeps its slot until then.
    private readonly HashSet<Job> _stopping = new();
    private bool _lowOnSpace;
    private readonly IPreparedDownloadRunner _runner;
    private readonly Func<int> _conversionSlots;
    private readonly Func<DateTime> _utcNow;

    public PreparedDownloadJobs(IPreparedDownloadRunner runner, Func<int> conversionSlots, Func<DateTime> utcNow)
    {
        _runner = runner;
        _conversionSlots = conversionSlots;
        _utcNow = utcNow;
    }

    /// <param name="request">A download the server has already checked the user may make.</param>
    /// <param name="freeBytes">Free space where files are written, or null when it cannot be measured.</param>
    public PreparedDownloadStart Start(PreparedDownloadRequest request, long? freeBytes)
    {
        Job job;
        SpaceCheck space;
        bool launch;
        lock (_gate)
        {
            var busy = _jobs.Values.FirstOrDefault(j => j.Request.UserId == request.UserId && j.IsActive);
            if (busy is not null)
            {
                return new PreparedDownloadStart(PreparedDownloadStartOutcome.Busy, ViewLocked(busy), default);
            }

            space = PreparedDownloadEstimate.CheckSpace(request.EstimateBytes, freeBytes, PendingBytesLocked());
            if (!space.Enough)
            {
                return new PreparedDownloadStart(PreparedDownloadStartOutcome.NotEnoughSpace, null, space);
            }

            var now = _utcNow();
            job = new Job(Guid.NewGuid().ToString("N"), request) { LastPolled = now };
            _jobs[job.Id] = job;

            launch = !request.IsConversion || RunningConversionsLocked() < Slots();
            if (launch)
            {
                job.State = PreparedDownloadState.Preparing;
            }
            else
            {
                _queue.Add(job);
            }
        }

        if (launch)
        {
            Launch(job);
        }

        lock (_gate)
        {
            return new PreparedDownloadStart(PreparedDownloadStartOutcome.Started, ViewLocked(job), space);
        }
    }

    /// <summary>A lookup by the owning client, which also tells the server the client is still waiting.</summary>
    public PreparedDownloadLookup Poll(string id, Guid userId, bool isAdmin)
    {
        lock (_gate)
        {
            var lookup = FindLocked(id, userId, isAdmin, out var job);
            if (job is not null)
            {
                job.LastPolled = _utcNow();
            }

            return lookup;
        }
    }

    public PreparedDownloadLookup Find(string id, Guid userId, bool isAdmin)
    {
        lock (_gate)
        {
            return FindLocked(id, userId, isAdmin, out _);
        }
    }

    /// <summary>Stops the download if it is still being prepared and deletes its files.</summary>
    public PreparedDownloadLookup Cancel(string id, Guid userId, bool isAdmin)
    {
        PreparedDownloadLookup lookup;
        var removed = new List<Removed>();
        List<Job> promoted;
        lock (_gate)
        {
            lookup = FindLocked(id, userId, isAdmin, out var job);
            if (job is null)
            {
                return lookup;
            }

            RemoveLocked(job, removed);
            promoted = PromoteLocked();
        }

        Clean(removed);
        promoted.ForEach(Launch);
        return lookup;
    }

    /// <summary>A response that sent the end of the file finished; the deletion clock starts again.</summary>
    public void MarkDelivered(string id)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(id, out var job) && job.State == PreparedDownloadState.Ready)
            {
                job.Delivered = _utcNow();
            }
        }
    }

    /// <summary>What downloads being prepared or waiting will still write.</summary>
    public long PendingBytes()
    {
        lock (_gate)
        {
            return PendingBytesLocked();
        }
    }

    /// <summary>
    /// Removes what has waited too long: unpolled downloads, saved files and failures. Below
    /// <see cref="LowSpaceBytes"/> of free space it stops every download being prepared and
    /// starts none from the line until the space comes back.
    /// </summary>
    /// <param name="freeBytes">Free space where new files are written, or null when it cannot be measured.</param>
    /// <param name="freeBytesOf">
    /// Free space on the disk a download's files are written to, which differs from the new
    /// files' disk once the transcode folder moves; null when it cannot be measured.
    /// </param>
    public void Sweep(long? freeBytes = null, Func<string, long?>? freeBytesOf = null)
    {
        var removed = new List<Removed>();
        var stopped = new List<Removed>();
        List<Job> promoted;
        List<string> preparing;
        lock (_gate)
        {
            preparing = _jobs.Values.Where(j => j.State == PreparedDownloadState.Preparing).Select(j => j.Id).ToList();
        }

        // The estimates leave out what the server cannot measure, such as subtitles inside a film
        // and Jellyfin's own playback conversions on the same disk, so the disk itself is the
        // last check. It is read outside the lock: a disk that stops answering would otherwise
        // hold every request for every download.
        var low = preparing
            .Where(id => (freeBytesOf is null ? freeBytes : freeBytesOf(id)) < LowSpaceBytes)
            .ToHashSet(StringComparer.Ordinal);

        lock (_gate)
        {
            var now = _utcNow();

            _lowOnSpace = freeBytes < LowSpaceBytes;
            foreach (var job in _jobs.Values.Where(j => j.State == PreparedDownloadState.Preparing).ToList())
            {
                if (low.Contains(job.Id))
                {
                    job.State = PreparedDownloadState.Failed;
                    job.Failed = now;
                    job.FailureReason = "The server ran low on disk space";
                    job.StoppedForSpace = true;
                    if (job.Request.IsConversion)
                    {
                        _stopping.Add(job);
                    }

                    stopped.Add(new Removed(job, job.Run));
                    job.Run = null;
                }
            }

            foreach (var job in _jobs.Values.ToList())
            {
                var expired = job.State switch
                {
                    PreparedDownloadState.Queued or PreparedDownloadState.Preparing => now - job.LastPolled >= AbandonAfter,
                    PreparedDownloadState.Ready => now - job.Ready >= KeepReady
                        || (job.Delivered is { } delivered && now - delivered >= KeepAfterDelivery),
                    _ => now - job.Failed >= KeepFailed,
                };

                if (expired)
                {
                    RemoveLocked(job, removed);
                }
            }

            foreach (var gone in _gone.Where(g => now - g.Value.Since >= KeepGone).ToList())
            {
                _gone.Remove(gone.Key);
            }

            promoted = PromoteLocked();
        }

        Clean(removed);
        Clean(stopped);
        promoted.ForEach(Launch);
    }

    /// <summary>Stops every download and deletes every file, when the server shuts down.</summary>
    public void StopAll()
    {
        var removed = new List<Removed>();
        lock (_gate)
        {
            foreach (var job in _jobs.Values.ToList())
            {
                RemoveLocked(job, removed);
            }
        }

        Clean(removed);
    }

    private void Launch(Job job)
    {
        IPreparedDownloadRun run;
        try
        {
            run = _runner.Start(job.Id, job.Request, p => OnProgress(job, p), r => OnFinished(job, r));
        }
        catch (Exception ex)
        {
            OnFinished(job, PreparedDownloadResult.Failed(ex.Message));
            Release(job);
            return;
        }

        bool cancelled;
        lock (_gate)
        {
            cancelled = job.Removed || job.StoppedForSpace;
            if (!cancelled && job.State == PreparedDownloadState.Preparing)
            {
                job.Run = run;
            }
        }

        // Cancelled or stopped for space while ffmpeg was starting: there was no run to stop.
        if (cancelled)
        {
            run.Stop();
            _runner.DeleteFiles(job.Id);
            Release(job);
        }
    }

    private void OnProgress(Job job, FfmpegProgress progress)
    {
        lock (_gate)
        {
            if (job.State == PreparedDownloadState.Preparing && !job.Removed)
            {
                job.Progress = progress;
            }
        }
    }

    private void OnFinished(Job job, PreparedDownloadResult result)
    {
        bool failed;
        List<Job> promoted;
        lock (_gate)
        {
            if (job.State != PreparedDownloadState.Preparing || job.Removed)
            {
                return;
            }

            job.Run = null;
            failed = result.FailureReason is not null || result.FilePath is null;
            if (failed)
            {
                job.State = PreparedDownloadState.Failed;
                job.Failed = _utcNow();
                job.FailureReason = result.FailureReason ?? "No file was written";
            }
            else
            {
                job.State = PreparedDownloadState.Ready;
                job.Ready = _utcNow();
                job.FilePath = result.FilePath;
                job.SizeBytes = result.SizeBytes;
            }

            promoted = PromoteLocked();
        }

        if (failed)
        {
            _runner.DeleteFiles(job.Id);
        }

        promoted.ForEach(Launch);
    }

    // Runs outside the lock: stopping waits for ffmpeg to exit, and ffmpeg's own progress
    // callback takes the lock on its way out.
    private void Clean(List<Removed> removed)
    {
        foreach (var (job, run) in removed)
        {
            run?.Stop();
            _runner.DeleteFiles(job.Id);

            // Without a run, ffmpeg was still starting; Launch stops it and frees the slot.
            if (run is not null)
            {
                Release(job);
            }
        }
    }

    private void Release(Job job)
    {
        List<Job> promoted;
        lock (_gate)
        {
            if (!_stopping.Remove(job))
            {
                return;
            }

            promoted = PromoteLocked();
        }

        promoted.ForEach(Launch);
    }

    private void RemoveLocked(Job job, List<Removed> removed)
    {
        _jobs.Remove(job.Id);
        _queue.Remove(job);
        job.Removed = true;
        if (job.Request.IsConversion && job.State == PreparedDownloadState.Preparing)
        {
            _stopping.Add(job);
        }

        _gone[job.Id] = new Gone(job.Request.UserId, _utcNow());
        removed.Add(new Removed(job, job.Run));
        job.Run = null;
    }

    private List<Job> PromoteLocked()
    {
        var promoted = new List<Job>();
        while (!_lowOnSpace && _queue.Count > 0 && RunningConversionsLocked() < Slots())
        {
            var next = _queue[0];
            _queue.RemoveAt(0);
            next.State = PreparedDownloadState.Preparing;
            promoted.Add(next);
        }

        return promoted;
    }

    private PreparedDownloadLookup FindLocked(string id, Guid userId, bool isAdmin, out Job? found)
    {
        found = null;
        if (_jobs.TryGetValue(id, out var job))
        {
            if (isAdmin || job.Request.UserId == userId)
            {
                found = job;
                return new PreparedDownloadLookup(ViewLocked(job), false);
            }

            return new PreparedDownloadLookup(null, false);
        }

        return new PreparedDownloadLookup(
            null,
            _gone.TryGetValue(id, out var gone) && (isAdmin || gone.UserId == userId));
    }

    private int Slots() => Math.Max(1, _conversionSlots());

    private int RunningConversionsLocked() =>
        _jobs.Values.Count(j => j.Request.IsConversion && j.State == PreparedDownloadState.Preparing) + _stopping.Count;

    private long PendingBytesLocked() =>
        _jobs.Values.Where(j => j.IsActive).Sum(j => Math.Max(0, j.Request.EstimateBytes - j.Progress.WrittenBytes));

    private PreparedDownloadView ViewLocked(Job job)
    {
        var queued = _queue.IndexOf(job);
        var ready = job.State == PreparedDownloadState.Ready;
        return new PreparedDownloadView(
            job.Id,
            job.Request.UserId,
            job.Request.FileName,
            job.State,
            ready ? 1 : job.Progress.Fraction,
            ready ? 0 : job.State == PreparedDownloadState.Preparing ? job.Progress.RemainingSeconds : null,
            queued >= 0 ? queued + 1 : null,
            ready ? job.SizeBytes : null,
            ready ? job.FilePath : null,
            job.FailureReason);
    }

    private sealed class Job
    {
        public Job(string id, PreparedDownloadRequest request)
        {
            Id = id;
            Request = request;
        }

        public string Id { get; }

        public PreparedDownloadRequest Request { get; }

        public PreparedDownloadState State { get; set; } = PreparedDownloadState.Queued;

        public bool IsActive => State is PreparedDownloadState.Queued or PreparedDownloadState.Preparing;

        /// <summary>Set once the job left the list; a run that starts or ends late does nothing.</summary>
        public bool Removed { get; set; }

        /// <summary>Set once the disk ran low while it was prepared; a run that starts late is stopped.</summary>
        public bool StoppedForSpace { get; set; }

        public IPreparedDownloadRun? Run { get; set; }

        public FfmpegProgress Progress { get; set; }

        public DateTime LastPolled { get; set; }

        public DateTime Ready { get; set; }

        public DateTime? Delivered { get; set; }

        public DateTime Failed { get; set; }

        public string? FilePath { get; set; }

        public long SizeBytes { get; set; }

        public string? FailureReason { get; set; }
    }

    private readonly record struct Gone(Guid UserId, DateTime Since);

    private readonly record struct Removed(Job Job, IPreparedDownloadRun? Run);
}
