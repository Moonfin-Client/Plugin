using System.Text.Json;
using System.Text.Json.Nodes;
using Emby.Plugins.Moonfin.Services;
using Moonfin.Themes;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// Version 2 of the theme format, as SCHEMA.md in the Themes repo defines it. Every validator has
/// to agree on it, so these cases match the catalog's validate-themes.mjs.
/// </summary>
public sealed class MoonfinThemeV2Tests : IDisposable
{
    private readonly string _themes = Path.Combine(Path.GetTempPath(), "moonfin-emby-theme-v2-" + Guid.NewGuid().ToString("N"));
    private readonly MoonfinThemeStore _store;

    public MoonfinThemeV2Tests()
    {
        _store = new MoonfinThemeStore(new MoonfinThemeValidator(), AdminDefaultsMergeTests.NoOpLogger.Create(), _themes);
    }

    public void Dispose()
    {
        if (Directory.Exists(_themes))
        {
            Directory.Delete(_themes, recursive: true);
        }
    }

    private static JsonObject FullVersion2()
    {
        var theme = ThemeFixture.Valid();
        theme["schemaVersion"] = 2;
        theme["author"] = new string('é', 80);
        theme["bodyFontFamily"] = "NeonPulseBody";
        theme["accentTitles"] = true;
        theme["edgeGlow"] = false;
        theme["outlinePanels"] = true;
        theme["navSurface"] = "glass";
        theme["colors"]!["accentSecondary"] = "#00E5FF";
        theme["card"] = new JsonObject { ["focusScale"] = 1.15, ["focusEffect"] = "glow" };
        theme["layout"] = new JsonObject
        {
            ["global"] = new JsonObject
            {
                ["detailScreenStyle"] = "quickLook",
                ["detailsScreenBlur"] = "25",
                ["browsingBlur"] = 0,
                ["detailsBackdropEnabled"] = false,
                ["someFutureKey"] = "x",
            },
            ["tv"] = new JsonObject { ["navbarPosition"] = "left", ["sidebarStyle"] = "mosaic" },
            ["watchOS"] = "an unknown scope is left alone",
        };
        return theme;
    }

    [Fact]
    public void Validate_AcceptsEveryVersion2Field()
    {
        var result = ThemeFixture.Validate(FullVersion2());

        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
    }

    public static TheoryData<string, string> Rejections => new()
    {
        { "author must be at most 80 characters.", """{"author": "😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀"}""" },
        { "author cannot contain script tags.", """{"author": "<script>"}""" },
        { "bodyFontFamily must be a string.", """{"bodyFontFamily": 1}""" },
        { "edgeGlow must be true or false.", """{"edgeGlow": "true"}""" },
        { "navSurface must be one of solid, translucent, transparent, glass.", """{"navSurface": "frosted"}""" },
        { "card must be an object.", """{"card": null}""" },
        { "card.focusScale must be between 1 and 1.15.", """{"card": {"focusScale": 1.2}}""" },
        { "card.focusEffect must be one of ring, glow.", """{"card": {"focusEffect": "pulse"}}""" },
        { "layout must be an object.", """{"layout": []}""" },
        { "layout.tv must be an object.", """{"layout": {"tv": "left"}}""" },
        { "layout.mobile.navbarPosition must be one of top, left, bottom.", """{"layout": {"mobile": {"navbarPosition": "right"}}}""" },
        { "layout.global.detailExpandedTabs must be true or false.", """{"layout": {"global": {"detailExpandedTabs": "true"}}}""" },
        { "layout.tv.detailsScreenBlur must be a whole number from 0 to 25.", """{"layout": {"tv": {"detailsScreenBlur": "26"}}}""" },
        { "layout.desktop.browsingBlur must be a whole number from 0 to 25.", """{"layout": {"desktop": {"browsingBlur": 2.5}}}""" },
        { "id conflicts with a protected built-in theme.", """{"id": "8bit_hero"}""" },
    };

    [Theory]
    [MemberData(nameof(Rejections))]
    public void Validate_RejectsABadVersion2Field(string error, string patch)
    {
        var result = ThemeFixture.ValidateWith(theme =>
        {
            foreach (var (key, value) in JsonNode.Parse(patch)!.AsObject())
            {
                theme[key] = value?.DeepClone();
            }
        });

        Assert.Contains(error, result.Errors);
    }

    [Fact]
    public void Validate_RejectsABadAccentSecondary()
    {
        Assert.Contains(
            ThemeFixture.ValidateWith(t => t["colors"]!["accentSecondary"] = "#0EF").Errors,
            e => e.StartsWith("colors.accentSecondary must be a valid", StringComparison.Ordinal));
    }

    [Fact]
    public void Warnings_FlagEveryLowContrastPair()
    {
        // The fixture paints every color the same, so every pair is 1:1.
        var result = ThemeFixture.Validate(ThemeFixture.Valid());

        Assert.True(result.IsValid);
        Assert.Equal(6, result.Warnings.Count);
        Assert.StartsWith("colors.onBackground on colors.background has a contrast of 1.00:1", result.Warnings[0]);
    }

    [Fact]
    public void Warnings_MeasureContrastTheWayTheCatalogDoes()
    {
        var white = new double[] { 1, 1, 1, 1 };
        var moonfinCyan = new[] { 0x00 / 255.0, 0xA4 / 255.0, 0xDC / 255.0, 1 };

        Assert.Equal("2.86", MoonfinThemeValidator.ContrastRatio(white, moonfinCyan).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Warnings_FlagALightBackgroundAndAnUnknownFont()
    {
        var result = ThemeFixture.ValidateWith(t =>
        {
            t["colors"]!["background"] = "#FFFFFF";
            t["fontFamily"] = string.Empty;
        });

        Assert.True(result.IsValid);
        Assert.Contains("Light backgrounds aren't supported yet. Parts of the apps would draw white text on them.", result.Warnings);
        Assert.Contains(result.Warnings, w => w.StartsWith("fontFamily should be one of Roboto", StringComparison.Ordinal));
    }

    [Fact]
    public void Warnings_AreLeftOutWhenThereAreErrors()
    {
        var result = ThemeFixture.ValidateWith(t => t["id"] = "Bad");

        Assert.False(result.IsValid);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"id":"a","navSurface":"glass"}""", """{"schemaVersion":1,"id":"a","navSurface":"glass","transparentNavbarSurface":true}""")]
    [InlineData("""{"id":"a","navSurface":"translucent"}""", """{"id":"a","navSurface":"translucent","schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":2,"navSurface":"transparent","transparentNavbarSurface":false}""", """{"schemaVersion":1,"navSurface":"transparent","transparentNavbarSurface":false}""")]
    public void ToVersion1_SetsTheVersionAndKeepsEveryKey(string stored, string expected)
    {
        Assert.Equal(expected, MoonfinThemeStore.ToVersion1(stored));
    }

    [Fact]
    public async Task Get_GivesVersion1CopiesUnlessAskedForVersion2()
    {
        var theme = FullVersion2();
        theme["id"] = "dusk";
        Assert.Empty((await _store.SaveThemeAsync(new ThemeUpload(theme.ToJsonString()), null)).Errors);

        var copy = (await _store.GetThemeAsync("dusk", asVersion1: true))!.Value;
        Assert.Equal(1, copy.GetProperty("schemaVersion").GetInt32());
        Assert.True(copy.GetProperty("transparentNavbarSurface").GetBoolean());
        Assert.True(copy.TryGetProperty("layout", out _));
        Assert.Equal(1, Assert.Single(await _store.ListThemesAsync(asVersion1: true)).GetProperty("schemaVersion").GetInt32());

        var stored = (await _store.GetThemeAsync("dusk"))!.Value;
        Assert.Equal(2, stored.GetProperty("schemaVersion").GetInt32());
        Assert.False(stored.TryGetProperty("transparentNavbarSurface", out _));
        Assert.Equal(2, Assert.Single(await _store.ListThemesAsync()).GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public async Task Save_ReturnsWarningsWithASuccessfulUpload()
    {
        var result = await _store.SaveThemeAsync(new ThemeUpload(ThemeFixture.Valid().ToJsonString()), null);

        Assert.NotNull(result.Entry);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task Save_RefusesAnOversizedThemeBeforeValidatingIt()
    {
        var result = await _store.SaveThemeAsync(
            new ThemeUpload($$"""{"id":"Bad Id","padding":"{{new string('x', ThemeUpload.MaxBytes)}}"}"""),
            null);

        Assert.Contains(result.Errors, e => e.Contains("exceeds max size", StringComparison.Ordinal));
    }
}

/// <summary>Skips when the pinned copy of the shared fixtures is missing.</summary>
public sealed class SharedFixturesFactAttribute : FactAttribute
{
    public SharedFixturesFactAttribute()
    {
        if (SharedThemeFixtureTests.Folder == null)
        {
            Skip = "Plugin/theme-fixtures/ is missing. Run Themes/scripts/sync-fixtures.sh to pin a copy of the shared fixtures.";
        }
    }
}

/// <summary>
/// The shared fixtures from the Themes repo, run through the upload path: good ones pass, bad ones
/// fail on the field their expect.json names, and warn ones pass with a warning.
/// </summary>
public sealed class SharedThemeFixtureTests : IDisposable
{
    private readonly string _themes = Path.Combine(Path.GetTempPath(), "moonfin-emby-theme-fixtures-" + Guid.NewGuid().ToString("N"));
    private readonly MoonfinThemeStore _store;

    public SharedThemeFixtureTests()
    {
        _store = new MoonfinThemeStore(new MoonfinThemeValidator(), AdminDefaultsMergeTests.NoOpLogger.Create(), _themes);
    }

    public static string? Folder { get; } = FindFolder();

    public void Dispose()
    {
        if (Directory.Exists(_themes))
        {
            Directory.Delete(_themes, recursive: true);
        }
    }

    private static string? FindFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "theme-fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string[] Files(string kind)
    {
        var files = Directory.GetFiles(Path.Combine(Folder!, kind), "*.theme.json").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(files);
        return files;
    }

    // An error is about a field when it starts with the field's path. The size limit applies to
    // the whole body, and the fixtures call that field size.
    private static bool About(string error, string field) =>
        field == "size"
            ? error.Contains("exceeds max size", StringComparison.Ordinal)
            : error == field || new[] { " ", ":", ".", "[" }.Any(c => error.StartsWith(field + c, StringComparison.Ordinal));

    private async Task<(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)> UploadAsync(string path)
    {
        ThemeUpload? payload;
        try
        {
            using var file = File.OpenRead(path);
            payload = await ThemeUpload.ReadAsync(file);
        }
        catch (JsonException)
        {
            return (new[] { "Invalid JSON body." }, Array.Empty<string>());
        }

        if (payload == null)
        {
            return (new[] { ThemeUpload.TooLargeError }, Array.Empty<string>());
        }

        var result = await _store.SaveThemeAsync(payload, null);
        return (result.Errors, result.Warnings);
    }

    [SharedFixturesFact]
    public async Task GoodFixturesPass()
    {
        var failures = new List<string>();
        foreach (var file in Files("good"))
        {
            var (errors, _) = await UploadAsync(file);
            if (errors.Count > 0)
            {
                failures.Add(Path.GetFileName(file) + ": " + string.Join(" | ", errors));
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [SharedFixturesFact]
    public async Task BadFixturesFailOnTheirField()
    {
        var failures = new List<string>();
        foreach (var file in Files("bad"))
        {
            var expectPath = file[..^".theme.json".Length] + ".expect.json";
            var field = File.Exists(expectPath)
                ? JsonDocument.Parse(File.ReadAllText(expectPath)).RootElement.GetProperty("field").GetString()
                : null;
            var (errors, _) = await UploadAsync(file);
            if (field == null || !errors.Any(e => About(e, field)))
            {
                failures.Add($"{Path.GetFileName(file)}: expected an error about {field ?? "(no expect.json)"}, got {string.Join(" | ", errors)}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [SharedFixturesFact]
    public async Task WarnFixturesPassWithAWarning()
    {
        var failures = new List<string>();
        foreach (var file in Files("warn"))
        {
            var (errors, warnings) = await UploadAsync(file);
            if (errors.Count > 0 || warnings.Count == 0)
            {
                failures.Add($"{Path.GetFileName(file)}: errors {string.Join(" | ", errors)}, {warnings.Count} warning(s)");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
