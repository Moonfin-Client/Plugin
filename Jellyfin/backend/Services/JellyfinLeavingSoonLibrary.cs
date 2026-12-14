using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Moonfin.LeavingSoon;

namespace Moonfin.Server.Services;

/// <summary>
/// Jellyfin's library as the scheduled delete sees it. Only a movie or series is ever found, so
/// nothing else can be deleted through it, and a series goes with its episodes and files.
/// </summary>
internal sealed class JellyfinLeavingSoonLibrary : ILeavingSoonLibrary
{
    private readonly ILibraryManager _libraryManager;

    public JellyfinLeavingSoonLibrary(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public LeavingSoonLibraryItem? Find(string key) => Describe(Lookup(key));

    public void Delete(string key)
    {
        var item = Lookup(key);
        if (Describe(item) is not { IsDeletable: true })
        {
            throw new InvalidOperationException("The title is not a movie or series in the library");
        }

        _libraryManager.DeleteItem(item!, new DeleteOptions { DeleteFileLocation = true });
    }

    private BaseItem? Lookup(string key) =>
        Guid.TryParse(key, out var id) && id != Guid.Empty ? _libraryManager.GetItemById(id) : null;

    private static LeavingSoonLibraryItem? Describe(BaseItem? item) => item switch
    {
        Movie => new LeavingSoonLibraryItem(item.Id.ToString("N"), item.Name ?? string.Empty, item.ProductionYear, LeavingSoonLibraryItem.Movie, item.Path),
        Series => new LeavingSoonLibraryItem(item.Id.ToString("N"), item.Name ?? string.Empty, item.ProductionYear, LeavingSoonLibraryItem.Series, item.Path),
        _ => null
    };
}
