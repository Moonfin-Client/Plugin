using System;
using System.IO;
using Xunit;

namespace Moonfin.SmartSearch.Tests;

public sealed class SmartReadinessTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "smart-readiness-tests-" + Guid.NewGuid().ToString("N"));

    public SmartReadinessTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            // The encoder retains a memory map and has no disposal API.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Directory.Delete(_folder, true);
        }
    }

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
    public void RebuildingEmptyLibraryCreatesReadyIndex()
    {
        // A tiny zero-layer encoder exercises the real rebuild without downloading a model.
        var folder = Path.Combine(_folder, "smart-search", "models", SmartModel.English.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "config.json"),
            """{"hidden_size":2,"num_attention_heads":1,"intermediate_size":2,"layer_norm_eps":0.00001,"max_position_embeddings":8,"num_hidden_layers":0}""");
        File.WriteAllLines(Path.Combine(folder, "vocab.txt"), new[] { "[UNK]", "[CLS]", "[SEP]" });
        var header = System.Text.Encoding.UTF8.GetBytes("""
            {
              "embeddings.word_embeddings.weight":{"dtype":"F32","shape":[3,2],"data_offsets":[0,24]},
              "embeddings.position_embeddings.weight":{"dtype":"F32","shape":[8,2],"data_offsets":[24,88]},
              "embeddings.token_type_embeddings.weight":{"dtype":"F32","shape":[1,2],"data_offsets":[88,96]},
              "embeddings.LayerNorm.weight":{"dtype":"F32","shape":[2],"data_offsets":[96,104]},
              "embeddings.LayerNorm.bias":{"dtype":"F32","shape":[2],"data_offsets":[104,112]}
            }
            """);
        using (var writer = new BinaryWriter(File.Create(Path.Combine(folder, "model.safetensors"))))
        {
            writer.Write((ulong)header.Length);
            writer.Write(header);
            writer.Write(new byte[112]);
        }

        var engine = Engine();
        Assert.False(engine.Ready);
        engine.RebuildLibrary(Array.Empty<(SmartEntry, string)>(), null, System.Threading.CancellationToken.None);

        Assert.True(engine.Ready);
        var index = SmartIndex.Load(IndexPath("library"));
        Assert.Equal(SmartModel.English.Id, index.Model);
        Assert.Empty(index.Entries);
        Assert.True(Engine().Ready);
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
