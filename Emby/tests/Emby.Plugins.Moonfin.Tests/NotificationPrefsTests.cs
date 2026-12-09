using System.Text.Json;
using Emby.Plugins.Moonfin.Services;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

public sealed class NotificationPrefsTests
{
    private static NotificationPrefs OldFile(bool requests, bool library, bool issues, bool newMedia) =>
        JsonSerializer.Deserialize<NotificationPrefs>(
            $"{{\"notifyOnNewRequests\":{Lower(requests)},\"notifyOnLibraryAdded\":{Lower(library)},\"notifyOnIssues\":{Lower(issues)},\"notifyOnNewMedia\":{Lower(newMedia)},\"devices\":[]}}")!;

    private static string Lower(bool value) => value ? "true" : "false";

    [Fact]
    public void OldFile_ThatMatchesTheOldDefaults_FollowsAdminDefaults()
    {
        var prefs = OldFile(true, true, true, false);
        prefs.ForgetDefaultsFromOldFiles();

        var config = new PluginConfiguration { DefaultNotifyOnNewMedia = true, DefaultNotifyOnIssues = false };
        var effective = EffectiveNotificationPrefs.Resolve(prefs, config);

        Assert.True(effective.NotifyOnNewMedia);
        Assert.False(effective.NotifyOnIssues);
        Assert.True(effective.NotifyOnNewRequests);
    }

    [Fact]
    public void OldFile_ChoicesThatDifferFromTheOldDefaults_AreKept()
    {
        var prefs = OldFile(false, true, true, true);
        prefs.ForgetDefaultsFromOldFiles();

        var config = new PluginConfiguration { DefaultNotifyOnNewRequests = true, DefaultNotifyOnNewMedia = false };
        var effective = EffectiveNotificationPrefs.Resolve(prefs, config);

        Assert.False(effective.NotifyOnNewRequests);
        Assert.True(effective.NotifyOnNewMedia);
    }

    [Fact]
    public void NoFile_UsesTheBuiltInDefaults()
    {
        var effective = EffectiveNotificationPrefs.Resolve(new NotificationPrefs(), new PluginConfiguration());

        Assert.True(effective.NotifyOnNewRequests);
        Assert.True(effective.NotifyOnLibraryAdded);
        Assert.True(effective.NotifyOnIssues);
        Assert.True(effective.NotifyOnRecordings);
        Assert.False(effective.NotifyOnNewMedia);
        Assert.Equal("all", effective.NewMediaScope);
        Assert.False(effective.QuietHoursEnabled);
    }

    [Fact]
    public void Update_ChangesOnlyWhatItCarries()
    {
        var prefs = new NotificationPrefs { Schema = NotificationPrefs.CurrentSchema, NotifyOnIssues = false };
        new NotificationPrefsUpdate { NotifyOnNewMedia = true, NewMediaScope = "watching" }.ApplyTo(prefs);

        Assert.True(prefs.NotifyOnNewMedia);
        Assert.Equal("watching", prefs.NewMediaScope);
        Assert.False(prefs.NotifyOnIssues);
        Assert.Null(prefs.NotifyOnNewRequests);
    }

    [Fact]
    public void SavedFile_IsNotMigratedTwice()
    {
        var prefs = new NotificationPrefs();
        new NotificationPrefsUpdate { NotifyOnNewRequests = true }.ApplyTo(prefs);
        var reloaded = JsonSerializer.Deserialize<NotificationPrefs>(JsonSerializer.Serialize(prefs))!;
        reloaded.ForgetDefaultsFromOldFiles();

        Assert.True(reloaded.NotifyOnNewRequests);
    }

    [Theory]
    [InlineData("{\"newMediaScope\":\"everything\"}")]
    [InlineData("{\"quietHoursStart\":\"25:00\"}")]
    [InlineData("{\"newMediaLibraryIds\":[\"not-an-id\"]}")]
    [InlineData("{\"newMediaLibraryIds\":[\"-4\"]}")]
    [InlineData("{\"utcOffsetMinutes\":2000}")]
    public void Update_RejectsBadValues(string json)
    {
        var update = JsonSerializer.Deserialize<NotificationPrefsUpdate>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.NotNull(update.Validate());
    }

    [Fact]
    public void LibraryIds_TakeEmbyNumericIdsAndGuids()
    {
        var guid = Guid.NewGuid();
        var update = new NotificationPrefsUpdate { NewMediaLibraryIds = new List<string> { "12", guid.ToString("D"), "12" } };
        Assert.Null(update.Validate());

        var prefs = new NotificationPrefs();
        update.ApplyTo(prefs);

        Assert.Equal(new[] { "12", guid.ToString("N") }, prefs.NewMediaLibraryIds);
    }

    [Fact]
    public void LibraryFilter_EmptyMeansEveryLibrary()
    {
        var all = EffectiveNotificationPrefs.Resolve(new NotificationPrefs(), null);
        var onlyMovies = EffectiveNotificationPrefs.Resolve(
            new NotificationPrefs { NewMediaLibraryIds = new List<string> { "12" } }, null);

        Assert.True(all.WantsLibrary(new[] { "13" }));
        Assert.True(onlyMovies.WantsLibrary(new[] { "12", Guid.NewGuid().ToString("N") }));
        Assert.False(onlyMovies.WantsLibrary(new[] { "13", Guid.NewGuid().ToString("N") }));
        Assert.False(onlyMovies.WantsLibrary(Array.Empty<string>()));
    }

    [Fact]
    public void QuietHours_OnlyWhenTurnedOn()
    {
        var at = new DateTime(2026, 12, 8, 23, 0, 0, DateTimeKind.Utc);
        var off = EffectiveNotificationPrefs.Resolve(new NotificationPrefs(), null);
        var on = EffectiveNotificationPrefs.Resolve(new NotificationPrefs { QuietHoursEnabled = true }, null);

        Assert.False(off.IsQuietAt(at));
        Assert.True(on.IsQuietAt(at));
        Assert.False(on.IsQuietAt(at.AddHours(9)));
    }

    [Fact]
    public void AdminDefaults_SurviveTheConfigXmlRoundTrip()
    {
        var config = new PluginConfiguration
        {
            DefaultNotifyOnNewMedia = true,
            DefaultNotifyOnIssues = false,
            DefaultNewMediaScope = "watching",
            NotificationTemplates = { new NotificationTemplateOverride { Key = "request", Title = "Hi {requester}" } }
        };

        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
        using var writer = new StringWriter();
        serializer.Serialize(writer, config);
        using var reader = new StringReader(writer.ToString());
        var back = (PluginConfiguration)serializer.Deserialize(reader)!;

        Assert.True(back.DefaultNotifyOnNewMedia);
        Assert.False(back.DefaultNotifyOnIssues);
        Assert.Null(back.DefaultNotifyOnNewRequests);
        Assert.Equal("watching", back.DefaultNewMediaScope);
        Assert.Equal("Hi {requester}", Assert.Single(back.NotificationTemplates).Title);
        Assert.Null(back.NotificationTemplates[0].Body);
    }
}
