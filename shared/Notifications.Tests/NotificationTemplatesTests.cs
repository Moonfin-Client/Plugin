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
        Assert.Equal(("Now available", "Season 2 of Bluey is now available"),
            NotificationTemplates.Render("requestAvailable", Values(("subject", "Bluey"), ("season_label", "Season 2"))));
        Assert.Equal(("Issue resolved", "The issue with Dune was resolved"),
            NotificationTemplates.Render("issueResolved", Values(("subject", "Dune"))));
    }

    [Fact]
    public void OptionalText_IsDroppedWhenItsValueIsMissing()
    {
        Assert.Equal("Dune is now available",
            NotificationTemplates.Render("requestAvailable", Values(("subject", "Dune"))).Body);
        Assert.Equal("Sam commented on Dune",
            NotificationTemplates.Render("issueComment", Values(("commenter", "Sam"), ("subject", "Dune"), ("comment", ""))).Body);
        Assert.Equal("Sam commented on Dune: Audio drops out",
            NotificationTemplates.Render("issueComment", Values(("commenter", "Sam"), ("subject", "Dune"), ("comment", "Audio drops out"))).Body);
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
        // {comment} belongs to issue comments, so a new request override leaves it as typed.
        var body = NotificationTemplates.Render("request", Values(("subject", "Dune"), ("comment", "Hi")), null, "{subject} {comment}").Body;
        Assert.Equal("Dune {comment}", body);
    }
}
