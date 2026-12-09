using System;
using System.Collections.Generic;
using Moonfin.Notifications;
using Xunit;

namespace Moonfin.Notifications.Tests;

public sealed class NotificationTemplatesTests
{
    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (key, value) in pairs)
        {
            values[key] = value;
        }

        return values;
    }

    [Fact]
    public void Defaults_MatchTheOldWording()
    {
        Assert.Equal(("New request", "Ann requested Dune"),
            NotificationTemplates.Render("request", Values(("requester", "Ann"), ("subject", "Dune"))));
        Assert.Equal(("Request approved", "Dune was approved"),
            NotificationTemplates.Render("requestApproved", Values(("subject", "Dune"))));
        Assert.Equal(("New in library", "Dune (2021) was added"),
            NotificationTemplates.Render("newMovie", Values(("title", "Dune"), ("year", "2021"))));
        Assert.Equal(("New in library", "Bluey: 3 new episodes"),
            NotificationTemplates.Render("newEpisodes", Values(("series", "Bluey"), ("episodes", "3 new episodes"))));
    }

    [Fact]
    public void OptionalText_IsDroppedWhenItsValueIsMissing()
    {
        Assert.Equal("Dune was added",
            NotificationTemplates.Render("newMovie", Values(("title", "Dune"), ("year", null))).Body);
        Assert.Equal("Dune is now available",
            NotificationTemplates.Render("requestAvailable", Values(("subject", "Dune"))).Body);
        Assert.Equal("Seasons 1, 2 of Bluey is now available",
            NotificationTemplates.Render("requestAvailable", Values(
                ("subject", "Bluey"), ("season_label", NotificationTemplates.SeasonLabel("1, 2")))).Body);
        Assert.Equal("Sam commented on Dune",
            NotificationTemplates.Render("issueComment", Values(("commenter", "Sam"), ("subject", "Dune"), ("comment", ""))).Body);
    }

    [Fact]
    public void Override_UsesTheAdminTextAndSeerrValues()
    {
        var (title, body) = NotificationTemplates.Render(
            "request",
            Values(("requester", "Ann"), ("subject", "Dune"), ("event", "New Movie Request"), ("media_type", "movie"), ("message", "Spice.")),
            "{event}",
            "{requester} wants the {media_type} {subject}. {message}");

        Assert.Equal("New Movie Request", title);
        Assert.Equal("Ann wants the movie Dune. Spice.", body);
    }

    [Fact]
    public void Override_KeepsUnknownPlaceholdersSoTyposShow()
    {
        var body = NotificationTemplates.Render("request", Values(("subject", "Dune")), null, "{subjct} is here").Body;
        Assert.Equal("{subjct} is here", body);
    }

    [Fact]
    public void Override_ThatRendersEmpty_FallsBackToTheDefault()
    {
        var (title, body) = NotificationTemplates.Render(
            "requestApproved", Values(("subject", "Dune"), ("event", null)), "{event}", "   ");
        Assert.Equal("Request approved", title);
        Assert.Equal("Dune was approved", body);
    }

    [Fact]
    public void Placeholder_AnotherTemplateKnows_IsNotFilled()
    {
        // {series} belongs to new episodes, so a new request override leaves it as typed.
        var body = NotificationTemplates.Render("request", Values(("subject", "Dune"), ("series", "Bluey")), null, "{subject} {series}").Body;
        Assert.Equal("Dune {series}", body);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("2", "Season 2")]
    [InlineData("1, 2", "Seasons 1, 2")]
    [InlineData("1,2,3", "Seasons 1, 2, 3")]
    public void SeasonLabel_ReadsSeerrsText(string? seasons, string? expected)
    {
        Assert.Equal(expected, NotificationTemplates.SeasonLabel(seasons));
    }

    [Theory]
    [InlineData("request", "moonfin_requests")]
    [InlineData("requestAvailable", "moonfin_request_updates")]
    [InlineData("issueComment", "moonfin_issues")]
    [InlineData("newMediaSummary", "moonfin_new_media")]
    [InlineData("recordingFailed", "moonfin_recordings")]
    [InlineData("test", "seerr_notifications")]
    [InlineData(null, "seerr_notifications")]
    public void ChannelFor_GroupsCategories(string? category, string channel)
    {
        Assert.Equal(channel, NotificationCategories.ChannelFor(category));
    }

    [Fact]
    public void EveryDefault_IsAKnownCategory()
    {
        foreach (var template in NotificationTemplates.Defaults)
        {
            Assert.NotEqual(NotificationCategories.DefaultChannel, NotificationCategories.ChannelFor(template.Category));
        }
    }
}

public sealed class NotificationTimingTests
{
    private static readonly DateTime Noon = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("22:00", "07:00", 23, true)]
    [InlineData("22:00", "07:00", 6, true)]
    [InlineData("22:00", "07:00", 7, false)]
    [InlineData("22:00", "07:00", 12, false)]
    [InlineData("13:00", "15:00", 14, true)]
    [InlineData("13:00", "15:00", 15, false)]
    [InlineData("09:00", "09:00", 9, false)]
    public void IsQuiet_HandlesWindowsPastMidnight(string start, string end, int localHour, bool quiet)
    {
        var utc = Noon.Date.AddHours(localHour);
        Assert.Equal(quiet, QuietHours.IsQuiet(QuietHours.Parse(start)!.Value, QuietHours.Parse(end)!.Value, utc, 0));
    }

    [Fact]
    public void IsQuiet_UsesTheUsersOffset()
    {
        // 06:00 UTC is 22:00 the day before at UTC-8.
        var utc = Noon.Date.AddHours(6);
        Assert.True(QuietHours.IsQuiet(TimeSpan.FromHours(22), TimeSpan.FromHours(7), utc, -8 * 60));
        Assert.False(QuietHours.IsQuiet(TimeSpan.FromHours(22), TimeSpan.FromHours(7), utc, 9 * 60));
    }

    [Theory]
    [InlineData("7:30", true)]
    [InlineData("23:59", true)]
    [InlineData("24:00", false)]
    [InlineData("7pm", false)]
    [InlineData("", false)]
    public void Parse_TakesHoursAndMinutes(string value, bool valid)
    {
        Assert.Equal(valid, QuietHours.Parse(value) != null);
    }

    [Fact]
    public void Dedupe_DropsTheSameNotificationWithinAMinute()
    {
        var dedupe = new NotificationDedupe();
        var user = Guid.NewGuid();
        Assert.True(dedupe.ShouldSend(user, "issueComment", "7", "/seerr/requests?tab=issues", Noon));
        Assert.False(dedupe.ShouldSend(user, "issueComment", "7", "/seerr/requests?tab=issues", Noon.AddSeconds(30)));
        Assert.True(dedupe.ShouldSend(user, "issueComment", "8", "/seerr/requests?tab=issues", Noon.AddSeconds(30)));
        Assert.True(dedupe.ShouldSend(user, "issueComment", "7", "/seerr/requests?tab=issues", Noon.AddSeconds(61)));
        Assert.True(dedupe.ShouldSend(Guid.NewGuid(), "issueComment", "7", "/seerr/requests?tab=issues", Noon));
    }

    [Fact]
    public void Dedupe_CountsOneItemOnceAcrossSources()
    {
        var dedupe = new NotificationDedupe();
        var user = Guid.NewGuid();
        Assert.True(dedupe.ShouldSend(user, "requestAvailable", "438631", "/item/abc", Noon));
        Assert.False(dedupe.ShouldSend(user, "newMedia", null, "/item/abc", Noon.AddMinutes(3)));
        Assert.False(dedupe.ShouldSend(user, "calendar", null, "/item/abc", Noon.AddMinutes(10)));
        Assert.True(dedupe.ShouldSend(user, "newMedia", null, "/item/abc", Noon.AddMinutes(16)));
    }

    [Fact]
    public void Dedupe_LetsASecondBatchFromTheSameSourceThrough()
    {
        var dedupe = new NotificationDedupe();
        var user = Guid.NewGuid();
        Assert.True(dedupe.ShouldSend(user, "newMedia", null, "/item/series", Noon));
        Assert.True(dedupe.ShouldSend(user, "newMedia", null, "/item/series", Noon.AddMinutes(5)));
    }

    [Fact]
    public void Tag_IsStableAndShort()
    {
        var a = NotificationTags.For("newMedia", null, "/item/abc");
        Assert.Equal(a, NotificationTags.For("newMedia", null, "/item/abc"));
        Assert.NotEqual(a, NotificationTags.For("newMedia", null, "/item/def"));
        Assert.Equal(32, a!.Length);
        Assert.Null(NotificationTags.For("newMediaSummary", null, ""));
    }
}
