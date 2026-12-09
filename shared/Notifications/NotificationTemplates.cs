using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Moonfin.Notifications;

/// <summary>
/// The kinds of notification the plugin sends. Clients use them to pick a channel and icon,
/// and the event keeps its old "seerrNotification" type so older clients still show it.
/// </summary>
public static class NotificationCategories
{
    public const string Request = "request";
    public const string RequestApproved = "requestApproved";
    public const string RequestDeclined = "requestDeclined";
    public const string RequestAvailable = "requestAvailable";
    public const string RequestFailed = "requestFailed";
    public const string RequestAutoApproved = "requestAutoApproved";
    public const string IssueCreated = "issueCreated";
    public const string IssueComment = "issueComment";
    public const string IssueResolved = "issueResolved";
    public const string IssueReopened = "issueReopened";
    public const string NewMedia = "newMedia";
    public const string NewMediaSummary = "newMediaSummary";
    public const string Calendar = "calendar";
    public const string StuckDownload = "stuckDownload";
    public const string Message = "message";
    public const string WatchParty = "watchParty";
    public const string Recording = "recording";
    public const string RecordingFailed = "recordingFailed";
    public const string Test = "test";
    public const string QuietSummary = "quietSummary";
    public const string KidsAsk = "kidsAsk";

    // The app creates these channels. "seerr_notifications" is the manifest default, so an older
    // app that lacks a channel still shows the push there.
    public const string DefaultChannel = "seerr_notifications";

    /// <summary>The Android notification channel a category is posted to.</summary>
    public static string ChannelFor(string? category) => category switch
    {
        Request or RequestFailed or RequestAutoApproved or KidsAsk => "moonfin_requests",
        RequestApproved or RequestDeclined or RequestAvailable or StuckDownload => "moonfin_request_updates",
        IssueCreated or IssueComment or IssueResolved or IssueReopened => "moonfin_issues",
        NewMedia or NewMediaSummary => "moonfin_new_media",
        Calendar => "moonfin_reminders",
        Message => "moonfin_messages",
        WatchParty => "moonfin_watch_party",
        Recording or RecordingFailed => "moonfin_recordings",
        _ => DefaultChannel
    };
}

/// <summary>The built-in title and body for one kind of notification, which admins can override.</summary>
public sealed class NotificationTemplateDefault
{
    public NotificationTemplateDefault(string key, string category, string label, string title, string body, params string[] placeholders)
    {
        Key = key;
        Category = category;
        Label = label;
        Title = title;
        Body = body;
        Placeholders = placeholders;
    }

    public string Key { get; }

    public string Category { get; }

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
        new NotificationTemplateDefault("request", NotificationCategories.Request, "New request",
            "New request", "{requester} requested {subject}",
            Seerr("requester")),
        new NotificationTemplateDefault("requestAutoApproved", NotificationCategories.RequestAutoApproved, "Request approved automatically",
            "Request auto-approved", "{requester} requested {subject}",
            Seerr("requester")),
        new NotificationTemplateDefault("requestApproved", NotificationCategories.RequestApproved, "Request approved",
            "Request approved", "{subject} was approved",
            Seerr("requester")),
        new NotificationTemplateDefault("requestDeclined", NotificationCategories.RequestDeclined, "Request declined",
            "Request declined", "{subject} was declined",
            Seerr("requester")),
        new NotificationTemplateDefault("requestAvailable", NotificationCategories.RequestAvailable, "Now available",
            "Now available", "[[{season_label} of ]]{subject} is now available",
            Seerr("requester", "season", "season_label")),
        new NotificationTemplateDefault("requestFailed", NotificationCategories.RequestFailed, "Request failed",
            "Request failed", "{subject} couldn't be sent to Radarr or Sonarr",
            Seerr("requester")),
        new NotificationTemplateDefault("issueCreated", NotificationCategories.IssueCreated, "New issue",
            "New issue", "{reporter} reported an issue with {subject}",
            Seerr("reporter", "issue_type")),
        new NotificationTemplateDefault("issueComment", NotificationCategories.IssueComment, "Issue comment",
            "Issue comment", "{commenter} commented on {subject}[[: {comment}]]",
            Seerr("reporter", "commenter", "comment", "issue_type")),
        new NotificationTemplateDefault("issueResolved", NotificationCategories.IssueResolved, "Issue resolved",
            "Issue resolved", "The issue with {subject} was resolved",
            Seerr("reporter", "issue_type")),
        new NotificationTemplateDefault("issueReopened", NotificationCategories.IssueReopened, "Issue reopened",
            "Issue reopened", "The issue with {subject} was reopened",
            Seerr("reporter", "issue_type")),
        new NotificationTemplateDefault("newMovie", NotificationCategories.NewMedia, "New movie",
            "New in library", "{title}[[ ({year})]] was added",
            "title", "year"),
        new NotificationTemplateDefault("newEpisodes", NotificationCategories.NewMedia, "New episodes",
            "New in library", "{series}: {episodes}",
            "series", "episodes", "count"),
        new NotificationTemplateDefault("newMediaSummary", NotificationCategories.NewMediaSummary, "Many new items",
            "New in library", "{count} new items were added to the library",
            "count"),
        new NotificationTemplateDefault("recording", NotificationCategories.Recording, "Recording finished",
            "Recording finished", "{title}[[ on {channel}]] finished recording",
            "title", "channel"),
        new NotificationTemplateDefault("recordingFailed", NotificationCategories.RecordingFailed, "Recording incomplete",
            "Recording incomplete", "{title}[[ on {channel}]] didn't record completely",
            "title", "channel"),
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

    /// <summary>"Season 2", "Seasons 1, 2", or null, from Seerr's "Requested Seasons" text.</summary>
    public static string? SeasonLabel(string? seasons)
    {
        if (string.IsNullOrWhiteSpace(seasons))
        {
            return null;
        }

        var parts = seasons!.Split(',')
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
        if (parts.Count == 0)
        {
            return null;
        }

        return parts.Count == 1 ? $"Season {parts[0]}" : $"Seasons {string.Join(", ", parts)}";
    }

    private static string[] Seerr(params string[] extra) => SeerrValues.Concat(extra).ToArray();
}
