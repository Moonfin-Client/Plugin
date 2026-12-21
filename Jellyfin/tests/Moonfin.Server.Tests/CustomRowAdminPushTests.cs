using System.Text.Json;
using Moonfin.Server.Models;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// An admin layout never holds a user's own custom rows, so Apply Defaults and a merge copy must
/// not read the missing row as the user deleting it, which removed it from every device.
/// </summary>
public sealed class CustomRowAdminPushTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _dataPath;
    private readonly MoonfinSettingsService _service;

    public CustomRowAdminPushTests()
    {
        _dataPath = Path.Combine(Path.GetTempPath(), "moonfin-custom-row-tests-" + Guid.NewGuid().ToString("N"));
        _service = new MoonfinSettingsService(new NoOpLogger<MoonfinSettingsService>(), _dataPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, recursive: true);
        }
    }

    private static MoonfinHomeSectionConfig Builtin(string type, int order) => new()
    {
        Kind = "builtin", Type = type, Enabled = true, Order = order,
    };

    private static MoonfinHomeSectionConfig Custom(bool enabled, int order) => new()
    {
        Kind = "pluginDynamic", Type = "none", Enabled = enabled, Order = order,
        PluginSource = "custom", PluginSection = "row-1", PluginDisplayText = "Mine",
    };

    private static MoonfinSettingsProfile AdminLayout() => new()
    {
        HomeSections = [Builtin("nextup", 0), Builtin("resume", 1), Builtin("latestmedia", 2)],
    };

    private MoonfinUserSettings Read(Guid userId) =>
        JsonSerializer.Deserialize<MoonfinUserSettings>(File.ReadAllText(Path.Combine(_dataPath, userId + ".json")), Json)!;

    private async Task<Guid> SeedAsync()
    {
        var gran = Guid.NewGuid();
        await _service.SaveProfileAsync(gran, "tv", new MoonfinSettingsProfile
        {
            HomeSections = [Builtin("resume", 0), Custom(true, 1), Builtin("latestmedia", 2)],
        }, "app", notifySettingsChanged: false);
        await _service.SaveProfileAsync(gran, "mobile", new MoonfinSettingsProfile
        {
            HomeSections = [Builtin("resume", 0), Builtin("latestmedia", 1), Custom(false, 2)],
        }, "app", notifySettingsChanged: false);
        return gran;
    }

    private static bool Has(MoonfinSettingsProfile? profile) =>
        profile?.HomeSections?.Any(s => s.PluginSection == "row-1") == true;

    [Fact]
    public async Task ApplyDefaultsKeepsACustomRowOnEveryDevice()
    {
        var gran = await SeedAsync();

        await _service.MergeDefaultsAsync(new PluginConfiguration { DefaultUserSettings = AdminLayout() }, ["global"], null, [gran]);

        var settings = Read(gran);
        Assert.True(Has(settings.Tv));
        Assert.True(Has(settings.Mobile));
    }

    [Fact]
    public async Task ApplyDefaultsLeavesATailoredLayoutsCustomRowAlone()
    {
        var gran = await SeedAsync();
        await _service.SetUserSettingsAsync(gran, "mobile", new MoonfinSettingsProfile
        {
            HomeSections = [Custom(true, 0), Builtin("resume", 1)],
        }, [], new PluginConfiguration());

        await _service.MergeDefaultsAsync(new PluginConfiguration { DefaultUserSettings = AdminLayout() }, ["global"], null, [gran]);

        var mobile = Read(gran).Mobile!.HomeSections!;
        Assert.Equal(["row-1", "resume"], mobile.OrderBy(s => s.Order).Select(s => s.PluginSection ?? s.Type));
        Assert.True(mobile[0].Enabled);
    }

    [Fact]
    public async Task MergeCopyKeepsTheTargetsCustomRow()
    {
        var gran = await SeedAsync();
        var source = Guid.NewGuid();
        await _service.SaveProfileAsync(source, "tv", AdminLayout(), "app", notifySettingsChanged: false);

        await _service.CopySettingsAsync(source, [gran], ["tv"], null, replace: false);

        var settings = Read(gran);
        Assert.True(Has(settings.Tv));
        Assert.True(Has(settings.Mobile));
    }

    [Fact]
    public async Task ReplaceCopyStillDeletesARowTheSourceLacks()
    {
        var gran = await SeedAsync();
        var source = Guid.NewGuid();
        await _service.SaveProfileAsync(source, "tv", AdminLayout(), "app", notifySettingsChanged: false);

        await _service.CopySettingsAsync(source, [gran], ["tv"], null, replace: true);

        // An exact copy is a deliberate layout, so the row goes from the other devices too.
        var settings = Read(gran);
        Assert.False(Has(settings.Tv));
        Assert.False(Has(settings.Mobile));
    }
}
