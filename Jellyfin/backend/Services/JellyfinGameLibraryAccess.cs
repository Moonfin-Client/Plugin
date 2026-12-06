using MediaBrowser.Controller.Library;
using Moonfin.Games;
using Moonfin.Server.Helpers;

namespace Moonfin.Server.Services;

/// <summary>
/// Builds <see cref="GameLibraryAccess"/> on Jellyfin's own library access: the library folder's
/// IsVisible, which applies EnableAllFolders, EnabledFolders and BlockedMediaFolders.
/// </summary>
internal static class JellyfinGameLibraryAccess
{
    public static GameLibraryAccess Create(ILibraryManager libraryManager, IServiceProvider services) => new(
        userId => UserReflection.ResolveUser(services, userId),
        (libraryId, user) => Guid.TryParse(libraryId, out var id) &&
            libraryManager.GetItemById(id) is { } library &&
            UserReflection.IsVisibleTo(library, user));
}
