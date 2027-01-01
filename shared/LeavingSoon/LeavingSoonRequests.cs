namespace Moonfin.LeavingSoon;

/// <summary>
/// Deletion requests: a user asks for a movie or series to be deleted, an admin approves it with
/// a date, rejects it or cancels it, and the title leaves the Leaving Soon row on that date.
/// This class only keeps the queue; <see cref="LeavingSoonDeleter"/> is what deletes.
/// </summary>
public sealed class LeavingSoonRequests
{
    /// <summary>How far in the past an approval's date may be, so an admin picking "now" a minute late is not refused.</summary>
    internal static readonly TimeSpan PastTolerance = TimeSpan.FromMinutes(5);

    /// <summary>The farthest ahead an approval's date may be.</summary>
    internal static readonly TimeSpan FurthestAhead = TimeSpan.FromDays(3650);

    private readonly LeavingSoonTracker _tracker;
    private readonly LeavingSoonDeleteQueue _queue;
    private readonly ILeavingSoonLibrary _library;
    private readonly Func<DateTime> _utcNow;

    public LeavingSoonRequests(LeavingSoonTracker tracker, LeavingSoonDeleteQueue queue, ILeavingSoonLibrary library, Func<DateTime>? utcNow = null)
    {
        _tracker = tracker;
        _queue = queue;
        _library = library;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// Whether a title's details page may offer a request, and where the user's own request
    /// stands. Adds both to what the tracker says about the title.
    /// </summary>
    public LeavingSoonItemResponse Item(LeavingSoonSettings? settings, LeavingSoonDeleteSettings deleteSettings, LeavingSoonViewer? viewer, string? key)
    {
        var response = _tracker.Item(settings, viewer, key);
        if (viewer == null || key == null || string.IsNullOrEmpty(viewer.UserId))
        {
            return response;
        }

        var own = _queue.StateFor(viewer.UserId, key);
        var mayAsk = deleteSettings.RequestsEnabled
            && (own == null || !LeavingSoonRequestStatus.IsOpen(own.Status))
            && !_queue.Scheduled().ContainsKey(key)
            && _library.Find(key) is { IsDeletable: true };

        // Only a title the user can see is answered for at all.
        if ((own != null || mayAsk) && _tracker.CanSee(viewer, key))
        {
            response.CanRequestDelete = mayAsk;
            response.RequestState = own == null ? null : LeavingSoonRequestState.From(own);
        }

        return response;
    }

    /// <summary>A user's request for a title to be deleted. Asking again while one is open answers with the open one.</summary>
    public (int Status, LeavingSoonRequestResponse Body) RequestDelete(LeavingSoonDeleteSettings deleteSettings, LeavingSoonViewer? viewer, string? key, string? reason)
    {
        if (!deleteSettings.RequestsEnabled)
        {
            return Refused(403, "Deletion requests are turned off");
        }

        if (viewer == null || string.IsNullOrEmpty(viewer.UserId) || key == null)
        {
            return Refused(404, "Item not found");
        }

        var text = (reason ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return Refused(400, "Give a reason for the request");
        }

        if (text.Length > LeavingSoonDeleteQueue.MaxReasonLength)
        {
            return Refused(400, "The reason is longer than " + LeavingSoonDeleteQueue.MaxReasonLength + " characters");
        }

        var item = _library.Find(key);
        if (!_tracker.CanSee(viewer, key) || item == null || !item.IsDeletable)
        {
            return Refused(404, "Item not found");
        }

        // One open request per user and title: asking again answers with the open one.
        // A title another user's request already scheduled can't be asked for again.
        var own = _queue.StateFor(viewer.UserId, key);
        if ((own == null || !LeavingSoonRequestStatus.IsOpen(own.Status)) && _queue.Scheduled().ContainsKey(key))
        {
            return Refused(409, "An admin already scheduled this title for deletion");
        }

        var (outcome, _) = _queue.Submit(key, item.Name, item.Year, item.Type, viewer.UserId, viewer.UserName, text);
        if (!outcome.Ok)
        {
            return Refused(outcome.Status, outcome.Error ?? "The request could not be saved");
        }

        return (200, new LeavingSoonRequestResponse { Success = true, RequestState = LeavingSoonRequestState.From(outcome.Request!) });
    }

    /// <summary>The admin's queue. <paramref name="status"/> narrows it to one status.</summary>
    public (int Status, LeavingSoonRequestList Body) List(LeavingSoonViewer? viewer, string? status)
    {
        if (viewer == null || !viewer.IsAdmin)
        {
            return (403, new LeavingSoonRequestList { Success = false, Error = AdminOnly });
        }

        var list = new LeavingSoonRequestList();
        list.Requests.AddRange(_queue.List(status).Select(LeavingSoonRequestEntry.From));
        return (200, list);
    }

    /// <summary>
    /// Schedules a request for deletion on <paramref name="deleteAt"/>, which is the countdown
    /// length from now when empty. A date once set is not moved; cancel takes it off.
    /// </summary>
    public (int Status, LeavingSoonAdminActionResponse Body) Approve(LeavingSoonDeleteSettings deleteSettings, LeavingSoonViewer? viewer, string? id, string? deleteAt)
    {
        if (viewer == null || !viewer.IsAdmin)
        {
            return Failure(403, AdminOnly);
        }

        var now = _utcNow();
        DateTime when;
        if (string.IsNullOrWhiteSpace(deleteAt))
        {
            when = now.AddDays(deleteSettings.GraceDays);
        }
        else if (!LeavingSoonBody.TryParseDate(deleteAt, out when))
        {
            return Failure(400, "The date is not valid");
        }

        if (when < now - PastTolerance)
        {
            return Failure(400, "The date is in the past");
        }

        if (when > now + FurthestAhead)
        {
            return Failure(400, "The date is too far ahead");
        }

        // A date a minute ago is read as now.
        if (when < now)
        {
            when = now;
        }

        var request = _queue.Get(id);
        if (request == null)
        {
            return Failure(404, "Request not found");
        }

        // Scheduling a title that is already gone would only fail on its date.
        if (_library.Find(request.ItemId) is not { IsDeletable: true })
        {
            return Failure(404, "The title is no longer in the library");
        }

        return Answer(_queue.Approve(id, when, AdminName(viewer)));
    }

    /// <summary>Turns a waiting request down, with a note the user can read.</summary>
    public (int Status, LeavingSoonAdminActionResponse Body) Reject(LeavingSoonViewer? viewer, string? id, string? note)
    {
        if (viewer == null || !viewer.IsAdmin)
        {
            return Failure(403, AdminOnly);
        }

        var text = (note ?? string.Empty).Trim();
        if (text.Length > LeavingSoonDeleteQueue.MaxNoteLength)
        {
            return Failure(400, "The note is longer than " + LeavingSoonDeleteQueue.MaxNoteLength + " characters");
        }

        return Answer(_queue.Reject(id, text, AdminName(viewer)));
    }

    /// <summary>Takes a scheduled request off its date. The title goes back to its normal countdown.</summary>
    public (int Status, LeavingSoonAdminActionResponse Body) Cancel(LeavingSoonViewer? viewer, string? id)
    {
        if (viewer == null || !viewer.IsAdmin)
        {
            return Failure(403, AdminOnly);
        }

        return Answer(_queue.Cancel(id, AdminName(viewer)));
    }

    internal const string AdminOnly = "Only admins can manage deletion requests";

    private static string AdminName(LeavingSoonViewer viewer) =>
        string.IsNullOrWhiteSpace(viewer.UserName) ? viewer.UserId : viewer.UserName;

    private static (int Status, LeavingSoonRequestResponse Body) Refused(int status, string error) =>
        (status, new LeavingSoonRequestResponse { Error = error });

    private static (int Status, LeavingSoonAdminActionResponse Body) Failure(int status, string error) =>
        (status, new LeavingSoonAdminActionResponse { Error = error });

    private static (int Status, LeavingSoonAdminActionResponse Body) Answer(LeavingSoonDeleteQueue.Outcome outcome) =>
        outcome.Ok
            ? (200, new LeavingSoonAdminActionResponse { Success = true, Request = LeavingSoonRequestEntry.From(outcome.Request!) })
            : (outcome.Status, new LeavingSoonAdminActionResponse { Error = outcome.Error, Request = outcome.Request == null ? null : LeavingSoonRequestEntry.From(outcome.Request) });
}
