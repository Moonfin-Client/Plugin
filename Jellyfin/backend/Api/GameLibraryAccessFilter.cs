using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Moonfin.Games;

namespace Moonfin.Server.Api;

/// <summary>
/// Answers 404 on any route with a <c>{libraryId}</c> the caller can't see, before the action
/// runs, so a library hidden from a user stays hidden on every Games route, including routes
/// added later.
/// </summary>
internal sealed class GameLibraryAccessFilter : IAsyncActionFilter
{
    internal const string RouteKey = "libraryId";

    private readonly GameLibraryAccess _access;

    public GameLibraryAccessFilter(GameLibraryAccess access)
    {
        _access = access;
    }

    public Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.RouteData.Values.TryGetValue(RouteKey, out var libraryId) &&
            !_access.CanSee((context.Controller as ControllerBase)?.GetUserIdFromClaims(), libraryId as string))
        {
            context.Result = new NotFoundResult();
            return Task.CompletedTask;
        }

        return next();
    }
}
