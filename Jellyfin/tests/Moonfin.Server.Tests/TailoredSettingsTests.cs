using System.Text.Json;
using Moonfin.Server.Models;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// Settings an admin tailors for one user: a value that differs from everyone's default, which
/// applying the defaults leaves alone and the user can still change.
/// </summary>
public sealed class TailoredSettingsTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _dataPath;
    private readonly MoonfinSettingsService _service;

    public TailoredSettingsTests()
    {
        _dataPath = Path.Combine(Path.GetTempPath(), "moonfin-tailored-" + Guid.NewGuid().ToString("N"));
        _service = new MoonfinSettingsService(new NoOpLogger<MoonfinSettingsService>(), _dataPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, recursive: true);
        }
    }

    private static PluginConfiguration Config() => new()
    {
        DefaultUserSettings = new MoonfinSettingsProfile { PosterSize = "large", ClockBehavior = "never" },
    };

    private MoonfinUserSettings Read(Guid userId) =>
        JsonSerializer.Deserialize<MoonfinUserSettings>(File.ReadAllText(Path.Combine(_dataPath, userId + ".json")), Json)!;

    private async Task<Guid> SeedAsync()
    {
        var id = Guid.NewGuid();
        foreach (var profile in new[] { "tv", "mobile" })
        {
            await _service.SaveProfileAsync(id, profile, new MoonfinSettingsProfile { PosterSize = "small", ClockBehavior = "always" }, "test-seed", notifySettingsChanged: false);
        }

        return id;
    }

    [Fact]
    public async Task OneDeviceOrEveryDeviceOfOneUser()
    {
        var gran = await SeedAsync();
        var other = await SeedAsync();

        var (_, written) = await _service.SetUserSettingsAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());
        Assert.Equal(["tv"], written);
        Assert.Equal("extraLarge", Read(gran).Tv!.PosterSize);
        Assert.Equal("small", Read(gran).Mobile!.PosterSize);
        Assert.Equal("small", Read(other).Tv!.PosterSize);

        (_, written) = await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { ClockBehavior = "inMenus" }, [], Config());
        Assert.Equal(["global", "mobile", "tv"], written.OrderBy(p => p));
        Assert.All(new[] { Read(gran).Global, Read(gran).Tv, Read(gran).Mobile }, p => Assert.Equal("inMenus", p!.ClockBehavior));

        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile(), ["clockBehavior"], Config());
        Assert.Null(Read(gran).Mobile!.ClockBehavior);
        Assert.Null(Read(gran).TailoredSettings?.GetValueOrDefault("mobile"));
    }

    [Fact]
    public async Task ResetKeepsTailoredByTheMergeRules()
    {
        var config = new PluginConfiguration
        {
            DefaultUserSettings = new MoonfinSettingsProfile { PosterSize = "large" },
            DefaultDeviceSettings = new MoonfinDeviceDefaults { Desktop = new MoonfinSettingsProfile { PosterSize = "medium" } },
        };
        var gran = await SeedAsync();
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], config);

        await _service.ResetUsersToDefaultsAsync(config, ["global", "desktop"], [gran], deleteOrphans: false);

        // The desktop default mustn't cover what's tailored for all devices.
        Assert.Equal("extraLarge", Read(gran).Global!.PosterSize);
        Assert.Null(Read(gran).Desktop?.PosterSize);
    }

    [Fact]
    public async Task ReviewCases()
    {
        var gran = await SeedAsync();

        // Tailored for all devices holds on a device profile that appears later.
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());
        await _service.SaveProfileAsync(gran, "desktop", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, "app", notifySettingsChanged: false);
        await _service.MergeDefaultsAsync(Config(), ["global"], null, [gran]);
        Assert.Equal("extraLarge", Read(gran).Desktop!.PosterSize);

        // A deleted profile takes its marks with it.
        await _service.DeleteProfileAsync(gran, "tv");
        Assert.False(Read(gran).TailoredSettings!.ContainsKey("tv"));

        // Not set matches keys whatever their case.
        await _service.SetUserSettingsAsync(gran, "mobile", new MoonfinSettingsProfile(), ["PosterSize"], Config());
        Assert.Null(Read(gran).Mobile!.PosterSize);
        Assert.False(Read(gran).TailoredSettings!.ContainsKey("mobile"));
    }

    [Fact]
    public async Task MarksFollowTheValues()
    {
        var gran = await SeedAsync();
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { ClockBehavior = "inMenus" }, [], Config());

        // The app saves its whole file without the mobile profile: its marks go with it.
        await _service.SaveUserSettingsAsync(gran, new MoonfinUserSettings
        {
            Tv = new MoonfinSettingsProfile { ClockBehavior = "inMenus" },
        }, "app", "replace");
        Assert.Equal(["tv"], Read(gran).TailoredSettings!.Keys);

        await _service.SaveProfileAsync(gran, "mobile", new MoonfinSettingsProfile { ClockBehavior = "always" }, "app", notifySettingsChanged: false);
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile(), ["clockBehavior"], Config());
        Assert.Null(Read(gran).TailoredSettings);
    }

    [Fact]
    public async Task ApplyingDefaultsKeepsTailoredSettings()
    {
        var gran = await SeedAsync();
        await _service.SetUserSettingsAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());
        // Matching everyone's default isn't tailored.
        await _service.SetUserSettingsAsync(gran, "mobile", new MoonfinSettingsProfile { PosterSize = "large" }, [], Config());
        Assert.Equal(["posterSize"], Read(gran).TailoredSettings!["tv"]);
        Assert.False(Read(gran).TailoredSettings!.ContainsKey("mobile"));

        // The app saving its whole file can neither drop nor set the marks.
        await _service.SaveUserSettingsAsync(gran, new MoonfinUserSettings
        {
            Tv = new MoonfinSettingsProfile { PosterSize = "extraLarge" },
            TailoredSettings = new() { ["mobile"] = ["clockBehavior"] },
        }, "app", "replace");
        Assert.Equal(["tv"], Read(gran).TailoredSettings!.Keys);
        await _service.SaveProfileAsync(gran, "mobile", new MoonfinSettingsProfile { PosterSize = "small" }, "app", notifySettingsChanged: false);

        var kept = new TailoredKeptCounter();
        await _service.MergeDefaultsAsync(Config(), ["global"], null, [gran], kept);
        Assert.Equal(1, kept.Count);
        Assert.Equal("extraLarge", Read(gran).Tv!.PosterSize);
        Assert.Equal("never", Read(gran).Tv!.ClockBehavior);
        Assert.Equal("large", Read(gran).Mobile!.PosterSize);

        kept = new TailoredKeptCounter();
        await _service.ResetUsersToDefaultsAsync(Config(), ["global"], [gran], deleteOrphans: false, tailoredKept: kept);
        Assert.Equal(1, kept.Count);
        Assert.Equal("extraLarge", Read(gran).Tv!.PosterSize);
        Assert.NotNull(Read(gran).TailoredSettings);

        await _service.ResetUsersToDefaultsAsync(Config(), ["global"], [gran], deleteOrphans: false, resetTailored: true);
        Assert.Null(Read(gran).Tv);
        Assert.Null(Read(gran).TailoredSettings);
    }

    [Fact]
    public async Task AdminLayoutEditUpdatesTheOtherDevicesCustomRows()
    {
        static MoonfinHomeSectionConfig Row(string text, bool enabled, int order) => new()
        {
            Kind = "pluginDynamic", Type = "none", Enabled = enabled, Order = order,
            PluginSource = "custom", PluginSection = "row-1", PluginDisplayText = text,
        };
        var gran = Guid.NewGuid();
        await _service.SaveProfileAsync(gran, "tv", new MoonfinSettingsProfile { HomeSections = [Row("Old", true, 0)] }, "app", notifySettingsChanged: false);
        await _service.SaveProfileAsync(gran, "mobile", new MoonfinSettingsProfile { HomeSections = [Row("Old", false, 3)] }, "app", notifySettingsChanged: false);

        await _service.SetUserSettingsAsync(gran, "tv", new MoonfinSettingsProfile { HomeSections = [Row("New", true, 0)] }, [], Config());

        var mobile = Assert.Single(Read(gran).Mobile!.HomeSections!);
        Assert.Equal("New", mobile.PluginDisplayText);
        // On/off and position stay the device's own.
        Assert.False(mobile.Enabled);
        Assert.Equal(3, mobile.Order);
    }

    [Fact]
    public async Task AppChangeEndsTheTailoring()
    {
        var gran = await SeedAsync();
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());

        // Unchanged values in the app's push don't count.
        await _service.SaveProfileAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, "moonfin-flutter", notifySettingsChanged: false);
        Assert.NotNull(Read(gran).TailoredSettings);

        // The app, syncing to Global, picks another size: it reaches every device and the mark goes.
        await _service.SaveProfileAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "medium" }, "moonfin-flutter", notifySettingsChanged: false);
        var settings = Read(gran);
        Assert.Equal("medium", settings.Global!.PosterSize);
        Assert.Null(settings.Tv!.PosterSize);
        Assert.Null(settings.Mobile!.PosterSize);
        Assert.Null(settings.TailoredSettings);

        // A change on one device ends the tailoring there.
        await _service.SetUserSettingsAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());
        await _service.SaveProfileAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "small" }, "moonfin-flutter", notifySettingsChanged: false);
        Assert.Equal("small", Read(gran).Tv!.PosterSize);
        Assert.Null(Read(gran).TailoredSettings);

        // Tailored for all devices, changed on TV: TV and the all-devices mark are the user's again,
        // mobile keeps its own mark.
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());
        await _service.SaveProfileAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "medium" }, "moonfin-flutter", notifySettingsChanged: false);
        Assert.Equal(["mobile"], Read(gran).TailoredSettings!.Keys);

        // A value tailored for TV alone survives the user's Global change.
        await _service.SetUserSettingsAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "extraLarge" }, [], Config());
        await _service.SetUserSettingsAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "small" }, [], Config());
        await _service.SaveProfileAsync(gran, "global", new MoonfinSettingsProfile { PosterSize = "medium" }, "moonfin-flutter", notifySettingsChanged: false);
        var after = Read(gran);
        Assert.Equal("small", after.Tv!.PosterSize);
        Assert.Null(after.Mobile!.PosterSize);
        Assert.Equal(["tv"], after.TailoredSettings!.Keys);
    }

    [Fact]
    public async Task CopySettingsEndsTheTailoring()
    {
        var gran = await SeedAsync();
        var source = await SeedAsync();
        await _service.SetUserSettingsAsync(gran, "tv", new MoonfinSettingsProfile { PosterSize = "extraLarge", ClockBehavior = "inMenus" }, [], Config());

        // A copied value is the other user's, so Apply Defaults no longer leaves it alone.
        await _service.CopySettingsAsync(source, [gran], ["tv"], ["posterSize"], replace: false);
        var settings = Read(gran);
        Assert.Equal("small", settings.Tv!.PosterSize);
        Assert.Equal(["clockBehavior"], settings.TailoredSettings!["tv"]);
    }
}
