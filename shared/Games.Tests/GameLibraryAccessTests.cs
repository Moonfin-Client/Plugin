using Moonfin.Games;
using Xunit;

namespace Moonfin.Games.Tests;

public class GameLibraryAccessTests
{
    private static readonly Guid Parent = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Child = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string GamesLibrary = "8f3e04c1bc361191c16f63a5c8f9c190";
    private const string RetroLibrary = "0c1e5a4f2b7d4e6a9f3b8c2d1e0f4a5b";
    private const string FoldersView = "5d2c8e7a1f4b4c9e8a3d6b0f2e1c7a94";

    // The parent sees both library folders. The child's library access leaves Games out. The
    // Folders view isn't a library, so it stands for every library folder.
    private static GameLibraryAccess Household() => new(
        userId => userId == Parent ? "parent" : userId == Child ? "child" : null,
        libraryId => libraryId switch
        {
            GamesLibrary => new object[] { "games-folder" },
            RetroLibrary => new object[] { "retro-folder" },
            FoldersView => new object[] { "games-folder", "retro-folder" },
            _ => null,
        },
        (folder, user) => (string)user == "parent" || (string)folder == "retro-folder");

    [Fact]
    public void CanSee_FollowsTheServersLibraryAccess()
    {
        var access = Household();

        Assert.True(access.CanSee(Parent, GamesLibrary));
        Assert.True(access.CanSee(Child, RetroLibrary));
        Assert.False(access.CanSee(Child, GamesLibrary));
    }

    [Fact]
    public void CanSee_AViewNeedsEveryLibraryFolderItStandsFor()
    {
        var access = Household();

        Assert.True(access.CanSee(Parent, FoldersView));
        Assert.False(access.CanSee(Child, FoldersView));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-library")]
    public void CanSee_IsFalseForALibraryTheServerDoesntKnow(string? libraryId)
    {
        Assert.False(Household().CanSee(Parent, libraryId));
    }

    [Fact]
    public void CanSee_IsFalseWhenAnIdStandsForNoFolders()
    {
        var access = new GameLibraryAccess(_ => "parent", _ => Array.Empty<object>(), (_, _) => true);

        Assert.False(access.CanSee(Parent, GamesLibrary));
    }

    [Fact]
    public void CanSee_IsFalseWithoutAKnownUser()
    {
        var access = Household();

        Assert.False(access.CanSee(null, GamesLibrary));
        Assert.False(access.CanSee(Guid.Empty, GamesLibrary));
        Assert.False(access.CanSee(Guid.NewGuid(), GamesLibrary));
    }

    [Fact]
    public void CanSee_IsFalseWhenALookupThrows()
    {
        var folder = new object[] { "games-folder" };
        var userThrows = new GameLibraryAccess(_ => throw new InvalidOperationException("user store down"), _ => folder, (_, _) => true);
        var foldersThrow = new GameLibraryAccess(_ => "parent", _ => throw new InvalidOperationException("library gone"), (_, _) => true);
        var visibilityThrows = new GameLibraryAccess(_ => "parent", _ => folder, (_, _) => throw new InvalidOperationException("policy unreadable"));

        Assert.False(userThrows.CanSee(Parent, GamesLibrary));
        Assert.False(foldersThrow.CanSee(Parent, GamesLibrary));
        Assert.False(visibilityThrows.CanSee(Parent, GamesLibrary));
    }

    [Fact]
    public void Visible_KeepsOnlyTheUsersLibrariesInOrder()
    {
        var libraries = new[]
        {
            new GameLibrary { Id = GamesLibrary, Name = "Games" },
            new GameLibrary { Id = RetroLibrary, Name = "Retro" },
            new GameLibrary { Id = FoldersView, Name = "RomM" },
        };
        var access = Household();

        Assert.Equal(new[] { "Games", "Retro", "RomM" }, access.Visible(Parent, libraries).Select(l => l.Name));
        Assert.Equal(new[] { "Retro" }, access.Visible(Child, libraries).Select(l => l.Name));
        Assert.Empty(access.Visible(null, libraries));
    }
}
