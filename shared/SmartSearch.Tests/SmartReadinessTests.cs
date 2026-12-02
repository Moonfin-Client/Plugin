using System;
using System.IO;
using Xunit;

namespace Moonfin.SmartSearch.Tests;

public sealed class SmartReadinessTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "smart-readiness-tests-" + Guid.NewGuid().ToString("N"));

    public SmartReadinessTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private string IndexPath(string name) => Path.Combine(_folder, "smart-search", name + ".bin");

    private void ModelFile(SmartModel model)
    {
        var folder = Path.Combine(_folder, "smart-search", "models", model.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "model.safetensors"), Array.Empty<byte>());
    }

    private void SaveIndex(string name, SmartModel model, bool populated = false)
    {
        var index = new SmartIndex { Model = model.Id };
        if (populated)
        {
            index.Entries.Add(new SmartEntry { Key = "movie:1", Kind = SmartQuery.Movie, Title = "Up", TmdbId = "1", Vector = new float[384] });
        }

        index.Save(IndexPath(name));
    }

    private SmartSearchEngine Engine() => new SmartSearchEngine(_folder, () => SmartModel.English);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuiltEmptyLibraryIsReadyWhetherOrNotCatalogExists(bool catalog)
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.English);
        if (catalog)
        {
            SaveIndex("catalog", SmartModel.English, populated: true);
        }

        var engine = Engine();
        Assert.True(engine.Ready);
        Assert.Equal(catalog ? 1 : 0, engine.CatalogCount);
    }

    [Fact]
    public void NonemptyLibraryRemainsReady()
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.English, populated: true);

        Assert.True(Engine().Ready);
    }

    [Fact]
    public void CatalogDoesNotReplaceAnUnbuiltLibrary()
    {
        ModelFile(SmartModel.English);
        SaveIndex("catalog", SmartModel.English, populated: true);

        Assert.False(Engine().Ready);
    }

    [Fact]
    public void AnIndexBuiltForAnotherModelIsNotReady()
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.Multilingual);
        SaveIndex("catalog", SmartModel.English, populated: true);

        Assert.False(Engine().Ready);
    }

    [Fact]
    public void EmptyLibraryStillNeedsTheModelFile()
    {
        SaveIndex("library", SmartModel.English);
        SaveIndex("catalog", SmartModel.English, populated: true);

        Assert.False(Engine().Ready);
    }

    [Fact]
    public void EmptyLibraryDoesNotRequireTheCatalogToMatch()
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.English);
        SaveIndex("catalog", SmartModel.Multilingual, populated: true);

        Assert.True(Engine().Ready);
    }

    [Theory]
    [InlineData(-1, 0, false)]
    [InlineData(0, -1, false)]
    [InlineData(0, 384, false)]
    [InlineData(0, 0, true)]
    public void InvalidEmptyIndexHeaderIsNotReady(int count, int dims, bool trailingData)
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.English);
        using (var stream = File.Open(IndexPath("library"), FileMode.Open, FileAccess.ReadWrite))
        using (var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        using (var writer = new BinaryWriter(stream))
        {
            reader.ReadInt32(); // File version
            reader.ReadString(); // Model id
            writer.Write(count);
            writer.Write(dims);
            if (trailingData)
            {
                writer.Write(1);
            }
        }

        Assert.False(Engine().Ready);
    }

    [Fact]
    public void PopulatedIndexWithNoVectorDimensionsIsNotReady()
    {
        ModelFile(SmartModel.English);
        var index = new SmartIndex { Model = SmartModel.English.Id };
        index.Entries.Add(new SmartEntry { Key = "movie:1", Kind = SmartQuery.Movie, Title = "Up" });
        index.Save(IndexPath("library"));

        Assert.False(Engine().Ready);
    }

    [Fact]
    public void UnsupportedIndexVersionIsNotReady()
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.English);
        using (var writer = new BinaryWriter(File.OpenWrite(IndexPath("library"))))
        {
            writer.Write(-1);
        }

        Assert.False(Engine().Ready);
    }

    [Fact]
    public void TruncatedLibraryIndexIsNotReady()
    {
        ModelFile(SmartModel.English);
        SaveIndex("library", SmartModel.English);
        using (var stream = File.OpenWrite(IndexPath("library")))
        {
            stream.SetLength(stream.Length - 1);
        }

        Assert.False(Engine().Ready);
    }
}
