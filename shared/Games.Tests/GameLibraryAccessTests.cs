using Moonfin.Games;
using Xunit;

namespace Moonfin.Games.Tests;

public class GameLibraryAccessTests
{
    private static readonly Guid Parent = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Child = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string GamesLibrary = "8f3e04c1bc361191c16f63a5c8f9c190";
    private const string RetroLibrary = "0c1e5a4f2b7d4e6a9f3b8c2d1e0f4a5b";

    // The parent sees both libraries. The child's library access leaves Games out.
    private static GameLibraryAccess Household() => new(
        userId => userId == Parent ? "parent" : userId == Child ? "child" : null,
        (libraryId, user) => (string)user == "parent"
            ? libraryId is GamesLibrary or RetroLibrary
            : libraryId == RetroLibrary);

    [Fact]
    public void CanSee_FollowsTheServersLibraryAccess()
    {
        var access = Household();

        Assert.True(access.CanSee(Parent, GamesLibrary));
        Assert.True(access.CanSee(Child, RetroLibrary));
        Assert.False(access.CanSee(Child, GamesLibrary));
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
        var userThrows = new GameLibraryAccess(_ => throw new InvalidOperationException("user store down"), (_, _) => true);
        var libraryThrows = new GameLibraryAccess(_ => "parent", (_, _) => throw new InvalidOperationException("library gone"));

        Assert.False(userThrows.CanSee(Parent, GamesLibrary));
        Assert.False(libraryThrows.CanSee(Parent, GamesLibrary));
    }

    [Fact]
    public void Visible_KeepsOnlyTheUsersLibrariesInOrder()
    {
        var libraries = new[]
        {
            new GameLibrary { Id = GamesLibrary, Name = "Games" },
            new GameLibrary { Id = RetroLibrary, Name = "Retro" },
        };
        var access = Household();

        Assert.Equal(new[] { "Games", "Retro" }, access.Visible(Parent, libraries).Select(l => l.Name));
        Assert.Equal(new[] { "Retro" }, access.Visible(Child, libraries).Select(l => l.Name));
        Assert.Empty(access.Visible(null, libraries));
    }
}
