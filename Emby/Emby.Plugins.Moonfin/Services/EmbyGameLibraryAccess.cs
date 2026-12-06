using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Moonfin.Games;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Builds <see cref="GameLibraryAccess"/> on Emby's own library access: IsVisible for each
    /// library folder the configured id stands for.
    /// </summary>
    internal static class EmbyGameLibraryAccess
    {
        public static GameLibraryAccess Create(ILibraryManager libraryManager, IUserManager userManager) => new GameLibraryAccess(
            userId => userManager.GetUserById(userId),
            libraryId => FoldersBehind(libraryManager, libraryId),
            (folder, user) => folder is BaseItem item && user is User viewer && item.IsVisible(viewer));

        /// <summary>
        /// The library folders a configured id stands for, matched the way
        /// <see cref="EmbyGameLibraryHost.FindLibraries"/> serves it: the library folder with that
        /// id, else the folder the id's item names. A view that names no library folder stands for
        /// every one, so only a user who can see them all gets through.
        /// </summary>
        internal static IReadOnlyCollection<object>? FoldersBehind(ILibraryManager libraryManager, string libraryId)
        {
            var folders = libraryManager.GetVirtualFolders();
            var byId = folders.FirstOrDefault(f => GamesService.SameId(f.ItemId, libraryId));
            if (byId != null)
            {
                return FolderItem(libraryManager, byId.ItemId) is { } folderItem ? new object[] { folderItem } : null;
            }

            var item = FindItem(libraryManager, libraryId);
            if (item == null) return null;
            if (item is CollectionFolder) return new object[] { item };

            var byName = folders.FirstOrDefault(f => string.Equals(f.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (byName != null)
            {
                return FolderItem(libraryManager, byName.ItemId) is { } namedItem ? new object[] { namedItem } : null;
            }

            return folders.Select(f => FolderItem(libraryManager, f.ItemId)).Where(f => f != null).Cast<object>().ToList();
        }

        private static BaseItem? FolderItem(ILibraryManager libraryManager, string? itemId) =>
            itemId == null ? null : FindItem(libraryManager, itemId);

        // Emby hands out a library's id as its internal number in some places and a GUID in others.
        private static BaseItem? FindItem(ILibraryManager libraryManager, string id)
        {
            if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var internalId)) return libraryManager.GetItemById(internalId);
            return Guid.TryParse(id, out var guid) ? libraryManager.GetItemById(guid) : null;
        }
    }
}
