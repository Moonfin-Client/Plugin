using System.Text.Json;
using System.Text.Json.Serialization;
using Moonfin.LiveTv;
using Xunit;

namespace Moonfin.LeavingSoon.Tests;

/// <summary>
/// The countdown, Keep and the row both plugins answer with: what starts and restarts the clock,
/// who may keep, and that what a user can't see is never listed or kept.
/// </summary>
public sealed class LeavingSoonTests : IDisposable
{
    private static readonly DateTime Now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "moonfin-leaving-soon-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStateFile _files = new MemoryStateFile();
    private readonly List<string> _warnings = new List<string>();
    private List<LeavingSoonTitle> _library = new List<LeavingSoonTitle>();
    private int _scans;

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void ACountdownStartsAfterTheInactiveDaysAndRunsForTheGraceDays()
    {
        var settings = Settings(inactiveDays: 90, graceDays: 14);
        var added = Now.AddDays(-100);

        Assert.Null(LeavingSoonClock.LeavingAt(added, settings, added.AddDays(90).AddSeconds(-1)));
        Assert.Equal(added.AddDays(104), LeavingSoonClock.LeavingAt(added, settings, added.AddDays(90)));
        Assert.Equal(added.AddDays(104), LeavingSoonClock.LeavingAt(added, settings, Now));
    }

    [Fact]
    public void AnAddAPlayOrAKeepRestartsTheClock()
    {
        var title = Title("1", added: Now.AddDays(-200), played: Now.AddDays(-150));

        Assert.Equal(Now.AddDays(-150), LeavingSoonClock.Start(title, keptAt: null));
        Assert.Equal(Now.AddDays(-10), LeavingSoonClock.Start(title, keptAt: Now.AddDays(-10)));
        Assert.Equal(Now.AddDays(-150), LeavingSoonClock.Start(title, keptAt: Now.AddDays(-300)));
        Assert.Equal(Now.AddDays(-5), LeavingSoonClock.Start(Title("2", added: Now.AddDays(-5)), keptAt: null));
        Assert.Equal(Now.AddDays(-20), LeavingSoonClock.Start(Title("3", added: Now.AddDays(-500), seen: Now.AddDays(-20)), keptAt: null));
        Assert.Equal(Now.AddDays(-8), LeavingSoonClock.Start(Title("4", added: Now.AddDays(-500), played: Now.AddDays(-8), seen: Now.AddDays(-20)), keptAt: null));
    }

    [Fact]
    public void ATitleWithAnOldAddDateIsNotDueUntilTheInactiveDaysPassedSinceItWasFirstSeen()
    {
        // A file's date from years back, in a library the plugin only just met.
        _library = new List<LeavingSoonTitle> { Unseen("old-file", Now.AddDays(-2000)) };
        var now = Now;
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => now);
        tracker.Refresh(CancellationToken.None);

        Assert.Empty(tracker.Row(Settings(), Viewer()).Items);
        Assert.False(tracker.Item(Settings(), Viewer(), "old-file").Leaving);

        now = Now.AddDays(90).AddSeconds(-1);
        Assert.Empty(tracker.Row(Settings(), Viewer()).Items);

        now = Now.AddDays(90);
        var row = tracker.Row(Settings(), Viewer());
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(104)), Assert.Single(row.Schedule).LeavingAt);
    }

    [Fact]
    public void ADateFirstSeenSurvivesLaterScansAndARestart()
    {
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-2000)) };
        var now = Now;
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => now);
        tracker.Refresh(CancellationToken.None);

        // The next night's scan reads the same file date; it must not move the day it was first seen.
        now = Now.AddDays(40);
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-2000)) };
        tracker.Refresh(CancellationToken.None);
        Assert.Equal(Now, SavedTitles().Single().Seen);

        // And a restart reads it back from the file.
        now = Now.AddDays(91);
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-2000)) };
        var restarted = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => now);
        restarted.Refresh(CancellationToken.None);
        Assert.Equal(Now, SavedTitles().Single().Seen);
        Assert.Equal("a", Assert.Single(restarted.Row(Settings(), Viewer()).Schedule).ItemId);
    }

    [Fact]
    public void ASavedScanThatCouldNotBeReadIsReadAgainBeforeItIsReplaced()
    {
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-400)) };
        var tracker = Tracker();
        tracker.Refresh(CancellationToken.None);
        var firstSeen = SavedTitles().Single().Seen;

        // After a restart the scan is there on disk, but the first read of it fails.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, LeavingSoonTracker.SnapshotFileName), "unreadable");
        _files.FailReadsOf = LeavingSoonTracker.SnapshotFileName;
        var restarted = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => Now.AddDays(30));
        Assert.Throws<IOException>(() => restarted.Row(Settings(), Viewer()));

        _files.FailReadsOf = null;
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-400)) };
        restarted.Refresh(CancellationToken.None);
        Assert.Equal(firstSeen, SavedTitles().Single().Seen);
        restarted.Row(Settings(), Viewer());
    }

    [Fact]
    public void ATitleThatLeftTheLibraryForgetsWhenItWasSeen()
    {
        _library = new List<LeavingSoonTitle> { Unseen("gone", Now.AddDays(-2000)), Unseen("stays", Now.AddDays(-2000)) };
        var now = Now;
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => now);
        tracker.Refresh(CancellationToken.None);

        now = Now.AddDays(30);
        _library = new List<LeavingSoonTitle> { Unseen("stays", Now.AddDays(-2000)) };
        tracker.Refresh(CancellationToken.None);
        Assert.Equal(new[] { "stays" }, SavedTitles().Select(t => t.Id));

        // Back again later, it is new: its clock starts then.
        now = Now.AddDays(60);
        _library = new List<LeavingSoonTitle> { Unseen("gone", Now.AddDays(-2000)), Unseen("stays", Now.AddDays(-2000)) };
        tracker.Refresh(CancellationToken.None);
        var byId = SavedTitles().ToDictionary(t => t.Id);
        Assert.Equal(Now, byId["stays"].Seen);
        Assert.Equal(Now.AddDays(60), byId["gone"].Seen);
    }

    [Fact]
    public void ASeriesIsOneTitleThatItsNewestEpisodeAndAnyEpisodePlayKeepAlive()
    {
        var scan = new LeavingSoonScan();
        scan.AddTitle("show", Now.AddDays(-400), new[] { "tv" });
        scan.AddEpisode("show", Now.AddDays(-300));
        scan.AddEpisode("show", Now.AddDays(-350));
        scan.AddEpisode("another-show", Now.AddDays(-1));
        scan.AddPlay("show", Now.AddDays(-120));
        scan.AddPlay("show", (DateTime?)null);
        scan.AddPlay("show", new DateTimeOffset(Now.AddDays(-130)));

        var title = Assert.Single(scan.Titles());
        Assert.Equal("show", title.Id);
        Assert.Equal(Now.AddDays(-300), title.Added);
        Assert.Equal(Now.AddDays(-120), title.LastPlayed);
        Assert.Equal(new[] { "tv" }, title.Libraries);
    }

    [Fact]
    public void ATitleWithoutARealAddDateIsLeftOut()
    {
        var scan = new LeavingSoonScan();
        scan.AddTitle("unknown", default(DateTime), null);
        scan.AddTitle("offset", DateTimeOffset.MinValue, null);
        scan.AddTitle("text", "2020-01-01", null);

        Assert.Empty(scan.Titles());
    }

    [Fact]
    public void TheRowListsWhatIsLeavingSoonestFirstAndLeavesOutTitlesPastTheirDate()
    {
        _library = new List<LeavingSoonTitle>
        {
            Title("fresh", added: Now.AddDays(-10)),
            Title("due-later", added: Now.AddDays(-91)),
            Title("due-soon", added: Now.AddDays(-100)),
            Title("past-due", added: Now.AddDays(-500)),
            Title("played", added: Now.AddDays(-500), played: Now.AddDays(-3)),
        };

        var row = Tracker().Row(Settings(), Viewer());

        Assert.Equal(new[] { "due-soon", "due-later" }, row.Schedule.Select(s => s.ItemId));
        Assert.Equal(new object[] { "card due-soon", "card due-later" }, row.Items);
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(-100 + 104)), row.Schedule[0].LeavingAt);
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(-91 + 104)), row.Schedule[1].LeavingAt);
        Assert.All(row.Schedule, entry => Assert.True(entry.CanKeep));
    }

    [Fact]
    public void TheRowIsEmptyWhenOffOrForAnUnknownUserAndThenNoScanRuns()
    {
        _library = new List<LeavingSoonTitle> { Title("old", added: Now.AddDays(-500)) };
        var tracker = Tracker();
        var scans = _scans;

        Assert.Empty(tracker.Row(null, Viewer()).Items);
        Assert.Empty(tracker.Row(Settings(), null).Items);
        Assert.Equal(scans, _scans);
    }

    [Fact]
    public void TheRowOnlyHoldsWhatTheUserCanSeeAndNeverAsksForNoIds()
    {
        _library = new List<LeavingSoonTitle> { Title("mine", added: Now.AddDays(-100)), Title("theirs", added: Now.AddDays(-100)) };
        var asked = new List<IReadOnlyList<string>>();
        var viewer = new LeavingSoonViewer(false, keys =>
        {
            Assert.NotEmpty(keys);
            asked.Add(keys);
            return Visible(keys, "mine");
        }, () => AllLibraries);

        var row = Tracker().Row(Settings(), viewer);

        Assert.Equal("mine", Assert.Single(row.Schedule).ItemId);
        Assert.Single(asked);

        _library = new List<LeavingSoonTitle> { Title("fresh", added: Now) };
        var nothingLeaving = new LeavingSoonTracker(Path.Combine(_folder, "second"), new MemoryStateFile(), _ => _library, _warnings.Add, () => Now);
        nothingLeaving.Refresh(CancellationToken.None);
        Assert.Empty(nothingLeaving.Row(Settings(), viewer).Items);
        Assert.Single(asked);
    }

    [Fact]
    public void TheRowCoversOnlyThePickedLibraries()
    {
        _library = new List<LeavingSoonTitle>
        {
            Title("movie", added: Now.AddDays(-100), library: "movies"),
            Title("show", added: Now.AddDays(-100), library: "tv"),
        };

        var row = Tracker().Row(Settings(libraries: new[] { "MOVIES" }), Viewer());

        Assert.Equal("movie", Assert.Single(row.Schedule).ItemId);
    }

    [Fact]
    public void AUserWhoCanOpenNoLibraryCostsNoItemQuery()
    {
        _library = new List<LeavingSoonTitle> { Title("movie", added: Now.AddDays(-100), library: "movies") };
        var lookups = 0;
        var viewer = new LeavingSoonViewer(false, keys =>
        {
            lookups++;
            return Visible(keys);
        }, () => new string[0]);

        Assert.Empty(Tracker().Row(Settings(), viewer).Items);
        Assert.Equal(0, lookups);
    }

    [Fact]
    public void TitlesInLibrariesTheUserCannotOpenAreDroppedBeforeAnyQuery()
    {
        _library = new List<LeavingSoonTitle>
        {
            Title("movie", added: Now.AddDays(-100), library: "movies"),
            Title("kids", added: Now.AddDays(-100), library: "kids"),
        };
        var asked = new List<string>();
        var viewer = new LeavingSoonViewer(false, keys =>
        {
            asked.AddRange(keys);
            return Visible(keys);
        }, () => new[] { "MOVIES" });

        Assert.Equal("movie", Assert.Single(Tracker().Row(Settings(), viewer).Schedule).ItemId);
        Assert.Equal(new[] { "movie" }, asked);
    }

    [Fact]
    public void ARowStopsAskingAfterAFewBatchesEvenWhenLittleIsVisible()
    {
        // All still counting down, a minute apart.
        _library = Enumerable.Range(0, 1000).Select(i => Title("t" + i.ToString("D4"), added: Now.AddDays(-91).AddMinutes(-i))).ToList();
        var lookups = 0;
        var viewer = new LeavingSoonViewer(false, keys =>
        {
            lookups++;
            return Visible(keys, "t0999", "t0000");
        }, () => AllLibraries);

        var row = Tracker().Row(Settings(), viewer);

        Assert.Equal(LeavingSoonTracker.MaxQueryBatches, lookups);
        // Soonest first, so the oldest title is in the first batch and the newest is never reached.
        Assert.Equal(new[] { "t0999" }, row.Schedule.Select(s => s.ItemId));
    }

    [Fact]
    public void TheItemAnswerSaysWhenItLeavesAndHidesWhatTheUserCannotSee()
    {
        _library = new List<LeavingSoonTitle> { Title("old", added: Now.AddDays(-100)), Title("new", added: Now) };
        var tracker = Tracker();

        var old = tracker.Item(Settings(), Viewer(), "old");
        Assert.True(old.Leaving);
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(4)), old.LeavingAt);
        Assert.True(old.CanKeep);

        Assert.False(tracker.Item(Settings(), Viewer(), "new").Leaving);
        Assert.False(tracker.Item(Settings(), Viewer(), "missing").Leaving);
        var hidden = tracker.Item(Settings(), ViewerSeeing("new"), "old");
        Assert.False(hidden.Leaving);
        Assert.Null(hidden.LeavingAt);
        Assert.False(hidden.CanKeep);
    }

    [Fact]
    public void KeepRestartsTheClockForThatTitleOnlyAndSavesIt()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)), Title("b", added: Now.AddDays(-100)) };
        var tracker = Tracker();

        var (status, body) = tracker.Keep(Settings(), Viewer(), "a");

        Assert.Equal(200, status);
        Assert.True(body.Success);
        Assert.Null(body.Error);
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(90)), body.KeptUntil);
        Assert.Equal(new[] { "b" }, tracker.Row(Settings(), Viewer()).Schedule.Select(s => s.ItemId));
        Assert.Equal(1, _scans);

        // Back after a restart, from the files alone.
        var restarted = new LeavingSoonTracker(_folder, _files, _ => throw new InvalidOperationException("no scan expected"), _warnings.Add, () => Now);
        Assert.False(restarted.Item(Settings(), Viewer(), "a").Leaving);
        Assert.True(restarted.Item(Settings(), Viewer(), "b").Leaving);
    }

    [Fact]
    public void KeepingTwiceSucceedsWithoutWritingAgain()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var tracker = Tracker();

        var first = tracker.Keep(Settings(), Viewer(), "a");
        var writes = _files.WriteCount;
        var second = tracker.Keep(Settings(), Viewer(), "a");

        Assert.Equal((200, true), (second.Status, second.Body.Success));
        Assert.Equal(first.Body.KeptUntil, second.Body.KeptUntil);
        Assert.Equal(writes, _files.WriteCount);
    }

    [Theory]
    [InlineData(false, 403)]
    [InlineData(true, 200)]
    public void OnlyAnAdminKeepsWhenTheAdminSaysSo(bool isAdmin, int status)
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var tracker = Tracker();
        var lookups = 0;
        var viewer = new LeavingSoonViewer(isAdmin, keys =>
        {
            lookups++;
            return Visible(keys);
        }, () => AllLibraries);
        var settings = Settings(keepAdminsOnly: true);

        var keep = tracker.Keep(settings, viewer, "a");

        Assert.Equal(status, keep.Status);
        Assert.Equal(isAdmin, keep.Body.Success);
        if (!isAdmin)
        {
            Assert.Equal(LeavingSoonTracker.AdminsOnlyError, keep.Body.Error);
            Assert.Equal(0, lookups);
            Assert.Equal(1, _scans);
            Assert.False(tracker.Item(settings, viewer, "a").CanKeep);
            Assert.False(Assert.Single(tracker.Row(settings, viewer).Schedule).CanKeep);
        }
    }

    [Fact]
    public void KeepRefusesWithAReasonWhenItCannot()
    {
        _library = new List<LeavingSoonTitle> { Title("old", added: Now.AddDays(-100)), Title("new", added: Now) };
        var tracker = Tracker();

        Assert.Equal((404, "Leaving Soon is turned off"), Refusal(tracker.Keep(null, Viewer(), "old")));
        Assert.Equal((404, "Item not found"), Refusal(tracker.Keep(Settings(), null, "old")));
        Assert.Equal((404, "Item not found"), Refusal(tracker.Keep(Settings(), Viewer(), null)));
        Assert.Equal((404, "Item not found"), Refusal(tracker.Keep(Settings(), ViewerSeeing("new"), "old")));
        Assert.Equal((404, "This item is not leaving"), Refusal(tracker.Keep(Settings(), Viewer(), "new")));
        Assert.Equal((404, "This item is not leaving"), Refusal(tracker.Keep(Settings(), Viewer(), "missing")));
        Assert.Equal(0, _files.WritesOf(LeavingSoonTracker.KeepsFileName));
    }

    [Fact]
    public void HomeLoadsNeverStartAScan()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => Now);

        // Before the scheduled task's first scan, the row is empty and nothing scans.
        Assert.Empty(tracker.Row(Settings(), Viewer()).Items);
        Assert.False(tracker.Item(Settings(), Viewer(), "a").Leaving);
        Assert.Equal((404, "This item is not leaving"), Refusal(tracker.Keep(Settings(), Viewer(), "a")));
        Assert.Equal(0, _scans);

        tracker.Refresh(CancellationToken.None);
        Assert.Equal("a", Assert.Single(tracker.Row(Settings(), Viewer()).Schedule).ItemId);
        Assert.Equal(1, _scans);
    }

    [Fact]
    public void ATitlePastItsDateLeavesTheRowAndItsDetailsButCanStillBeKept()
    {
        // Many titles past their date must not crowd out the ones still counting down.
        _library = Enumerable.Range(0, 49).Select(i => Title("past" + i, added: Now.AddDays(-104 - i))).ToList();
        _library.AddRange(Enumerable.Range(0, 6).Select(i => Title("counting" + i, added: Now.AddDays(-100 + i))));
        var tracker = Tracker();

        var row = tracker.Row(Settings(), Viewer());
        Assert.Equal(Enumerable.Range(0, 6).Select(i => "counting" + i), row.Schedule.Select(s => s.ItemId));
        Assert.False(tracker.Item(Settings(), Viewer(), "past0").Leaving);

        // Nothing is deleted: a Keep starts its clock again.
        var (status, body) = tracker.Keep(Settings(), Viewer(), "past0");
        Assert.Equal(200, status);
        Assert.Equal(LeavingSoonClock.Format(Now.AddDays(90)), body.KeptUntil);
    }

    [Fact]
    public void AnEmptyScanKeepsTheLastOneAndEveryDateFirstSeen()
    {
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-2000)) };
        var now = Now;
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => now);
        Assert.Equal(1, tracker.Refresh(CancellationToken.None));

        // A library that isn't ready answers with nothing.
        now = Now.AddDays(30);
        _library = new List<LeavingSoonTitle>();
        Assert.Equal(1, tracker.Refresh(CancellationToken.None));
        Assert.Contains("no titles", Assert.Single(_warnings));
        Assert.Equal(Now, Assert.Single(SavedTitles()).Seen);

        // And is not asked again for every Home load.
        var scans = _scans;
        tracker.Row(Settings(), Viewer());
        Assert.Equal(scans, _scans);

        now = Now.AddDays(60);
        _library = new List<LeavingSoonTitle> { Unseen("a", Now.AddDays(-2000)) };
        tracker.Refresh(CancellationToken.None);
        Assert.Equal(Now, Assert.Single(SavedTitles()).Seen);
    }

    [Fact]
    public void AnEmptyFirstScanIsSavedAndKeepsEveryKeep()
    {
        _files.Write(Path.Combine(_folder, LeavingSoonTracker.KeepsFileName), "{\"a\":\"" + Now.ToString("O") + "\"}");
        _library = new List<LeavingSoonTitle>();
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => Now);

        Assert.Equal(0, tracker.Refresh(CancellationToken.None));
        Assert.Empty(SavedTitles());
        Assert.Equal(1, _files.WritesOf(LeavingSoonTracker.KeepsFileName));
    }

    [Fact]
    public void ANewScanIsOnlyUsedOnceItIsSaved()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var tracker = Tracker();
        tracker.Refresh(CancellationToken.None);

        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)), Title("b", added: Now.AddDays(-100)) };
        _files.FailWrites = true;
        Assert.Throws<IOException>(() => tracker.Refresh(CancellationToken.None));

        _files.FailWrites = false;
        var row = tracker.Row(Settings(), Viewer());
        Assert.Equal("a", Assert.Single(row.Schedule).ItemId);
        Assert.False(tracker.Item(Settings(), Viewer(), "b").Leaving);
    }

    [Fact]
    public void AKeepIsOnlyUsedOnceItIsSaved()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var tracker = Tracker();
        tracker.Refresh(CancellationToken.None);

        _files.FailWrites = true;
        Assert.Throws<IOException>(() => tracker.Keep(Settings(), Viewer(), "a"));

        // Not kept in this process either, so a restart does not undo what the user was shown.
        _files.FailWrites = false;
        Assert.True(tracker.Item(Settings(), Viewer(), "a").Leaving);
        Assert.Equal(200, tracker.Keep(Settings(), Viewer(), "a").Status);
        Assert.False(tracker.Item(Settings(), Viewer(), "a").Leaving);
    }

    [Fact]
    public void AKeepsFileThatCannotBeReadIsNeverWrittenOver()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)), Title("b", added: Now.AddDays(-100)) };
        var tracker = Tracker();
        Assert.Equal(200, tracker.Keep(Settings(), Viewer(), "a").Status);

        // After a restart the Keeps file is there on disk but can't be read.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, LeavingSoonTracker.KeepsFileName), "unreadable");
        _files.FailReadsOf = LeavingSoonTracker.KeepsFileName;
        var restarted = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => Now);
        var writes = _files.WritesOf(LeavingSoonTracker.KeepsFileName);
        Assert.Throws<IOException>(() => restarted.Keep(Settings(), Viewer(), "b"));
        Assert.Equal(writes, _files.WritesOf(LeavingSoonTracker.KeepsFileName));

        // Once it reads again, a new Keep is added to the ones already saved.
        _files.FailReadsOf = null;
        Assert.Equal(200, restarted.Keep(Settings(), Viewer(), "b").Status);
        Assert.False(restarted.Item(Settings(), Viewer(), "a").Leaving);
        Assert.False(restarted.Item(Settings(), Viewer(), "b").Leaving);
    }

    [Fact]
    public void APickedLibraryThatCannotBeFoundNeverWidensToEveryLibrary()
    {
        var picked = new[] { "not-a-library" };
        var settings = LeavingSoonSettings.From(true, 90, 14, false, LeavingSoonSettings.ResolvedLibraries(picked, Array.Empty<string>()))!;

        Assert.False(settings.Covers(new[] { "movies" }));
        Assert.False(settings.Covers(Array.Empty<string>()));

        // Nothing picked is every library, and a pick that resolved is that library.
        Assert.True(LeavingSoonSettings.From(true, 90, 14, false, LeavingSoonSettings.ResolvedLibraries(Array.Empty<string>(), Array.Empty<string>()))!.Covers(new[] { "movies" }));
        var resolved = LeavingSoonSettings.From(true, 90, 14, false, LeavingSoonSettings.ResolvedLibraries(new[] { "gone", "movies" }, new[] { "movies" }))!;
        Assert.True(resolved.Covers(new[] { "movies" }));
        Assert.False(resolved.Covers(new[] { "shows" }));
    }

    [Fact]
    public void AViewerWhoseLibrariesCannotBeReadGetsNoRowAndKeepsNothing()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var tracker = Tracker();

        foreach (var viewer in new[]
        {
            new LeavingSoonViewer(true, keys => Visible(keys)),
            new LeavingSoonViewer(true, keys => Visible(keys), () => null),
            new LeavingSoonViewer(true, keys => Visible(keys), () => throw new InvalidOperationException("libraries")),
        })
        {
            Assert.Throws<IOException>(() => tracker.Row(Settings(), viewer));
            Assert.False(tracker.Item(Settings(), viewer, "a").Leaving);
            Assert.Equal((404, "Item not found"), Refusal(tracker.Keep(Settings(), viewer, "a")));
        }

        Assert.Equal(0, _files.WritesOf(LeavingSoonTracker.KeepsFileName));
        Assert.True(tracker.Item(Settings(), Viewer(), "a").Leaving);
    }

    [Fact]
    public void ATitleInALibraryTheViewerCannotOpenAnswersLikeAnIdThatDoesNotExist()
    {
        _library = new List<LeavingSoonTitle>
        {
            Title("movie", added: Now.AddDays(-100), library: "movies"),
            Title("kids", added: Now.AddDays(-100), library: "kids"),
        };
        var tracker = Tracker();

        // The by-id query does not limit libraries, so it finds the title; only the unknown id is missing.
        var viewer = new LeavingSoonViewer(
            false,
            keys => keys.Contains("nope") ? new Dictionary<string, LeavingSoonVisibleItem>() : Visible(keys),
            () => new[] { "movies" });

        Assert.False(tracker.Item(Settings(), viewer, "kids").Leaving);
        Assert.Equal(
            JsonSerializer.Serialize(tracker.Item(Settings(), viewer, "nope")),
            JsonSerializer.Serialize(tracker.Item(Settings(), viewer, "kids")));
        Assert.Equal(Refusal(tracker.Keep(Settings(), viewer, "nope")), Refusal(tracker.Keep(Settings(), viewer, "kids")));
        Assert.Equal(0, _files.WritesOf(LeavingSoonTracker.KeepsFileName));

        // The title they can open still works, and the other one was not kept behind their back.
        Assert.True(tracker.Item(Settings(), viewer, "movie").Leaving);
        Assert.Equal(200, tracker.Keep(Settings(), viewer, "movie").Status);
        Assert.True(tracker.Item(Settings(), Viewer(), "kids").Leaving);
    }

    [Fact]
    public void AFailedScanThrowsAndKeepsTheLastScan()
    {
        _library = new List<LeavingSoonTitle> { Title("a", added: Now.AddDays(-100)) };
        var fail = false;
        var tracker = new LeavingSoonTracker(_folder, _files, token => fail ? throw new InvalidOperationException("library busy") : Scan(token), _warnings.Add, () => Now);
        tracker.Refresh(CancellationToken.None);

        fail = true;
        Assert.Throws<InvalidOperationException>(() => tracker.Refresh(CancellationToken.None));
        Assert.Equal("a", Assert.Single(tracker.Row(Settings(), Viewer()).Schedule).ItemId);
    }

    [Fact]
    public void SettingsAreClampedAndOffMeansNone()
    {
        Assert.Null(LeavingSoonSettings.From(false, 90, 14, false, null));

        var low = LeavingSoonSettings.From(true, 0, -3, false, new[] { "", " " })!;
        Assert.Equal((1, 1), (low.InactiveDays, low.GraceDays));
        Assert.Null(low.LibraryIds);

        var high = LeavingSoonSettings.From(true, 99999, 99999, true, null)!;
        Assert.Equal((3650, 365), (high.InactiveDays, high.GraceDays));
        Assert.True(high.KeepAdminsOnly);
    }

    [Fact]
    public void AStartTooLateToCountFromIsNeverLeaving()
    {
        Assert.Null(LeavingSoonClock.LeavingAt(DateTime.MaxValue.AddDays(-1), Settings(), DateTime.MaxValue));
    }

    [Fact]
    public void TheAnswersWriteTheSameJsonWhetherOrNotTheHostLeavesNullsOut()
    {
        var plain = new JsonSerializerOptions();
        var skipsNulls = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        foreach (var options in new[] { plain, skipsNulls })
        {
            Assert.Equal(LeavingSoonJsonShape.EmptyRow, JsonSerializer.Serialize(new LeavingSoonRowResponse(), options));
            Assert.Equal(LeavingSoonJsonShape.Row, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleRow(), options));
            Assert.Equal(LeavingSoonJsonShape.NotLeaving, JsonSerializer.Serialize(new LeavingSoonItemResponse(), options));
            Assert.Equal(LeavingSoonJsonShape.Leaving, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleItem(), options));
            Assert.Equal(LeavingSoonJsonShape.Kept, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleKept(), options));
            Assert.Equal(LeavingSoonJsonShape.Refused, JsonSerializer.Serialize(LeavingSoonJsonShape.SampleRefused(), options));
            LeavingSoonJsonShape.AssertShapes(answer => JsonSerializer.Serialize(answer, answer.GetType(), options));
        }
    }

    private static (int, string?) Refusal((int Status, LeavingSoonKeepResponse Body) answer)
    {
        Assert.False(answer.Body.Success);
        Assert.Null(answer.Body.KeptUntil);
        return (answer.Status, answer.Body.Error);
    }

    private IReadOnlyList<LeavingSoonTitle> SavedTitles() =>
        _files.Read(Path.Combine(_folder, LeavingSoonTracker.SnapshotFileName), text => JsonSerializer.Deserialize<LeavingSoonSnapshot>(text))!.Titles;

    private IReadOnlyList<LeavingSoonTitle> Scan(CancellationToken cancellationToken)
    {
        _scans++;
        return _library;
    }

    /// <summary>A tracker after its first scan, as the startup task leaves it.</summary>
    private LeavingSoonTracker Tracker()
    {
        var tracker = new LeavingSoonTracker(_folder, _files, Scan, _warnings.Add, () => Now);
        tracker.Refresh(CancellationToken.None);
        return tracker;
    }

    private static LeavingSoonSettings Settings(int inactiveDays = 90, int graceDays = 14, bool keepAdminsOnly = false, string[]? libraries = null) =>
        LeavingSoonSettings.From(true, inactiveDays, graceDays, keepAdminsOnly, libraries)!;

    /// <summary>A title long since seen, so only its add, play and Keep dates count, unless <paramref name="seen"/> says otherwise.</summary>
    private static LeavingSoonTitle Title(string id, DateTime added, DateTime? played = null, string library = "movies", DateTime? seen = null) =>
        new LeavingSoonTitle { Id = id, Added = added, LastPlayed = played, Seen = seen ?? DateTime.SpecifyKind(new DateTime(2000, 1, 1), DateTimeKind.Utc), Libraries = new List<string> { library } };

    /// <summary>A title as a scan leaves it, before the tracker records when it was first seen.</summary>
    private static LeavingSoonTitle Unseen(string id, DateTime added) =>
        new LeavingSoonTitle { Id = id, Added = added, Libraries = new List<string> { "movies" } };

    /// <summary>A user who sees everything.</summary>
    private static LeavingSoonViewer Viewer() => new LeavingSoonViewer(false, keys => Visible(keys), () => AllLibraries);

    /// <summary>A user who sees only <paramref name="key"/>.</summary>
    private static LeavingSoonViewer ViewerSeeing(string key) => new LeavingSoonViewer(false, keys => Visible(keys, key), () => AllLibraries);

    private static readonly string[] AllLibraries = { "movies", "tv", "kids" };

    private static IReadOnlyDictionary<string, LeavingSoonVisibleItem> Visible(IReadOnlyList<string> keys, params string[] visible)
    {
        Assert.NotEmpty(keys);
        return keys
            .Where(key => visible.Length == 0 || visible.Contains(key))
            .ToDictionary(key => key, key => new LeavingSoonVisibleItem(key, () => "card " + key));
    }

    internal sealed class MemoryStateFile : ILeavingSoonRequestFile
    {
        private readonly Dictionary<string, string> _files = new Dictionary<string, string>();
        private readonly List<string> _written = new List<string>();

        public int WriteCount => _written.Count;

        public int WritesOf(string fileName) => _written.Count(path => Path.GetFileName(path) == fileName);

        /// <summary>Makes reads of this file come back empty, as the server's reader does for a file it can't read.</summary>
        public string? FailReadsOf { get; set; }

        public T? Read<T>(string path, Func<string, T?> parse)
            where T : class => Path.GetFileName(path) != FailReadsOf && _files.TryGetValue(path, out var text) ? parse(text) : null;

        /// <summary>One copy only. A file in <see cref="FailReadsOf"/> can't be opened.</summary>
        public T? ReadExact<T>(string path, Func<string, T?> parse)
            where T : class
        {
            if (Path.GetFileName(path) == FailReadsOf) throw new IOException("access denied");
            if (!_files.TryGetValue(path, out var text)) return null;
            try { return parse(text); }
            catch (System.Text.Json.JsonException) { return null; }
        }

        /// <summary>Leaves a file with contents nothing can parse, its backup untouched.</summary>
        public void Corrupt(string path) => _files[path] = "{";

        /// <summary>Removes a file, its backup untouched.</summary>
        public void Lose(string path) => _files.Remove(path);

        /// <summary>Makes every write fail, as a full or read-only disk would.</summary>
        public bool FailWrites { get; set; }

        public void Write(string path, string contents)
        {
            if (FailWrites) throw new IOException("disk full");

            // Like the server's writer, the previous contents stay behind as the backup.
            if (_files.TryGetValue(path, out var previous)) _files[path + ".bak"] = previous;
            _files[path] = contents;
            _written.Add(path);
        }
    }
}

/// <summary>
/// The JSON both servers answer with, character for character. The Jellyfin and Emby tests
/// serialize the same answers with their own host's options and compare against these.
/// </summary>
internal static class LeavingSoonJsonShape
{
    public const string EmptyRow = "{\"success\":true,\"items\":[],\"schedule\":[]}";
    public const string Row = "{\"success\":true,\"items\":[{\"Id\":\"abc\"}],\"schedule\":[{\"itemId\":\"abc\",\"leavingAt\":\"2026-12-20T08:30:00Z\",\"canKeep\":true}]}";
    public const string NotLeaving = "{\"leaving\":false,\"leavingAt\":null,\"canKeep\":false,\"canRequestDelete\":false,\"requestState\":null}";
    public const string Leaving = "{\"leaving\":true,\"leavingAt\":\"2026-12-20T08:30:00Z\",\"canKeep\":true,\"canRequestDelete\":false,\"requestState\":null}";
    public const string LeavingWithRequest = "{\"leaving\":true,\"leavingAt\":\"2027-01-03T08:30:00Z\",\"canKeep\":false,\"canRequestDelete\":false,\"requestState\":" + RequestState + "}";
    public const string RequestState = "{\"id\":\"r1\",\"status\":\"scheduled\",\"createdAt\":\"2026-12-20T08:30:00Z\",\"deleteAt\":\"2027-01-03T08:30:00Z\",\"decidedAt\":\"2026-12-20T09:30:00Z\",\"adminNote\":null}";
    public const string RequestEntry = "{\"id\":\"r1\",\"itemId\":\"abc\",\"itemName\":\"Heat\",\"year\":1995,\"type\":\"Movie\",\"userId\":\"u1\",\"userName\":\"sam\",\"reason\":\"Nobody watches it\",\"createdAt\":\"2026-12-20T08:30:00Z\",\"status\":\"scheduled\",\"decidedBy\":\"admin\",\"decidedAt\":\"2026-12-20T09:30:00Z\",\"deleteAt\":\"2027-01-03T08:30:00Z\",\"adminNote\":null,\"result\":null,\"error\":null}";
    public const string RequestAccepted = "{\"success\":true,\"error\":null,\"requestState\":" + RequestState + "}";
    public const string RequestRefused = "{\"success\":false,\"error\":\"Deletion requests are turned off\",\"requestState\":null}";
    public const string RequestList = "{\"success\":true,\"requests\":[" + RequestEntry + "],\"error\":null}";
    public const string RequestListRefused = "{\"success\":false,\"requests\":[],\"error\":\"Only admins can manage deletion requests\"}";
    public const string AdminApproved = "{\"success\":true,\"error\":null,\"request\":" + RequestEntry + "}";
    public const string AdminRefused = "{\"success\":false,\"error\":\"Request not found\",\"request\":null}";
    public const string Kept = "{\"success\":true,\"keptUntil\":\"2026-12-20T08:30:00Z\",\"error\":null}";
    public const string Refused = "{\"success\":false,\"keptUntil\":null,\"error\":\"Item not found\"}";

    private static readonly DateTime Date = new DateTime(2026, 12, 20, 8, 30, 0, DateTimeKind.Utc);

    public static LeavingSoonRowResponse SampleRow() => new LeavingSoonRowResponse
    {
        Items = new List<object> { new Dictionary<string, string> { ["Id"] = "abc" } },
        Schedule = new List<LeavingSoonScheduleEntry> { new LeavingSoonScheduleEntry { ItemId = "abc", LeavingAt = LeavingSoonClock.Format(Date), CanKeep = true } }
    };

    public static LeavingSoonItemResponse SampleItem() =>
        new LeavingSoonItemResponse { Leaving = true, LeavingAt = LeavingSoonClock.Format(Date), CanKeep = true };

    public static LeavingSoonKeepResponse SampleKept() =>
        new LeavingSoonKeepResponse { Success = true, KeptUntil = LeavingSoonClock.Format(Date) };

    public static LeavingSoonKeepResponse SampleRefused() =>
        new LeavingSoonKeepResponse { Error = "Item not found" };

    /// <summary>A request an admin scheduled, as the queue keeps it.</summary>
    public static LeavingSoonDeleteRequest SampleRequest() => new LeavingSoonDeleteRequest
    {
        Id = "r1",
        ItemId = "abc",
        ItemName = "Heat",
        Year = 1995,
        Type = "Movie",
        UserId = "u1",
        UserName = "sam",
        Reason = "Nobody watches it",
        CreatedAt = Date,
        Status = LeavingSoonRequestStatus.Scheduled,
        DecidedBy = "admin",
        DecidedAt = Date.AddHours(1),
        DeleteAt = Date.AddDays(14)
    };

    public static LeavingSoonItemResponse SampleScheduledItem() => new LeavingSoonItemResponse
    {
        Leaving = true,
        LeavingAt = LeavingSoonClock.Format(Date.AddDays(14)),
        RequestState = LeavingSoonRequestState.From(SampleRequest())
    };

    public static LeavingSoonRequestResponse SampleAccepted() =>
        new LeavingSoonRequestResponse { Success = true, RequestState = LeavingSoonRequestState.From(SampleRequest()) };

    public static LeavingSoonRequestResponse SampleRequestRefused() =>
        new LeavingSoonRequestResponse { Error = "Deletion requests are turned off" };

    public static LeavingSoonRequestList SampleList()
    {
        var list = new LeavingSoonRequestList();
        list.Requests.Add(LeavingSoonRequestEntry.From(SampleRequest()));
        return list;
    }

    public static LeavingSoonRequestList SampleListRefused() =>
        new LeavingSoonRequestList { Success = false, Error = "Only admins can manage deletion requests" };

    public static LeavingSoonAdminActionResponse SampleApproved() =>
        new LeavingSoonAdminActionResponse { Success = true, Request = LeavingSoonRequestEntry.From(SampleRequest()) };

    public static LeavingSoonAdminActionResponse SampleAdminRefused() =>
        new LeavingSoonAdminActionResponse { Error = "Request not found" };

    /// <summary>Every answer of stage 2 against the JSON it has to write, whichever options a server serializes with.</summary>
    public static void AssertShapes(Func<object, string> write)
    {
        Assert.Equal(LeavingSoonJsonShape.LeavingWithRequest, write(SampleScheduledItem()));
        Assert.Equal(RequestState, write(LeavingSoonRequestState.From(SampleRequest())));
        Assert.Equal(RequestAccepted, write(SampleAccepted()));
        Assert.Equal(LeavingSoonJsonShape.RequestRefused, write(SampleRequestRefused()));
        Assert.Equal(RequestList, write(SampleList()));
        Assert.Equal(RequestListRefused, write(SampleListRefused()));
        Assert.Equal(AdminApproved, write(SampleApproved()));
        Assert.Equal(AdminRefused, write(SampleAdminRefused()));
    }
}
