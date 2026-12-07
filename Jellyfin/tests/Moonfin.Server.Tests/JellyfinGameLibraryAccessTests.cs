using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// The games library picker stores the ids the apps see, and some of those are views. Jellyfin
/// only applies a user's library access to library folders, so a view has to stand for every
/// library folder instead of being checked on its own.
/// </summary>
public sealed class JellyfinGameLibraryAccessTests
{
    private static readonly CollectionFolder Games = new() { Id = Guid.Parse("8f3e04c1-bc36-1191-c16f-63a5c8f9c190"), Name = "Games" };
    private static readonly CollectionFolder Movies = new() { Id = Guid.Parse("0c1e5a4f-2b7d-4e6a-9f3b-8c2d1e0f4a5b"), Name = "Movies" };
    private static readonly UserView FoldersView = new() { Id = Guid.Parse("5d2c8e7a-1f4b-4c9e-8a3d-6b0f2e1c7a94"), Name = "Folders" };

    private static FakeLibraryManager Library(params VirtualFolderInfo[] moreFolders) => new(new List<VirtualFolderInfo>
    {
        new() { Name = "Games", ItemId = Games.Id.ToString("N") },
        new() { Name = "Movies", ItemId = Movies.Id.ToString("N") },
    }.Concat(moreFolders).ToList())
    {
        ItemByIdHandler = id => new BaseItem[] { Games, Movies, FoldersView }.FirstOrDefault(item => item.Id == id),
    };

    [Fact]
    public void ALibraryFolder_StandsForItself()
    {
        Assert.Equal(new object[] { Games }, JellyfinGameLibraryAccess.FoldersBehind(Library(), Games.Id.ToString("N"))!);
    }

    [Fact]
    public void AView_StandsForEveryLibraryFolder()
    {
        Assert.Equal(new object[] { Games, Movies }, JellyfinGameLibraryAccess.FoldersBehind(Library(), FoldersView.Id.ToString("N"))!);
    }

    [Theory]
    [InlineData("0f9e8d7c-6b5a-4938-2716-05f4e3d2c1b0")]
    [InlineData("not-a-guid")]
    public void AViewWithAFolderThatCannotBeResolved_StandsForNothing(string missingFolderId)
    {
        // The unresolved folder could be one the user is barred from, so the view must not pass
        // on the folders that did resolve.
        var library = Library(new VirtualFolderInfo { Name = "Gone", ItemId = missingFolderId });

        Assert.Null(JellyfinGameLibraryAccess.FoldersBehind(library, FoldersView.Id.ToString("N")));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("99999999999999999999999999999999")]
    public void AnUnknownId_StandsForNothing(string libraryId)
    {
        Assert.Null(JellyfinGameLibraryAccess.FoldersBehind(Library(), libraryId));
    }
}
