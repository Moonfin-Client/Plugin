using System.Text.Json;
using Moonfin.LiveTv;

namespace Moonfin.LeavingSoon;

/// <summary>The titles an admin scheduled for deletion, and the date each one leaves.</summary>
public interface ILeavingSoonSchedule
{
    /// <summary>The server's key of each scheduled title, and the earliest date any request scheduled it for.</summary>
    IReadOnlyDictionary<string, DateTime> Scheduled();
}

/// <summary>
/// The queue's file. Unlike the other state files, its backup copy can't stand in for it unnoticed:
/// it is one write old, so it can still have a date on a delete that was cancelled or already tried.
/// </summary>
public interface ILeavingSoonRequestFile : IStateFile
{
    /// <summary>
    /// This file alone, never its backup: null when it is missing or invalid. Throws when it is
    /// there but can't be opened.
    /// </summary>
    T? ReadExact<T>(string path, Func<string, T?> parse)
        where T : class;
}

/// <summary>
/// The admin's queue of deletion requests, kept in memory and in <c>requests.json</c>. Each change
/// is saved before it is reported, and undone in memory when the save fails, so what the queue
/// says is what a restart will read back. Nothing in here deletes anything.
/// </summary>
public sealed class LeavingSoonDeleteQueue : ILeavingSoonSchedule
{
    public const string FileName = "requests.json";
    public const int MaxReasonLength = 1000;
    public const int MaxNoteLength = 1000;

    /// <summary>One user's open requests at most, so a single account can't fill the queue.</summary>
    public const int MaxOpenPerUser = 50;

    /// <summary>
    /// How many requests are kept. Past it the oldest finished ones are dropped; one still open is
    /// never dropped.
    /// </summary>
    public const int MaxKept = 1000;

    /// <summary>What a scheduled request says once its date was found only in the backup copy.</summary>
    public const string RecoveredError = "Restored from a backup copy, so this delete was stopped. Ask again if the title should still be deleted.";

    private readonly string _folder;
    private readonly ILeavingSoonRequestFile _files;
    private readonly Action<string> _warn;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new object();
    private List<LeavingSoonDeleteRequest>? _requests;

    // Set while the file is there but can't be read. Nothing is saved then, or the requests in it would be lost.
    private bool _unreadable;

    public LeavingSoonDeleteQueue(string folder, ILeavingSoonRequestFile files, Action<string> warn, Func<DateTime>? utcNow = null)
    {
        _folder = folder;
        _files = files;
        _warn = warn;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>What a queue change answers with: the HTTP status, and the request or what was wrong.</summary>
    public readonly struct Outcome
    {
        public Outcome(int status, LeavingSoonDeleteRequest? request, string? error)
        {
            Status = status;
            Request = request;
            Error = error;
        }

        public int Status { get; }

        public LeavingSoonDeleteRequest? Request { get; }

        public string? Error { get; }

        public bool Ok => Status == 200;
    }

    /// <summary>
    /// Adds a request, unless this user has one open for the title already, which comes back
    /// instead with Created false.
    /// </summary>
    public (Outcome Outcome, bool Created) Submit(string itemKey, string itemName, int? year, string type, string userId, string userName, string reason)
    {
        lock (_gate)
        {
            var requests = Load();
            var existing = requests.FirstOrDefault(r => r.UserId == userId && r.ItemId == itemKey && LeavingSoonRequestStatus.IsOpen(r.Status));
            if (existing != null)
            {
                return (new Outcome(200, existing.Copy(), null), false);
            }

            if (requests.Count(r => r.UserId == userId && LeavingSoonRequestStatus.IsOpen(r.Status)) >= MaxOpenPerUser)
            {
                return (new Outcome(429, null, "You have too many open requests"), false);
            }

            var request = new LeavingSoonDeleteRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                ItemId = itemKey,
                ItemName = itemName,
                Year = year,
                Type = type,
                UserId = userId,
                UserName = userName,
                Reason = reason,
                CreatedAt = _utcNow(),
                Status = LeavingSoonRequestStatus.Pending
            };

            requests.Add(request);
            Prune(requests);
            if (!TrySave(requests, () => requests.Remove(request)))
            {
                return (new Outcome(500, null, "The request could not be saved"), false);
            }

            return (new Outcome(200, request.Copy(), null), true);
        }
    }

    /// <summary>One request, or null when there is none by that id.</summary>
    public LeavingSoonDeleteRequest? Get(string? id)
    {
        lock (_gate)
        {
            return Load().FirstOrDefault(r => r.Id == id)?.Copy();
        }
    }

    /// <summary>The requests, those waiting for an admin first, then the rest newest first. <paramref name="status"/> narrows it when it names one.</summary>
    public IReadOnlyList<LeavingSoonDeleteRequest> List(string? status)
    {
        lock (_gate)
        {
            return Load()
                .Where(r => !LeavingSoonRequestStatus.IsKnown(status) || r.Status == status)
                .OrderBy(r => r.Status == LeavingSoonRequestStatus.Pending ? 0 : r.Status == LeavingSoonRequestStatus.Scheduled ? 1 : 2)
                .ThenByDescending(r => r.CreatedAt)
                .Select(r => r.Copy())
                .ToList();
        }
    }

    /// <summary>
    /// What a user is told about one title: their newest request that is waiting, scheduled,
    /// rejected or failed. A cancelled or finished one says nothing.
    /// </summary>
    public LeavingSoonDeleteRequest? StateFor(string userId, string itemKey)
    {
        lock (_gate)
        {
            return Load()
                .Where(r => r.UserId == userId && r.ItemId == itemKey && r.Status != LeavingSoonRequestStatus.Cancelled && r.Status != LeavingSoonRequestStatus.Deleted)
                .OrderBy(r => LeavingSoonRequestStatus.IsOpen(r.Status) ? 0 : 1)
                .ThenByDescending(r => r.CreatedAt)
                .FirstOrDefault()?.Copy();
        }
    }

    public IReadOnlyDictionary<string, DateTime> Scheduled()
    {
        lock (_gate)
        {
            var scheduled = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (var request in Load())
            {
                if (request.Status == LeavingSoonRequestStatus.Scheduled && request.DeleteAt is { } at
                    && (!scheduled.TryGetValue(request.ItemId, out var earlier) || at < earlier))
                {
                    scheduled[request.ItemId] = at;
                }
            }

            return scheduled;
        }
    }

    /// <summary>Schedules a waiting or already scheduled request for <paramref name="deleteAt"/>, which moves a scheduled one.</summary>
    public Outcome Approve(string? id, DateTime deleteAt, string adminName)
    {
        var now = _utcNow();
        return Change(id, request =>
        {
            if (request.Status != LeavingSoonRequestStatus.Pending && request.Status != LeavingSoonRequestStatus.Scheduled)
            {
                return "Only a waiting or scheduled request can be approved";
            }

            request.Status = LeavingSoonRequestStatus.Scheduled;
            request.DeleteAt = deleteAt;
            request.DecidedBy = adminName;
            request.DecidedAt = now;
            request.AdminNote = null;
            request.Result = null;
            request.Error = null;
            return null;
        });
    }

    /// <summary>Turns a waiting request down. A scheduled one is cancelled instead.</summary>
    public Outcome Reject(string? id, string? note, string adminName)
    {
        var now = _utcNow();
        return Change(id, request =>
        {
            if (request.Status != LeavingSoonRequestStatus.Pending)
            {
                return "Only a waiting request can be rejected";
            }

            request.Status = LeavingSoonRequestStatus.Rejected;
            request.DecidedBy = adminName;
            request.DecidedAt = now;
            request.AdminNote = string.IsNullOrWhiteSpace(note) ? null : note;
            return null;
        });
    }

    /// <summary>Takes a scheduled request off its date. The title goes back to its normal countdown.</summary>
    public Outcome Cancel(string? id, string adminName)
    {
        var now = _utcNow();
        return Change(id, request =>
        {
            if (request.Status != LeavingSoonRequestStatus.Scheduled)
            {
                return "Only a scheduled request can be cancelled";
            }

            request.Status = LeavingSoonRequestStatus.Cancelled;
            request.DecidedBy = adminName;
            request.DecidedAt = now;
            return null;
        });
    }

    /// <summary>The scheduled requests whose date came, earliest first.</summary>
    public IReadOnlyList<string> DueIds(DateTime now)
    {
        lock (_gate)
        {
            return Load()
                .Where(r => r.Status == LeavingSoonRequestStatus.Scheduled && r.DeleteAt is { } at && at <= now)
                .OrderBy(r => r.DeleteAt)
                .ThenBy(r => r.CreatedAt)
                .Select(r => r.Id)
                .ToList();
        }
    }

    /// <summary>
    /// Takes a request that is due for its delete, saving that before the delete starts: the
    /// request becomes failed until the delete is confirmed, and any other approval for the same
    /// title goes back to waiting. A delete that fails or is interrupted therefore never runs again
    /// without a new approval. False when the request isn't scheduled and due any more.
    /// </summary>
    public bool Claim(string id, DateTime now)
    {
        lock (_gate)
        {
            var requests = Load();
            var request = requests.FirstOrDefault(r => r.Id == id);
            if (request == null || request.Status != LeavingSoonRequestStatus.Scheduled || request.DeleteAt is not { } at || at > now)
            {
                return false;
            }

            var before = requests.Select(r => r.Copy()).ToList();
            request.Status = LeavingSoonRequestStatus.Failed;
            request.Result = null;
            request.Error = "The delete started and was not confirmed. Check the library.";
            foreach (var other in requests.Where(r => r.Id != id && r.ItemId == request.ItemId && r.Status == LeavingSoonRequestStatus.Scheduled))
            {
                other.Status = LeavingSoonRequestStatus.Pending;
                other.DeleteAt = null;
                other.DecidedBy = null;
                other.DecidedAt = null;
                other.Result = null;
            }

            return TrySave(requests, () => Restore(requests, before));
        }
    }

    /// <summary>
    /// Records that a claimed delete went through. Any other open request for the same title is
    /// closed with it, since there is nothing left to delete.
    /// </summary>
    public void Complete(string id, string result)
    {
        lock (_gate)
        {
            var requests = Load();
            var request = requests.FirstOrDefault(r => r.Id == id);
            if (request == null)
            {
                return;
            }

            var before = requests.Select(r => r.Copy()).ToList();
            request.Status = LeavingSoonRequestStatus.Deleted;
            request.Result = result;
            request.Error = null;
            var now = _utcNow();
            foreach (var other in requests.Where(r => r.Id != id && r.ItemId == request.ItemId && LeavingSoonRequestStatus.IsOpen(r.Status)))
            {
                other.Status = LeavingSoonRequestStatus.Deleted;
                other.DecidedAt = now;
                other.Result = "The title was deleted for another request";
            }

            TrySave(requests, () => Restore(requests, before));
        }
    }

    /// <summary>Marks a request failed, with what went wrong. It is not tried again on its own.</summary>
    public void Fail(string id, string error)
    {
        Change(id, request =>
        {
            request.Status = LeavingSoonRequestStatus.Failed;
            request.Result = null;
            request.Error = error;
            return null;
        });
    }

    /// <summary>Notes what a dry run would have done, on a request that is still scheduled. Nothing else changes.</summary>
    public void NoteDryRun(string id, string result)
    {
        Change(id, request =>
        {
            if (request.Status != LeavingSoonRequestStatus.Scheduled)
            {
                return "Not scheduled";
            }

            request.Result = result;
            return null;
        });
    }

    // Applies one change to one request and saves it; the change answers with what is wrong, or null.
    private Outcome Change(string? id, Func<LeavingSoonDeleteRequest, string?> change)
    {
        lock (_gate)
        {
            var requests = Load();
            var request = requests.FirstOrDefault(r => r.Id == id);
            if (request == null)
            {
                return new Outcome(404, null, "Request not found");
            }

            var before = request.Copy();
            var problem = change(request);
            if (problem != null)
            {
                Restore(request, before);
                return new Outcome(409, request.Copy(), problem);
            }

            if (!TrySave(requests, () => Restore(request, before)))
            {
                return new Outcome(500, null, "The change could not be saved");
            }

            return new Outcome(200, request.Copy(), null);
        }
    }

    private static void Restore(LeavingSoonDeleteRequest request, LeavingSoonDeleteRequest before)
    {
        request.Status = before.Status;
        request.DecidedBy = before.DecidedBy;
        request.DecidedAt = before.DecidedAt;
        request.DeleteAt = before.DeleteAt;
        request.AdminNote = before.AdminNote;
        request.Result = before.Result;
        request.Error = before.Error;
    }

    private static void Restore(List<LeavingSoonDeleteRequest> requests, List<LeavingSoonDeleteRequest> before)
    {
        foreach (var saved in before)
        {
            var current = requests.FirstOrDefault(r => r.Id == saved.Id);
            if (current != null)
            {
                Restore(current, saved);
            }
        }
    }

    private bool TrySave(List<LeavingSoonDeleteRequest> requests, Action undo)
    {
        if (_unreadable)
        {
            undo();
            _warn("the deletion requests were not saved, as the saved ones can't be read");
            return false;
        }

        try
        {
            Directory.CreateDirectory(_folder);
            _files.Write(Path.Combine(_folder, FileName), JsonSerializer.Serialize(new LeavingSoonRequestFile { Requests = requests }));
            return true;
        }
        catch (Exception ex)
        {
            undo();
            _warn("the deletion requests could not be saved: " + ex.Message);
            return false;
        }
    }

    // Drops the oldest finished requests past the cap. One still open stays.
    private static void Prune(List<LeavingSoonDeleteRequest> requests)
    {
        var extra = requests.Count - MaxKept;
        if (extra <= 0)
        {
            return;
        }

        foreach (var old in requests.Where(r => !LeavingSoonRequestStatus.IsOpen(r.Status)).OrderBy(r => r.CreatedAt).Take(extra).ToList())
        {
            requests.Remove(old);
        }
    }

    private List<LeavingSoonDeleteRequest> Load()
    {
        if (_requests != null)
        {
            return _requests;
        }

        var path = Path.Combine(_folder, FileName);
        LeavingSoonRequestFile? saved = null;
        var recovered = false;
        string? error = null;
        try
        {
            saved = ReadCopy(path);
            if (saved == null)
            {
                saved = ReadCopy(path + ".bak");
                recovered = saved != null;
            }

            // A copy that is missing and one that is invalid both read as null.
            if (saved == null && (File.Exists(path) || File.Exists(path + ".bak")))
            {
                error = "the file is there but can't be read";
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        // Not kept, so the next call reads the file again, and nothing is saved over it meanwhile.
        _unreadable = error != null;
        if (_unreadable)
        {
            _warn("the saved deletion requests could not be read, so none are saved until they can be: " + error);
            return new List<LeavingSoonDeleteRequest>();
        }

        _requests = (saved?.Requests ?? new List<LeavingSoonDeleteRequest>())
            .Where(r => r != null && !string.IsNullOrEmpty(r.Id))
            .ToList();
        foreach (var request in _requests)
        {
            request.CreatedAt = LeavingSoonClock.Utc(request.CreatedAt) ?? request.CreatedAt;
            request.DecidedAt = request.DecidedAt is { } decided ? LeavingSoonClock.Utc(decided) ?? decided : null;
            request.DeleteAt = request.DeleteAt is { } at ? LeavingSoonClock.Utc(at) ?? at : null;
        }

        if (recovered)
        {
            StopRecoveredDeletes(_requests);
        }

        return _requests;
    }

    private LeavingSoonRequestFile? ReadCopy(string path) =>
        _files.ReadExact(path, text => JsonSerializer.Deserialize<LeavingSoonRequestFile>(text));

    // The backup is one write old: a delete it has as scheduled may since have been cancelled, moved
    // or tried. None of them runs until a user asks again and an admin approves it.
    private void StopRecoveredDeletes(List<LeavingSoonDeleteRequest> requests)
    {
        var stopped = 0;
        foreach (var request in requests.Where(r => r.Status == LeavingSoonRequestStatus.Scheduled))
        {
            request.Status = LeavingSoonRequestStatus.Failed;
            request.Result = null;
            request.Error = RecoveredError;
            stopped++;
        }

        _warn("the deletion requests were restored from their backup copy, and " + stopped + " scheduled deletes were stopped");

        // Saved so the file is whole again. If that fails, the next start reads the backup and
        // stops them again.
        TrySave(requests, () => { });
    }
}
