using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Emby.Plugins.Moonfin.Services;
using Moonfin.Themes;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// The route id reaches a file path, so anything that isn't a plain theme id must stop before it
/// touches the disk. Next to the themes folder sits the settings data, which holds users' API keys.
/// </summary>
public sealed class MoonfinThemeStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "moonfin-emby-theme-store-" + Guid.NewGuid().ToString("N"));
    private readonly string _themes;
    private readonly string _secret;
    private readonly MoonfinThemeStore _store;

    public MoonfinThemeStoreTests()
    {
        _themes = Path.Combine(_root, "themes");
        _store = new MoonfinThemeStore(new MoonfinThemeValidator(), AdminDefaultsMergeTests.NoOpLogger.Create(), _themes);

        _secret = Path.Combine(_root, "secret.json");
        File.WriteAllText(_secret, "{\"seerrApiKey\":\"do-not-leak\"}");
        WriteTheme("dusk");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void WriteTheme(string id)
    {
        var theme = ThemeFixture.Valid();
        theme["id"] = id;
        File.WriteAllText(Path.Combine(_themes, id + ".json"), theme.ToJsonString());
    }

    public static TheoryData<string> EscapingIds => new()
    {
        "..\\secret",
        "../secret",
        "..\\..\\secret",
        "..%5Csecret",
        Uri.UnescapeDataString("%5C..%5Csecret"),
        "C:\\secret",
        "c:secret",
        "C:/secret",
        "\\\\server\\share\\secret",
        "/etc/passwd",
        ".",
        "..",
        "...",
        "./dusk",
        "dusk.json",
        "dusk\0",
        "",
        "   ",
    };

    [Theory]
    [MemberData(nameof(EscapingIds))]
    public async Task Get_RefusesAnIdThatIsNotAPlainThemeId(string id)
    {
        Assert.Null(await _store.GetThemeAsync(id));
    }

    [Theory]
    [MemberData(nameof(EscapingIds))]
    public async Task Delete_RefusesAnIdThatIsNotAPlainThemeId(string id)
    {
        Assert.False(await _store.DeleteThemeAsync(id));
        Assert.True(File.Exists(_secret));
        Assert.True(File.Exists(Path.Combine(_themes, "dusk.json")));
    }

    [Fact]
    public async Task Get_ServesAPlainIdWhateverItsCaseOrPadding()
    {
        var theme = await _store.GetThemeAsync(" DUSK ");

        Assert.NotNull(theme);
        Assert.Equal("dusk", theme.Value.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Delete_RemovesAPlainIdAndItsBackup()
    {
        var theme = ThemeFixture.Valid();
        theme["id"] = "dawn";
        var payload = new ThemeUpload(theme.ToJsonString());
        Assert.Empty((await _store.SaveThemeAsync(payload, null)).Errors);
        Assert.Empty((await _store.SaveThemeAsync(payload, null)).Errors);
        Assert.True(File.Exists(Path.Combine(_themes, "dawn.json.bak")));

        Assert.True(await _store.DeleteThemeAsync("dawn"));

        Assert.False(File.Exists(Path.Combine(_themes, "dawn.json")));
        Assert.False(File.Exists(Path.Combine(_themes, "dawn.json.bak")));
    }

    [Fact]
    public async Task Save_WritesThroughTheAtomicHelperAndListsOneCopy()
    {
        var theme = ThemeFixture.Valid();
        theme["id"] = "dawn";
        var payload = new ThemeUpload(theme.ToJsonString());

        await _store.SaveThemeAsync(payload, null);
        await _store.SaveThemeAsync(payload, null);

        Assert.False(File.Exists(Path.Combine(_themes, "dawn.json.tmp")));
        Assert.Equal(2, (await _store.ListThemesAsync()).Count);
    }

    [Theory]
    [InlineData("moonfin")]
    [InlineData("neon_pulse")]
    [InlineData("glass")]
    [InlineData("8bit_hero")]
    public async Task Save_RefusesAReservedId(string id)
    {
        var theme = ThemeFixture.Valid();
        theme["id"] = id;

        var result = await _store.SaveThemeAsync(new ThemeUpload(theme.ToJsonString()), null);

        Assert.Null(result.Entry);
        Assert.NotEmpty(result.Errors);
        Assert.False(File.Exists(Path.Combine(_themes, id + ".json")));
    }

    [Theory]
    [InlineData("glass")]
    [InlineData("8bit_hero")]
    public async Task AnOldUploadUnderAReservedIdIsNeverServedButStaysDeletable(string id)
    {
        WriteTheme(id);

        Assert.Null(await _store.GetThemeAsync(id));
        Assert.DoesNotContain(await _store.ListThemesAsync(), t => t.GetProperty("id").GetString() == id);
        Assert.NotNull(await _store.GetStoredThemeTextAsync(id));

        Assert.True(await _store.DeleteThemeAsync(id));
        Assert.False(File.Exists(Path.Combine(_themes, id + ".json")));
    }

    [Fact]
    public async Task AFileWhoseIdIsNotItsNameIsNeitherListedNorServed()
    {
        var theme = ThemeFixture.Valid();
        theme["id"] = "moonfin";
        File.WriteAllText(Path.Combine(_themes, "foo.json"), theme.ToJsonString());

        var listed = await _store.ListThemesAsync();

        Assert.Equal(new[] { "dusk" }, listed.Select(t => t.GetProperty("id").GetString()));
        Assert.Null(await _store.GetThemeAsync("foo"));
        Assert.Null(await _store.GetStoredThemeTextAsync("foo"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    public async Task Save_KeepsTheUploadedTextForTheAdminDownload(string bom)
    {
        var theme = ThemeFixture.Valid();
        theme["id"] = "dawn";
        var pretty = theme.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var bytes = Encoding.UTF8.GetBytes(bom + " \r\n\t" + pretty + "\r\n\n");
        var upload = await ThemeUpload.ReadAsync(new MemoryStream(bytes));
        Assert.NotNull(upload);
        var result = await _store.SaveThemeAsync(upload, null);

        Assert.NotNull(result.Entry);
        Assert.Equal(bytes.Length, result.Entry.SizeBytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), result.Entry.ChecksumSha256);
        Assert.Equal(bytes, Encoding.UTF8.GetBytes((await _store.GetStoredThemeTextAsync(" DAWN "))!));
        Assert.NotNull(await _store.GetThemeAsync("dawn", asVersion1: true));
    }

    [Fact]
    public async Task Delete_AnswersNotFoundForAReservedIdWithNothingStored()
    {
        Assert.False(await _store.DeleteThemeAsync("moonfin"));
    }
}
