using System.Text.Json;
using Moonfin.Server.Models;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

public sealed class MetadataLanguageProfileTests : IDisposable
{
    private static readonly JsonSerializerOptions CamelCase =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _dataPath;
    private readonly MoonfinSettingsService _service;

    public MetadataLanguageProfileTests()
    {
        _dataPath = Path.Combine(Path.GetTempPath(), "moonfin-metadata-language-tests-" + Guid.NewGuid().ToString("N"));
        _service = new MoonfinSettingsService(new NoOpLogger<MoonfinSettingsService>(), _dataPath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, recursive: true);
        }
    }

    [Fact]
    public void FieldsUseClientWireNames()
    {
        var json = JsonSerializer.Serialize(new MoonfinSettingsProfile { MetadataLanguage = "en" });

        Assert.Contains("\"metadataLanguage\":\"en\"", json);

        var back = JsonSerializer.Deserialize<MoonfinSettingsProfile>(json)!;
        Assert.Equal("en", back.MetadataLanguage);
    }

    [Fact]
    public async Task PushWithoutFieldsPreservesStoredValues()
    {
        var userId = Guid.NewGuid();
        await _service.SaveProfileAsync(userId, "tv", new MoonfinSettingsProfile { MetadataLanguage = "en" }, "new-client", notifySettingsChanged: false);
        await _service.SaveProfileAsync(userId, "tv", new MoonfinSettingsProfile { DetailScreenStyle = "classic" }, "old-client", notifySettingsChanged: false);

        var stored = JsonSerializer.Deserialize<MoonfinUserSettings>(File.ReadAllText(Path.Combine(_dataPath, userId + ".json")), CamelCase)!.GetProfile("tv")!;
        Assert.Equal("en", stored.MetadataLanguage);
    }
}
