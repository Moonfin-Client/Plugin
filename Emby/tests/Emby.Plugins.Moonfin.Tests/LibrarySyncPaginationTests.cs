using System.Reflection;
using MediaBrowser.Model.Querying;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Emby.Plugins.Moonfin.Services;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

public sealed class LibrarySyncPaginationTests
{
    private const int PageSize = 2000;

    [Theory]
    [InlineData(false, 2000, 1998, 1)]
    [InlineData(false, 2000, 0, 1)]
    [InlineData(false, 2000, 2000, 0)]
    [InlineData(false, 2000, 2000, 2000)]
    [InlineData(false, 3, 2, 0)]
    [InlineData(false, 0, 0, 0)]
    [InlineData(true, 2000, 1998, 1)]
    [InlineData(true, 2000, 0, 1)]
    [InlineData(true, 2000, 2000, 0)]
    [InlineData(true, 2000, 2000, 2000)]
    [InlineData(true, 3, 2, 0)]
    [InlineData(true, 0, 0, 0)]
    public void ScansRawPagesRegardlessOfMissingTmdbIds(bool studio, int firstCount, int eligibleFirst, int tailCount)
    {
        var items = new List<BaseItem>();
        var expected = new List<(string Id, string Type)>();
        for (var i = 0; i < firstCount; i++)
        {
            var movie = new Movie { Id = Guid.NewGuid(), Name = "Movie" };
            if (i < eligibleFirst)
            {
                var id = (i / 2 + 1).ToString();
                movie.SetProviderId("Tmdb", id);
                expected.Add((id, "movie"));
            }

            items.Add(movie);
        }

        for (var i = 0; i < tailCount; i++)
        {
            var series = new Series { Id = Guid.NewGuid(), Name = "Series" };
            var id = (i + 1).ToString();
            series.SetProviderId("Tmdb", id);
            items.Add(series);
            expected.Add((id, studio ? "tv" : "show"));
        }

        var offsets = new List<int>();
        var library = Library(query =>
        {
            Assert.Equal(PageSize, query.Limit);
            Assert.True(query.Recursive);
            Assert.False(query.IsVirtualItem);
            var offset = query.StartIndex ?? 0;
            offsets.Add(offset);
            return items.Skip(offset).Take(PageSize).ToList();
        });

        Assert.Equal(expected, Scan(library, studio, CancellationToken.None).ToList());
        Assert.Equal(Enumerable.Range(0, items.Count / PageSize + 1).Select(i => i * PageSize), offsets);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChecksCancellationEvenAfterAWhollyFilteredPage(bool studio)
    {
        using var source = new CancellationTokenSource();
        var calls = 0;
        var library = Library(_ =>
        {
            calls++;
            source.Cancel();
            return Enumerable.Range(0, PageSize).Select(_ => (BaseItem)new Movie { Id = Guid.NewGuid() }).ToList();
        });

        Assert.Throws<OperationCanceledException>(() => Scan(library, studio, source.Token).ToList());
        Assert.Equal(1, calls);
    }

    private static IEnumerable<(string Id, string Type)> Scan(ILibraryManager library, bool studio, CancellationToken token)
        => studio
            ? StudioLogoSyncTask.GetLibraryItems(library, token).Select(item => (item.TmdbId, item.Type))
            : MdbListBatchTask.GetLibraryItems(library, token).Select(item => (item.TmdbId, item.Type));

    private static ILibraryManager Library(Func<InternalItemsQuery, List<BaseItem>> page)
    {
        var library = DispatchProxy.Create<ILibraryManager, LibraryProxy>();
        ((LibraryProxy)(object)library).Page = page;
        return library;
    }

    public class LibraryProxy : DispatchProxy
    {
        public Func<InternalItemsQuery, List<BaseItem>> Page { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetItemsResult" && args?[0] is InternalItemsQuery query)
            {
                return new QueryResult<BaseItem> { Items = Page(query).ToArray() };
            }

            throw new NotImplementedException(method?.Name);
        }
    }
}
