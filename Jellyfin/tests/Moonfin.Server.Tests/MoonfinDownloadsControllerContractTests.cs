using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Moonfin.Server.Api;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

/// <summary>
/// A prepared download hands out a whole film, so its routes answer only people Jellyfin lets
/// download, and the app learns from Ping that it can ask for one.
/// </summary>
public sealed class MoonfinDownloadsControllerContractTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), "moonfin-downloads-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, recursive: true);
        }
    }

    // "Download" is the policy Jellyfin's own /Items/{id}/Download route carries; it checks the
    // user's Allow media downloading permission.
    [Fact]
    public void EveryRouteNeedsThePermissionToDownload()
    {
        var controller = typeof(MoonfinDownloadsController);
        var policies = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Select(a => a.Policy);
        Assert.Equal(new[] { "Download" }, policies);

        var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
            .ToList();
        Assert.NotEmpty(actions);
        Assert.All(actions, action => Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true)));
    }

    // Moonfin web reads preparedDownloadsSupported to choose between this route and Jellyfin's
    // plain download, and a plugin with no saved setting yet has them on.
    [Fact]
    public void PingTellsTheAppItCanPrepareDownloads()
    {
        var controller = new MoonfinController(
            new MoonfinSettingsService(new NoOpLogger<MoonfinSettingsService>(), _dataPath),
            null!, null!, null!, null!, null!, null!, null!,
            new NoOpLogger<MoonfinController>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var ping = Assert.IsType<OkObjectResult>(controller.Ping().Result).Value;

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ping));
        Assert.True(json.RootElement.GetProperty("preparedDownloadsSupported").GetBoolean());
    }
}
