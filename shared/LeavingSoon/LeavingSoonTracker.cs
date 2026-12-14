using System.Collections.Concurrent;
using System.Text.Json;
using Moonfin.LiveTv;

namespace Moonfin.LeavingSoon;

/// <summary>
/// Leaving Soon, built into Moonbase: the titles nobody added to, played or kept for a while, as
/// a Home row with a countdown, and the Keep action that restarts one title's clock. It only
/// warns. Nothing here deletes anything.
/// </summary>
/// <remarks>
/// Play data comes from one scan of the library, run by the scheduled task, or in the background
/// when there is none or it is old. A Home load only reads what the scan saved, so no request
/// walks every user's play data. Keep changes one entry, in memory and in its own small file.
/// </remarks>
public sealed class LeavingSoonTracker
{
    public const string SnapshotFileName = "titles.json";
    public const string KeepsFileName = "keeps.json";

    /// <summary>The error a refused Keep answers with when only admins may keep.</summary>
    public const string AdminsOnlyError = "Only admins can keep titles";

    private const int MaxRowItems = 40;
    private const int QueryBatch = 100;

    /// <summary>
    /// The most item queries one row may cost. Titles are already cut to the user's libraries,
    /// so what is left is mostly parental limits and blocked tags.
    /// </summary>
    internal const int MaxQueryBatches = 3;

    /// <summary>A scan older than this is refreshed in the background, in case the task stopped running.</summary>
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromDays(2);

    /// <summary>After a failed scan, how long Home loads wait before starting another one.</summary>
    internal static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    private readonly string _folder;
    private readonly IStateFile _files;
    private readonly Func<CancellationToken, IReadOnlyList<LeavingSoonTitle>> _scan;
    private readonly Action<string> _warn;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<Action> _inBackground;
    private readonly object _loadGate = new object();
    private readonly object _saveGate = new object();
    private readonly SemaphoreSlim _scanGate = new SemaphoreSlim(1, 1);

    private volatile Loaded? _loaded;
    private volatile ConcurrentDictionary<string, DateTime>? _keeps;
    private int _backgroundScan;

    // When the last scan failed, in ticks, or 0 when it didn't.
    private long _failedAtTicks;

    /// <param name="folder">Where the scan and the Keeps are saved.</param>
    /// <param name="files">The server's safe-write helper.</param>
    /// <param name="scan">Reads every movie and series with its newest add and play. It should stop once the token is cancelled.</param>
    /// <param name="warn">Told what failed, for the log.</param>
    /// <param name="utcNow">The clock, for tests.</param>
    /// <param name="inBackground">Runs a background scan, for tests. Defaults to the thread pool.</param>
    public LeavingSoonTracker(
        string folder,
        IStateFile files,
        Func<CancellationToken, IReadOnlyList<LeavingSoonTitle>> scan,
        Action<string> warn,
        Func<DateTime>? utcNow = null,
        Action<Action>? inBackground = null)
    {
        _folder = folder;
        _files = files;
        _scan = scan;
        _warn = warn;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _inBackground = inBackground ?? (work => Task.Run(work));
    }

    /// <summary>The row for one user. Empty when the feature is off, the user is unknown or no scan has finished yet.</summary>
    public LeavingSoonRowResponse Row(LeavingSoonSettings? settings, LeavingSoonViewer? viewer)
    {
        var response = new LeavingSoonRowResponse();
        if (settings == null || viewer == null)
        {
            return response;
        }

        // A viewer whose libraries can't be read sees nothing, rather than everything.
        var openable = Openable(viewer);
        if (openable == null)
        {
            return response;
        }

        var loaded = Current();
        var now = _utcNow();
        var leaving = new List<(string Key, DateTime LeavingAt)>();
        foreach (var title in loaded.Titles.Values)
        {
            if (!IsOpenable(openable, title))
            {
                continue;
            }

            if (LeavingAt(title, settings, now) is { } at)
            {
                leaving.Add((title.Id, at));
            }
        }

        leaving.Sort((a, b) =>
        {
            var byDate = a.LeavingAt.CompareTo(b.LeavingAt);
            return byDate != 0 ? byDate : string.CompareOrdinal(a.Key, b.Key);
        });

        var mayKeep = MayKeep(settings, viewer);
        var maxTitles = QueryBatch * MaxQueryBatches;
        for (var offset = 0; offset < leaving.Count && offset < maxTitles && response.Items.Count < MaxRowItems; offset += QueryBatch)
        {
            var batch = leaving.Skip(offset).Take(QueryBatch).ToList();
            var visible = viewer.Visible(batch.Select(l => l.Key).ToList());
            foreach (var (key, at) in batch)
            {
                if (response.Items.Count >= MaxRowItems || !visible.TryGetValue(key, out var item))
                {
                    continue;
                }

                response.Items.Add(item.Card());
                response.Schedule.Add(new LeavingSoonScheduleEntry
                {
                    ItemId = item.ClientId,
                    LeavingAt = LeavingSoonClock.Format(at),
                    CanKeep = mayKeep
                });
            }
        }

        return response;
    }

    /// <summary>Whether one title is leaving, for its details page. An item the user can't see answers like one that isn't leaving.</summary>
    public LeavingSoonItemResponse Item(LeavingSoonSettings? settings, LeavingSoonViewer? viewer, string? key)
    {
        var response = new LeavingSoonItemResponse();
        if (settings == null || viewer == null || key == null)
        {
            return response;
        }

        var openable = Openable(viewer);
        if (openable == null)
        {
            return response;
        }

        var loaded = Current();
        if (!loaded.Titles.TryGetValue(key, out var title)
            || !IsOpenable(openable, title)
            || LeavingAt(title, settings, _utcNow()) is not { } at
            || !IsVisible(viewer, key))
        {
            return response;
        }

        response.Leaving = true;
        response.LeavingAt = LeavingSoonClock.Format(at);
        response.CanKeep = MayKeep(settings, viewer);
        return response;
    }

    /// <summary>
    /// Restarts one title's countdown, answering with the HTTP status to send. Pressing it again
    /// while the title is still kept succeeds without changing anything.
    /// </summary>
    public (int Status, LeavingSoonKeepResponse Body) Keep(LeavingSoonSettings? settings, LeavingSoonViewer? viewer, string? key)
    {
        if (settings == null)
        {
            return Refused(404, "Leaving Soon is turned off");
        }

        if (viewer == null || key == null)
        {
            return Refused(404, "Item not found");
        }

        // Before anything is looked up, so a refused caller costs nothing.
        if (!MayKeep(settings, viewer))
        {
            return Refused(403, AdminsOnlyError);
        }

        // A viewer whose libraries can't be read can't keep anything.
        var openable = Openable(viewer);
        if (openable == null || !IsVisible(viewer, key))
        {
            return Refused(404, "Item not found");
        }

        var loaded = Current();

        if (!loaded.Titles.TryGetValue(key, out var title))
        {
            return Refused(404, "This item is not leaving");
        }

        // A title in a library the viewer can't open answers as an id that doesn't exist.
        if (!IsOpenable(openable, title))
        {
            return Refused(404, "Item not found");
        }

        if (!settings.Covers(title.Libraries))
        {
            return Refused(404, "This item is not leaving");
        }

        var now = _utcNow();
        var keeps = Keeps();
        if (LeavingAt(title, settings, now) != null)
        {
            CommitKeeps(saved => saved[key] = now);
            return Kept(now, settings);
        }

        // Kept already and not leaving again yet: the same answer, nothing written.
        if (keeps.TryGetValue(key, out var keptAt) && LeavingSoonClock.Start(title, keptAt) == keptAt)
        {
            return Kept(keptAt, settings);
        }

        return Refused(404, "This item is not leaving");
    }

    /// <summary>
    /// Scans the library now and saves what it found. Runs one at a time; a call while another
    /// scan runs waits for it. Answers how many titles were found.
    /// </summary>
    public int Refresh(CancellationToken cancellationToken)
    {
        _scanGate.Wait(cancellationToken);
        try
        {
            IReadOnlyList<LeavingSoonTitle> titles;
            try
            {
                titles = _scan(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Interlocked.Exchange(ref _failedAtTicks, _utcNow().Ticks);
                throw;
            }

            var previous = Saved().Titles;
            if (titles.Count == 0 && previous.Count > 0)
            {
                // More likely a library that isn't ready than one that was emptied. Saving it would
                // forget every title's first-seen day, and every countdown would start over.
                Interlocked.Exchange(ref _failedAtTicks, _utcNow().Ticks);
                _warn("the scan found no titles, so the last scan is kept");
                return previous.Count;
            }

            // A title keeps the day it was first seen, and one that is new today starts its clock
            // today, whatever date the server holds for its file. Titles the scan no longer finds
            // drop out here.
            var scannedAt = _utcNow();
            foreach (var title in titles)
            {
                title.Seen ??= previous.TryGetValue(title.Id, out var before) && before.Seen != null ? before.Seen : scannedAt;
            }

            var snapshot = new LeavingSoonSnapshot { ScannedAt = scannedAt, Titles = titles.ToList() };
            var loaded = new Loaded(snapshot);

            // Saved before it is used, so a write that fails leaves the last scan in place.
            try
            {
                Directory.CreateDirectory(_folder);
                _files.Write(Path.Combine(_folder, SnapshotFileName), JsonSerializer.Serialize(snapshot));
            }
            catch
            {
                Interlocked.Exchange(ref _failedAtTicks, _utcNow().Ticks);
                throw;
            }

            _loaded = loaded;
            Interlocked.Exchange(ref _failedAtTicks, 0);

            // Keeps of titles that are gone mean nothing any more. An empty scan keeps them all, as
            // it is more likely a library that isn't ready. Losing them is harmless, so a write that
            // fails here is only logged.
            var gone = loaded.Titles.Count == 0 ? new List<string>() : Keeps().Keys.Where(id => !loaded.Titles.ContainsKey(id)).ToList();
            if (gone.Count > 0)
            {
                try
                {
                    CommitKeeps(keeps =>
                    {
                        foreach (var id in gone)
                        {
                            keeps.Remove(id);
                        }
                    });
                }
                catch (Exception ex)
                {
                    _warn("the Keeps of titles that are gone could not be saved: " + ex.Message);
                }
            }

            return loaded.Titles.Count;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private DateTime? LeavingAt(LeavingSoonTitle title, LeavingSoonSettings settings, DateTime now)
    {
        if (!settings.Covers(title.Libraries))
        {
            return null;
        }

        DateTime? keptAt = Keeps().TryGetValue(title.Id, out var kept) ? kept : null;
        return LeavingSoonClock.LeavingAt(LeavingSoonClock.Start(title, keptAt), settings, now);
    }

    /// <summary>The saved scan, read from its file the first time. Never starts a scan.</summary>
    private Loaded Saved()
    {
        var loaded = _loaded;
        if (loaded != null)
        {
            return loaded;
        }

        lock (_loadGate)
        {
            loaded = _loaded;
            if (loaded == null)
            {
                LeavingSoonSnapshot? snapshot = null;
                try
                {
                    snapshot = _files.Read(Path.Combine(_folder, SnapshotFileName), text => JsonSerializer.Deserialize<LeavingSoonSnapshot>(text));
                }
                catch (Exception ex)
                {
                    _warn("the saved scan could not be read, so the library is scanned again: " + ex.Message);
                }

                loaded = new Loaded(snapshot ?? new LeavingSoonSnapshot());
                _loaded = loaded;
            }

            return loaded;
        }
    }

    /// <summary>The saved scan, and a background scan when it is missing or old.</summary>
    private Loaded Current()
    {
        var loaded = Saved();

        var now = _utcNow();
        var failedAt = Interlocked.Read(ref _failedAtTicks);
        var backingOff = failedAt != 0 && now.Ticks - failedAt < RetryAfterFailure.Ticks;
        if (!backingOff && (loaded.ScannedAt == null || now - loaded.ScannedAt.Value > StaleAfter))
        {
            ScanInBackground();

            // Newer when the scan ran inline, as in tests.
            return _loaded ?? loaded;
        }

        return loaded;
    }

    private void ScanInBackground()
    {
        if (Interlocked.CompareExchange(ref _backgroundScan, 1, 0) != 0)
        {
            return;
        }

        _inBackground(() =>
        {
            try
            {
                Refresh(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _warn("the library scan failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _backgroundScan, 0);
            }
        });
    }

    private ConcurrentDictionary<string, DateTime> Keeps()
    {
        var keeps = _keeps;
        if (keeps != null)
        {
            return keeps;
        }

        lock (_loadGate)
        {
            keeps = _keeps;
            if (keeps == null)
            {
                Dictionary<string, DateTime>? saved = null;
                try
                {
                    saved = _files.Read(Path.Combine(_folder, KeepsFileName), text => JsonSerializer.Deserialize<Dictionary<string, DateTime>>(text));
                }
                catch (Exception ex)
                {
                    _warn("the saved Keeps could not be read: " + ex.Message);
                }

                keeps = new ConcurrentDictionary<string, DateTime>(
                    (saved ?? new Dictionary<string, DateTime>()).Select(pair => new KeyValuePair<string, DateTime>(pair.Key, LeavingSoonClock.Utc(pair.Value) ?? pair.Value)),
                    StringComparer.Ordinal);
                _keeps = keeps;
            }

            return keeps;
        }
    }

    /// <summary>
    /// Changes the Keeps and saves them, one writer at a time. The change is made to a copy and
    /// saved first; the Keeps in use only change once the write has worked.
    /// </summary>
    private void CommitKeeps(Action<Dictionary<string, DateTime>> change)
    {
        var live = Keeps();
        lock (_saveGate)
        {
            var candidate = new Dictionary<string, DateTime>(live, StringComparer.Ordinal);
            change(candidate);
            Directory.CreateDirectory(_folder);
            _files.Write(Path.Combine(_folder, KeepsFileName), JsonSerializer.Serialize(candidate));

            foreach (var key in live.Keys.Where(key => !candidate.ContainsKey(key)).ToList())
            {
                live.TryRemove(key, out _);
            }

            foreach (var pair in candidate)
            {
                live[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>The libraries the viewer can open, or null when they can't be read.</summary>
    private static HashSet<string>? Openable(LeavingSoonViewer viewer)
    {
        try
        {
            var libraries = viewer.Libraries?.Invoke();
            return libraries == null ? null : new HashSet<string>(libraries, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsOpenable(HashSet<string> openable, LeavingSoonTitle title) =>
        title.Libraries != null && title.Libraries.Any(openable.Contains);

    private static bool MayKeep(LeavingSoonSettings settings, LeavingSoonViewer viewer) =>
        !settings.KeepAdminsOnly || viewer.IsAdmin;

    private static bool IsVisible(LeavingSoonViewer viewer, string key) =>
        viewer.Visible(new[] { key }).ContainsKey(key);

    private static (int Status, LeavingSoonKeepResponse Body) Kept(DateTime keptAt, LeavingSoonSettings settings) =>
        (200, new LeavingSoonKeepResponse { Success = true, KeptUntil = LeavingSoonClock.Format(keptAt.AddDays(settings.InactiveDays)) });

    private static (int Status, LeavingSoonKeepResponse Body) Refused(int status, string error) =>
        (status, new LeavingSoonKeepResponse { Error = error });

    /// <summary>A scan with its titles by key, swapped whole so readers never see half of one.</summary>
    private sealed class Loaded
    {
        public Loaded(LeavingSoonSnapshot snapshot)
        {
            ScannedAt = snapshot.ScannedAt == default ? (DateTime?)null : snapshot.ScannedAt;
            Titles = new Dictionary<string, LeavingSoonTitle>(StringComparer.Ordinal);
            foreach (var title in snapshot.Titles ?? new List<LeavingSoonTitle>())
            {
                if (title != null && !string.IsNullOrEmpty(title.Id))
                {
                    // Saved before titles carried the day they were first seen: that was the scan's day.
                    if (title.Seen == null && ScannedAt != null)
                    {
                        title.Seen = ScannedAt;
                    }

                    Titles[title.Id] = title;
                }
            }
        }

        public DateTime? ScannedAt { get; }

        public Dictionary<string, LeavingSoonTitle> Titles { get; }
    }
}
