using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.SmartSearch;

/// <summary>
/// Everything smart search keeps on disk and in memory, shared by every server port: the model
/// files, the library index the host fills, and the TMDB catalog index behind the Seerr row.
/// Rebuilds swap whole indexes in, so searches never see one half written.
/// </summary>
public sealed class SmartSearchEngine
{
    private const float RelativeCutoff = 0.35f;

    // Every visibility check is a lookup, so a user who can't see any of this many matches gets no
    // library row. Otherwise a Movies-only user asking for an episode would have every episode checked.
    internal const int MaxHiddenChecked = 500;

    private readonly string _folder;
    private readonly Func<SmartModel> _model;
    private readonly SemaphoreSlim _modelGate = new SemaphoreSlim(1, 1);
    private readonly object _encoderLock = new object();
    private BertEncoder? _encoder;
    private SmartModel? _encoderModel;
    private volatile Snapshot _snapshot;

    /// <summary>The model is the one the admin picked, read again before every build and search.</summary>
    public SmartSearchEngine(string dataFolder, Func<SmartModel> model)
    {
        _folder = Path.Combine(dataFolder, "smart-search");
        _model = model;
        _snapshot = Snapshot.Create(SafeLoad(LibraryPath), SafeLoad(CatalogPath));
    }

    /// <summary>
    /// True once the picked model has built a library index, even an empty one. The catalog needs a
    /// TMDB key. After the admin switches models this is false until the next build.
    /// </summary>
    public bool Ready
    {
        get
        {
            var model = _model();
            return _snapshot.Library.Model == model.Id
                && File.Exists(Path.Combine(ModelFolder(model), "model.safetensors"));
        }
    }

    public int CatalogCount => _snapshot.Catalog.Entries.Count;

    private string ModelsFolder => Path.Combine(_folder, "models");

    private string LibraryPath => Path.Combine(_folder, "library.bin");

    private string CatalogPath => Path.Combine(_folder, "catalog.bin");

    /// <summary>
    /// Downloads the picked model once and checks every file against its hash. Only one model is
    /// kept, since the multilingual one alone is 471 MB.
    /// </summary>
    public async Task EnsureModelAsync(HttpClient http, CancellationToken cancellationToken)
    {
        var model = _model();
        await _modelGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var folder = ModelFolder(model);
            Directory.CreateDirectory(folder);
            foreach (var (name, sha) in model.Files)
            {
                var path = Path.Combine(folder, name);
                if (File.Exists(path) && Sha256Of(path) == sha)
                {
                    continue;
                }

                var temp = path + ".download";
                using (var response = await http.GetAsync(model.BaseUrl + name, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var target = File.Create(temp);
                    await source.CopyToAsync(target, 81920, cancellationToken).ConfigureAwait(false);
                }

                if (Sha256Of(temp) != sha)
                {
                    File.Delete(temp);
                    throw new InvalidDataException($"Smart search model file {name} failed its hash check.");
                }

                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                File.Move(temp, path);
            }

            foreach (var other in Directory.GetDirectories(ModelsFolder).Where(d => Path.GetFileName(d) != model.Id))
            {
                try
                {
                    Directory.Delete(other, true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Windows won't delete a model a search still has open, so it goes on the next run.
                }
            }
        }
        finally
        {
            _modelGate.Release();
        }
    }

    /// <summary>Replaces the library index, reusing vectors of entries whose text didn't change.</summary>
    public SmartRebuildCounts RebuildLibrary(IReadOnlyList<(SmartEntry Entry, string Text)> items, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var (index, counts) = Embed(items, _snapshot.Library, progress, cancellationToken);
        index.Save(LibraryPath);
        _snapshot = Snapshot.Create(index, _snapshot.Catalog);
        return counts;
    }

    /// <summary>Refreshes the TMDB catalog. A fetch that comes back far smaller than before keeps the old one.</summary>
    public async Task<SmartRebuildCounts> RebuildCatalogAsync(HttpClient http, string apiKey, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var items = await TmdbCatalog.FetchAsync(http, apiKey, Path.Combine(_folder, "catalog-details.json"), progress, cancellationToken).ConfigureAwait(false);
        if (items.Count < _snapshot.Catalog.Entries.Count / 2)
        {
            throw new InvalidDataException($"TMDB returned {items.Count} titles, fewer than half of the {_snapshot.Catalog.Entries.Count} already indexed.");
        }

        var embedProgress = progress == null ? null : new Progress<double>(p => progress.Report(0.5 + 0.5 * p));
        var (index, counts) = Embed(items, _snapshot.Catalog, embedProgress, cancellationToken);
        index.Save(CatalogPath);
        _snapshot = Snapshot.Create(_snapshot.Library, index);
        return counts;
    }

    /// <summary>
    /// The best library and catalog candidates for the text. Catalog titles already in the library are left out.
    /// <paramref name="visible"/> says whether the caller can see a library entry.
    /// </summary>
    public SmartResults Search(string text, int candidates, Func<SmartEntry, bool>? visible = null)
    {
        var snapshot = _snapshot;
        var model = _model();
        var query = SmartQuery.Parse(text, snapshot.People, DateTime.Today);
        var vector = Encoder(model).Embed(model.QueryPrefix + text);
        var library = For(model, snapshot.Library).Rank(vector, query, model, true, snapshot.Votes, snapshot.Credits);
        var catalog = For(model, snapshot.Catalog).Rank(vector, query, model, false)
            .Where(h => !snapshot.LibraryTitles.Contains(SmartIndex.TitleKey(h.Entry.Kind, h.Entry.TmdbId)))
            .Take(candidates)
            .ToList();
        var (libraryHits, catalogHits) = Cut(library, catalog, candidates, visible);
        return new SmartResults(query, libraryHits, catalogHits);
    }

    /// <summary>
    /// Drops hits in either row that are far below the best match the caller can see. The library row
    /// checks <paramref name="visible"/> as it's read, so titles the caller can't see don't crowd out
    /// the ones they can, and no more are checked than the caller reads.
    /// </summary>
    internal static (IEnumerable<SmartHit> Library, List<SmartHit> Catalog) Cut(List<SmartHit> rankedLibrary, List<SmartHit> catalog, int candidates, Func<SmartEntry, bool>? visible)
    {
        var hidden = 0;
        bool Visible(SmartHit h)
        {
            if (visible == null || visible(h.Entry))
            {
                return true;
            }

            hidden++;
            return false;
        }

        // Anything far below the best match in either row is noise, so "breaking bad" on a server
        // without it shows the Seerr hit and no stand-ins. People named in the query score high
        // on purpose, so they don't set the bar for the titles they're in. Hits come best first,
        // so the first title the caller can see is the best one in the library.
        var best = catalog.Where(h => h.Entry.Kind != SmartQuery.Person).Select(h => h.Score).DefaultIfEmpty(float.MinValue).Max();
        var top = rankedLibrary.TakeWhile(_ => hidden < MaxHiddenChecked)
            .Where(h => h.Score <= best || (h.Entry.Kind != SmartQuery.Person && Visible(h)))
            .Select(h => h.Score).DefaultIfEmpty(best).First();
        var floor = Math.Max(best, top) - RelativeCutoff;
        hidden = 0;
        return (rankedLibrary.TakeWhile(h => h.Score >= floor && hidden < MaxHiddenChecked).Where(Visible).Take(candidates), catalog.Where(h => h.Score >= floor).ToList());
    }

    /// <summary>Catalog titles the person is in the top cast of, most voted first, so a person's text can say what they're known for.</summary>
    public IReadOnlyList<string> KnownFor(string normalizedName, int max)
    {
        return _snapshot.KnownFor.TryGetValue(normalizedName, out var titles) ? titles.Take(max).ToList() : (IReadOnlyList<string>)Array.Empty<string>();
    }

    /// <summary>The index, or an empty one when another model built it, since its vectors can't be compared.</summary>
    private static SmartIndex For(SmartModel model, SmartIndex index) => index.Model == model.Id ? index : new SmartIndex();

    private string ModelFolder(SmartModel model) => Path.Combine(ModelsFolder, model.Id);

    private BertEncoder Encoder(SmartModel model)
    {
        lock (_encoderLock)
        {
            if (_encoderModel != model)
            {
                _encoder = BertEncoder.Load(ModelFolder(model));
                _encoderModel = model;
            }

            return _encoder!;
        }
    }

    private (SmartIndex Index, SmartRebuildCounts Counts) Embed(IReadOnlyList<(SmartEntry Entry, string Text)> items, SmartIndex previous, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var model = _model();
        var encoder = Encoder(model);
        var old = For(model, previous).Entries.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var done = 0;
        var reused = 0;
        var reEmbedded = 0;
        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            // Half the cores, so a rebuild never starves playback and transcodes.
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
        };
        Parallel.For(0, items.Count, options, i =>
        {
            var (entry, text) = items[i];
            entry.Hash = SmartIndex.HashText(text);
            var known = old.TryGetValue(entry.Key, out var prior);
            if (known && prior.Hash == entry.Hash)
            {
                entry.Vector = prior.Vector;
                Interlocked.Increment(ref reused);
            }
            else
            {
                entry.Vector = encoder.Embed(model.PassagePrefix + text);
                if (known)
                {
                    Interlocked.Increment(ref reEmbedded);
                }
            }
            var n = Interlocked.Increment(ref done);
            if (n % 100 == 0)
            {
                progress?.Report((double)n / items.Count);
            }
        });

        var index = new SmartIndex { Model = model.Id };
        index.Entries.AddRange(items.Select(i => i.Entry));
        var keys = new HashSet<string>(items.Select(i => i.Entry.Key), StringComparer.Ordinal);
        var counts = new SmartRebuildCounts(reused, reEmbedded, items.Count - reused - reEmbedded, old.Keys.Count(k => !keys.Contains(k)));
        return (index, counts);
    }

    private static SmartIndex SafeLoad(string path)
    {
        try
        {
            return SmartIndex.Load(path);
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
        {
            return new SmartIndex();
        }
    }

    private static string Sha256Of(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
    }

    private sealed class Snapshot
    {
        private Snapshot(SmartIndex library, SmartIndex catalog)
        {
            Library = library;
            Catalog = catalog;
        }

        public SmartIndex Library { get; }

        public SmartIndex Catalog { get; }

        public PeopleDirectory People { get; } = new PeopleDirectory();

        public Dictionary<string, int> Votes { get; } = new Dictionary<string, int>(StringComparer.Ordinal);

        public HashSet<string> LibraryTitles { get; } = new HashSet<string>(StringComparer.Ordinal);

        public Dictionary<string, List<string>> KnownFor { get; } = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        /// <summary>Normalized titles each person is credited on, in the library or the catalog's top cast.</summary>
        public Dictionary<string, HashSet<string>> Credits { get; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        private void Credit(SmartEntry e)
        {
            foreach (var p in e.People)
            {
                if (!Credits.TryGetValue(p, out var titles))
                {
                    Credits[p] = titles = new HashSet<string>(StringComparer.Ordinal);
                }

                titles.Add(e.MatchTitle);
            }
        }

        public static Snapshot Create(SmartIndex library, SmartIndex catalog)
        {
            var s = new Snapshot(library, catalog);
            var catalogTitles = new Dictionary<string, SmartEntry>(StringComparer.Ordinal);
            foreach (var e in catalog.Entries.OrderByDescending(e => e.Votes))
            {
                var key = SmartIndex.TitleKey(e.Kind, e.TmdbId);
                e.SetMatchTitles(e.AltTitles);
                catalogTitles[key] = e;
                s.People.AddTitleWords(e.MatchTitle);
                s.Credit(e);
                s.Votes[key] = e.Votes;
                foreach (var p in e.People)
                {
                    s.People.Add(p);
                    if (!s.KnownFor.TryGetValue(p, out var titles))
                    {
                        s.KnownFor[p] = titles = new List<string>();
                    }

                    titles.Add(e.Title);
                }
            }

            foreach (var e in library.Entries)
            {
                // A title the library has is left out of the catalog row, so it takes the catalog's names with it.
                e.SetMatchTitles(e.TmdbId.Length > 0 && catalogTitles.TryGetValue(SmartIndex.TitleKey(e.Kind, e.TmdbId), out var known)
                    ? known.MatchTitles.Select(t => t.Title)
                    : e.AltTitles);
                if (e.Kind != SmartQuery.Person)
                {
                    // Episode titles would rule out too many surnames, since a big TV library has thousands.
                    if (e.Kind != SmartQuery.Episode)
                    {
                        s.People.AddTitleWords(e.MatchTitle);
                    }

                    s.Credit(e);
                }
                if (e.TmdbId.Length > 0)
                {
                    s.LibraryTitles.Add(SmartIndex.TitleKey(e.Kind, e.TmdbId));
                }

                foreach (var p in e.People)
                {
                    s.People.Add(p);
                }
            }

            return s;
        }
    }
}

public sealed class SmartResults
{
    public SmartResults(SmartQuery query, IEnumerable<SmartHit> library, List<SmartHit> catalog)
    {
        Query = query;
        Library = library;
        Catalog = catalog;
    }

    public SmartQuery Query { get; }

    /// <summary>Best first. Read it once: it checks what the caller can see as it goes.</summary>
    public IEnumerable<SmartHit> Library { get; }

    public List<SmartHit> Catalog { get; }
}

/// <summary>What a rebuild did with each entry, so a slow one shows whether texts keep changing.</summary>
public sealed class SmartRebuildCounts
{
    internal SmartRebuildCounts(int reused, int reEmbedded, int added, int removed)
    {
        Reused = reused;
        ReEmbedded = reEmbedded;
        Added = added;
        Removed = removed;
    }

    public int Reused { get; }

    public int ReEmbedded { get; }

    public int Added { get; }

    public int Removed { get; }

    public override string ToString() => $"{Reused} reused, {ReEmbedded} re-embedded, {Added} new, {Removed} removed";
}
