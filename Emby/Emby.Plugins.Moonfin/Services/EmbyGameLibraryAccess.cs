using System;
using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Moonfin.Games;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Builds <see cref="GameLibraryAccess"/> on Emby's own library access: the library folder's
    /// IsVisible for the user.
    /// </summary>
    internal static class EmbyGameLibraryAccess
    {
        public static GameLibraryAccess Create(ILibraryManager libraryManager, IUserManager userManager) => new GameLibraryAccess(
            userId => userManager.GetUserById(userId),
            (libraryId, user) => user is User viewer && FindLibrary(libraryManager, libraryId) is { } library && library.IsVisible(viewer));

        // Emby hands out a library's id as its internal number in some places and a GUID in others.
        private static BaseItem? FindLibrary(ILibraryManager libraryManager, string id)
        {
            if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var internalId)) return libraryManager.GetItemById(internalId);
            return Guid.TryParse(id, out var guid) ? libraryManager.GetItemById(guid) : null;
        }
    }
}
