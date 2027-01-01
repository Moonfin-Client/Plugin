using System.Text;
using Moonfin.LiveTv;
using Xunit;

namespace Moonfin.LeavingSoon.Tests;

/// <summary>
/// Deletion requests, the admin's queue, how a scheduled title shows in the row, and the
/// scheduled delete. The delete only ever reaches a fake library here, which records what it was
/// asked to delete and deletes nothing.
/// </summary>
public sealed class LeavingSoonDeleteTests : IDisposable
{
    private static readonly DateTime Now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "moonfin-leaving-soon-delete-" + Guid.NewGuid().ToString("N"));
    private readonly LeavingSoonTests.MemoryStateFile _files = new LeavingSoonTests.MemoryStateFile();
    private readonly List<string> _warnings = new List<string>();
    private readonly List<string> _infos = new List<string>();
    private readonly FakeLibrary _library = new FakeLibrary();
    private DateTime _now = Now;
    private List<LeavingSoonTitle> _titles = new List<LeavingSoonTitle>();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // The queue

    [Fact]
    public void ARequestIsKeptAndAskingAgainReturnsTheOpenOne()
    {
        var queue = Queue();

        var (first, created) = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "Never watched");
        var (second, createdAgain) = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "Still never");
        var (other, createdByOther) = queue.Submit("a", "Heat", 1995, "Movie", "u2", "kim", "Me neither");

        Assert.True(created);
        Assert.False(createdAgain);
        Assert.True(createdByOther);
        Assert.Equal(first.Request!.Id, second.Request!.Id);
        Assert.Equal("Never watched", second.Request.Reason);
        Assert.NotEqual(first.Request.Id, other.Request!.Id);
        Assert.Equal(LeavingSoonRequestStatus.Pending, first.Request.Status);
        Assert.Equal(2, queue.List(null).Count);
    }

    [Fact]
    public void TheQueueSurvivesARestart()
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "Never watched").Outcome.Request!.Id;
        queue.Approve(id, Now.AddDays(14), "admin");

        var restarted = Queue();

        var request = Assert.Single(restarted.List(null));
        Assert.Equal((id, LeavingSoonRequestStatus.Scheduled, (DateTime?)Now.AddDays(14), "admin"), (request.Id, request.Status, request.DeleteAt, request.DecidedBy));
        Assert.Equal(Now.AddDays(14), restarted.Scheduled()["a"]);
    }

    [Fact]
    public void AnAdminApprovesRejectsAndCancelsAndEachOnlyFromTheRightStatus()
    {
        var queue = Queue();
        var approved = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        var rejected = queue.Submit("b", "Alien", 1979, "Movie", "u1", "sam", "r").Outcome.Request!.Id;

        Assert.True(queue.Approve(approved, Now.AddDays(7), "admin").Ok);
        Assert.Equal(409, queue.Reject(approved, "no", "admin").Status);
        Assert.True(queue.Reject(rejected, "Others like it", "admin").Ok);
        Assert.Equal("Others like it", queue.Get(rejected)!.AdminNote);
        Assert.Equal(409, queue.Approve(rejected, Now.AddDays(7), "admin").Status);
        Assert.Equal(409, queue.Cancel(rejected, "admin").Status);
        Assert.Equal(404, queue.Approve("missing", Now, "admin").Status);

        // A stale pending card can't move a date already set. Only cancel takes it off the schedule.
        Assert.Equal(409, queue.Approve(approved, Now.AddDays(3), "other").Status);
        Assert.Equal(Now.AddDays(7), queue.Scheduled()["a"]);
        Assert.Equal("admin", queue.Get(approved)!.DecidedBy);
        Assert.True(queue.Cancel(approved, "admin").Ok);
        Assert.Empty(queue.Scheduled());
        Assert.Equal(LeavingSoonRequestStatus.Cancelled, queue.Get(approved)!.Status);
    }

    [Fact]
    public void ATitleScheduledByTwoRequestsLeavesOnTheEarlierDate()
    {
        var queue = Queue();
        var first = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        var second = queue.Submit("a", "Heat", 1995, "Movie", "u2", "kim", "r").Outcome.Request!.Id;

        queue.Approve(first, Now.AddDays(20), "admin");
        queue.Approve(second, Now.AddDays(5), "admin");

        Assert.Equal(Now.AddDays(5), queue.Scheduled()["a"]);
    }

    [Fact]
    public void ARequestsFileThatCannotBeReadIsNeverWrittenOver()
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        queue.Approve(id, Now.AddDays(7), "admin");

        // After a restart the file is there on disk but can't be read.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, LeavingSoonDeleteQueue.FileName), "unreadable");
        _files.FailReadsOf = LeavingSoonDeleteQueue.FileName;
        var restarted = Queue();
        var writes = _files.WritesOf(LeavingSoonDeleteQueue.FileName);

        var (outcome, created) = restarted.Submit("b", "Ronin", 1998, "Movie", "u2", "kim", "r");
        Assert.Equal(500, outcome.Status);
        Assert.False(created);
        Assert.Equal(writes, _files.WritesOf(LeavingSoonDeleteQueue.FileName));

        // Once it reads again, the scheduled request is still there and a new one is added to it.
        _files.FailReadsOf = null;
        Assert.True(restarted.Submit("b", "Ronin", 1998, "Movie", "u2", "kim", "r").Created);
        Assert.Equal(id, Assert.Single(restarted.List(LeavingSoonRequestStatus.Scheduled)).Id);
        Assert.Equal(2, restarted.List(null).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACancelledDeleteDoesNotComeBackFromTheBackup(bool lost)
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        queue.Approve(id, Now.AddDays(7), "admin");
        queue.Cancel(id, "admin");

        // The backup still has the request scheduled.
        var path = Path.Combine(_folder, LeavingSoonDeleteQueue.FileName);
        if (lost) _files.Lose(path); else _files.Corrupt(path);
        var restarted = Queue();

        Assert.Empty(restarted.DueIds(Now.AddDays(8)));
        Assert.Empty(restarted.Scheduled());
        Assert.False(restarted.Claim(id, Now.AddDays(8)));
        var request = restarted.Get(id)!;
        Assert.Equal((LeavingSoonRequestStatus.Failed, LeavingSoonDeleteQueue.RecoveredError), (request.Status, request.Error));
        Assert.Contains(_warnings, w => w.Contains("1 scheduled deletes were stopped"));

        // The stop is saved, so it holds after another restart.
        Assert.Empty(Queue().DueIds(Now.AddDays(8)));
    }

    [Fact]
    public void AnInterruptedDeleteIsNotTriedAgainFromTheBackup()
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        queue.Approve(id, Now, "admin");
        Assert.True(queue.Claim(id, Now));

        _files.Corrupt(Path.Combine(_folder, LeavingSoonDeleteQueue.FileName));

        Assert.Empty(Queue().DueIds(Now.AddDays(1)));
    }

    [Fact]
    public void ARecoveredDeleteStaysStoppedWhileItCannotBeSaved()
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        queue.Approve(id, Now.AddDays(7), "admin");
        queue.Cancel(id, "admin");
        _files.Corrupt(Path.Combine(_folder, LeavingSoonDeleteQueue.FileName));

        _files.FailWrites = true;
        Assert.Empty(Queue().DueIds(Now.AddDays(8)));
        var restarted = Queue();
        Assert.Empty(restarted.DueIds(Now.AddDays(8)));

        // A user can ask again, and an admin's new approval runs as usual.
        _files.FailWrites = false;
        var again = restarted.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        restarted.Approve(again, Now.AddDays(9), "admin");
        Assert.Equal(again, Assert.Single(Queue().DueIds(Now.AddDays(10))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoApprovalsForOneTitleSendTheDeleteOnce(bool interrupted)
    {
        _library.Add("a", "Heat", "Movie");
        var queue = Queue();
        var ids = new[] { "u1", "u2" }.Select(user => queue.Submit("a", "Heat", 1995, "Movie", user, user, "r").Outcome.Request!.Id).ToList();
        foreach (var id in ids) queue.Approve(id, Now, "admin");

        if (interrupted)
        {
            // The server stopped between saving the claim and hearing back.
            Assert.True(queue.Claim(ids[0], Now));
            queue = Queue();
        }
        else
        {
            _library.ThrowOn.Add("a");
            Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        }

        _library.ThrowOn.Clear();
        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(interrupted ? 0 : 1, _library.Attempted.Count);
        var other = queue.Get(ids[1])!;
        Assert.Equal((LeavingSoonRequestStatus.Pending, (DateTime?)null, (string?)null), (other.Status, other.DeleteAt, other.DecidedBy));

        // A new approval is what sends it again.
        Assert.True(queue.Approve(ids[1], Now, "admin").Ok);
        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        Assert.Equal("a", Assert.Single(_library.Deleted));
    }

    [Fact]
    public void AClaimThatCannotBeSavedLeavesBothApprovals()
    {
        var queue = Queue();
        var ids = new[] { "u1", "u2" }.Select(user => queue.Submit("a", "Heat", 1995, "Movie", user, user, "r").Outcome.Request!.Id).ToList();
        foreach (var id in ids) queue.Approve(id, Now, "admin");

        _files.FailWrites = true;
        Assert.False(queue.Claim(ids[0], Now));

        Assert.All(ids, id => Assert.Equal(LeavingSoonRequestStatus.Scheduled, queue.Get(id)!.Status));
    }

    [Fact]
    public void AChangeThatCouldNotBeSavedIsUndone()
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;

        _files.FailWrites = true;
        var outcome = queue.Approve(id, Now.AddDays(7), "admin");
        _files.FailWrites = false;

        Assert.Equal(500, outcome.Status);
        Assert.Equal(LeavingSoonRequestStatus.Pending, queue.Get(id)!.Status);
        Assert.Empty(queue.Scheduled());
        Assert.Single(_warnings);
    }

    [Fact]
    public void OneUserCannotFillTheQueue()
    {
        var queue = Queue();
        for (var i = 0; i < LeavingSoonDeleteQueue.MaxOpenPerUser; i++)
        {
            Assert.True(queue.Submit("item" + i, "Title", null, "Movie", "u1", "sam", "r").Outcome.Ok);
        }

        Assert.Equal(429, queue.Submit("one-more", "Title", null, "Movie", "u1", "sam", "r").Outcome.Status);
        Assert.True(queue.Submit("one-more", "Title", null, "Movie", "u2", "kim", "r").Outcome.Ok);
    }

    [Fact]
    public void OldFinishedRequestsAreDroppedPastTheCapAndOpenOnesNever()
    {
        var queue = Queue();
        var open = queue.Submit("open", "Heat", 1995, "Movie", "u0", "sam", "r").Outcome.Request!.Id;
        for (var i = 0; i < LeavingSoonDeleteQueue.MaxKept + 20; i++)
        {
            _now = Now.AddMinutes(i);
            var id = queue.Submit("item" + i, "Title", null, "Movie", "user" + i, "x", "r").Outcome.Request!.Id;
            queue.Reject(id, null, "admin");
        }

        Assert.NotNull(queue.Get(open));
        Assert.True(queue.List(null).Count <= LeavingSoonDeleteQueue.MaxKept + 1);
    }

    [Fact]
    public void AUserOnlyHearsOfTheirOwnRequestAndNotOfOnesThatAreOver()
    {
        var queue = Queue();
        var id = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;

        Assert.Equal(id, queue.StateFor("u1", "a")!.Id);
        Assert.Null(queue.StateFor("u2", "a"));

        queue.Approve(id, Now.AddDays(1), "admin");
        queue.Cancel(id, "admin");
        Assert.Null(queue.StateFor("u1", "a"));
    }

    // Deletion requests

    [Fact]
    public void RequestsAreRefusedWhileTheAdminHasThemOff()
    {
        var requests = Requests(out _);

        var (status, body) = requests.RequestDelete(Switches(requests: false), User("u1"), "a", "Never watched");

        Assert.Equal(403, status);
        Assert.False(body.Success);
        Assert.NotNull(body.Error);
        Assert.Null(body.RequestState);
    }

    [Fact]
    public void ARequestNeedsAReasonOfAtMostAThousandCharactersAndATitleTheUserCanSee()
    {
        _library.Add("a", "Heat", "Movie");
        _library.Add("ep", "Pilot", "Episode");
        var requests = Requests(out _);

        Assert.Equal(400, requests.RequestDelete(Switches(), User("u1"), "a", "   ").Status);
        Assert.Equal(400, requests.RequestDelete(Switches(), User("u1"), "a", new string('x', 1001)).Status);
        Assert.Equal(200, requests.RequestDelete(Switches(), User("u1"), "a", new string('x', 1000)).Status);

        // Not visible, not in the library, not a movie or series, no such user.
        Assert.Equal(404, requests.RequestDelete(Switches(), UserSeeing("u2", "other"), "a", "r").Status);
        Assert.Equal(404, requests.RequestDelete(Switches(), User("u1"), "missing", "r").Status);
        Assert.Equal(404, requests.RequestDelete(Switches(), User("u1"), "ep", "r").Status);
        Assert.Equal(404, requests.RequestDelete(Switches(), User("u1"), null, "r").Status);
        Assert.Equal(404, requests.RequestDelete(Switches(), null, "a", "r").Status);
    }

    [Fact]
    public void AskingTwiceAnswersWithTheOpenRequestAndASecondUserGetsTheirOwn()
    {
        _library.Add("a", "Heat", "Movie", 1995);
        var requests = Requests(out var queue);

        var first = requests.RequestDelete(Switches(), User("u1", "sam"), "a", "Never watched").Body;
        var again = requests.RequestDelete(Switches(), User("u1", "sam"), "a", "Please").Body;
        var other = requests.RequestDelete(Switches(), User("u2", "kim"), "a", "Me too").Body;

        Assert.True(first.Success);
        Assert.Equal(first.RequestState!.Id, again.RequestState!.Id);
        Assert.NotEqual(first.RequestState.Id, other.RequestState!.Id);
        var stored = queue.Get(first.RequestState.Id)!;
        Assert.Equal(("Heat", (int?)1995, "Movie", "u1", "sam", "Never watched"), (stored.ItemName, stored.Year, stored.Type, stored.UserId, stored.UserName, stored.Reason));
    }

    [Fact]
    public void ATitleAnotherRequestScheduledCannotBeAskedForAgain()
    {
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _);
        var id = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;
        requests.Approve(Switches(), Admin(), id, null);

        Assert.Equal(409, requests.RequestDelete(Switches(), User("u2"), "a", "r").Status);

        // Their own scheduled request answers as before.
        var own = requests.RequestDelete(Switches(), User("u1"), "a", "r");
        Assert.Equal((200, LeavingSoonRequestStatus.Scheduled), (own.Status, own.Body.RequestState!.Status));
    }

    [Fact]
    public void TheDetailsAnswerOffersARequestUntilOneIsOpenAndThenShowsItsState()
    {
        _titles = new List<LeavingSoonTitle> { Title("a", Now.AddDays(-10)) };
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _);
        var user = User("u1");

        var before = requests.Item(Settings(), Switches(), user, "a");
        Assert.True(before.CanRequestDelete);
        Assert.Null(before.RequestState);
        Assert.False(requests.Item(Settings(), Switches(requests: false), user, "a").CanRequestDelete);
        Assert.False(requests.Item(null, Switches(requests: false), user, "a").CanRequestDelete);

        requests.RequestDelete(Switches(), user, "a", "r");
        var open = requests.Item(Settings(), Switches(), user, "a");
        Assert.False(open.CanRequestDelete);
        Assert.Equal(LeavingSoonRequestStatus.Pending, open.RequestState!.Status);

        // Someone else sees nothing of it, and can still ask.
        var other = requests.Item(Settings(), Switches(), User("u2"), "a");
        Assert.True(other.CanRequestDelete);
        Assert.Null(other.RequestState);

        // A title the user can't see, or that isn't a movie or series, is never offered.
        Assert.False(requests.Item(Settings(), Switches(), UserSeeing("u3", "other"), "a").CanRequestDelete);
        Assert.False(requests.Item(Settings(), Switches(), user, "missing").CanRequestDelete);
    }

    [Fact]
    public void ARejectedUserSeesTheNoteAndMayAskAgain()
    {
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _);
        var user = User("u1");
        var id = requests.RequestDelete(Switches(), user, "a", "r").Body.RequestState!.Id;

        Assert.Equal(200, requests.Reject(Admin(), id, "Others like it").Status);

        var item = requests.Item(Settings(), Switches(), user, "a");
        Assert.Equal((LeavingSoonRequestStatus.Rejected, "Others like it"), (item.RequestState!.Status, item.RequestState.AdminNote));
        Assert.True(item.CanRequestDelete);
    }

    // The admin's side

    [Fact]
    public void OnlyAdminsManageTheQueue()
    {
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _);
        var id = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;
        var user = User("u1");

        Assert.Equal(403, requests.List(user, null).Status);
        Assert.False(requests.List(user, null).Body.Success);
        Assert.Equal(403, requests.Approve(Switches(), user, id, null).Status);
        Assert.Equal(403, requests.Reject(user, id, null).Status);
        Assert.Equal(403, requests.Cancel(user, id).Status);
        Assert.Equal(403, requests.List(null, null).Status);
        Assert.Equal(LeavingSoonRequestStatus.Pending, Assert.Single(requests.List(Admin(), null).Body.Requests).Status);
    }

    [Fact]
    public void AnApprovalTakesTheDateTheAdminGaveOrTheCountdownLength()
    {
        _library.Add("a", "Heat", "Movie");
        _library.Add("b", "Alien", "Movie");
        var requests = Requests(out var queue);
        var first = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;
        var second = requests.RequestDelete(Switches(), User("u1"), "b", "r").Body.RequestState!.Id;

        var byDefault = requests.Approve(Switches(graceDays: 10), Admin(), first, null);
        var chosen = requests.Approve(Switches(), Admin(), second, "2027-01-05T08:30:00Z");

        Assert.Equal((200, LeavingSoonClock.Format(Now.AddDays(10))), (byDefault.Status, byDefault.Body.Request!.DeleteAt));
        Assert.Equal(("2027-01-05T08:30:00Z", "admin", LeavingSoonRequestStatus.Scheduled), (chosen.Body.Request!.DeleteAt, chosen.Body.Request.DecidedBy, chosen.Body.Request.Status));
        Assert.Equal(new DateTime(2027, 1, 5, 8, 30, 0, DateTimeKind.Utc), queue.Get(second)!.DeleteAt);
    }

    [Fact]
    public void AnApprovalWithABadDateOrForAMissingRequestOrTitleIsRefusedWithAnError()
    {
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out var queue);
        var id = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;

        foreach (var (date, status) in new[]
        {
            ("tomorrow-ish", 400),
            (LeavingSoonClock.Format(Now.AddHours(-1)), 400),
            (LeavingSoonClock.Format(Now.AddDays(4000)), 400)
        })
        {
            var refused = requests.Approve(Switches(), Admin(), id, date);
            Assert.Equal(status, refused.Status);
            Assert.False(refused.Body.Success);
            Assert.NotNull(refused.Body.Error);
        }

        Assert.Equal(LeavingSoonRequestStatus.Pending, queue.Get(id)!.Status);
        Assert.Equal(404, requests.Approve(Switches(), Admin(), "missing", null).Status);

        // A date a minute ago is read as now.
        Assert.Equal(LeavingSoonClock.Format(Now), requests.Approve(Switches(), Admin(), id, LeavingSoonClock.Format(Now.AddMinutes(-1))).Body.Request!.DeleteAt);

        // The title left the library meanwhile.
        _library.Add("b", "Alien", "Movie");
        var gone = requests.RequestDelete(Switches(), User("u2"), "b", "r").Body.RequestState!.Id;
        _library.Remove("b");
        Assert.Equal(404, requests.Approve(Switches(), Admin(), gone, null).Status);
    }

    [Fact]
    public void ARejectionNoteHasALimit()
    {
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _);
        var id = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;

        Assert.Equal(400, requests.Reject(Admin(), id, new string('x', 1001)).Status);
        Assert.Equal(200, requests.Reject(Admin(), id, null).Status);
    }

    [Fact]
    public void TheQueueListsWaitingRequestsFirstAndFiltersByStatus()
    {
        _library.Add("a", "Heat", "Movie");
        _library.Add("b", "Alien", "Movie");
        var requests = Requests(out _);
        var rejected = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;
        requests.Reject(Admin(), rejected, null);
        _now = Now.AddMinutes(1);
        var waiting = requests.RequestDelete(Switches(), User("u1"), "b", "r").Body.RequestState!.Id;

        Assert.Equal(new[] { waiting, rejected }, requests.List(Admin(), null).Body.Requests.Select(r => r.Id));
        Assert.Equal(new[] { rejected }, requests.List(Admin(), LeavingSoonRequestStatus.Rejected).Body.Requests.Select(r => r.Id));
        Assert.Equal(2, requests.List(Admin(), "nonsense").Body.Requests.Count);
    }

    // The row

    [Fact]
    public void AScheduledTitleLeavesOnTheAdminsDateAndCannotBeKept()
    {
        _titles = new List<LeavingSoonTitle> { Title("fresh", Now.AddDays(-5)), Title("idle", Now.AddDays(-100)) };
        _library.Add("fresh", "Heat", "Movie");
        _library.Add("idle", "Alien", "Movie");
        var requests = Requests(out _, out var tracker);

        // Nothing but the idle one is leaving yet, on its own countdown.
        var plain = tracker.Row(Settings(), User("u1"));
        Assert.Equal(new[] { "idle" }, plain.Schedule.Select(s => s.ItemId));
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(-100 + 104)), plain.Schedule.Single().LeavingAt);

        var freshRequest = requests.RequestDelete(Switches(), User("u1"), "fresh", "r").Body.RequestState!.Id;
        var idleRequest = requests.RequestDelete(Switches(), User("u1"), "idle", "r").Body.RequestState!.Id;
        requests.Approve(Switches(), Admin(), freshRequest, LeavingSoonClock.Format(Now.AddDays(30)));
        requests.Approve(Switches(), Admin(), idleRequest, LeavingSoonClock.Format(Now.AddDays(60)));

        var row = tracker.Row(Settings(), User("u2"));
        Assert.Equal(new[] { "fresh", "idle" }, row.Schedule.Select(s => s.ItemId));
        Assert.Equal(new[] { LeavingSoonClock.Format(Now.AddDays(30)), LeavingSoonClock.Format(Now.AddDays(60)) }, row.Schedule.Select(s => s.LeavingAt));
        Assert.All(row.Schedule, entry => Assert.False(entry.CanKeep));

        var item = tracker.Item(Settings(), User("u2"), "idle");
        Assert.Equal((true, LeavingSoonClock.Format(Now.AddDays(60)), false), (item.Leaving, item.LeavingAt, item.CanKeep));

        var kept = tracker.Keep(Settings(), User("u2"), "idle");
        Assert.Equal(403, kept.Status);
        Assert.False(kept.Body.Success);
        Assert.Equal(LeavingSoonTracker.ScheduledError, kept.Body.Error);
        Assert.Equal(403, tracker.Keep(Settings(), Admin(), "idle").Status);

        // An admin cancelling puts the title back on its own countdown, and Keep works again.
        requests.Cancel(Admin(), idleRequest);
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(4)), tracker.Row(Settings(), User("u2")).Schedule.Single(s => s.ItemId == "idle").LeavingAt);
        Assert.Equal(200, tracker.Keep(Settings(), User("u2"), "idle").Status);
    }

    [Fact]
    public void AScheduledTitleOnlyShowsToUsersWhoCanSeeIt()
    {
        _titles = new List<LeavingSoonTitle> { Title("a", Now.AddDays(-5)) };
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _, out var tracker);
        var id = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;
        requests.Approve(Switches(), Admin(), id, null);

        Assert.Empty(tracker.Row(Settings(), UserSeeing("u2", "other")).Items);
        Assert.False(tracker.Item(Settings(), UserSeeing("u2", "other"), "a").Leaving);
        Assert.Equal(404, tracker.Keep(Settings(), UserSeeing("u2", "other"), "a").Status);
        Assert.Single(tracker.Row(Settings(), User("u2")).Items);
    }

    [Fact]
    public void AScheduledTitleShowsWhateverLibrariesTheRowCoversAndNothingShowsWhileTheRowIsOff()
    {
        _titles = new List<LeavingSoonTitle> { Title("a", Now.AddDays(-5), library: "movies") };
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _, out var tracker);
        var id = requests.RequestDelete(Switches(), User("u1"), "a", "r").Body.RequestState!.Id;
        requests.Approve(Switches(), Admin(), id, null);

        Assert.Single(tracker.Row(LeavingSoonSettings.From(true, 90, 14, false, new[] { "tv" })!, User("u2")).Items);
        Assert.Empty(tracker.Row(null, User("u2")).Items);
    }

    [Fact]
    public void ATitleAtZeroLeavesTheRowButCanStillBeRequestedAndQueued()
    {
        // Idle 200 days: its countdown reached zero 96 days ago.
        _titles = new List<LeavingSoonTitle> { Title("gone", Now.AddDays(-200)) };
        _library.Add("gone", "Heat", "Movie");
        var requests = Requests(out _, out var tracker);
        var user = User("u1");

        Assert.Empty(tracker.Row(Settings(), user).Items);
        var item = requests.Item(Settings(), Switches(), user, "gone");
        Assert.False(item.Leaving);
        Assert.True(item.CanRequestDelete);

        var id = requests.RequestDelete(Switches(), user, "gone", "r").Body.RequestState!.Id;
        Assert.Equal("gone", Assert.Single(requests.List(Admin(), null).Body.Requests).ItemId);

        // Scheduled, it shows again on the admin's date, and leaves once that date passes.
        requests.Approve(Switches(), Admin(), id, LeavingSoonClock.Format(Now.AddDays(3)));
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(3)), Assert.Single(tracker.Row(Settings(), user).Schedule).LeavingAt);
        Assert.True(tracker.Item(Settings(), user, "gone").Leaving);

        _now = Now.AddDays(4);
        Assert.Empty(tracker.Row(Settings(), user).Items);
        Assert.False(tracker.Item(Settings(), user, "gone").Leaving);
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, requests.Item(Settings(), Switches(), user, "gone").RequestState!.Status);
    }

    [Fact]
    public void AUserWhoseLibrariesCannotBeReadCannotRequest()
    {
        _titles = new List<LeavingSoonTitle> { Title("a", Now.AddDays(-5)) };
        _library.Add("a", "Heat", "Movie");
        var requests = Requests(out _);
        var blind = new LeavingSoonViewer(false, keys => Visible(keys), null, "u1", "sam");
        var elsewhere = new LeavingSoonViewer(false, keys => Visible(keys), () => new[] { "tv" }, "u2", "kim");

        Assert.Equal(404, requests.RequestDelete(Switches(), blind, "a", "r").Status);
        Assert.Equal(404, requests.RequestDelete(Switches(), elsewhere, "a", "r").Status);
        Assert.False(requests.Item(Settings(), Switches(), elsewhere, "a").CanRequestDelete);
    }

    // The scheduled delete

    [Fact]
    public void NothingIsDeletedWhileTheDeleteSwitchIsOff()
    {
        var (queue, _) = Scheduled(("a", -1));

        var run = Deleter(queue).Run(() => Switches(deleteEnabled: false, dryRun: false), CancellationToken.None);

        Assert.Equal(0, run.Handled);
        Assert.Empty(_library.Deleted);
        Assert.Empty(_infos);
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, Assert.Single(queue.List(null)).Status);
    }

    [Fact]
    public void ADryRunOnlySaysWhatItWouldDelete()
    {
        var (queue, ids) = Scheduled(("a", -1), ("b", 5));

        var run = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: true), CancellationToken.None);

        Assert.Equal((1, 1, 0), (run.Handled, run.WouldDelete, run.Deleted));
        Assert.Empty(_library.Deleted);
        var line = Assert.Single(_infos);
        Assert.Contains("would delete", line);
        Assert.Contains("Title a", line);

        // Still scheduled, with a note, so the real run later still deletes it.
        var request = queue.Get(ids["a"])!;
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, request.Status);
        Assert.Contains("Dry run", request.Result);
        Assert.Null(queue.Get(ids["b"])!.Result);
    }

    [Fact]
    public void ADryRunListsEveryDueRequestAndTheDeleteStaysCapped()
    {
        var (queue, ids) = Scheduled(Enumerable.Range(0, 12).Select(i => ("t" + i.ToString("00"), -12 + i)).ToArray());

        var preview = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: true), CancellationToken.None);

        Assert.Equal(12, preview.WouldDelete);
        Assert.All(ids.Values, id => Assert.NotNull(queue.Get(id)!.Result));
        Assert.Empty(_library.Attempted);

        var live = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        Assert.Equal(LeavingSoonDeleter.MaxPerRun, live.Deleted);
    }

    [Fact]
    public void SwitchingDryRunOffDuringARunKeepsTheCap()
    {
        var (queue, _) = Scheduled(Enumerable.Range(0, 14).Select(i => ("t" + i.ToString("00"), -14 + i)).ToArray());
        var asked = 0;

        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: asked++ < 13), CancellationToken.None);

        Assert.Empty(_library.Attempted);
    }

    [Fact]
    public void ARealRunDeletesOnlyScheduledTitlesWhoseDateCame()
    {
        var (queue, ids) = Scheduled(("due", -1), ("later", 3));
        var pending = queue.Submit("pending", "Title pending", null, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        var rejected = queue.Submit("rejected", "Title rejected", null, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        queue.Reject(rejected, null, "admin");
        var cancelled = queue.Submit("cancelled", "Title cancelled", null, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        queue.Approve(cancelled, Now.AddDays(-1), "admin");
        queue.Cancel(cancelled, "admin");
        foreach (var key in new[] { "pending", "rejected", "cancelled" }) _library.Add(key, "Title " + key, "Movie");

        var run = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(new[] { "due" }, _library.Deleted);
        Assert.Equal((1, 1), (run.Handled, run.Deleted));
        Assert.Equal(LeavingSoonRequestStatus.Deleted, queue.Get(ids["due"])!.Status);
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, queue.Get(ids["later"])!.Status);
        Assert.Equal(LeavingSoonRequestStatus.Pending, queue.Get(pending)!.Status);
        Assert.Equal(LeavingSoonRequestStatus.Rejected, queue.Get(rejected)!.Status);
        Assert.Equal(LeavingSoonRequestStatus.Cancelled, queue.Get(cancelled)!.Status);
    }

    [Fact]
    public void ARunDeletesAtMostTenAndTheRestWaitForTheNextOne()
    {
        var (queue, ids) = Scheduled(Enumerable.Range(0, 14).Select(i => ("t" + i.ToString("D2"), -30 + i)).ToArray());

        var first = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        Assert.Equal((10, 10), (first.Handled, _library.Deleted.Count));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => "t" + i.ToString("D2")), _library.Deleted);

        var second = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        Assert.Equal((4, 14), (second.Handled, _library.Deleted.Count));
        Assert.All(ids.Values, id => Assert.Equal(LeavingSoonRequestStatus.Deleted, queue.Get(id)!.Status));
    }

    [Fact]
    public void EverythingIsCheckedAgainBeforeEachDelete()
    {
        var (queue, ids) = Scheduled(("a", -3), ("b", -2), ("c", -1));
        var asked = 0;

        // The admin turns the delete off after the first title.
        var run = Deleter(queue).Run(() => Switches(deleteEnabled: asked++ < 2, dryRun: false), CancellationToken.None);

        Assert.Equal(new[] { "a" }, _library.Deleted);
        Assert.Equal(1, run.Deleted);
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, queue.Get(ids["b"])!.Status);
    }

    [Fact]
    public void ATitleAnAdminCancelsDuringARunIsNotDeleted()
    {
        var (queue, ids) = Scheduled(("x", -2), ("y", -1));
        _library.OnDelete = key => queue.Cancel(ids["y"], "admin");

        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(new[] { "x" }, _library.Deleted);
        Assert.Equal(LeavingSoonRequestStatus.Cancelled, queue.Get(ids["y"])!.Status);
    }

    [Fact]
    public void ATitleThatIsGoneOrNotAMovieOrSeriesIsMarkedFailedAndNeverDeleted()
    {
        var (queue, ids) = Scheduled(("gone", -3), ("episode", -2), ("movie", -1));
        _library.Remove("gone");
        _library.Add("episode", "Title episode", "Episode");

        var run = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(new[] { "movie" }, _library.Deleted);
        Assert.Equal((3, 1, 2), (run.Handled, run.Deleted, run.Failed));
        Assert.Equal(LeavingSoonRequestStatus.Failed, queue.Get(ids["gone"])!.Status);
        Assert.Contains("no longer", queue.Get(ids["gone"])!.Error);
        Assert.Equal(LeavingSoonRequestStatus.Failed, queue.Get(ids["episode"])!.Status);
        Assert.Equal(LeavingSoonRequestStatus.Deleted, queue.Get(ids["movie"])!.Status);
    }

    [Fact]
    public void AnErrorMarksThatTitleFailedAndStopsTheRun()
    {
        var (queue, ids) = Scheduled(("a", -3), ("b", -2), ("c", -1));
        _library.ThrowOn.Add("b");

        var run = Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(new[] { "a", "b" }, _library.Attempted);
        Assert.True(run.Stopped);
        Assert.Equal((1, 1), (run.Deleted, run.Failed));
        Assert.Equal(LeavingSoonRequestStatus.Deleted, queue.Get(ids["a"])!.Status);
        Assert.Equal(LeavingSoonRequestStatus.Failed, queue.Get(ids["b"])!.Status);
        Assert.Contains("disk is full", queue.Get(ids["b"])!.Error);
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, queue.Get(ids["c"])!.Status);
        Assert.Contains(_warnings, line => line.Contains("disk is full"));

        // A failed request is not tried again by itself.
        _library.ThrowOn.Clear();
        _library.Attempted.Clear();
        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        Assert.Equal(new[] { "c" }, _library.Attempted);
    }

    [Fact]
    public void TheRequestIsSavedAsNotConfirmedBeforeTheDeleteStarts()
    {
        var (queue, ids) = Scheduled(("a", -1));
        string? statusDuringDelete = null;
        _library.OnDelete = key => statusDuringDelete = queue.Get(ids[key])!.Status;

        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(LeavingSoonRequestStatus.Failed, statusDuringDelete);
        Assert.Equal(LeavingSoonRequestStatus.Deleted, queue.Get(ids["a"])!.Status);

        // The same request can't be claimed twice.
        Assert.False(queue.Claim(ids["a"], Now));
    }

    [Fact]
    public void AClaimThatCouldNotBeSavedDeletesNothing()
    {
        var (queue, ids) = Scheduled(("a", -1));
        _files.FailWrites = true;

        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);
        _files.FailWrites = false;

        Assert.Empty(_library.Attempted);
        Assert.Equal(LeavingSoonRequestStatus.Scheduled, queue.Get(ids["a"])!.Status);
    }

    [Fact]
    public void EveryDeleteWritesOneLineNamingWhoAskedWhoApprovedAndWhat()
    {
        var (queue, ids) = Scheduled(("a", -2), ("b", -1));
        _library.Add("a", "Heat\nforged line", "Movie", path: "/media/movies/Heat (1995)");

        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(2, _infos.Count);
        var line = _infos[0];
        Assert.DoesNotContain("\n", line);
        Assert.Contains("deleted", line);
        Assert.Contains(ids["a"], line);
        Assert.Contains("Heat forged line", line);
        Assert.Contains("/media/movies/Heat (1995)", line);
        Assert.Contains("requested by sam", line);
        Assert.Contains("approved by admin", line);
    }

    [Fact]
    public void ADeletedTitleClosesTheOtherOpenRequestsForIt()
    {
        var queue = Queue();
        _library.Add("a", "Heat", "Movie");
        var first = queue.Submit("a", "Heat", 1995, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
        var second = queue.Submit("a", "Heat", 1995, "Movie", "u2", "kim", "r").Outcome.Request!.Id;
        queue.Approve(first, Now.AddDays(-1), "admin");

        Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), CancellationToken.None);

        Assert.Equal(LeavingSoonRequestStatus.Deleted, queue.Get(second)!.Status);
        Assert.Empty(queue.Scheduled());
    }

    [Fact]
    public void ACancelledRunLeavesTheRestScheduled()
    {
        var (queue, ids) = Scheduled(("a", -2), ("b", -1));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => Deleter(queue).Run(() => Switches(deleteEnabled: true, dryRun: false), cancel.Token));

        Assert.Empty(_library.Attempted);
        Assert.All(ids.Values, id => Assert.Equal(LeavingSoonRequestStatus.Scheduled, queue.Get(id)!.Status));
    }

    // Bodies

    [Fact]
    public async Task ABodyOverTheCapIsRefusedWithoutBeingHeld()
    {
        Assert.Empty((await LeavingSoonBody.ReadCappedAsync(null))!);
        Assert.Equal(LeavingSoonBody.MaxBytes, (await LeavingSoonBody.ReadCappedAsync(new MemoryStream(new byte[LeavingSoonBody.MaxBytes])))!.Length);
        Assert.Null(await LeavingSoonBody.ReadCappedAsync(new MemoryStream(new byte[LeavingSoonBody.MaxBytes + 1])));
    }

    [Fact]
    public void ABodyIsReadWhateverTheCaseAndAnEmptyOneIsEmpty()
    {
        Assert.True(LeavingSoonBody.TryParse<LeavingSoonRequestBody>(Encoding.UTF8.GetBytes("{\"Reason\":\"Never watched\"}"), out var body));
        Assert.Equal("Never watched", body.Reason);
        Assert.True(LeavingSoonBody.TryParse<LeavingSoonApproveBody>(Array.Empty<byte>(), out var empty));
        Assert.Null(empty.DeleteAt);
        Assert.False(LeavingSoonBody.TryParse<LeavingSoonRequestBody>(Encoding.UTF8.GetBytes("not json"), out _));
        Assert.False(LeavingSoonBody.TryParse<LeavingSoonRequestBody>(Encoding.UTF8.GetBytes("null"), out _));
    }

    [Theory]
    [InlineData("2027-01-05T08:30:00Z", true)]
    [InlineData("2027-01-05T09:30:00+01:00", true)]
    [InlineData("2027-01-05T08:30:00", true)]
    [InlineData("soon", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ADateIsReadAsUtc(string? text, bool valid)
    {
        Assert.Equal(valid, LeavingSoonBody.TryParseDate(text, out var utc));
        if (valid) Assert.Equal(new DateTime(2027, 1, 5, 8, 30, 0, DateTimeKind.Utc), utc);
    }

    // Helpers

    private LeavingSoonDeleteQueue Queue() => new LeavingSoonDeleteQueue(_folder, _files, _warnings.Add, () => _now);

    private LeavingSoonRequests Requests(out LeavingSoonDeleteQueue queue) => Requests(out queue, out _);

    private LeavingSoonRequests Requests(out LeavingSoonDeleteQueue queue, out LeavingSoonTracker tracker)
    {
        queue = Queue();
        tracker = new LeavingSoonTracker(_folder, _files, _ => _titles, _warnings.Add, () => _now, queue);

        // Home never scans; the scheduled task does, at startup and each night.
        tracker.Refresh(CancellationToken.None);
        return new LeavingSoonRequests(tracker, queue, _library, () => _now);
    }

    private LeavingSoonDeleter Deleter(LeavingSoonDeleteQueue queue) =>
        new LeavingSoonDeleter(queue, _library, _infos.Add, _warnings.Add, () => _now);

    // Titles scheduled by "sam" and approved by "admin", each on its own day, relative to now.
    private (LeavingSoonDeleteQueue Queue, Dictionary<string, string> Ids) Scheduled(params (string Key, int DaysFromNow)[] titles)
    {
        var queue = Queue();
        var ids = new Dictionary<string, string>();
        foreach (var (key, days) in titles)
        {
            _library.Add(key, "Title " + key, "Movie");
            var id = queue.Submit(key, "Title " + key, null, "Movie", "u1", "sam", "r").Outcome.Request!.Id;
            queue.Approve(id, Now.AddDays(days), "admin");
            ids[key] = id;
        }

        return (queue, ids);
    }

    private static LeavingSoonDeleteSettings Switches(bool requests = true, bool deleteEnabled = false, bool dryRun = true, int graceDays = 14) =>
        LeavingSoonDeleteSettings.From(requests, deleteEnabled, dryRun, graceDays);

    private static LeavingSoonSettings Settings() => LeavingSoonSettings.From(true, 90, 14, false, null)!;

    private static LeavingSoonTitle Title(string id, DateTime added, string library = "movies") =>
        new LeavingSoonTitle { Id = id, Added = added, Seen = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), Libraries = new List<string> { library } };

    private static LeavingSoonViewer User(string id, string name = "sam") =>
        new LeavingSoonViewer(false, keys => Visible(keys), Libraries, id, name);

    private static LeavingSoonViewer Admin() =>
        new LeavingSoonViewer(true, keys => Visible(keys), Libraries, "admin-id", "admin");

    /// <summary>A user who can only see the title <paramref name="key"/>.</summary>
    private static LeavingSoonViewer UserSeeing(string id, string key) =>
        new LeavingSoonViewer(false, keys => Visible(keys, key), Libraries, id, "kim");

    private static IReadOnlyCollection<string>? Libraries() => new[] { "movies", "tv" };

    private static IReadOnlyDictionary<string, LeavingSoonVisibleItem> Visible(IReadOnlyList<string> keys, params string[] visible)
    {
        Assert.NotEmpty(keys);
        return keys
            .Where(key => visible.Length == 0 || visible.Contains(key))
            .ToDictionary(key => key, key => new LeavingSoonVisibleItem(key, () => "card " + key));
    }

    /// <summary>A library that records what it is asked to delete and deletes nothing.</summary>
    private sealed class FakeLibrary : ILeavingSoonLibrary
    {
        private readonly Dictionary<string, LeavingSoonLibraryItem> _items = new Dictionary<string, LeavingSoonLibraryItem>();

        public List<string> Attempted { get; } = new List<string>();

        public List<string> Deleted { get; } = new List<string>();

        public HashSet<string> ThrowOn { get; } = new HashSet<string>();

        public Action<string>? OnDelete { get; set; }

        public void Add(string key, string name, string type, int? year = null, string? path = null) =>
            _items[key] = new LeavingSoonLibraryItem(key, name, year, type, path ?? "/media/" + key);

        public void Remove(string key) => _items.Remove(key);

        public LeavingSoonLibraryItem? Find(string key) => _items.TryGetValue(key, out var item) ? item : null;

        public void Delete(string key)
        {
            Attempted.Add(key);
            OnDelete?.Invoke(key);
            if (ThrowOn.Contains(key)) throw new IOException("the disk is full");
            Deleted.Add(key);
            _items.Remove(key);
        }
    }
}
