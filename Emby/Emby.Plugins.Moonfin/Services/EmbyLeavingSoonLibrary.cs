using System;
using System.Globalization;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Moonfin.LeavingSoon;

namespace Emby.Plugins.Moonfin.Services
{
    /// <summary>
    /// Emby's library as the scheduled delete sees it. Titles go by their number. Only a movie or
    /// series is ever found, so nothing else can be deleted through it, and a series goes with its
    /// episodes and files.
    /// </summary>
    internal sealed class EmbyLeavingSoonLibrary : ILeavingSoonLibrary
    {
        private readonly Func<ILibraryManager?> _libraryManager;

        public EmbyLeavingSoonLibrary(Func<ILibraryManager?> libraryManager)
        {
            _libraryManager = libraryManager;
        }

        public LeavingSoonLibraryItem? Find(string key) => Describe(Lookup(key));

        public void Delete(string key)
        {
            var item = Lookup(key);
            if (Describe(item) == null || !Describe(item)!.IsDeletable)
                throw new InvalidOperationException("The title is not a movie or series in the library");

            var libraryManager = _libraryManager() ?? throw new InvalidOperationException("The library is not ready");
            libraryManager.DeleteItem(item!, new DeleteOptions { DeleteFileLocation = true });
        }

        private BaseItem? Lookup(string key) =>
            long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? _libraryManager()?.GetItemById(number)
                : null;

        private static LeavingSoonLibraryItem? Describe(BaseItem? item)
        {
            string? type = item is Movie ? LeavingSoonLibraryItem.Movie : item is Series ? LeavingSoonLibraryItem.Series : null;
            return item == null || type == null
                ? null
                : new LeavingSoonLibraryItem(item.InternalId.ToString(CultureInfo.InvariantCulture), item.Name ?? string.Empty, item.ProductionYear, type, item.Path);
        }
    }
}
