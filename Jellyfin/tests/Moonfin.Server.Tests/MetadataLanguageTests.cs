using System.Text.Json;
using MediaBrowser.Controller.Providers;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

public sealed class MetadataLanguageTests
{
    [Theory]
    [InlineData("en", "en", null)]
    [InlineData("EN", "en", null)]
    [InlineData("en-US", "en", "US")]
    [InlineData("en_gb", "en", "GB")]
    [InlineData("pt-BR", "pt-BR", "BR")]
    [InlineData("zh-tw", "zh-TW", "TW")]
    [InlineData(" ja ", "ja", null)]
    [InlineData("zh-Hant", "zh-TW", "TW")]
    [InlineData("zh-Hans", "zh-CN", "CN")]
    [InlineData("zh-Hant-HK", "zh-HK", "HK")]
    [InlineData("es-419", "es", null)]
    public void ParsesLanguageCodes(string code, string language, string? country)
    {
        var parsed = MetadataLanguage.Parse(code);
        Assert.NotNull(parsed);
        Assert.Equal(language, parsed!.Value.Language);
        Assert.Equal(country, parsed.Value.Country);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("english")]
    [InlineData("en-US-x")]
    [InlineData("en&api_key=1")]
    public void RejectsAnythingElse(string? code) => Assert.Null(MetadataLanguage.Parse(code));

    [Theory]
    [InlineData("fr", "fr", true)]
    [InlineData("fr", "FR", true)]
    [InlineData("en", "fr", false)]
    [InlineData("pt-BR", "pt", false)]
    [InlineData("en", null, false)]
    [InlineData("en", "en-US", true)]
    [InlineData("pt-BR", "pt-br", true)]
    public void KnowsTheLibraryLanguage(string wanted, string? library, bool expected) =>
        Assert.Equal(expected, MetadataLanguage.IsLibraryLanguage(wanted, library));

    [Theory]
    [InlineData("The Empress (2022)", 2022, "L'Impératrice", "The Empress")]
    [InlineData("The Empress (2022)", 2021, "L'Impératrice", "The Empress (2022)")]
    [InlineData("The Empress (2022)", null, "L'Impératrice", "The Empress (2022)")]
    [InlineData("Dune (2021)", 2021, "Dune (2021)", "Dune (2021)")]
    [InlineData("1984", 1984, "1984", "1984")]
    [InlineData(" (2022)", 2022, "x", " (2022)")]
    public void StripYearSuffix(string name, int? year, string library, string expected) =>
        Assert.Equal(expected, MetadataLanguage.StripYearSuffix(name, year, library));

    [Fact]
    public void OnlyMatchedItemsAreLookedUp()
    {
        Assert.False(MetadataTranslationService.HasProviderIds(new MovieInfo()));
        Assert.False(MetadataTranslationService.HasProviderIds(new MovieInfo { ProviderIds = new() { ["Tmdb"] = " " } }));
        Assert.True(MetadataTranslationService.HasProviderIds(new MovieInfo { ProviderIds = new() { ["Tmdb"] = "238" } }));
        Assert.True(MetadataTranslationService.HasProviderIds(new EpisodeInfo { SeriesProviderIds = new() { ["Tvdb"] = "75299" } }));
        Assert.False(MetadataTranslationService.HasProviderIds(new EpisodeInfo()));
    }

    [Fact]
    public void TranslationJsonUsesClientNames()
    {
        var json = JsonSerializer.Serialize(new MetadataTranslation("Goodfellas", "A young man…", "Three decades of life in the mafia."));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("Goodfellas", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal("A young man…", doc.RootElement.GetProperty("overview").GetString());
        Assert.Equal("Three decades of life in the mafia.", doc.RootElement.GetProperty("tagline").GetString());
    }
}
