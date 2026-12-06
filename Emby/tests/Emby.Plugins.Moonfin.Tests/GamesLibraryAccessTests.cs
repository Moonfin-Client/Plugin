using System.Reflection;
using System.Runtime.CompilerServices;
using MediaBrowser.Model.Services;
using Xunit;
using EmbyGamesService = Emby.Plugins.Moonfin.Api.GamesService;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// Emby routes each request to its handler with no filter between them, so every handler for a
/// route with a library checks the caller's access itself. This fails when one doesn't.
/// </summary>
public class GamesLibraryAccessTests
{
    private static readonly MethodInfo Guard =
        typeof(EmbyGamesService).GetMethod("CanSeeLibrary", BindingFlags.NonPublic | BindingFlags.Instance)!;

    [Fact]
    public void EveryLibraryRoute_HasAHandler()
    {
        var routed = typeof(EmbyGamesService).Assembly.GetTypes()
            .Where(type => type.GetCustomAttributes<RouteAttribute>().Any(route => route.Path.StartsWith("/Moonfin/Games/{LibraryId}", StringComparison.Ordinal)))
            .ToHashSet();
        var handled = LibraryHandlers().Select(handler => handler.GetParameters()[0].ParameterType).ToHashSet();

        Assert.NotEmpty(routed);
        Assert.Subset(handled, routed);
    }

    [Fact]
    public void EveryLibraryHandler_ChecksTheCallersAccess()
    {
        Assert.NotNull(Guard);
        Assert.All(LibraryHandlers(), handler => Assert.True(
            Calls(handler, Guard),
            $"{handler.Name}({handler.GetParameters()[0].ParameterType.Name}) doesn't call {Guard.Name}."));
    }

    private static List<MethodInfo> LibraryHandlers() => typeof(EmbyGamesService)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        .Where(method => method.GetParameters() is [var request] && request.ParameterType.GetProperty("LibraryId") != null)
        .ToList();

    // Looks for a call to target in the method's IL, or in its state machine's for an async one.
    private static bool Calls(MethodInfo method, MethodInfo target)
    {
        var body = method.GetCustomAttribute<AsyncStateMachineAttribute>() is { } async
            ? async.StateMachineType.GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance)!
            : method;
        var il = body.GetMethodBody()!.GetILAsByteArray()!;
        for (var i = 0; i + 4 < il.Length; i++)
        {
            // call and callvirt, each followed by a method token.
            if (il[i] is not (0x28 or 0x6F))
            {
                continue;
            }

            try
            {
                var called = body.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                if (called?.Module == target.Module && called.MetadataToken == target.MetadataToken)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return false;
    }
}
