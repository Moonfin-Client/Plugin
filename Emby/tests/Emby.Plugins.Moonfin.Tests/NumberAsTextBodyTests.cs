using System.Text;
using Emby.Plugins.Moonfin.Api;
using Emby.Plugins.Moonfin.Services;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// Smart-TV pushes browsingBlur as a number, and the profile keeps it as text. One such field
/// used to fail the whole push with a 400, so none of that device's settings synced.
/// </summary>
public sealed class NumberAsTextBodyTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), "moonfin-emby-number-text-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, recursive: true);
        }
    }

    private static Task<SaveProfileBody?> ReadAsync(string json) =>
        MoonfinJson.ReadBodyAsync<SaveProfileBody>(new MemoryStream(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public async Task AProfilePushWithANumberForATextFieldIsStoredAsText()
    {
        var body = await ReadAsync("{\"profile\":{\"browsingBlur\":12,\"detailsBackdropBlur\":30},\"clientId\":\"smart-tv\"}");
        Assert.NotNull(body?.Profile);

        var service = new MoonfinSettingsService(AdminDefaultsMergeTests.NoOpLogger.Create(), _dataPath);
        var userId = Guid.NewGuid();
        await service.SaveProfileAsync(userId, "tv", body!.Profile!, body.ClientId, notifySettingsChanged: false);

        var stored = (await service.GetUserSettingsAsync(userId))!.Tv!;
        Assert.Equal("12", stored.BrowsingBlur);
        Assert.Equal(30, stored.DetailsBackdropBlur);
        Assert.Contains("\"browsingBlur\": \"12\"", File.ReadAllText(Path.Combine(_dataPath, userId + ".json")));
    }

    [Theory]
    [InlineData("{\"profile\":{\"browsingBlur\":true}}")]
    [InlineData("{\"profile\":{\"browsingBlur\":[12]}}")]
    [InlineData("{\"profile\":{\"browsingBlur\":{\"value\":12}}}")]
    public async Task OtherNonTextValuesForATextFieldStillFail(string json)
    {
        Assert.Null(await ReadAsync(json));
    }
}
