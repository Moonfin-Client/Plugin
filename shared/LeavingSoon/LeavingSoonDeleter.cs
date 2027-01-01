namespace Moonfin.LeavingSoon;

/// <summary>A movie or series as the server's library holds it.</summary>
/// <param name="Key">The server's key for it, as <see cref="LeavingSoonTitle.Id"/>.</param>
/// <param name="Name">What the server calls it.</param>
/// <param name="Year">Its production year, when the server has one.</param>
/// <param name="Type">Movie or Series. Nothing else is ever deleted.</param>
/// <param name="Path">Where it lives on disk, for the log.</param>
public sealed record LeavingSoonLibraryItem(string Key, string Name, int? Year, string Type, string? Path)
{
    public const string Movie = "Movie";
    public const string Series = "Series";

    public bool IsDeletable => Type == Movie || Type == Series;
}

/// <summary>
/// The only way the scheduled delete reaches the library. Each server's plugin implements it
/// with its own library manager; tests implement it with a fake that deletes nothing.
/// </summary>
public interface ILeavingSoonLibrary
{
    /// <summary>The title, or null when the library no longer holds it.</summary>
    LeavingSoonLibraryItem? Find(string key);

    /// <summary>Deletes a movie or series with its files. Throws when it can't.</summary>
    void Delete(string key);
}

/// <summary>What one run of the scheduled delete did.</summary>
public sealed class LeavingSoonDeleteRun
{
    public int Deleted { get; set; }

    public int WouldDelete { get; set; }

    public int Failed { get; set; }

    /// <summary>Requests the run looked at. The cap counts these when it deletes.</summary>
    public int Handled { get; set; }

    /// <summary>True when an error ended the run early.</summary>
    public bool Stopped { get; set; }
}

/// <summary>
/// Deletes the titles an admin scheduled, once their date has come. It deletes only a request an
/// admin approved, only with the delete switch on, one title at a time, and checks everything
/// again right before each one. With the dry-run switch on it only says what it would do.
/// </summary>
public sealed class LeavingSoonDeleter
{
    /// <summary>The most requests one run deletes. The rest wait for the next run. A dry run has no cap.</summary>
    public const int MaxPerRun = 10;

    private readonly LeavingSoonDeleteQueue _queue;
    private readonly ILeavingSoonLibrary _library;
    private readonly Action<string> _info;
    private readonly Action<string> _warn;
    private readonly Func<DateTime> _utcNow;

    /// <param name="queue">The requests to work through.</param>
    /// <param name="library">The only way the deletes reach the library.</param>
    /// <param name="utcNow">The clock, for tests.</param>
    /// <param name="info">Gets one line for every delete, or every delete a dry run skipped.</param>
    /// <param name="warn">Gets what went wrong.</param>
    public LeavingSoonDeleter(LeavingSoonDeleteQueue queue, ILeavingSoonLibrary library, Action<string> info, Action<string> warn, Func<DateTime>? utcNow = null)
    {
        _queue = queue;
        _library = library;
        _info = info;
        _warn = warn;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <param name="settings">Read again before every title, so switching the delete off stops the run at the next one.</param>
    /// <param name="cancellationToken">Stops the run before the next title.</param>
    public LeavingSoonDeleteRun Run(Func<LeavingSoonDeleteSettings> settings, CancellationToken cancellationToken)
    {
        var run = new LeavingSoonDeleteRun();
        if (!settings().DeleteEnabled)
        {
            return run;
        }

        foreach (var id in _queue.DueIds(_utcNow()))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Everything is looked at again here, since the admin may have changed it since the list was made.
            var current = settings();
            var now = _utcNow();
            var request = _queue.Get(id);
            // The cap limits deletes. A dry run lists every due request, or the later ones would
            // first be seen when they are deleted.
            if (!current.DeleteEnabled || (!current.DryRun && run.Handled >= MaxPerRun))
            {
                break;
            }

            if (request == null || request.Status != LeavingSoonRequestStatus.Scheduled || request.DeleteAt is not { } at || at > now)
            {
                continue;
            }

            run.Handled++;
            if (!HandleOne(request, current.DryRun, now, run))
            {
                run.Stopped = true;
                break;
            }
        }

        return run;
    }

    // False when the run should stop.
    private bool HandleOne(LeavingSoonDeleteRequest request, bool dryRun, DateTime now, LeavingSoonDeleteRun run)
    {
        LeavingSoonLibraryItem? item;
        try
        {
            item = _library.Find(request.ItemId);
        }
        catch (Exception ex)
        {
            return Failed(request, "the title could not be looked up: " + ex.Message, run);
        }

        if (item == null)
        {
            _queue.Fail(request.Id, "The title is no longer in the library");
            _info(Line("skipped, the title is no longer in the library", request, null));
            run.Failed++;
            return true;
        }

        if (!item.IsDeletable)
        {
            _queue.Fail(request.Id, "Only a movie or a series is deleted, and this is a " + item.Type);
            _info(Line("skipped, it is a " + Clean(item.Type) + ", not a movie or series", request, item));
            run.Failed++;
            return true;
        }

        if (dryRun)
        {
            _queue.NoteDryRun(request.Id, "Dry run: would delete on " + LeavingSoonClock.Format(now));
            _info(Line("would delete (dry run, nothing was deleted)", request, item));
            run.WouldDelete++;
            return true;
        }

        // Saved before the delete starts, so a crash in the middle can't end in a second try.
        if (!_queue.Claim(request.Id, now))
        {
            return true;
        }

        try
        {
            _library.Delete(request.ItemId);
        }
        catch (Exception ex)
        {
            return Failed(request, ex.Message, run, item);
        }

        _queue.Complete(request.Id, "Deleted on " + LeavingSoonClock.Format(_utcNow()));
        _info(Line("deleted", request, item));
        run.Deleted++;
        return true;
    }

    private bool Failed(LeavingSoonDeleteRequest request, string error, LeavingSoonDeleteRun run, LeavingSoonLibraryItem? item = null)
    {
        _queue.Fail(request.Id, error);
        _warn(Line("failed, " + Clean(error), request, item));
        run.Failed++;
        return false;
    }

    // One line: who asked, who approved, which title, and what came of it.
    private static string Line(string outcome, LeavingSoonDeleteRequest request, LeavingSoonLibraryItem? item) =>
        "Leaving Soon delete: " + outcome
        + ", request " + request.Id
        + ", item " + Clean(request.ItemId) + " \"" + Clean(item?.Name ?? request.ItemName) + "\""
        + " (" + Clean(item?.Type ?? request.Type) + ", " + Clean(item?.Path ?? "no path") + ")"
        + ", requested by " + Clean(request.UserName)
        + ", approved by " + Clean(request.DecidedBy ?? "unknown");

    // A name or path can hold a line break, which would split the log line.
    private static string Clean(string? text) =>
        new string((text ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
}
