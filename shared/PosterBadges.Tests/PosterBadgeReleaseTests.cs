using System;
using System.Collections.Generic;
using System.Linq;
using Moonfin.PosterBadges;
using Moonfin.ReleaseInfo;
using Xunit;

namespace Moonfin.PosterBadges.Tests;

/// <summary>Labels from the item's kind and from what Seerr knows about its release.</summary>
public class PosterBadgeReleaseTests
{
    private static readonly DateTime Today = new(2026, 12, 9);

    private static readonly ReleaseLookup Lookup = new();

    private static PosterBadgeCondition When(string field, string op, string value, string match = PosterBadgeMatcher.Any) =>
        new() { Field = field, Match = match, Operator = op, Value = value };

    private static PosterBadgeRule Rule(params PosterBadgeCondition[] conditions) =>
        new() { Label = "X", Conditions = conditions.ToList() };

    private static ReleaseInfoEntry Movie(DateTime? theatrical, DateTime? digital) => new()
    {
        Format = ReleaseInfoEntry.CurrentFormat,
        MediaType = ReleaseMediaType.Movie,
        Countries = Lookup.CountryKey,
        Theatrical = new ReleaseDates { Primary = theatrical },
        Digital = new ReleaseDates { Primary = digital },
        Physical = new ReleaseDates(),
    };

    private static bool Shows(PosterBadgeRule rule, string itemType, ReleaseInfoEntry? entry) =>
        PosterBadgeMatcher.Match(new[] { rule }, null, null, itemType: itemType, release: new ReleaseFacts(entry, itemType, null, Lookup, Today)).Any();

    /// <summary>In cinemas lately and not out digitally yet.</summary>
    private static readonly PosterBadgeRule InCinemas = Rule(
        When(ReleaseFacts.Theatrical, PosterBadgeMatcher.AtMost, "60"),
        When(ReleaseFacts.Digital, PosterBadgeMatcher.AtLeast, "0", PosterBadgeMatcher.None));

    [Fact]
    public void AMovieStillInCinemasShowsUntilItsDigitalRelease()
    {
        Assert.True(Shows(InCinemas, "Movie", Movie(Today.AddDays(-20), null)));
        Assert.True(Shows(InCinemas, "Movie", Movie(Today.AddDays(-20), Today.AddDays(10))));
        Assert.False(Shows(InCinemas, "Movie", Movie(Today.AddDays(-20), Today.AddDays(-1))));
        Assert.False(Shows(InCinemas, "Movie", Movie(Today.AddDays(-90), null)));
    }

    [Fact]
    public void UnknownReleaseDataNeverLetsNoneHold()
    {
        var noDigital = Rule(When(ReleaseFacts.Digital, PosterBadgeMatcher.AtLeast, "0", PosterBadgeMatcher.None));

        Assert.False(Shows(noDigital, "Movie", null));
        Assert.False(Shows(noDigital, "Series", Movie(null, null)));
        Assert.False(PosterBadgeMatcher.Match(new[] { noDigital }, null, null, itemType: "Movie").Any());
    }

    [Fact]
    public void ARunningSeriesHasEpisodesOnBothSides()
    {
        var airing = Rule(
            When(ReleaseFacts.EpisodeLast, PosterBadgeMatcher.AtMost, "10"),
            When(ReleaseFacts.EpisodeNext, PosterBadgeMatcher.AtLeast, "0"),
            When(ReleaseFacts.EpisodeNext, PosterBadgeMatcher.AtMost, "10"));
        var series = new ReleaseInfoEntry
        {
            Format = ReleaseInfoEntry.CurrentFormat,
            MediaType = ReleaseMediaType.Tv,
            Status = ReleaseSeriesStatus.Continuing,
            LastEpisode = new ReleaseEpisode { Season = 2, Episode = 4, AirDate = Today.AddDays(-5) },
            NextEpisode = new ReleaseEpisode { Season = 2, Episode = 5, AirDate = Today.AddDays(2) },
        };

        Assert.True(Shows(airing, "Series", series));

        series.NextEpisode.AirDate = Today.AddDays(90);
        Assert.False(Shows(airing, "Series", series));

        series.NextEpisode = null;
        Assert.False(Shows(airing, "Series", series));
    }

    [Fact]
    public void TheStatusReadsAsText()
    {
        var continuing = Rule(When(ReleaseFacts.SeriesStatus, PosterBadgeMatcher.Is, "continuing"));
        var series = new ReleaseInfoEntry { Format = ReleaseInfoEntry.CurrentFormat, MediaType = ReleaseMediaType.Tv, Status = "Continuing" };

        Assert.True(Shows(continuing, "Series", series));
        Assert.False(Shows(continuing, "Episode", series));
    }

    [Fact]
    public void TheItemTypeLimitsALabel()
    {
        var moviesOnly = Rule(When(PosterBadgeMatcher.ItemTypeField, PosterBadgeMatcher.OneOf, "Movie, Series"));

        Assert.True(PosterBadgeMatcher.Match(new[] { moviesOnly }, "/a.mkv", Array.Empty<object>(), itemType: "Movie").Any());
        Assert.False(PosterBadgeMatcher.Match(new[] { moviesOnly }, "/a.mkv", Array.Empty<object>(), itemType: "Episode").Any());
        Assert.False(PosterBadgeMatcher.Match(new[] { moviesOnly }, "/a.mkv", Array.Empty<object>()).Any());
    }

    [Fact]
    public void OnlyEnabledRulesOnReleaseFieldsAskForReleaseData()
    {
        var release = Rule(When(ReleaseFacts.Digital, PosterBadgeMatcher.AtMost, "30"));
        var path = Rule(When("Path", PosterBadgeMatcher.Contains, "REMUX"));

        Assert.True(PosterBadgeMatcher.UsesReleaseFields(new[] { path, release }));
        Assert.False(PosterBadgeMatcher.UsesReleaseFields(new[] { path }));
        release.Enabled = false;
        Assert.False(PosterBadgeMatcher.UsesReleaseFields(new[] { path, release }));
    }

    [Fact]
    public void TheVersionMovesWithTheExtra()
    {
        var rules = new List<PosterBadgeRule> { Rule(When(ReleaseFacts.Digital, PosterBadgeMatcher.AtMost, "30")) };

        Assert.Equal(PosterBadgeMatcher.Version(rules, null), PosterBadgeMatcher.Version(rules, null, null));
        Assert.NotEqual(PosterBadgeMatcher.Version(rules, null, "2026-12-09|1"), PosterBadgeMatcher.Version(rules, null, "2026-12-10|1"));
    }

    [Fact]
    public void TheTestExplainsReleaseConditions()
    {
        var results = PosterBadgeTest.Explain(
            new[] { InCinemas },
            null,
            null,
            itemType: "Movie",
            release: new ReleaseFacts(Movie(Today.AddDays(-20), null), "Movie", null, Lookup, Today));

        Assert.Equal("shown", results[0].Outcome);
        Assert.Equal(new[] { true, true }, results[0].Conditions);
    }
}
