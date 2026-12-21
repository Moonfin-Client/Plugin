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
    [InlineData("es-419", "es-419", null)]
    [InlineData("pt-076", "pt", null)]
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
    [InlineData("es-419", "es-419", true)]
    [InlineData("es-419", "es", false)]
    [InlineData("es", "es-419", false)]
    public void KnowsTheLibraryLanguage(string wanted, string? library, bool expected) =>
        Assert.Equal(expected, MetadataLanguage.IsLibraryLanguage(wanted, library, null));

    [Theory]
    [InlineData("es-MX", "MX", true)]
    [InlineData("es-MX", null, true)]
    [InlineData("es-AR", "AR", true)]
    [InlineData("es-MX", "AR", false)]
    [InlineData("es-AR", "MX", false)]
    public void LatinAmericanLibraryShowsItsCountrysSpanish(string wanted, string? country, bool expected) =>
        Assert.Equal(expected, MetadataLanguage.IsLibraryLanguage(wanted, "es-419", country));

    [Theory]
    [InlineData("es-MX", "MX", true)]
    [InlineData("es-AR", "AR", true)]
    [InlineData("es-AR", "MX", false)]
    [InlineData("es-ES", "ES", false)]
    [InlineData("es", "MX", false)]
    public void RegionalSpanishLibraryShowsLatinAmericanSpanish(string library, string? country, bool expected) =>
        Assert.Equal(expected, MetadataLanguage.IsLibraryLanguage("es-419", library, country));

    [Theory]
    [InlineData("es-419", "TheMovieDb", "MX", "es-MX")]
    [InlineData("es-419", "TheMovieDb", null, "es-MX")]
    [InlineData("es-419", "TheMovieDb", "AR", "es-AR")]
    [InlineData("es-419", "TheTVDB", "MX", "es")]
    [InlineData("es-419", "The Open Movie Database", null, "es")]
    [InlineData("pt-BR", "TheMovieDb", "BR", "pt-BR")]
    [InlineData("en", "TheTVDB", null, "en")]
    [InlineData("es-MX", "TheMovieDb", "MX", "es-MX")]
    [InlineData("es-MX", "TheTVDB", "MX", "es")]
    [InlineData("es-AR", "TheTVDB", "AR", "es")]
    [InlineData("es-DO", "TheTVDB", null, "es")]
    [InlineData("es-DO", "TheMovieDb", null, "es-DO")]
    [InlineData("pt-BR", "TheTVDB", null, "pt-BR")]
    public void GivesEachProviderItsLanguage(string language, string provider, string? country, string expected) =>
        Assert.Equal(expected, MetadataLanguage.ProviderLanguage(language, provider, country));

    [Theory]
    [InlineData("es-MX", "es")]
    [InlineData("es-DO", "es")]
    [InlineData("es", null)]
    [InlineData("pt-BR", null)]
    public void FallsBackToPlainSpanish(string language, string? expected) =>
        Assert.Equal(expected, MetadataLanguage.ProviderFallback(language));

    [Theory]
    [InlineData("Episodio 5", true)]
    [InlineData("episodio 12", true)]
    [InlineData("Episodio 5: El regreso", false)]
    [InlineData("El regreso", false)]
    public void KnowsEpisodePlaceholders(string name, bool expected) =>
        Assert.Equal(expected, MetadataLanguage.IsEpisodePlaceholder(name));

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
