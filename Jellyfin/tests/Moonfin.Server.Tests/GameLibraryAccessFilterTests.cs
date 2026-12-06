using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Moonfin.Games;
using Moonfin.Server.Api;
using Xunit;

namespace Moonfin.Server.Tests;

public sealed class GameLibraryAccessFilterTests
{
    private static readonly Guid Child = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string HiddenLibrary = "8f3e04c1bc361191c16f63a5c8f9c190";
    private const string SharedLibrary = "0c1e5a4f2b7d4e6a9f3b8c2d1e0f4a5b";

    private static readonly GameLibraryAccess ChildAccess = new(
        userId => userId == Child ? "child" : null,
        libraryId => new object[] { libraryId },
        (folder, _) => (string)folder == SharedLibrary);

    [Fact]
    public async Task HiddenLibrary_AnswersNotFoundWithoutRunningTheAction()
    {
        var (context, ran) = await RunAsync(HiddenLibrary, Child);

        Assert.IsType<NotFoundResult>(context.Result);
        Assert.False(ran);
    }

    [Fact]
    public async Task VisibleLibrary_RunsTheAction()
    {
        var (context, ran) = await RunAsync(SharedLibrary, Child);

        Assert.Null(context.Result);
        Assert.True(ran);
    }

    [Fact]
    public async Task CallerWithoutAUserId_AnswersNotFound()
    {
        var (context, ran) = await RunAsync(SharedLibrary, userId: null);

        Assert.IsType<NotFoundResult>(context.Result);
        Assert.False(ran);
    }

    [Fact]
    public async Task RouteWithoutALibrary_RunsTheAction()
    {
        var (context, ran) = await RunAsync(libraryId: null, Child);

        Assert.Null(context.Result);
        Assert.True(ran);
    }

    // Any controller with a library in its route has to carry the filter, so a new games route
    // can't skip the check.
    [Fact]
    public void EveryLibraryRoute_IsBehindTheFilter()
    {
        var libraryControllers = typeof(GamesController).Assembly.GetTypes()
            .Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(method => method.GetCustomAttributes<HttpMethodAttribute>())
                .Any(route => route.Template?.Contains("{" + GameLibraryAccessFilter.RouteKey + "}", StringComparison.Ordinal) == true))
            .ToList();

        Assert.Contains(typeof(GamesController), libraryControllers);
        Assert.All(libraryControllers, controller => Assert.Contains(
            controller.GetCustomAttributes<TypeFilterAttribute>(),
            filter => filter.ImplementationType == typeof(GameLibraryAccessFilter)));
    }

    private static async Task<(ActionExecutingContext Context, bool Ran)> RunAsync(string? libraryId, Guid? userId)
    {
        var claims = userId == null ? Array.Empty<Claim>() : new[] { new Claim("Jellyfin-UserId", userId.Value.ToString()) };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        var routeData = new RouteData();
        if (libraryId != null)
        {
            routeData.Values[GameLibraryAccessFilter.RouteKey] = libraryId;
        }

        var controller = new ProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
        var context = new ActionExecutingContext(
            new ActionContext(http, routeData, new ActionDescriptor()),
            new List<IFilterMetadata>(),
            new Dictionary<string, object?>(),
            controller);
        var ran = false;
        await new GameLibraryAccessFilter(ChildAccess).OnActionExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });
        return (context, ran);
    }

    private sealed class ProbeController : ControllerBase
    {
    }
}
