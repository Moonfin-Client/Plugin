using System;
using System.Linq;
using Moonfin.SmartSearch;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// Smart search reads years, kinds and names out of a sentence with rules, so these pin down
/// the phrasings people actually type.
/// </summary>
public sealed class SmartQueryTests
{
    private static readonly DateTime Today = new DateTime(2026, 11, 6);

    private static PeopleDirectory People(params string[] names)
    {
        var people = new PeopleDirectory();
        foreach (var name in names)
        {
            people.Add(SmartQuery.NormalizeName(name));
        }

        return people;
    }

    [Theory]
    [InlineData("90s movie about a board game", 1990, 1999)]
    [InlineData("matt damon movies from the 2000s", 2000, 2009)]
    [InlineData("late 80s horror", 1986, 1989)]
    [InlineData("early 2010s show", 2010, 2013)]
    [InlineData("a '70s cop show", 1970, 1979)]
    [InlineData("movie from 1995", 1995, 1995)]
    [InlineData("westerns before 1960", 1800, 1959)]
    public void ReadsYearRanges(string text, int min, int max)
    {
        var query = SmartQuery.Parse(text, People(), Today);

        Assert.Equal(min, query.YearMin);
        Assert.Equal(max, query.YearMax);
    }

    [Theory]
    [InlineData("new sci-fi movies", 20251106, 20261106)]
    [InlineData("latest marvel movie", 20251106, 20261106)]
    [InlineData("brand new horror shows", 20251106, 20261106)]
    [InlineData("upcoming horror movies", 20261107, 99991231)]
    [InlineData("sci-fi coming soon", 20261107, 99991231)]
    [InlineData("star wars a new hope", 0, 0)]
    [InlineData("new york crime shows", 0, 0)]
    [InlineData("new movies from the 90s", 0, 0)]
    public void ReadsHowRecent(string text, int min, int max)
    {
        var query = SmartQuery.Parse(text, People(), Today);

        Assert.Equal((min, max), (query.DateMin, query.DateMax));
    }

    [Fact]
    public void NewAndUpcomingLeaveOutEverythingElse()
    {
        var index = new SmartIndex { Model = SmartModel.English.Id };
        foreach (var (key, kind, year, released) in new[]
        {
            ("old", SmartQuery.Movie, 1986, 19860718), ("new", SmartQuery.Movie, 2026, 20260320), ("soon", SmartQuery.Movie, 2026, 20261218),
            ("library", SmartQuery.Movie, 2026, 0), ("long running show", SmartQuery.Series, 1989, 0), ("no date", SmartQuery.Movie, 0, 0), ("person", SmartQuery.Person, 0, 0),
        })
        {
            index.Entries.Add(new SmartEntry { Key = key, Kind = kind, Title = key, YearMin = year, YearMax = kind == SmartQuery.Series ? 2026 : year, Released = released, Vector = new float[384] });
        }

        string[] Kept(string text) => index.Rank(new float[384], SmartQuery.Parse(text, People(), Today), SmartModel.English, false)
            .Select(h => h.Entry.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { "library", "new" }, Kept("new sci-fi movies"));
        Assert.Equal(new[] { "soon" }, Kept("upcoming sci-fi movies"));
        Assert.Equal(7, Kept("sci-fi movies").Length);
    }

    [Fact]
    public void TwentiesMeanThisCenturyOnceTheDecadeHasStarted()
    {
        Assert.Equal(2020, SmartQuery.Parse("20s sitcom", People(), Today).YearMin);
        Assert.Equal(1930, SmartQuery.Parse("30s gangster film", People(), Today).YearMin);
    }

    [Fact]
    public void ReadsKinds()
    {
        Assert.Equal(new[] { SmartQuery.Movie }, SmartQuery.Parse("matt damon movies", People(), Today).Kinds);
        Assert.Contains(SmartQuery.MusicArtist, SmartQuery.Parse("electronic music duo from the 90s", People(), Today).Kinds);
        Assert.Empty(SmartQuery.Parse("kid who sees dead people", People(), Today).Kinds);
        Assert.Equal(new[] { SmartQuery.Episode }, SmartQuery.Parse("the simpsons episode where homer becomes a bodyguard", People(), Today).Kinds);
        Assert.Empty(SmartQuery.Parse("star wars episode iv", People(), Today).Kinds);
        Assert.Empty(SmartQuery.Parse("star wars episode 4", People(), Today).Kinds);
        Assert.Empty(SmartQuery.Parse("star wars episodes 4", People(), Today).Kinds);
        Assert.Equal(new[] { SmartQuery.Episode }, SmartQuery.Parse("episodes about space", People(), Today).Kinds);
    }

    [Fact]
    public void EpisodesRankLowerUnlessAskedFor()
    {
        var index = new SmartIndex { Model = SmartModel.English.Id };
        index.Entries.Add(new SmartEntry { Key = "movie", Kind = SmartQuery.Movie, Title = "movie", Vector = new float[384] });
        index.Entries.Add(new SmartEntry { Key = "episode", Kind = SmartQuery.Episode, Title = "episode", Vector = new float[384] });

        // How far the movie scores above the episode, since equal vectors would tie without the penalty.
        float Lead(string text)
        {
            var hits = index.Rank(new float[384], SmartQuery.Parse(text, People(), Today), SmartModel.English, true);
            return hits.Single(h => h.Entry.Key == "movie").Score - hits.Single(h => h.Entry.Key == "episode").Score;
        }

        Assert.Equal(SmartIndex.EpisodePenalty, Lead("man fights a bear"), 3);
        Assert.True(Lead("the episode where a man fights a bear") < 0);
    }

    [Fact]
    public void HiddenTitlesDontCrowdOutOrSetTheBarForVisibleOnes()
    {
        static SmartHit Hit(string key, float score, string kind = SmartQuery.Episode) =>
            new SmartHit(new SmartEntry { Key = key, Kind = kind }, score, score);

        // Five hidden episodes outscore every visible title, and the last visible one is noise.
        var ranked = Enumerable.Range(0, 5).Select(i => Hit("hidden" + i, 2f - i * 0.01f))
            .Concat(new[] { Hit("movie", 1.2f, SmartQuery.Movie), Hit("show", 1.1f, SmartQuery.Series), Hit("noise", 0.5f, SmartQuery.Movie) })
            .ToList();
        var catalog = new List<SmartHit> { Hit("seerr", 1f, SmartQuery.Movie) };
        var visited = new List<string>();
        bool Visible(SmartEntry e)
        {
            visited.Add(e.Key);
            return !e.Key.StartsWith("hidden", StringComparison.Ordinal);
        }

        var (library, seerr) = SmartSearchEngine.Cut(ranked, catalog, 5, Visible);
        Assert.Equal("movie", library.First().Entry.Key);
        Assert.DoesNotContain("show", visited);
        Assert.Equal(new[] { "movie", "show" }, library.Select(h => h.Entry.Key));
        Assert.Equal(new[] { "seerr" }, seerr.Select(h => h.Entry.Key));
        Assert.DoesNotContain("noise", visited);

        // With no check every title counts as visible, so the episodes fill every slot and push the Seerr hit under the bar.
        var (all, allSeerr) = SmartSearchEngine.Cut(ranked, catalog, 5, null);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => "hidden" + i), all.Select(h => h.Entry.Key));
        Assert.Empty(allSeerr);

        // A user who can see none of the top matches costs a bounded number of checks, not one per title.
        var buried = Enumerable.Range(0, SmartSearchEngine.MaxHiddenChecked + 100).Select(i => Hit("hidden" + i, 3f - i * 0.001f))
            .Append(Hit("movie", 1f, SmartQuery.Movie)).ToList();
        visited.Clear();
        Assert.Empty(SmartSearchEngine.Cut(buried, new List<SmartHit>(), 120, Visible).Library);
        Assert.Equal(SmartSearchEngine.MaxHiddenChecked, visited.Distinct().Count());
    }

    [Fact]
    public void FindsNamesWithATypo()
    {
        var people = People("Jim Carrey", "Tom Hanks", "Matt Damon");

        Assert.Equal(new[] { "jim carrey" }, SmartQuery.Parse("jim carey movie about a mask", people, Today).People);
        Assert.Equal(new[] { "matt damon" }, SmartQuery.Parse("matt damon movies from the 2000s", people, Today).People);
        Assert.Empty(SmartQuery.Parse("tom stranded on an island", people, Today).People);
    }

    [Fact]
    public void TellsANameFromAPlotWithAName()
    {
        var people = People("Tom Hanks");

        Assert.True(SmartQuery.Parse("tom hanks", people, Today).NameOnly);
        Assert.False(SmartQuery.Parse("tom hanks stranded on an island", people, Today).NameOnly);
    }

    [Fact]
    public void IgnoresASurnameThatIsAlsoATitleWord()
    {
        var people = People("Eric Christmas", "Eric Christmas", "Eric Christmas");
        people.AddTitleWords(SmartQuery.NormalizeName("A Christmas Story"));

        Assert.Empty(SmartQuery.Parse("christmas movies from the 80s", people, Today).People);
    }

    [Fact]
    public void WhoPlayedAsksForAPerson()
    {
        Assert.Contains(SmartQuery.Person, SmartQuery.Parse("the guy who played iron man", People(), Today).Kinds);
        Assert.DoesNotContain(SmartQuery.Person, SmartQuery.Parse("movie where kids play a board game", People(), Today).Kinds);
    }

    [Fact]
    public void FindsAWellKnownSurnameOnItsOwn()
    {
        var people = People("Leonardo DiCaprio", "Leonardo DiCaprio", "Leonardo DiCaprio", "Tom Hanks");

        Assert.Equal(new[] { "leonardo dicaprio" }, SmartQuery.Parse("dicaprio detective on an island asylum", people, Today).People);
    }
}
