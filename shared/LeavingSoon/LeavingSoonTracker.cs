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
/// Play data comes from one scan of the library, run by the scheduled task at startup and each
/// night. A Home load only reads what the scan saved, so no request walks every user's play data
/// or starts a scan. Keep changes one entry, in memory and in its own small file. A title whose
/// countdown reached zero leaves the row and its details page; a play or a Keep brings it back.
/// </remarks>
public sealed class LeavingSoonTracker
{
    public const string SnapshotFileName = "titles.json";
    public const string KeepsFileName = "keeps.json";

    /// <summary>The error a refused Keep answers with when only admins may keep.</summary>
    public const string AdminsOnlyError = "Only admins can keep titles";

    /// <summary>The error a refused Keep answers with when an admin scheduled the title for deletion.</summary>
    public const string ScheduledError = "An admin scheduled this title for deletion";

    private static readonly IReadOnlyDictionary<string, DateTime> EmptySchedule = new Dictionary<string, DateTime>();

    private const int MaxRowItems = 40;
    private const int QueryBatch = 100;

    /// <summary>
    /// The most item queries one row may cost. Titles are already cut to the user's libraries,
    /// so what is left is mostly parental limits and blocked tags.
    /// </summary>
    internal const int MaxQueryBatches = 3;

    private static readonly TimeSpan KeepsRetryAfter = TimeSpan.FromMinutes(1);

    private readonly string _folder;
    private readonly IStateFile _files;
    private readonly Func<CancellationToken, IReadOnlyList<LeavingSoonTitle>> _scan;
    private readonly Action<string> _warn;
    private readonly Func<DateTime> _utcNow;
    private readonly ILeavingSoonSchedule? _schedule;
    private readonly object _loadGate = new object();
    private readonly object _saveGate = new object();
    private readonly SemaphoreSlim _scanGate = new SemaphoreSlim(1, 1);

    private volatile Loaded? _loaded;

    // The saved scan is there but couldn't be read, so _loaded is empty for now.
    private volatile bool _snapshotUnread;
    private volatile ConcurrentDictionary<string, DateTime>? _keeps;

    // When the Keeps file was last found but couldn't be read, in ticks; 0 once it was read.
    private long _keepsUnreadSince;

    /// <param name="folder">Where the scan and the Keeps are saved.</param>
    /// <param name="files">The server's safe-write helper.</param>
    /// <param name="scan">Reads every movie and series with its newest add and play. It should stop once the token is cancelled.</param>
    /// <param name="warn">Told what failed, for the log.</param>
    /// <param name="utcNow">The clock, for tests.</param>
    /// <param name="schedule">The titles an admin scheduled for deletion. They leave on the admin's date, whatever their idle countdown says, and can't be kept.</param>
    public LeavingSoonTracker(
        string folder,
        IStateFile files,
        Func<CancellationToken, IReadOnlyList<LeavingSoonTitle>> scan,
        Action<string> warn,
        Func<DateTime>? utcNow = null,
        ILeavingSoonSchedule? schedule = null)
    {
        _folder = folder;
        _files = files;
        _scan = scan;
        _warn = warn;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _schedule = schedule;
    }

    /// <summary>The row for one user. Empty when the feature is off, the user is unknown or no scan has finished yet. Throws when the user's libraries or the saved scan can't be read.</summary>
    public LeavingSoonRowResponse Row(LeavingSoonSettings? settings, LeavingSoonViewer? viewer)
    {
        var response = new LeavingSoonRowResponse();
        if (settings == null || viewer == null)
        {
            return response;
        }

        // Fails rather than answering with an empty row, which would take the titles an app
        // already shows off its Home.
        var openable = Openable(viewer) ?? throw new IOException("the user's libraries can't be read");
        var loaded = Saved();
        if (_snapshotUnread)
        {
            throw new IOException("the saved scan can't be read");
        }

        var now = _utcNow();
        var scheduled = _schedule?.Scheduled() ?? EmptySchedule;
        var leaving = new List<(string Key, DateTime LeavingAt, bool Scheduled)>();
        foreach (var title in loaded.Titles.Values)
        {
            if (!IsOpenable(openable, title))
            {
                continue;
            }

            // The admin's date wins over the idle countdown, and over which libraries the row
            // covers. Like any title, one whose date passed leaves the row.
            if (scheduled.TryGetValue(title.Id, out var deleteAt))
            {
                if (deleteAt > now)
                {
                    leaving.Add((title.Id, deleteAt, true));
                }
            }
            else if (Counting(title, settings, now) is { } at)
            {
                leaving.Add((title.Id, at, false));
            }
        }

        // A scheduled title the last scan didn't list is left to the visibility check below.
        foreach (var (key, deleteAt) in scheduled)
        {
            if (!loaded.Titles.ContainsKey(key) && deleteAt > now)
            {
                leaving.Add((key, deleteAt, true));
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
            foreach (var (key, at, isScheduled) in batch)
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
                    CanKeep = mayKeep && !isScheduled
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

        var loaded = Saved();
        var now = _utcNow();
        var known = loaded.Titles.TryGetValue(key, out var title);
        if (known && !IsOpenable(openable, title!))
        {
            return response;
        }

        var scheduledAt = ScheduledAt(key);
        var isScheduled = scheduledAt != null;
        DateTime at;
        if (scheduledAt is { } deleteAt)
        {
            // Past the admin's date the title leaves its details page, as one at zero does.
            if (deleteAt <= now)
            {
                return response;
            }

            at = deleteAt;
        }
        else if (known && Counting(title!, settings, now) is { } idle)
        {
            at = idle;
        }
        else
        {
            return response;
        }

        if (!IsVisible(viewer, key))
        {
            return response;
        }

        response.Leaving = true;
        response.LeavingAt = LeavingSoonClock.Format(at);
        response.CanKeep = MayKeep(settings, viewer) && !isScheduled;
        return response;
    }

    /// <summary>
    /// Whether the user can see the title, whether or not it is leaving. A title they can't see is
    /// never named in an answer. Like the row, a title the last scan put in a library the user
    /// can't open is not seen, and a user whose libraries can't be read sees nothing.
    /// </summary>
    public bool CanSee(LeavingSoonViewer viewer, string key)
    {
        var openable = Openable(viewer);
        if (openable == null)
        {
            return false;
        }

        if (Saved().Titles.TryGetValue(key, out var title) && !IsOpenable(openable, title))
        {
            return false;
        }

        return IsVisible(viewer, key);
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

        var loaded = Saved();
        var known = loaded.Titles.TryGetValue(key, out var title);

        // A title in a library the viewer can't open answers as an id that doesn't exist.
        if (known && !IsOpenable(openable, title!))
        {
            return Refused(404, "Item not found");
        }

        // An admin scheduled it for deletion; it goes back to its own countdown when the admin cancels.
        if (ScheduledAt(key) != null)
        {
            return Refused(403, ScheduledError);
        }

        if (!known || title == null || !settings.Covers(title.Libraries))
        {
            return Refused(404, "This item is not leaving");
        }

        // A title whose countdown already reached zero can still be kept.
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
    /// scan runs waits for it. Answers how many titles were found. A scan that fails throws and
    /// leaves the last one in place.
    /// </summary>
    public int Refresh(CancellationToken cancellationToken)
    {
        _scanGate.Wait(cancellationToken);
        try
        {
            var titles = _scan(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // The first-seen days live in the saved scan, so one that couldn't be read gets another
            // try before it is written over.
            Saved();
            if (_snapshotUnread)
            {
                lock (_loadGate)
                {
                    _loaded = LoadSnapshot();
                }
            }

            var previous = Saved().Titles;
            if (titles.Count == 0 && previous.Count > 0)
            {
                // More likely a library that isn't ready than one that was emptied. Saving it would
                // forget every title's first-seen day, and every countdown would start over.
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
            Directory.CreateDirectory(_folder);
            _files.Write(Path.Combine(_folder, SnapshotFileName), JsonSerializer.Serialize(snapshot));
            _loaded = loaded;
            _snapshotUnread = false;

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

    /// <summary>When the title leaves, while its countdown still runs; null before it starts and once it reached zero.</summary>
    private DateTime? Counting(LeavingSoonTitle title, LeavingSoonSettings settings, DateTime now) =>
        LeavingAt(title, settings, now) is { } at && at > now ? at : (DateTime?)null;

    private DateTime? ScheduledAt(string key)
    {
        var scheduled = _schedule?.Scheduled();
        return scheduled != null && scheduled.TryGetValue(key, out var deleteAt) ? deleteAt : (DateTime?)null;
    }

    /// <summary>When the title leaves once its countdown started, including one that already reached zero.</summary>
    private DateTime? LeavingAt(LeavingSoonTitle title, LeavingSoonSettings settings, DateTime now)
    {
        if (!settings.Covers(title.Libraries))
        {
            return null;
        }

        DateTime? keptAt = Keeps().TryGetValue(title.Id, out var kept) ? kept : null;
        return LeavingSoonClock.LeavingAt(LeavingSoonClock.Start(title, keptAt), settings, now);
    }

    /// <summary>The saved scan, read from its file the first time, or none until the first scan. Never starts a scan.</summary>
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
                loaded = LoadSnapshot();
                _loaded = loaded;
            }

            return loaded;
        }
    }

    private Loaded LoadSnapshot()
    {
        var path = Path.Combine(_folder, SnapshotFileName);
        LeavingSoonSnapshot? snapshot = null;
        string? error = null;
        try
        {
            snapshot = _files.Read(path, text => JsonSerializer.Deserialize<LeavingSoonSnapshot>(text));
            if (snapshot == null && IsThere(path))
            {
                error = "the file is there but can't be read";
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (error != null)
        {
            _warn("the saved scan could not be read, so the row can't be shown until the next scan: " + error);
        }

        _snapshotUnread = error != null;
        return new Loaded(snapshot ?? new LeavingSoonSnapshot());
    }

    /// <summary>Tells a missing file from an unreadable one: the server's reader answers null for both.</summary>
    private static bool IsThere(string path) => File.Exists(path) || File.Exists(path + ".bak");

    /// <summary>
    /// The Keeps, read from their file the first time. A file that is there but can't be read
    /// counts as no Keeps for now and is read again a minute later.
    /// </summary>
    private ConcurrentDictionary<string, DateTime> Keeps()
    {
        var keeps = _keeps;
        var unreadSince = Interlocked.Read(ref _keepsUnreadSince);
        if (keeps != null && (unreadSince == 0 || _utcNow().Ticks - unreadSince < KeepsRetryAfter.Ticks))
        {
            return keeps;
        }

        lock (_loadGate)
        {
            keeps = _keeps;
            unreadSince = Interlocked.Read(ref _keepsUnreadSince);
            if (keeps == null || (unreadSince != 0 && _utcNow().Ticks - unreadSince >= KeepsRetryAfter.Ticks))
            {
                keeps = LoadKeeps();
                _keeps = keeps;
            }

            return keeps;
        }
    }

    /// <summary>
    /// The Keeps to change. While the file is there but can't be read, nothing is written, or the
    /// Keeps in it would be lost.
    /// </summary>
    private ConcurrentDictionary<string, DateTime> WritableKeeps()
    {
        // Under the lock, so a reload on another thread can't be seen half done: its Keeps read,
        // but the empty ones still in use.
        lock (_loadGate)
        {
            if (_keeps == null || Interlocked.Read(ref _keepsUnreadSince) != 0)
            {
                _keeps = LoadKeeps();
                if (Interlocked.Read(ref _keepsUnreadSince) != 0)
                {
                    throw new IOException("the saved Keeps can't be read, so nothing is written over them");
                }
            }

            return _keeps!;
        }
    }

    private ConcurrentDictionary<string, DateTime> LoadKeeps()
    {
        var path = Path.Combine(_folder, KeepsFileName);
        Dictionary<string, DateTime>? saved = null;
        string? error = null;
        try
        {
            saved = _files.Read(path, text => JsonSerializer.Deserialize<Dictionary<string, DateTime>>(text));

            if (saved == null && IsThere(path))
            {
                error = "the file is there but can't be read";
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        var unreadable = error != null;
        if (unreadable)
        {
            _warn("the saved Keeps could not be read, so none are written until they can be: " + error);
        }

        Interlocked.Exchange(ref _keepsUnreadSince, unreadable ? _utcNow().Ticks : 0);
        return new ConcurrentDictionary<string, DateTime>(
            (saved ?? new Dictionary<string, DateTime>()).Select(pair => new KeyValuePair<string, DateTime>(pair.Key, LeavingSoonClock.Utc(pair.Value) ?? pair.Value)),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Changes the Keeps and saves them, one writer at a time. The change is made to a copy and
    /// saved first; the Keeps in use only change once the write has worked.
    /// </summary>
    private void CommitKeeps(Action<Dictionary<string, DateTime>> change)
    {
        var live = WritableKeeps();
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
            Titles = new Dictionary<string, LeavingSoonTitle>(StringComparer.Ordinal);
            foreach (var title in snapshot.Titles ?? new List<LeavingSoonTitle>())
            {
                if (title != null && !string.IsNullOrEmpty(title.Id))
                {
                    Titles[title.Id] = title;
                }
            }
        }

        public Dictionary<string, LeavingSoonTitle> Titles { get; }
    }
}
