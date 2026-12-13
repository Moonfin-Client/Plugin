using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moonfin.ReleaseInfo;
using Xunit;

namespace Moonfin.ReleaseInfo.Tests;

/// <summary>Seerr's answers read into entries, the values counted from them, and when they are fetched again.</summary>
public class ReleaseInfoTests
{
    private static readonly DateTime Today = new(2026, 12, 9);

    private static readonly DateTime Now = new(2026, 12, 9, 3, 0, 0, DateTimeKind.Utc);

    private const string MovieJson = @"{
        ""id"": 603,
        ""releases"": { ""results"": [
            { ""iso_3166_1"": ""US"", ""release_dates"": [
                { ""type"": 1, ""release_date"": ""2026-08-01T00:00:00.000Z"" },
                { ""type"": 3, ""release_date"": ""2026-09-12T00:00:00.000Z"" },
                { ""type"": 4, ""release_date"": ""2026-11-25T00:00:00.000Z"" }
            ] },
            { ""iso_3166_1"": ""DE"", ""release_dates"": [
                { ""type"": 3, ""release_date"": ""2026-09-26T00:00:00.000Z"" },
                { ""type"": 3, ""release_date"": ""2026-09-20T00:00:00.000Z"" }
            ] },
            { ""iso_3166_1"": ""AU"", ""release_dates"": [
                { ""type"": 5, ""release_date"": ""2026-12-01T00:00:00.000Z"" }
            ] }
        ] }
    }";

    private const string TvJson = @"{
        ""id"": 1399,
        ""status"": ""Returning Series"",
        ""firstAirDate"": ""2024-04-01"",
        ""lastEpisodeToAir"": { ""airDate"": ""2026-12-04"", ""seasonNumber"": 3, ""episodeNumber"": 5 },
        ""nextEpisodeToAir"": { ""airDate"": ""2026-12-11"", ""seasonNumber"": 3, ""episodeNumber"": 6 },
        ""seasons"": [
            { ""seasonNumber"": 0, ""airDate"": ""2023-01-01"" },
            { ""seasonNumber"": 1, ""airDate"": ""2024-04-01"" },
            { ""seasonNumber"": 2, ""airDate"": ""2025-05-01"" },
            { ""seasonNumber"": 3, ""airDate"": ""2026-11-06"" },
            { ""seasonNumber"": 4, ""airDate"": null }
        ]
    }";

    private static ReleaseLookup Lookup(string country = "US", string? fallback = "US", bool worldwide = true) =>
        ReleaseLookup.From(country, fallback, worldwide);

    private static ReleaseInfoEntry Movie(ReleaseLookup lookup) => SeerrReleaseParser.ParseMovie(MovieJson, 603, lookup, Now)!;

    private static ReleaseInfoEntry Tv() => SeerrReleaseParser.ParseTv(TvJson, 1399, Now)!;

    private static List<string?>? Values(ReleaseInfoEntry? entry, string itemType, string field, ReleaseLookup? lookup = null, int? season = null) =>
        new ReleaseFacts(entry, itemType, season, lookup ?? Lookup(), Today).Values(field);

    [Fact]
    public void AMovieKeepsOnlyTheTwoCountriesAndTheEarliestDate()
    {
        var entry = Movie(Lookup("DE", "US"));

        Assert.Equal(new DateTime(2026, 9, 20), entry.Theatrical!.Primary);
        Assert.Equal(new DateTime(2026, 9, 12), entry.Theatrical.Fallback);
        Assert.Equal(new DateTime(2026, 9, 12), entry.Theatrical.Worldwide);
        Assert.Null(entry.Digital!.Primary);
        Assert.Equal(new DateTime(2026, 11, 25), entry.Digital.Fallback);
        Assert.Null(entry.Physical!.Fallback);
        Assert.Equal(new DateTime(2026, 12, 1), entry.Physical.Worldwide);
        Assert.Equal("DE|US", entry.Countries);
    }

    [Fact]
    public void EachKindFallsBackOnItsOwn()
    {
        var lookup = Lookup("DE", "US");
        var facts = new ReleaseFacts(Movie(lookup), "Movie", null, lookup, Today);

        Assert.Equal((80, "DE"), facts.Days(ReleaseFacts.Theatrical)!.Value);
        Assert.Equal((14, "US"), facts.Days(ReleaseFacts.Digital)!.Value);
        Assert.Equal((8, "world"), facts.Days(ReleaseFacts.Physical)!.Value);
    }

    [Fact]
    public void WithoutTheWorldwideFallbackAMissingDateIsAbsent()
    {
        var lookup = Lookup("DE", "US", worldwide: false);

        Assert.Empty(Values(Movie(lookup), "Movie", ReleaseFacts.Physical, lookup)!);
    }

    [Fact]
    public void WithoutAFallbackCountryOnlyTheCountryAndTheWorldCount()
    {
        var lookup = Lookup("DE", "", worldwide: false);

        Assert.Empty(Values(Movie(lookup), "Movie", ReleaseFacts.Digital, lookup)!);
        Assert.Equal(new[] { "80" }, Values(Movie(lookup), "Movie", ReleaseFacts.Theatrical, lookup)!);
    }

    [Fact]
    public void DatesPickedForOtherCountriesAreUnknown()
    {
        var entry = Movie(Lookup("US", "US"));

        Assert.Null(Values(entry, "Movie", ReleaseFacts.Digital, Lookup("DE", "US")));
        Assert.True(ReleaseRefresh.IsStale(entry, Lookup("DE", "US"), Now, Today));
    }

    [Fact]
    public void TheWorldwideSwitchNeedsNoNewFetch()
    {
        var entry = Movie(Lookup());

        Assert.False(ReleaseRefresh.IsStale(entry, Lookup(worldwide: false), Now, Today));
    }

    [Fact]
    public void ReleaseFieldsOnlyApplyToMovies()
    {
        Assert.Null(Values(Movie(Lookup()), "Series", ReleaseFacts.Digital));
        Assert.Null(Values(Tv(), "Series", ReleaseFacts.Digital));
        Assert.Null(Values(null, "Movie", ReleaseFacts.Digital));
    }

    [Fact]
    public void ASeriesReadsItsStatusSeasonsAndEpisodes()
    {
        var entry = Tv();

        Assert.Equal(new[] { "Continuing" }, Values(entry, "Series", ReleaseFacts.SeriesStatus)!);
        Assert.Equal(new[] { "33" }, Values(entry, "Series", ReleaseFacts.SeasonLatest)!);
        Assert.Equal(new[] { "5" }, Values(entry, "Series", ReleaseFacts.EpisodeLast)!);
        Assert.Equal(new[] { "2" }, Values(entry, "Series", ReleaseFacts.EpisodeNext)!);
        Assert.Equal(new[] { "982" }, Values(entry, "Series", ReleaseFacts.SeriesFirstAired)!);
        // Season 4 has no date yet, so no next season is known.
        Assert.Empty(Values(entry, "Series", ReleaseFacts.SeasonNext)!);
        Assert.DoesNotContain(entry.Seasons, s => s.Number == 0);
    }

    [Fact]
    public void ANextSeasonPremiereCountsFromItsFirstEpisode()
    {
        var entry = Tv();
        entry.LastEpisode = new ReleaseEpisode { Season = 3, Episode = 10, AirDate = new DateTime(2026, 11, 20) };
        entry.NextEpisode = new ReleaseEpisode { Season = 4, Episode = 1, AirDate = new DateTime(2027, 1, 8) };

        Assert.Equal(new[] { "30" }, Values(entry, "Series", ReleaseFacts.SeasonNext)!);
        Assert.Equal(new[] { "30" }, Values(entry, "Season", ReleaseFacts.SeasonNext, season: 4)!);
        Assert.Empty(Values(entry, "Season", ReleaseFacts.SeasonNext, season: 3)!);
    }

    [Fact]
    public void ASeasonOnlyCountsItsOwnEpisodes()
    {
        var entry = Tv();

        Assert.Equal(new[] { "5" }, Values(entry, "Season", ReleaseFacts.EpisodeLast, season: 3)!);
        Assert.Empty(Values(entry, "Season", ReleaseFacts.EpisodeLast, season: 2)!);
        Assert.Equal(new[] { "587" }, Values(entry, "Season", ReleaseFacts.SeasonLatest, season: 2)!);
    }

    [Fact]
    public void AFinishedSeasonHasNoNextEpisode()
    {
        var entry = Tv();
        entry.NextEpisode = null;

        Assert.Empty(Values(entry, "Series", ReleaseFacts.EpisodeNext)!);
    }

    [Fact]
    public void EpisodesGetNoSeriesValues()
    {
        Assert.Null(Values(Tv(), "Episode", ReleaseFacts.EpisodeLast));
        Assert.Null(Values(Tv(), "Episode", ReleaseFacts.SeriesStatus));
    }

    [Fact]
    public void TmdbStatusesReadAsJellyfinsWords()
    {
        Assert.Equal("Continuing", ReleaseSeriesStatus.FromTmdb("Returning Series"));
        Assert.Equal("Canceled", ReleaseSeriesStatus.FromTmdb("Cancelled"));
        Assert.Equal("Upcoming", ReleaseSeriesStatus.FromTmdb("In Production"));
        Assert.Null(ReleaseSeriesStatus.FromTmdb("Something new"));
    }

    [Fact]
    public void RunningTitlesAreFetchedEveryNightAndOldOnesMonthly()
    {
        var running = Tv();
        Assert.Equal(ReleaseRefresh.Daily, ReleaseRefresh.MaxAge(running, Today));

        running.Status = ReleaseSeriesStatus.Ended;
        Assert.Equal(ReleaseRefresh.Monthly, ReleaseRefresh.MaxAge(running, Today));

        var movie = Movie(Lookup());
        Assert.Equal(ReleaseRefresh.Daily, ReleaseRefresh.MaxAge(movie, Today));
        Assert.Equal(ReleaseRefresh.Monthly, ReleaseRefresh.MaxAge(movie, Today.AddYears(2)));
        Assert.False(ReleaseRefresh.IsStale(movie, Lookup(), Now.AddHours(19), Today));
        Assert.True(ReleaseRefresh.IsStale(movie, Lookup(), Now.AddHours(21), Today));
    }

    [Fact]
    public void KeysNameAMovieOrASeries()
    {
        Assert.True(ReleaseInfoQueue.TryParseKey("movie:603", out var type, out var id));
        Assert.Equal(("movie", 603), (type, id));
        Assert.False(ReleaseInfoQueue.TryParseKey("episode:1", out _, out _));
        Assert.False(ReleaseInfoQueue.TryParseKey("tv:-3", out _, out _));
    }

    private sealed class FakeHost : IReleaseInfoHost
    {
        public Dictionary<string, ReleaseInfoEntry> Entries { get; } = new();

        public List<string> Asked { get; } = new();

        public bool Enabled { get; set; } = true;

        public bool HasSession { get; set; } = true;

        public int Flushes { get; private set; }

        public Func<string, SeerrAnswer> Answer { get; set; } = path => new SeerrAnswer
        {
            StatusCode = 200,
            Body = path.StartsWith("movie/") ? MovieJson : TvJson,
        };

        public ReleaseLookup Lookup { get; set; } = new();

        public Task<SeerrAnswer?> GetAsync(string path, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(path);
            }

            return Task.FromResult(HasSession ? Answer(path) : null);
        }

        public ReleaseInfoEntry? Get(string key)
        {
            lock (Entries)
            {
                return Entries.TryGetValue(key, out var entry) ? entry : null;
            }
        }

        public void Store(string key, ReleaseInfoEntry entry)
        {
            lock (Entries)
            {
                Entries[key] = entry;
            }
        }

        public Func<CancellationToken, Task> Save { get; set; } = _ => Task.CompletedTask;

        public Task FlushAsync(CancellationToken cancellationToken)
        {
            Flushes++;
            return Save(cancellationToken);
        }

        public void LogInfo(string message)
        {
        }

        public void LogWarning(string message)
        {
        }
    }

    private static ReleaseInfoQueue Queue(FakeHost host) => new(host, () => Now, () => Today, TimeSpan.Zero);

    [Fact]
    public async Task AMissingEntryIsFetchedInTheBackground()
    {
        var host = new FakeHost();
        var queue = Queue(host);
        var before = queue.Generation;

        Assert.Null(queue.Get("movie:603"));
        await queue.IdleAsync();

        Assert.NotNull(host.Get("movie:603"));
        Assert.Equal(new[] { "movie/603" }, host.Asked);
        Assert.Equal(before + 1, queue.Generation);
        Assert.Equal(1, host.Flushes);
    }

    [Fact]
    public async Task NothingIsFetchedWhileNoOneReadsReleaseData()
    {
        var host = new FakeHost { Enabled = false };
        var queue = Queue(host);

        queue.Get("movie:603");
        await queue.IdleAsync();
        var run = await queue.RefreshAsync(new[] { "tv:1399" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.Empty(host.Asked);
        Assert.Equal(0, run.Stale);
    }

    [Fact]
    public async Task AnUnknownTitleIsKeptSoItIsntAskedEveryNight()
    {
        var host = new FakeHost { Answer = _ => new SeerrAnswer { StatusCode = 404 } };
        var queue = Queue(host);

        await queue.RefreshAsync(new[] { "movie:1" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);
        var second = await queue.RefreshAsync(new[] { "movie:1" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(host.Get("movie:1")!.NotFound);
        Assert.Equal(0, second.Stale);
        Assert.Single(host.Asked);
    }

    [Fact]
    public async Task ARunStopsWhenSeerrKeepsFailing()
    {
        var host = new FakeHost { Answer = _ => new SeerrAnswer { StatusCode = 500 } };
        var queue = Queue(host);
        var keys = Enumerable.Range(1, 20).Select(i => "movie:" + i).ToList();

        var run = await queue.RefreshAsync(keys, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(run.StoppedEarly);
        Assert.Equal(ReleaseInfoQueue.MaxConsecutiveFailures, host.Asked.Count);
        Assert.Empty(host.Entries);
    }

    [Fact]
    public async Task WithoutAnAdminSessionARunStopsAtOnce()
    {
        var host = new FakeHost { HasSession = false };
        var queue = Queue(host);

        var run = await queue.RefreshAsync(new[] { "movie:1", "movie:2" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(run.StoppedEarly);
        Assert.Single(host.Asked);
    }

    [Fact]
    public async Task FreshEntriesArentFetchedAgain()
    {
        var host = new FakeHost();
        host.Store("tv:1399", Tv());
        var queue = Queue(host);

        Assert.NotNull(queue.Get("tv:1399"));
        await queue.IdleAsync();

        Assert.Empty(host.Asked);
    }

    private static SeerrAnswer Unknown(string path) => new()
    {
        StatusCode = 500,
        Body = path.StartsWith("movie/") ? "{\"message\":\"Unable to retrieve movie.\"}" : "{\"message\":\"Unable to retrieve series.\"}",
    };

    [Fact]
    public async Task ATitleSeerrCantReadIsStoredAndDoesntStopTheRun()
    {
        var host = new FakeHost { Answer = Unknown };
        var queue = Queue(host);
        var keys = Enumerable.Range(1, 20).Select(i => "movie:" + i).ToList();

        var run = await queue.RefreshAsync(keys, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.False(run.StoppedEarly);
        Assert.Equal(20, run.Stored);
        var entry = host.Get("movie:1")!;
        Assert.True(entry.NotFound);
        Assert.Equal(1, entry.Misses);
        Assert.Equal(ReleaseRefresh.Daily, ReleaseRefresh.MaxAge(entry, Today));
    }

    [Fact]
    public void MissesBackOffToAMonth()
    {
        var lookup = new ReleaseLookup();
        var first = ReleaseInfoQueue.Missing(null, "tv", 5, lookup, Now);
        var second = ReleaseInfoQueue.Missing(first, "tv", 5, lookup, Now);
        var third = ReleaseInfoQueue.Missing(second, "tv", 5, lookup, Now);

        Assert.Equal(TimeSpan.FromDays(7), ReleaseRefresh.MaxAge(second, Today));
        Assert.Equal(ReleaseRefresh.Monthly, ReleaseRefresh.MaxAge(third, Today));
        Assert.Equal(ReleaseRefresh.Monthly, ReleaseRefresh.MaxAge(SeerrReleaseParser.NotFound("tv", 5, lookup, Now), Today));
    }

    [Fact]
    public void AMissKeepsTheDatesReadBefore()
    {
        var lookup = new ReleaseLookup();
        var old = Movie(lookup);
        old.FetchedAt = Now.AddDays(-2);

        var kept = ReleaseInfoQueue.Missing(old, "movie", 603, lookup, Now);

        Assert.False(kept.NotFound);
        Assert.Equal(Now, kept.FetchedAt);
        Assert.True(ReleaseInfoQueue.SameValues(old, kept));
    }

    [Fact]
    public async Task TheGenerationMovesOnlyForNewValuesAndAtMostEveryTenMinutes()
    {
        var now = Now;
        var host = new FakeHost();
        var queue = new ReleaseInfoQueue(host, () => now, () => Today, TimeSpan.Zero);
        var start = queue.Generation;

        await queue.RefreshAsync(new[] { "movie:603" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);
        Assert.Equal(start + 1, queue.Generation);

        now = now.AddMinutes(1);
        await queue.RefreshAsync(new[] { "tv:1399" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);
        Assert.Equal(start + 1, queue.Generation);

        now = now.AddMinutes(10);
        Assert.Equal(start + 2, queue.Generation);

        // The same values fetched again a day later change nothing.
        now = now.AddDays(1);
        await queue.RefreshAsync(new[] { "movie:603", "tv:1399" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);
        Assert.Equal(start + 2, queue.Generation);
    }

    [Fact]
    public void ARestartNeverRepeatsAGeneration()
    {
        var host = new FakeHost();
        var before = new ReleaseInfoQueue(host, () => Now, () => Today, TimeSpan.Zero).Generation;
        var after = new ReleaseInfoQueue(host, () => Now.AddMinutes(1), () => Today, TimeSpan.Zero).Generation;

        Assert.True(after > before);
    }

    [Fact]
    public async Task ACancelledRunStillSavesWhatItFetched()
    {
        using var cancel = new CancellationTokenSource();
        var host = new FakeHost();
        host.Answer = path =>
        {
            cancel.Cancel();
            return new SeerrAnswer { StatusCode = 200, Body = path.StartsWith("movie/") ? MovieJson : TvJson };
        };
        var queue = Queue(host);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            queue.RefreshAsync(new[] { "movie:603", "tv:1399" }, TimeSpan.FromMinutes(1), null, cancel.Token));

        Assert.NotNull(host.Get("movie:603"));
        Assert.Equal(1, host.Flushes);
    }

    [Fact]
    public void AMissingStatusOrFirstDateIsUnknown()
    {
        var entry = Tv();
        entry.Status = null;
        entry.FirstAired = null;

        Assert.Null(Values(entry, "Series", ReleaseFacts.SeriesStatus));
        Assert.Null(Values(entry, "Series", ReleaseFacts.SeriesFirstAired));
        Assert.DoesNotContain(new ReleaseFacts(entry, "Series", null, Lookup(), Today).Describe(), r => r.Field == ReleaseFacts.SeriesStatus);
    }

    [Fact]
    public void ASeasonWithoutANumberKnowsOnlyTheSeriesValues()
    {
        var entry = Tv();

        Assert.Null(Values(entry, "Season", ReleaseFacts.SeasonNext));
        Assert.Null(Values(entry, "Season", ReleaseFacts.EpisodeNext));
        Assert.Equal(new[] { "Continuing" }, Values(entry, "Season", ReleaseFacts.SeriesStatus)!);
    }

    [Fact]
    public void APremiereCountsOnItsDayAndAfterSeerrMovesItToLast()
    {
        var entry = Tv();
        entry.Seasons.RemoveAll(s => s.Number == 4);
        entry.NextEpisode = new ReleaseEpisode { Season = 4, Episode = 1, AirDate = Today };

        // On the day, Seerr still lists it as next.
        Assert.Equal(new[] { "0" }, Values(entry, "Series", ReleaseFacts.SeasonLatest)!);
        Assert.Equal(new[] { "0" }, Values(entry, "Season", ReleaseFacts.SeasonLatest, season: 4)!);

        // After the next fetch it is the last episode.
        entry.LastEpisode = entry.NextEpisode;
        entry.NextEpisode = null;
        Assert.Equal(new[] { "0" }, Values(entry, "Season", ReleaseFacts.SeasonLatest, season: 4)!);
    }

    [Fact]
    public void ValuesOfTheWrongJsonKindAreSkipped()
    {
        const string movie = @"{ ""releases"": { ""results"": [ { ""iso_3166_1"": ""US"", ""release_dates"": [
            { ""type"": ""3"", ""release_date"": ""2026-01-01"" },
            { ""type"": 3, ""release_date"": ""2026-09-12"" } ] } ] } }";
        const string tv = @"{ ""status"": ""Ended"", ""seasons"": [ { ""seasonNumber"": null, ""airDate"": ""2020-01-01"" }, { ""seasonNumber"": 1, ""airDate"": ""2021-01-01"" } ] }";

        var parsed = SeerrReleaseParser.ParseMovie(movie, 1, Lookup(), Now)!;
        Assert.Equal(new DateTime(2026, 9, 12), parsed.Theatrical!.Primary);
        Assert.Equal(new[] { 1 }, SeerrReleaseParser.ParseTv(tv, 2, Now)!.Seasons.Select(x => x.Number));
    }

    [Fact]
    public void OnlyLatinLettersMakeACountry()
    {
        Assert.Equal("DE", ReleaseLookup.CleanCountry(" de "));
        Assert.Null(ReleaseLookup.CleanCountry("ÄÖ"));
    }

    [Fact]
    public async Task ARunStopsWhenFetchingIsTurnedOff()
    {
        var host = new FakeHost();
        host.Answer = path =>
        {
            host.Enabled = false;
            return new SeerrAnswer { StatusCode = 200, Body = MovieJson };
        };
        var queue = Queue(host);

        var run = await queue.RefreshAsync(new[] { "movie:1", "movie:2", "movie:3" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(run.StoppedEarly);
        Assert.Single(host.Asked);
        Assert.Single(host.Entries);
    }

    [Fact]
    public async Task DatesForCountriesChangedMeanwhileArentStored()
    {
        var host = new FakeHost();
        host.Answer = path =>
        {
            host.Lookup = Lookup("DE");
            return new SeerrAnswer { StatusCode = 200, Body = MovieJson };
        };
        var queue = Queue(host);

        await queue.RefreshAsync(new[] { "movie:1" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.Empty(host.Entries);
    }

    [Fact]
    public void FitsLookupOnlyChecksAMoviesCountries()
    {
        Assert.True(ReleaseFacts.FitsLookup(Movie(Lookup()), Lookup()));
        Assert.False(ReleaseFacts.FitsLookup(Movie(Lookup()), Lookup("DE")));
        Assert.True(ReleaseFacts.FitsLookup(Tv(), Lookup("DE")));
    }

    [Fact]
    public void SeasonStartsComeFromTheSeasonFirst()
    {
        var entry = Tv();

        // Season 4 has no date: unknown for its poster, not "no next season".
        Assert.Null(Values(entry, "Season", ReleaseFacts.SeasonNext, season: 4));

        // The season row wins over an earlier first episode.
        entry.Seasons.RemoveAll(x => x.Number == 4);
        entry.Seasons.Add(new ReleaseSeason { Number = 4, AirDate = new DateTime(2026, 12, 10) });
        entry.LastEpisode = new ReleaseEpisode { Season = 4, Episode = 1, AirDate = Today };
        Assert.Equal(new[] { "1" }, Values(entry, "Series", ReleaseFacts.SeasonNext)!);
        Assert.Equal(new[] { "33" }, Values(entry, "Series", ReleaseFacts.SeasonLatest)!);

        // Specials never start a season.
        entry = Tv();
        entry.LastEpisode = new ReleaseEpisode { Season = 0, Episode = 1, AirDate = Today };
        Assert.Equal(new[] { "33" }, Values(entry, "Series", ReleaseFacts.SeasonLatest)!);
    }

    [Fact]
    public async Task ACountryChangeKeepsASeriesAndDropsAMovie()
    {
        var host = new FakeHost();
        host.Answer = path =>
        {
            host.Lookup = Lookup("DE");
            return new SeerrAnswer { StatusCode = 200, Body = path.StartsWith("movie/") ? MovieJson : TvJson };
        };
        var queue = Queue(host);

        var run = await queue.RefreshAsync(new[] { "movie:1", "tv:2" }, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.False(host.Entries.ContainsKey("movie:1"));
        Assert.True(host.Entries.ContainsKey("tv:2"));
        Assert.Equal(1, run.Stored);
    }

    [Fact]
    public async Task ARunWithNothingToFetchStillSavesWhatWaits()
    {
        var host = new FakeHost();
        var queue = Queue(host);

        await queue.RefreshAsync(Array.Empty<string>(), TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.Equal(1, host.Flushes);
    }

    [Fact]
    public async Task NoRequestStartsAfterTheBudget()
    {
        var host = new FakeHost();
        var queue = Queue(host);

        var run = await queue.RefreshAsync(new[] { "movie:1" }, TimeSpan.Zero, null, CancellationToken.None);

        Assert.True(run.StoppedEarly);
        Assert.Empty(host.Asked);
    }

    [Fact]
    public async Task ACancelledRunDoesntWaitForAStuckSave()
    {
        var stuck = new TaskCompletionSource<bool>();
        var host = new FakeHost { Save = _ => stuck.Task };
        var queue = new ReleaseInfoQueue(host, () => Now, () => Today, TimeSpan.Zero, TimeSpan.FromMilliseconds(50));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var run = queue.RefreshAsync(new[] { "movie:1" }, TimeSpan.FromMinutes(1), null, cancelled.Token);
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(run, finished);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, host.Flushes);
        stuck.SetResult(true);
    }

    [Fact]
    public async Task TheSaveTokenEndsWhenTheRunStopsWaiting()
    {
        var token = CancellationToken.None;
        var host = new FakeHost
        {
            Save = async t =>
            {
                token = t;
                await Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { });
            },
        };
        var queue = new ReleaseInfoQueue(host, () => Now, () => Today, TimeSpan.Zero, TimeSpan.FromMilliseconds(50));

        await queue.RefreshAsync(Array.Empty<string>(), TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(token.IsCancellationRequested);
    }
}
