using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Moonfin.Games;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Builds <see cref="GameLibraryAccess"/> on Jellyfin's own library access: each library folder's
/// IsVisible, which applies EnableAllFolders, EnabledFolders and BlockedMediaFolders.
/// </summary>
internal static class JellyfinGameLibraryAccess
{
    public static GameLibraryAccess Create(ILibraryManager libraryManager, IServiceProvider services) => new(
        userId => UserReflection.ResolveUser(services, userId),
        libraryId => FoldersBehind(libraryManager, libraryId),
        (folder, user) => folder is BaseItem item && UserReflection.IsVisibleTo(item, user));

    /// <summary>
    /// The library folders a configured id stands for. The picker stores the ids the apps see, and
    /// some of those are views rather than libraries (Folders, a grouped Movies view, Live TV).
    /// IsVisible only applies a user's library access to library folders, so a view stands for
    /// every library folder: only a user who can see them all gets through, and a view with a
    /// folder that cannot be resolved passes no one.
    /// </summary>
    internal static IReadOnlyCollection<object>? FoldersBehind(ILibraryManager libraryManager, string libraryId)
    {
        if (!Guid.TryParse(libraryId, out var id) || libraryManager.GetItemById(id) is not { } item)
        {
            return null;
        }

        if (item is ICollectionFolder)
        {
            return new object[] { item };
        }

        // A folder that cannot be resolved could be one the user is barred from, so the view
        // then stands for a folder no one can see and passes no one.
        var folders = new List<object>();
        foreach (var folder in libraryManager.GetVirtualFolders())
        {
            if (!Guid.TryParse(folder.ItemId, out var folderId) || libraryManager.GetItemById(folderId) is not { } folderItem)
            {
                return null;
            }

            folders.Add(folderItem);
        }

        return folders;
    }
}
