using System;
using System.IO;
using Moonfin.SmartSearch;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// Smart search matches titles word by word too, so a short query with cut or singular words
/// still finds the title, in whichever language the title is typed.
/// </summary>
public sealed class SmartTitleMatchTests
{
    private static float Coverage(string query, string title) =>
        SmartQuery.TitleWordCoverage(
            SmartQuery.SignificantWords(SmartQuery.NormalizeName(query)),
            SmartQuery.SignificantWords(SmartQuery.NormalizeName(title)));

    [Theory]
    [InlineData("devorador estrelas", "Devoradores de Estrelas")]
    [InlineData("devoradores estrelas", "Devoradores de Estrelas")]
    [InlineData("estrelas devoradores", "Devoradores de Estrelas")]
    [InlineData("poderoso chefao", "O Poderoso Chefão")]
    [InlineData("senhor aneis retorno rei", "O Senhor dos Anéis: O Retorno do Rei")]
    [InlineData("hail mary project", "Project Hail Mary")]
    public void MatchesWholeTitleFromCutWords(string query, string title)
    {
        Assert.Equal(1f, Coverage(query, title));
    }

    [Fact]
    public void PartialTitleGetsPartialCoverage()
    {
        Assert.Equal(0.5f, Coverage("senhor aneis", "O Senhor dos Anéis: O Retorno do Rei"), 3);
    }

    [Theory]
    [InlineData("devorador planetas", "Devoradores de Estrelas")]
    [InlineData("filme devorador estrelas espaço", "Devoradores de Estrelas")]
    [InlineData("de", "Devoradores de Estrelas")]
    [InlineData("de", "De")]
    [InlineData("go", "Gone Girl")]
    public void RejectsQueriesWithUnmatchedWords(string query, string title)
    {
        Assert.Equal(0f, Coverage(query, title));
    }

    [Fact]
    public void EachTitleWordMatchesOnce()
    {
        Assert.Equal(0f, Coverage("star star", "A Star Is Born"));
    }

    [Fact]
    public void AlternativeTitlesSurviveSaveAndLoad()
    {
        var path = Path.Combine(Path.GetTempPath(), "smart-alt-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var index = new SmartIndex { Model = "test" };
            index.Entries.Add(new SmartEntry
            {
                Key = "movie:687163",
                Kind = SmartQuery.Movie,
                Title = "Project Hail Mary",
                AltTitles = new[] { "Devoradores de Estrelas", "Proyecto Hail Mary" },
                Vector = new[] { 1f, 0f },
            });
            index.Save(path);

            var loaded = SmartIndex.Load(path);

            Assert.Equal(new[] { "Devoradores de Estrelas", "Proyecto Hail Mary" }, Assert.Single(loaded.Entries).AltTitles);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
