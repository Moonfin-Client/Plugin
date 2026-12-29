using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Moonfin.Downloads.Tests;

// The rules a prepared download follows from the request to the deleted file, as the one-file
// download design set them: one download at a time per person, stream copies at once,
// conversions queued for the server's conversion slots, and every file removed on a timer.
public class PreparedDownloadJobsTests
{
    private static readonly Guid Alice = Guid.Parse("4f1b8a52-0d6c-4c8e-9a7e-2b0c1d9e5f11");
    private static readonly Guid Bob = Guid.Parse("a3c9e2d4-7b15-4f60-8e21-6d4b0f3a9c22");
    private static readonly Guid Carol = Guid.Parse("c7d2f1e0-5a34-4b98-b6c3-1e8f2a7d4b33");

    // Test Film at Medium: TestFilm's two-hour estimate.
    private const long MediumBytes = 2_030_406_200;
    private const long OriginalBytes = 4_500_006_200;
    private const long PlentyFree = 500_000_000_000;

    private readonly FakeRunner _runner = new();
    private DateTime _now = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);
    private int _slots = 1;
    private readonly PreparedDownloadJobs _jobs;

    public PreparedDownloadJobsTests()
    {
        _jobs = new PreparedDownloadJobs(_runner, () => _slots, () => _now);
    }

    private static PreparedDownloadRequest Converted(Guid user) => new()
    {
        UserId = user, ItemId = Guid.Parse("9e0d3b7a-1c42-4e58-a6f9-3b2d8c1e7a44"),
        FileName = "Test Film (2020).mkv", IsConversion = true, EstimateBytes = MediumBytes,
    };

    private static PreparedDownloadRequest Original(Guid user) => new()
    {
        UserId = user, ItemId = Guid.Parse("9e0d3b7a-1c42-4e58-a6f9-3b2d8c1e7a44"),
        FileName = "Test Film (2020).mkv", IsConversion = false, EstimateBytes = OriginalBytes,
    };

    private string StartId(PreparedDownloadRequest request)
    {
        var start = _jobs.Start(request, PlentyFree);
        Assert.Equal(PreparedDownloadStartOutcome.Started, start.Outcome);
        return start.Job!.Id;
    }

    private PreparedDownloadView Owner(string id, Guid user) => _jobs.Find(id, user, isAdmin: false).Job!;

    [Fact]
    public void AConversionStartsWhenASlotIsFree()
    {
        var id = StartId(Converted(Alice));

        Assert.Equal(PreparedDownloadState.Preparing, Owner(id, Alice).State);
        Assert.Equal(new[] { id }, _runner.Runs.Select(r => r.JobId));
    }

    [Fact]
    public void ConversionsBeyondTheSlotsWaitInOrderAndMoveUpWhenOneFinishes()
    {
        var first = StartId(Converted(Alice));
        var second = StartId(Converted(Bob));
        var third = StartId(Converted(Carol));

        Assert.Equal(PreparedDownloadState.Queued, Owner(second, Bob).State);
        Assert.Equal(1, Owner(second, Bob).QueuePosition);
        Assert.Equal(2, Owner(third, Carol).QueuePosition);
        Assert.Single(_runner.Runs);

        _runner.Run(first).Finish(PreparedDownloadResult.Ready("/transcodes/moonbase-downloads/" + first + "/Test Film (2020).mkv", 2_011_000_000));

        Assert.Equal(PreparedDownloadState.Preparing, Owner(second, Bob).State);
        Assert.Null(Owner(second, Bob).QueuePosition);
        Assert.Equal(1, Owner(third, Carol).QueuePosition);
        Assert.Equal(new[] { first, second }, _runner.Runs.Select(r => r.JobId));
    }

    // The administrator's Conversions at once setting is read each time a slot could open.
    [Fact]
    public void TwoSlotsRunTwoConversions()
    {
        _slots = 2;

        var first = StartId(Converted(Alice));
        var second = StartId(Converted(Bob));
        var third = StartId(Converted(Carol));

        Assert.Equal(PreparedDownloadState.Preparing, Owner(second, Bob).State);
        Assert.Equal(PreparedDownloadState.Queued, Owner(third, Carol).State);
        Assert.Equal(new[] { first, second }, _runner.Runs.Select(r => r.JobId));
    }

    // A stream copy reads and writes the disk without re-encoding, so it never waits.
    [Fact]
    public void OriginalStartsAtOnceWhileTheSlotsAreFull()
    {
        StartId(Converted(Alice));
        var original = StartId(Original(Bob));

        Assert.Equal(PreparedDownloadState.Preparing, Owner(original, Bob).State);
        Assert.Equal(2, _runner.Runs.Count);
    }

    [Fact]
    public void ASecondDownloadWhileOneIsBeingPreparedIsBusyAndNamesTheFirst()
    {
        var first = StartId(Converted(Alice));

        var again = _jobs.Start(Original(Alice), PlentyFree);

        Assert.Equal(PreparedDownloadStartOutcome.Busy, again.Outcome);
        Assert.Equal(first, again.Job!.Id);
        Assert.Single(_runner.Runs);
    }

    // A finished file waiting to be saved does not stop its owner from preparing the next one.
    [Fact]
    public void AReadyDownloadDoesNotBlockTheNext()
    {
        var first = StartId(Converted(Alice));
        _runner.Run(first).Finish(PreparedDownloadResult.Ready("/transcodes/moonbase-downloads/" + first + "/Test Film (2020).mkv", 2_011_000_000));

        Assert.Equal(PreparedDownloadStartOutcome.Started, _jobs.Start(Converted(Alice), PlentyFree).Outcome);
    }

    [Fact]
    public void ProgressShowsWhileTheFileIsWritten()
    {
        var id = StartId(Converted(Alice));

        _runner.Run(id).Progress(new FfmpegProgress(0.475, 1, 1_310_720, false));

        var view = Owner(id, Alice);
        Assert.Equal(0.475, view.Progress);
        Assert.Equal(1, view.RemainingSeconds);
    }

    [Fact]
    public void AFinishedFileIsReadyWithItsSize()
    {
        var id = StartId(Converted(Alice));
        var path = "/transcodes/moonbase-downloads/" + id + "/Test Film (2020).mkv";

        _runner.Run(id).Finish(PreparedDownloadResult.Ready(path, 2_011_000_000));

        var view = Owner(id, Alice);
        Assert.Equal(PreparedDownloadState.Ready, view.State);
        Assert.Equal(2_011_000_000, view.SizeBytes);
        Assert.Equal(path, view.FilePath);
        Assert.Equal(1, view.Progress);
    }

    [Fact]
    public void AFailedRunDeletesItsFilesAndKeepsTheReasonForItsOwner()
    {
        var id = StartId(Converted(Alice));

        _runner.Run(id).Finish(PreparedDownloadResult.Failed("ffmpeg exited with code 1"));

        var view = Owner(id, Alice);
        Assert.Equal(PreparedDownloadState.Failed, view.State);
        Assert.Equal("ffmpeg exited with code 1", view.FailureReason);
        Assert.Contains(id, _runner.Deleted);

        _now += PreparedDownloadJobs.KeepFailed;
        _jobs.Sweep();

        Assert.True(_jobs.Find(id, Alice, isAdmin: false).Gone);
    }

    [Fact]
    public void CancelStopsFfmpegDeletesTheFilesAndLeavesTheDownloadGone()
    {
        var id = StartId(Converted(Alice));

        var cancel = _jobs.Cancel(id, Alice, isAdmin: false);

        Assert.NotNull(cancel.Job);
        Assert.True(_runner.Run(id).Stopped);
        Assert.Contains(id, _runner.Deleted);
        Assert.True(_jobs.Find(id, Alice, isAdmin: false).Gone);
    }

    [Fact]
    public void CancellingTheRunningConversionStartsTheNextInLine()
    {
        var first = StartId(Converted(Alice));
        var second = StartId(Converted(Bob));

        _jobs.Cancel(first, Alice, isAdmin: false);

        Assert.Equal(PreparedDownloadState.Preparing, Owner(second, Bob).State);
    }

    // Review finding on the pull request: ffmpeg takes a moment to exit once stopped, and a
    // conversion asked for in that moment started beside it, past the admin's limit.
    [Fact]
    public void AStoppedConversionKeepsItsSlotUntilFfmpegHasExited()
    {
        var first = StartId(Converted(Alice));
        string? second = null;
        PreparedDownloadState? whileStopping = null;
        _runner.Run(first).Stopping = () =>
        {
            second = StartId(Converted(Bob));
            whileStopping = Owner(second, Bob).State;
        };

        _jobs.Cancel(first, Alice, isAdmin: false);

        Assert.Equal(PreparedDownloadState.Queued, whileStopping);
        Assert.Equal(PreparedDownloadState.Preparing, Owner(second!, Bob).State);
        Assert.Equal(new[] { first, second }, _runner.Runs.Select(r => r.JobId));
    }

    // Closing the tab stops the polling; the server stops writing a file nobody will collect.
    [Fact]
    public void ADownloadNobodyPollsForFiveMinutesIsStoppedAndDeleted()
    {
        var polled = StartId(Converted(Alice));
        var forgotten = StartId(Original(Bob));

        _now += TimeSpan.FromMinutes(4);
        _jobs.Poll(polled, Alice, isAdmin: false);
        _now += TimeSpan.FromMinutes(1);
        _jobs.Sweep();

        Assert.True(_runner.Run(forgotten).Stopped);
        Assert.Contains(forgotten, _runner.Deleted);
        Assert.True(_jobs.Find(forgotten, Bob, isAdmin: false).Gone);
        Assert.Equal(PreparedDownloadState.Preparing, Owner(polled, Alice).State);
    }

    [Fact]
    public void ASavedFileIsDeletedHalfAnHourAfterItsLastDelivery()
    {
        var id = StartId(Converted(Alice));
        _runner.Run(id).Finish(PreparedDownloadResult.Ready("/transcodes/moonbase-downloads/" + id + "/Test Film (2020).mkv", 2_011_000_000));

        _jobs.MarkDelivered(id);
        _now += TimeSpan.FromMinutes(20);
        _jobs.MarkDelivered(id);
        _now += TimeSpan.FromMinutes(20);
        _jobs.Sweep();

        Assert.Equal(PreparedDownloadState.Ready, Owner(id, Alice).State);

        _now += TimeSpan.FromMinutes(10);
        _jobs.Sweep();

        Assert.Contains(id, _runner.Deleted);
        Assert.True(_jobs.Find(id, Alice, isAdmin: false).Gone);
    }

    [Fact]
    public void AFileNeverSavedIsDeletedADayAfterItWasReady()
    {
        var id = StartId(Converted(Alice));
        _runner.Run(id).Finish(PreparedDownloadResult.Ready("/transcodes/moonbase-downloads/" + id + "/Test Film (2020).mkv", 2_011_000_000));

        _now += PreparedDownloadJobs.KeepReady - TimeSpan.FromMinutes(1);
        _jobs.Sweep();
        Assert.DoesNotContain(id, _runner.Deleted);

        _now += TimeSpan.FromMinutes(1);
        _jobs.Sweep();
        Assert.Contains(id, _runner.Deleted);
    }

    [Fact]
    public void OnlyTheOwnerAndAdministratorsSeeADownload()
    {
        var id = StartId(Converted(Alice));

        var other = _jobs.Find(id, Bob, isAdmin: false);
        Assert.Null(other.Job);
        Assert.False(other.Gone);

        Assert.Null(_jobs.Cancel(id, Bob, isAdmin: false).Job);
        Assert.False(_runner.Run(id).Stopped);

        Assert.NotNull(_jobs.Find(id, Bob, isAdmin: true).Job);
    }

    [Fact]
    public void RefusesADownloadTheDiskHasNoRoomFor()
    {
        var start = _jobs.Start(Converted(Alice), freeBytes: 3_000_000_000);

        Assert.Equal(PreparedDownloadStartOutcome.NotEnoughSpace, start.Outcome);
        Assert.Equal(MediumBytes + PreparedDownloadEstimate.ReserveBytes, start.Space.NeededBytes);
        Assert.Empty(_runner.Runs);
    }

    // Bytes a download being prepared will still write count against the free space of the next.
    [Fact]
    public void PendingBytesAreWhatRunningDownloadsWillStillWrite()
    {
        var first = StartId(Converted(Alice));
        StartId(Converted(Bob));
        _runner.Run(first).Progress(new FfmpegProgress(0.475, 1, 1_000_000_000, false));

        Assert.Equal((MediumBytes - 1_000_000_000) + MediumBytes, _jobs.PendingBytes());
    }

    // Review finding on the pull request: the estimates leave out what the server cannot
    // measure, so downloads in line could together fill the disk past the one reserve.
    [Fact]
    public void WhenTheDiskRunsLowTheDownloadsBeingPreparedStopAndNoneStartsUntilSpaceReturns()
    {
        var running = StartId(Converted(Alice));
        var copy = StartId(Original(Bob));
        var queued = StartId(Converted(Carol));

        _jobs.Sweep(freeBytes: 400_000_000);

        Assert.True(_runner.Run(running).Stopped);
        Assert.True(_runner.Run(copy).Stopped);
        Assert.Equal(new[] { copy, running }.OrderBy(x => x), _runner.Deleted.OrderBy(x => x));
        Assert.Equal(PreparedDownloadState.Failed, Owner(running, Alice).State);
        Assert.Equal("The server ran low on disk space", Owner(running, Alice).FailureReason);
        Assert.Equal(PreparedDownloadState.Queued, Owner(queued, Carol).State);

        _jobs.Sweep(freeBytes: PlentyFree);

        Assert.Equal(PreparedDownloadState.Preparing, Owner(queued, Carol).State);
    }

    // Review finding on the pull request: after the transcode folder moves, a download keeps
    // writing to the disk it started on, so it is checked against that disk, and the new
    // folder's disk decides only whether the line moves.
    [Fact]
    public void EachDownloadIsCheckedAgainstTheDiskItIsWrittenTo()
    {
        _slots = 2;
        var onFullDisk = StartId(Converted(Alice));
        var onHealthyDisk = StartId(Converted(Bob));
        var queued = StartId(Converted(Carol));

        _jobs.Sweep(freeBytes: 400_000_000, freeBytesOf: id => id == onFullDisk ? 400_000_000 : PlentyFree);

        Assert.True(_runner.Run(onFullDisk).Stopped);
        Assert.False(_runner.Run(onHealthyDisk).Stopped);
        Assert.Equal(PreparedDownloadState.Preparing, Owner(onHealthyDisk, Bob).State);
        Assert.Equal(PreparedDownloadState.Queued, Owner(queued, Carol).State);
    }

    // Review finding on the pull request: the free space was read while every request waited on
    // the downloads' lock, so a disk that stopped answering held the status of every download.
    [Fact]
    public void TheFreeSpaceIsReadWhileOtherRequestsGoOn()
    {
        var id = StartId(Converted(Alice));
        var answered = false;

        _jobs.Sweep(freeBytes: PlentyFree, freeBytesOf: _ =>
        {
            answered = System.Threading.Tasks.Task.Run(() => _jobs.Find(id, Alice, isAdmin: false)).Wait(TimeSpan.FromSeconds(5));
            return PlentyFree;
        });

        Assert.True(answered);
    }

    [Fact]
    public void ShutdownStopsAndDeletesEverything()
    {
        var running = StartId(Converted(Alice));
        var queued = StartId(Converted(Bob));
        var ready = StartId(Original(Carol));
        _runner.Run(ready).Finish(PreparedDownloadResult.Ready("/transcodes/moonbase-downloads/" + ready + "/Test Film (2020).mkv", OriginalBytes));

        _jobs.StopAll();

        Assert.True(_runner.Run(running).Stopped);
        Assert.Equal(new[] { queued, ready, running }.OrderBy(x => x), _runner.Deleted.OrderBy(x => x));
        Assert.Equal(2, _runner.Runs.Count);
    }

    private sealed class FakeRunner : IPreparedDownloadRunner
    {
        public List<FakeRun> Runs { get; } = new();

        public List<string> Deleted { get; } = new();

        public FakeRun Run(string jobId) => Runs.Single(r => r.JobId == jobId);

        public IPreparedDownloadRun Start(
            string jobId,
            PreparedDownloadRequest request,
            Action<FfmpegProgress> progress,
            Action<PreparedDownloadResult> finished)
        {
            var run = new FakeRun(jobId, progress, finished);
            Runs.Add(run);
            return run;
        }

        public void DeleteFiles(string jobId) => Deleted.Add(jobId);
    }

    private sealed class FakeRun : IPreparedDownloadRun
    {
        private readonly Action<FfmpegProgress> _progress;
        private readonly Action<PreparedDownloadResult> _finished;

        public FakeRun(string jobId, Action<FfmpegProgress> progress, Action<PreparedDownloadResult> finished)
        {
            JobId = jobId;
            _progress = progress;
            _finished = finished;
        }

        public string JobId { get; }

        public bool Stopped { get; private set; }

        public void Progress(FfmpegProgress progress) => _progress(progress);

        public void Finish(PreparedDownloadResult result) => _finished(result);

        /// <summary>Runs while ffmpeg is exiting, before Stop returns.</summary>
        public Action? Stopping { get; set; }

        public void Stop()
        {
            Stopping?.Invoke();
            Stopped = true;
        }
    }
}
