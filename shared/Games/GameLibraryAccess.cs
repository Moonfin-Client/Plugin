namespace Moonfin.Games;

/// <summary>
/// Whether a user can see a game library. Each server answers with its own library access for
/// the library's folder, so the games routes follow what the admin set for that user. An unknown
/// user or library, or a lookup that fails, is never visible.
/// </summary>
public sealed class GameLibraryAccess
{
    private readonly Func<Guid, object?> _findUser;
    private readonly Func<string, object, bool> _libraryVisibleTo;

    /// <param name="findUser">The server's user for an id, or null when there is none.</param>
    /// <param name="libraryVisibleTo">Whether the library with this id exists and the user can see it.</param>
    public GameLibraryAccess(Func<Guid, object?> findUser, Func<string, object, bool> libraryVisibleTo)
    {
        _findUser = findUser;
        _libraryVisibleTo = libraryVisibleTo;
    }

    public bool CanSee(Guid? userId, string? libraryId)
    {
        if (userId == null || userId.Value == Guid.Empty || string.IsNullOrWhiteSpace(libraryId))
        {
            return false;
        }

        try
        {
            var user = _findUser(userId.Value);
            return user != null && _libraryVisibleTo(libraryId!.Trim(), user);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The libraries in <paramref name="libraries"/> that the user can see.</summary>
    public List<GameLibrary> Visible(Guid? userId, IEnumerable<GameLibrary> libraries) =>
        libraries.Where(library => CanSee(userId, library.Id)).ToList();
}
