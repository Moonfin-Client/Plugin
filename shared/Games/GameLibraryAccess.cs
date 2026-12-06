namespace Moonfin.Games;

/// <summary>
/// Whether a user can see a game library. Each server answers with its own library access for
/// the library folders the id stands for, so the games routes follow what the admin set for that
/// user. An unknown user or library, or a lookup that fails, is never visible.
/// </summary>
public sealed class GameLibraryAccess
{
    private readonly Func<Guid, object?> _findUser;
    private readonly Func<string, IReadOnlyCollection<object>?> _foldersBehind;
    private readonly Func<object, object, bool> _folderVisibleTo;

    /// <param name="findUser">The server's user for an id, or null when there is none.</param>
    /// <param name="foldersBehind">
    /// The library folders a configured id stands for: the one library it names, or every library
    /// folder for a view that spans several (so only a user who can see them all gets through).
    /// Null when the server doesn't know the id.
    /// </param>
    /// <param name="folderVisibleTo">Whether the user can see a library folder.</param>
    public GameLibraryAccess(
        Func<Guid, object?> findUser,
        Func<string, IReadOnlyCollection<object>?> foldersBehind,
        Func<object, object, bool> folderVisibleTo)
    {
        _findUser = findUser;
        _foldersBehind = foldersBehind;
        _folderVisibleTo = folderVisibleTo;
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
            var folders = user == null ? null : _foldersBehind(libraryId!.Trim());
            return folders != null && folders.Count > 0 && folders.All(folder => _folderVisibleTo(folder, user!));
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
