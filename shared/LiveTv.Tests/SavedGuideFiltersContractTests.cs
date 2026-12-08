using Moonfin.LiveTv;
using Xunit;
#if MOONFIN_EMBY_TESTS
using SettingsReadError = MediaBrowser.Common.Extensions.ServiceUnavailableException;
using Emby.Plugins.Moonfin.Models;
using Emby.Plugins.Moonfin.Services;
namespace Emby.Plugins.Moonfin.Tests;
#else
using SettingsReadError = Moonfin.Server.Services.UnreadableSettingsException;
using Moonfin.Server.Models;
using Moonfin.Server.Services;
namespace Moonfin.Server.Tests;
#endif

// One contract, compiled against Jellyfin and Emby's independent settings services.
public sealed class SavedGuideFiltersContractTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("guide-pins-").FullName;
    private readonly MoonfinSettingsService _service;
    private readonly Guid _user = Guid.NewGuid();
    private string SettingsFile => Path.Combine(_path, _user + ".json");

    public SavedGuideFiltersContractTests()
    {
#if MOONFIN_EMBY_TESTS
        _service = new MoonfinSettingsService(AdminDefaultsMergeTests.NoOpLogger.Create(), _path);
#else
        _service = new MoonfinSettingsService(new NoOpLogger<MoonfinSettingsService>(), _path);
#endif
    }

    public void Dispose() => Directory.Delete(_path, true);
    private void Store(MoonfinUserSettings settings) =>
        File.WriteAllText(SettingsFile, System.Text.Json.JsonSerializer.Serialize(settings));
    private Task<MoonfinUserSettings?> Read() => _service.GetUserSettingsAsync(_user);
    private Task<List<string>?> Edit(string profile, string action, string? pin = null, params string[] filters) =>
        _service.SaveProfileAsync(_user, profile, new MoonfinSettingsProfile(), notifySettingsChanged: false,
            savedFilterChange: new LiveTvSavedFilterChange { Action = action, Filter = pin,
                Filters = action == "initializeIfAbsent" ? new List<string>(filters) : null });
    private static PluginConfiguration Defaults(params string[] pins) => new() {
        DefaultUserSettings = new MoonfinSettingsProfile { LiveTvSavedFilters = new List<string>(pins) } };

    private static LiveTvSavedFilterChange Change(string action, string pin) => new() { Action = action, Filter = pin };
    private List<string>? Pins(MoonfinUserSettings user, PluginConfiguration config) =>
        _service.ResolveProfile(user, "tv", config).LiveTvSavedFilters;
    private async Task<List<string>?> StoredPins() => (await Read())!.Global!.LiveTvSavedFilters;

    [Fact]
    public void AdminConfigurationXmlPreservesAbsentEmptyAndPopulatedPinLists()
    {
        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(PluginConfiguration));
        foreach (var pins in new List<string>?[] { null, [], ["group:Café"] })
        {
            var config = new PluginConfiguration { DefaultUserSettings = new MoonfinSettingsProfile
                { ClockBehavior = "always", LiveTvSavedFilters = pins } };
            using var xml = new StringWriter();
            serializer.Serialize(xml, config);
            Assert.DoesNotContain("LiveTvSavedFiltersXml", xml.ToString());
            using var input = new StringReader(xml.ToString());
            var restored = Assert.IsType<PluginConfiguration>(serializer.Deserialize(input));
            Assert.Equal(pins, restored.DefaultUserSettings!.LiveTvSavedFilters);
            var defaults = MoonfinSettingsService.AdminDefaultsFor("tv", restored)!;
            Assert.Equal(pins, defaults.LiveTvSavedFilters);
            var resolved = _service.ResolveProfile(new MoonfinUserSettings(), "tv", restored);
            Assert.Equal(pins, resolved.LiveTvSavedFilters);
            Assert.DoesNotContain("LiveTvSavedFiltersXml", System.Text.Json.JsonSerializer.Serialize(defaults));
        }
    }

    [Fact]
    public async Task UnreadablePinSettingsLeaveBothCopiesIntact()
    {
        await Edit("tv", "add", "group:Sports");
        var good = File.ReadAllText(SettingsFile);
        var backup = AtomicFile.BackupPath(SettingsFile);
        File.WriteAllText(SettingsFile, "{primary");
        File.WriteAllText(backup, "{backup");

        await Assert.ThrowsAsync<SettingsReadError>(() => _service.GetProfileForPullAsync(_user, "tv", true));
        await Assert.ThrowsAsync<SettingsReadError>(() => Edit("tv", "add", "group:News"));
        Assert.Equal("{primary", File.ReadAllText(SettingsFile));
        Assert.Equal("{backup", File.ReadAllText(backup));

        File.WriteAllText(SettingsFile, good);
        await Edit("tv", "add", "group:News");
        Assert.Equal(["group:Sports", "group:News"], await StoredPins());
    }

    [Fact]
    public async Task PinLimitCountsPersonalPinsAndExclusionsAndRejectsTheWholeSave()
    {
        var pins = Enumerable.Range(0, 1000).Select(i => $"group:{i}").ToArray();
        GuidePinRules.ValidateAdminPins([.. pins]);
        Assert.Throws<ArgumentException>(() => GuidePinRules.ValidateAdminPins([.. pins, "group:extra"]));
        await Edit("tv", "initializeIfAbsent", null, pins);
        await Assert.ThrowsAsync<GuidePinLimitException>(() => _service.SaveProfileAsync(_user, "mobile",
            new MoonfinSettingsProfile { LiveTvCategoryDisplay = "groups" }, savedFilterChange:
            Change("add", "group:extra")));
        var stored = (await Read())!;
        Assert.Null(stored.Mobile?.LiveTvCategoryDisplay);
        Assert.Equal(pins, stored.Global!.LiveTvSavedFilters);
        var exclude = Change("remove", "group:managed");
        Assert.Throws<GuidePinLimitException>(() => GuidePinSettings.ApplyChange(stored, exclude, ["group:managed"]));
        Assert.Empty(stored.LiveTvSavedFilterExclusions!);
        await Edit("tv", "remove", pins[0]);
        await Edit("tv", "add", "group:extra");
        Assert.Equal(1000, (await StoredPins())!.Count);
    }

    [Fact]
    public async Task AdminDefaultsAndStaleDeviceSavesRespectPersonalPinEdits()
    {
        var config = Defaults("group:Sports", "group:News");
        Store(new MoonfinUserSettings
        {
            Global = new() { LiveTvSavedFilters = ["group:Local"] },
            LiveTvSavedFilterExclusions = ["group:Sports"],
        });

        await _service.SaveProfileAsync(_user, "mobile", new() { LiveTvSavedFilters = [] });
        Assert.Equal(["group:News", "group:Local"], Pins((await Read())!, config));
        await _service.MergeDefaultsAsync(config, ["global"], ["liveTvSavedFilters"], [_user]);
        Assert.Equal(["group:Sports", "group:News", "group:Local"], Pins((await Read())!, config));
        await _service.ResetUsersToDefaultsAsync(config, ["global"], [_user], deleteOrphans: false);
        Assert.Empty((await StoredPins())!);
        Assert.Equal(["group:Sports", "group:News"], Pins((await Read())!, config));
    }

    [Fact]
    public async Task GuidePinEditsRespectTailoredSettings()
    {
        var config = Defaults("group:Sports");
        config.DefaultUserSettings!.ClockBehavior = "always";
        Store(new MoonfinUserSettings
        {
            Global = new() { ClockBehavior = "never" },
            LiveTvSavedFilterExclusions = ["group:Sports"],
            TailoredSettings = new() { ["global"] = ["clockBehavior"] },
        });

        await Edit("tv", "add", "group:Local");
        await _service.MergeDefaultsAsync(config, ["global"], ["clockBehavior", "liveTvSavedFilters"], [_user]);
        var stored = (await Read())!;
        Assert.Equal("never", stored.Global!.ClockBehavior);
        Assert.Equal(["clockBehavior"], stored.TailoredSettings!["global"]);
        Assert.Equal(["group:Sports", "group:Local"], Pins(stored, config));

        await _service.SaveProfileAsync(_user, "global", new() { ClockBehavior = "inMenus" },
            notifySettingsChanged: false, savedFilterChange: Change("remove", "group:Local"));
        stored = (await Read())!;
        Assert.Equal("inMenus", stored.Global!.ClockBehavior);
        Assert.Null(stored.TailoredSettings);
        Assert.Equal(["group:Sports"], Pins(stored, config));
    }

    [Fact]
    public async Task AdminCopyAndProfileDeletionPreserveSavedPins()
    {
        var to = Guid.NewGuid();
        await Edit("tv", "add", "group:News");
        await _service.SaveProfileAsync(to, "tv", new() { ClockBehavior = "never" }, savedFilterChange: Change("add", "group:Old"));

        Assert.Equal(1, await _service.CopySettingsAsync(_user, [to], ["global"], ["liveTvSavedFilters"], replace: false));
        Assert.Equal("never", (await _service.GetUserSettingsAsync(to))!.Tv!.ClockBehavior);

        await _service.DeleteProfileAsync(to, "tv");
        var settings = (await _service.GetUserSettingsAsync(to))!;
        Assert.Null(settings.Tv);
        Assert.Equal(["group:News"], settings.Global!.LiveTvSavedFilters);
    }
}
