using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Moonfin.Notifications;

/// <summary>The built-in title and body for one kind of notification, which admins can override.</summary>
public sealed class NotificationTemplateDefault
{
    public NotificationTemplateDefault(string key, string label, string title, string body, params string[] placeholders)
    {
        Key = key;
        Label = label;
        Title = title;
        Body = body;
        Placeholders = placeholders;
    }

    public string Key { get; }

    public string Label { get; }

    public string Title { get; }

    public string Body { get; }

    public IReadOnlyList<string> Placeholders { get; }
}

/// <summary>
/// Notification text with placeholders. <c>{name}</c> takes a value. <c>[[ ... ]]</c> wraps optional
/// text that's left out when a placeholder inside it has no value, so a movie doesn't read
/// "Season  of". A placeholder the template doesn't know stays as typed, so a typo shows up in a test.
/// </summary>
public static class NotificationTemplates
{
    private static readonly string[] SeerrValues = { "subject", "event", "message", "media_type" };

    public static readonly IReadOnlyList<NotificationTemplateDefault> Defaults = new[]
    {
        new NotificationTemplateDefault("request", "New request",
            "New request", "{requester} requested {subject}",
            Seerr("requester")),
        new NotificationTemplateDefault("requestApproved", "Request approved",
            "Request approved", "{subject} was approved",
            Seerr("requester")),
        new NotificationTemplateDefault("requestDeclined", "Request declined",
            "Request declined", "{subject} was declined",
            Seerr("requester")),
        new NotificationTemplateDefault("requestAvailable", "Now available",
            "Now available", "[[{season_label} of ]]{subject} is now available",
            Seerr("requester", "season", "season_label")),
        new NotificationTemplateDefault("issueCreated", "New issue",
            "New issue", "{reporter} reported an issue with {subject}",
            Seerr("reporter", "issue_type")),
        new NotificationTemplateDefault("issueComment", "Issue comment",
            "Issue comment", "{commenter} commented on {subject}[[: {comment}]]",
            Seerr("reporter", "commenter", "comment", "issue_type")),
        new NotificationTemplateDefault("issueResolved", "Issue resolved",
            "Issue resolved", "The issue with {subject} was resolved",
            Seerr("reporter", "issue_type")),
        new NotificationTemplateDefault("issueReopened", "Issue reopened",
            "Issue reopened", "The issue with {subject} was reopened",
            Seerr("reporter", "issue_type")),
    };

    private static readonly Regex OptionalSegment = new(@"\[\[(.*?)\]\]", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"\{([a-z_]+)\}", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    public static NotificationTemplateDefault? Find(string key) =>
        Defaults.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    /// <summary>
    /// The title and body for <paramref name="key"/>, using an admin override when one is set and
    /// renders to something, and the built-in text otherwise.
    /// </summary>
    public static (string Title, string Body) Render(
        string key,
        IReadOnlyDictionary<string, string?> values,
        string? titleOverride = null,
        string? bodyOverride = null)
    {
        var template = Find(key) ?? throw new ArgumentException($"Unknown notification template {key}", nameof(key));
        var title = Fill(titleOverride, template, values);
        var body = Fill(bodyOverride, template, values);
        return (
            string.IsNullOrEmpty(title) ? Fill(template.Title, template, values) : title,
            string.IsNullOrEmpty(body) ? Fill(template.Body, template, values) : body);
    }

    private static string Fill(string? text, NotificationTemplateDefault template, IReadOnlyDictionary<string, string?> values)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var known = new HashSet<string>(template.Placeholders, StringComparer.Ordinal);
        string? Value(string name) =>
            known.Contains(name) && values.TryGetValue(name, out var v) ? v?.Trim() : null;

        var withOptional = OptionalSegment.Replace(text!, match =>
        {
            var inner = match.Groups[1].Value;
            var missing = Placeholder.Matches(inner).Cast<Match>()
                .Any(m => known.Contains(m.Groups[1].Value) && string.IsNullOrEmpty(Value(m.Groups[1].Value)));
            return missing ? string.Empty : inner;
        });

        var filled = Placeholder.Replace(withOptional, match =>
        {
            var name = match.Groups[1].Value;
            return known.Contains(name) ? Value(name) ?? string.Empty : match.Value;
        });

        return Whitespace.Replace(filled, " ").Trim();
    }

    private static string[] Seerr(params string[] extra) => SeerrValues.Concat(extra).ToArray();
}
