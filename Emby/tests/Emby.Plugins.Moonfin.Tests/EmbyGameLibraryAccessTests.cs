using System.Reflection;
using Emby.Plugins.Moonfin.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// The games library picker stores the ids the apps see, which can be a user view rather than the
/// library folder. Access is decided on the folder the games host actually serves for that id, and
/// a view that names no library stands for every library folder.
/// </summary>
public class EmbyGameLibraryAccessTests
{
    private static readonly CollectionFolder Games = new() { InternalId = 11, Name = "Games" };
    private static readonly CollectionFolder Movies = new() { InternalId = 12, Name = "Movies" };
    private static readonly UserView GamesView = new() { InternalId = 21, Name = "Games" };
    private static readonly UserView FoldersView = new() { InternalId = 22, Name = "Folders" };

    [Fact]
    public void ALibraryFolder_StandsForItself()
    {
        Assert.Equal(new object[] { Games }, EmbyGameLibraryAccess.FoldersBehind(Library(), "11")!);
    }

    [Fact]
    public void AViewOfOneLibrary_StandsForTheFolderTheHostServes()
    {
        Assert.Equal(new object[] { Games }, EmbyGameLibraryAccess.FoldersBehind(Library(), "21")!);
    }

    [Fact]
    public void AViewOfNoLibrary_StandsForEveryLibraryFolder()
    {
        Assert.Equal(new object[] { Games, Movies }, EmbyGameLibraryAccess.FoldersBehind(Library(), "22")!);
    }

    [Fact]
    public void AViewWithAFolderThatCannotBeResolved_StandsForNothing()
    {
        // The unresolved folder could be one the user is barred from, so the view must not pass
        // on the folders that did resolve.
        var library = Library();
        ((ItemLibraryManager)(object)library).Folders.Add(new VirtualFolderInfo { Name = "Gone", ItemId = "13" });

        Assert.Null(EmbyGameLibraryAccess.FoldersBehind(library, "22"));
    }

    [Theory]
    [InlineData("99")]
    [InlineData("not-an-id")]
    public void AnUnknownId_StandsForNothing(string libraryId)
    {
        Assert.Null(EmbyGameLibraryAccess.FoldersBehind(Library(), libraryId));
    }

    private static ILibraryManager Library()
    {
        var manager = DispatchProxy.Create<ILibraryManager, ItemLibraryManager>();
        var fake = (ItemLibraryManager)(object)manager;
        fake.Folders.Add(new VirtualFolderInfo { Name = "Games", ItemId = "11" });
        fake.Folders.Add(new VirtualFolderInfo { Name = "Movies", ItemId = "12" });
        fake.Items.AddRange(new BaseItem[] { Games, Movies, GamesView, FoldersView });
        return manager;
    }

    /// <summary>Answers the folder list and item lookups by internal id.</summary>
    public class ItemLibraryManager : DispatchProxy
    {
        public List<VirtualFolderInfo> Folders { get; } = new();

        public List<BaseItem> Items { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "GetVirtualFolders")
            {
                return targetMethod.ReturnType.IsArray ? Folders.ToArray() : Folders;
            }

            if (targetMethod?.Name == "GetItemById" && args?[0] is long id)
            {
                return Items.FirstOrDefault(item => item.InternalId == id);
            }

            if (targetMethod?.Name == "GetItemById" && args?[0] is Guid)
            {
                return null;
            }

            throw new NotImplementedException(targetMethod?.Name);
        }
    }
}
