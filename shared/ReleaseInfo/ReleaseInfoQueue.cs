using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.ReleaseInfo;

/// <summary>What a server gives the release data: its settings, Seerr and a place to keep entries.</summary>
public interface IReleaseInfoHost
{
    /// <summary>Seerr is set up and something on the server reads release data.</summary>
    bool Enabled { get; }

    ReleaseLookup Lookup { get; }

    /// <summary>
    /// A GET on Seerr's API, such as "movie/603", through an admin session. Null when there is
    /// no such session, so nothing can be fetched now.
    /// </summary>
    Task<SeerrAnswer?> GetAsync(string path, CancellationToken cancellationToken);

    ReleaseInfoEntry? Get(string key);

    void Store(string key, ReleaseInfoEntry entry);

    /// <summary>
    /// Saves what was stored. The token ends a wait for another save; the queue stops waiting
    /// after <see cref="ReleaseInfoQueue.FlushTimeout"/> in any case.
    /// </summary>
    Task FlushAsync(CancellationToken cancellationToken);

    void LogInfo(string message);

    void LogWarning(string message);
}

public class SeerrAnswer
{
    public int StatusCode { get; set; }

    public string? Body { get; set; }
}

/// <summary>
/// Fetches release data from Seerr one title at a time, gently: a short pause between titles,
/// and a pause of its own when Seerr keeps failing. Titles come from the nightly run, from
/// the library when something is added, and from labels asked for before their data was
/// there. Each title is queued once however often it is asked for.
/// </summary>
public sealed class ReleaseInfoQueue
{
    /// <summary>Between two titles, so a library of thousands doesnt flood Seerr.</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(250);

    /// <summary>Failures in a row after which Seerr is left alone for a while.</summary>
    public const int MaxConsecutiveFailures = 5;

    public static readonly TimeSpan FailurePause = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The least time between two moves of <see cref="Generation"/>. Every move makes each
    /// client ask for its labels again, so while a big library fills in they are told at
    /// most this often.
    /// </summary>
    public static readonly TimeSpan GenerationInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The longest a run waits for its save, so a stuck disk never holds a stopping run. A save
    /// that doesnt finish leaves the entries marked for the next one.
    /// </summary>
    public static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(30);

    private readonly IReleaseInfoHost _host;
    private readonly Func<DateTime> _nowUtc;
    private readonly Func<DateTime> _today;
    private readonly TimeSpan _spacing;
    private readonly TimeSpan _flushTimeout;
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _fetchLock = new(1, 1);
    private readonly object _workerLock = new();
    private Task? _worker;
    private Task? _lastWorker;
    private DateTime _pausedUntil = DateTime.MinValue;
    private readonly object _generationLock = new();
    private long _generation;
    private bool _changed;
    private DateTime _generationMovedAt = DateTime.MinValue;

    public ReleaseInfoQueue(IReleaseInfoHost host, Func<DateTime>? nowUtc = null, Func<DateTime>? today = null, TimeSpan? spacing = null, TimeSpan? flushTimeout = null)
    {
        _host = host;
        _nowUtc = nowUtc ?? (() => DateTime.UtcNow);
        _today = today ?? (() => DateTime.Now.Date);
        _spacing = spacing ?? Spacing;
        _flushTimeout = flushTimeout ?? FlushTimeout;
        // Starts from the clock in milliseconds, so a restart never hands out a number a client
        // already holds for older data: it moves by one at most every ten minutes.
        _generation = (long)(_nowUtc() - new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
    }

    /// <summary>
    /// Moves when stored data changed, so clients that keep labels for a session ask again.
    /// It moves at most once per <see cref="GenerationInterval"/>, and a change waiting for
    /// its turn shows on the first read after that.
    /// </summary>
    public long Generation
    {
        get
        {
            lock (_generationLock)
            {
                var now = _nowUtc();
                if (_changed && now - _generationMovedAt >= GenerationInterval)
                {
                    _generation++;
                    _changed = false;
                    _generationMovedAt = now;
                }

                return _generation;
            }
        }
    }

    private void MarkChanged()
    {
        lock (_generationLock)
        {
            _changed = true;
        }
    }

    public int PendingCount => _pending.Count;

    /// <summary>The stored entry, queuing a fetch when it is missing or stale. Never waits for Seerr.</summary>
    public ReleaseInfoEntry? Get(string key)
    {
        var entry = _host.Get(key);
        if (_host.Enabled && ReleaseRefresh.IsStale(entry, _host.Lookup, _nowUtc(), _today()))
        {
            Enqueue(key);
        }

        return entry;
    }

    /// <summary>Queues a title for the background worker. False when it was queued already or fetching is off.</summary>
    public bool Enqueue(string key)
    {
        if (!_host.Enabled || !TryParseKey(key, out _, out _))
        {
            return false;
        }

        // Under the lock the worker also checks before it stops, so a title is never left
        // queued with no worker to fetch it.
        lock (_workerLock)
        {
            if (_nowUtc() < _pausedUntil || !_pending.TryAdd(key, 0))
            {
                return false;
            }

            if (_worker == null)
            {
                _worker = Task.Run(DrainAsync);
                _lastWorker = _worker;
            }
        }

        return true;
    }

    /// <summary>
    /// Fetches every stale title among the keys, for the nightly run. Stops when the budget is
    /// spent or Seerr keeps failing, leaving the rest for the next run.
    /// </summary>
    public async Task<ReleaseRunResult> RefreshAsync(
        IReadOnlyCollection<string> keys,
        TimeSpan budget,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var result = new ReleaseRunResult();
        if (!_host.Enabled)
        {
            return result;
        }

        var lookup = _host.Lookup;
        var stale = keys
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(key => ReleaseRefresh.IsStale(_host.Get(key), lookup, _nowUtc(), _today()))
            .ToList();
        result.Stale = stale.Count;

        var clock = Stopwatch.StartNew();
        var failures = 0;
        // Ends the wait for the fetch lock and a request in flight when the budget runs out, so
        // no request starts after it.
        using var budgetSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budgetSource.CancelAfter(budget);
        try
        {
            for (var i = 0; i < stale.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FetchOutcome outcome;
                try
                {
                    if (clock.Elapsed > budget)
                    {
                        throw new OperationCanceledException(budgetSource.Token);
                    }

                    outcome = await FetchOneAsync(stale[i], budgetSource.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    result.StoppedEarly = true;
                    _host.LogInfo($"Release info: stopped after {budget.TotalMinutes:0} minutes, {stale.Count - i} titles left for the next run");
                    break;
                }
                if (outcome == FetchOutcome.Off)
                {
                    result.StoppedEarly = true;
                    _host.LogInfo("Release info: fetching was turned off, so the run stopped");
                    break;
                }

                if (outcome == FetchOutcome.NoSession)
                {
                    result.StoppedEarly = true;
                    _host.LogWarning("Release info: no admin Seerr session, so nothing was fetched. Sign in to Seerr in a Moonfin app as a Seerr admin");
                    break;
                }

                if (outcome == FetchOutcome.Discarded)
                {
                    failures = 0;
                }
                else if (outcome == FetchOutcome.Failed)
                {
                    result.Failed++;
                    if (++failures >= MaxConsecutiveFailures)
                    {
                        result.StoppedEarly = true;
                        _host.LogWarning($"Release info: stopped after {failures} failed Seerr requests in a row");
                        break;
                    }
                }
                else
                {
                    failures = 0;
                    result.Stored++;
                }

                progress?.Report(100.0 * (i + 1) / stale.Count);
                await Task.Delay(_spacing, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Also when the run is cancelled, so what it fetched survives a shutdown, and when it
            // fetched nothing, so a save that failed earlier is tried again.
            await FlushBoundedAsync().ConfigureAwait(false);
        }

        return result;
    }

    private async Task DrainAsync()
    {
        var stored = 0;
        var failures = 0;
        var stop = false;
        try
        {
            while (true)
            {
                string? key;
                lock (_workerLock)
                {
                    key = stop || !_host.Enabled || _nowUtc() < _pausedUntil ? null : _pending.Keys.FirstOrDefault();
                    if (key == null)
                    {
                        // Whatever is left can't be fetched now. The next request or run queues it again.
                        _pending.Clear();
                        _worker = null;
                        break;
                    }
                }

                var outcome = await FetchOneAsync(key, CancellationToken.None).ConfigureAwait(false);
                _pending.TryRemove(key, out _);

                switch (outcome)
                {
                    case FetchOutcome.Off:
                    case FetchOutcome.NoSession:
                        // Nothing can be fetched until fetching is on again or an admin signs in to Seerr.
                        stop = true;
                        break;
                    case FetchOutcome.Failed:
                        if (++failures >= MaxConsecutiveFailures)
                        {
                            _pausedUntil = _nowUtc() + FailurePause;
                            stop = true;
                            _host.LogWarning($"Release info: Seerr failed {failures} times in a row, pausing for {FailurePause.TotalMinutes:0} minutes");
                        }

                        break;
                    case FetchOutcome.Discarded:
                        failures = 0;
                        break;
                    default:
                        failures = 0;
                        stored++;
                        break;
                }

                if (!stop)
                {
                    await Task.Delay(_spacing).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            _host.LogWarning("Release info: the background fetch stopped: " + ex.Message);
            lock (_workerLock)
            {
                _pending.Clear();
                _worker = null;
            }
        }
        finally
        {
            if (stored > 0)
            {
                await FlushBoundedAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task FlushBoundedAsync()
    {
        using var timeout = new CancellationTokenSource(_flushTimeout);
        var save = _host.FlushAsync(timeout.Token);
        var expired = Task.Delay(Timeout.Infinite, timeout.Token);
        if (await Task.WhenAny(save, expired).ConfigureAwait(false) != save)
        {
            // Left running: it keeps the entries marked when it fails, so the next save tries again.
            _ = save.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _host.LogWarning($"Release info: saving took longer than {_flushTimeout.TotalSeconds:0} seconds, so the run stopped waiting for it");
            return;
        }

        await save.ConfigureAwait(false);
    }

    /// <summary>Waits until the background worker has nothing left, for tests.</summary>
    public async Task IdleAsync()
    {
        while (true)
        {
            Task? worker;
            lock (_workerLock)
            {
                worker = _lastWorker;
            }

            if (worker == null)
            {
                return;
            }

            await worker.ConfigureAwait(false);
            lock (_workerLock)
            {
                if (_worker == null && ReferenceEquals(_lastWorker, worker))
                {
                    return;
                }
            }
        }
    }

    private enum FetchOutcome
    {
        Stored,
        Failed,
        NoSession,
        Off,

        /// <summary>Fetched, but not kept, since the admin's countries changed meanwhile.</summary>
        Discarded,
    }

    /// <summary>One title, under a lock so the nightly run and the queue never fetch side by side.</summary>
    private async Task<FetchOutcome> FetchOneAsync(string key, CancellationToken cancellationToken)
    {
        if (!TryParseKey(key, out var mediaType, out var tmdbId))
        {
            return FetchOutcome.Failed;
        }

        await _fetchLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Checked again after the wait: the admin may have turned fetching off meanwhile.
            if (!_host.Enabled)
            {
                return FetchOutcome.Off;
            }

            var lookup = _host.Lookup;
            // Someone else may have fetched it while this one waited.
            if (!ReleaseRefresh.IsStale(_host.Get(key), lookup, _nowUtc(), _today()))
            {
                return FetchOutcome.Stored;
            }

            SeerrAnswer? answer;
            try
            {
                answer = await _host.GetAsync(mediaType + "/" + tmdbId.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _host.LogWarning($"Release info: Seerr couldnt be read for {key}: {ex.Message}");
                return FetchOutcome.Failed;
            }

            if (answer == null)
            {
                return FetchOutcome.NoSession;
            }

            // A movie's dates picked for countries the admin has since changed would replace data
            // a newer fetch may already hold, so they are dropped and the movie is asked again
            // later. A series has no country, so its answer is kept.
            if (mediaType == "movie" && !string.Equals(_host.Lookup.CountryKey, lookup.CountryKey, StringComparison.OrdinalIgnoreCase))
            {
                return FetchOutcome.Discarded;
            }

            var previous = _host.Get(key);
            var entry = IsUnknownTitle(answer)
                ? Missing(previous, mediaType, tmdbId, lookup, _nowUtc())
                : Read(answer, mediaType, tmdbId, lookup, _nowUtc());
            if (entry == null)
            {
                return FetchOutcome.Failed;
            }

            _host.Store(key, entry);
            if (!SameValues(previous, entry))
            {
                MarkChanged();
            }

            return FetchOutcome.Stored;
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    /// <summary>The entry for Seerr's answer, or null for an answer that is no use, to try again later.</summary>
    public static ReleaseInfoEntry? Read(SeerrAnswer answer, string mediaType, int tmdbId, ReleaseLookup lookup, DateTime nowUtc)
    {
        if (answer.StatusCode == 404)
        {
            return SeerrReleaseParser.NotFound(mediaType, tmdbId, lookup, nowUtc);
        }

        if (answer.StatusCode != 200 || answer.Body == null)
        {
            return null;
        }

        return mediaType == ReleaseMediaType.Movie
            ? SeerrReleaseParser.ParseMovie(answer.Body, tmdbId, lookup, nowUtc)
            : SeerrReleaseParser.ParseTv(answer.Body, tmdbId, nowUtc);
    }

    /// <summary>
    /// Seerr's answer for a TMDB id it can't read: a 500 saying "Unable to retrieve movie."
    /// or "... series.", not a 404. TMDB being down answers the same way, so such a title is
    /// tried again soon, see <see cref="ReleaseRefresh.MaxAge"/>, and doesn't count toward
    /// the pause meant for a Seerr that is down.
    /// </summary>
    public static bool IsUnknownTitle(SeerrAnswer answer) =>
        answer.StatusCode == 500
        && answer.Body != null
        && answer.Body.IndexOf("Unable to retrieve", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// What to keep for a title Seerr couldn't read this time. Dates read before are kept, as
    /// it is more likely TMDB had a bad moment than that the title vanished. Otherwise a not
    /// found entry that counts the misses, so it is asked again sooner the first times.
    /// </summary>
    public static ReleaseInfoEntry Missing(ReleaseInfoEntry? previous, string mediaType, int tmdbId, ReleaseLookup lookup, DateTime nowUtc)
    {
        if (previous != null
            && !previous.NotFound
            && previous.Format == ReleaseInfoEntry.CurrentFormat
            && (!previous.IsMovie || string.Equals(previous.Countries, lookup.CountryKey, StringComparison.OrdinalIgnoreCase)))
        {
            var kept = Copy(previous);
            kept.FetchedAt = nowUtc;
            return kept;
        }

        var entry = SeerrReleaseParser.NotFound(mediaType, tmdbId, lookup, nowUtc);
        entry.Misses = (previous != null && previous.NotFound ? previous.Misses : 0) + 1;
        return entry;
    }

    /// <summary>The two entries say the same, leaving out when they were fetched.</summary>
    public static bool SameValues(ReleaseInfoEntry? a, ReleaseInfoEntry? b)
    {
        if (a == null || b == null)
        {
            return a == null && b == null;
        }

        return string.Equals(ValuesJson(a), ValuesJson(b), StringComparison.Ordinal);
    }

    private static string ValuesJson(ReleaseInfoEntry entry)
    {
        var copy = Copy(entry);
        copy.FetchedAt = default;
        copy.Misses = 0;
        return JsonSerializer.Serialize(copy);
    }

    private static ReleaseInfoEntry Copy(ReleaseInfoEntry entry) =>
        JsonSerializer.Deserialize<ReleaseInfoEntry>(JsonSerializer.Serialize(entry))!;

    public static bool TryParseKey(string? key, out string mediaType, out int tmdbId)
    {
        mediaType = string.Empty;
        tmdbId = 0;
        var colon = key?.IndexOf(':') ?? -1;
        if (colon <= 0)
        {
            return false;
        }

        var type = key!.Substring(0, colon).ToLowerInvariant();
        if ((type != ReleaseMediaType.Movie && type != ReleaseMediaType.Tv)
            || !int.TryParse(key.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out tmdbId)
            || tmdbId <= 0)
        {
            return false;
        }

        mediaType = type;
        return true;
    }
}

public class ReleaseRunResult
{
    /// <summary>Titles that needed a fetch.</summary>
    public int Stale { get; set; }

    public int Stored { get; set; }

    public int Failed { get; set; }

    public bool StoppedEarly { get; set; }
}
